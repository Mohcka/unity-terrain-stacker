using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Keeps hand sculpting non-destructive. Sculpt the terrain with Unity's own brushes (raise / lower, smooth, set
/// height, stamp...): once a stroke settles, what it changed (the terrain now, minus what the stack makes) is added
/// into a <see cref="SculptStamp"/> and the terrain is rebuilt from the stack, so the sculpting survives every later
/// rebuild and can be moved, scaled, weakened, reordered, switched off or cleared like any stamp.
///
/// Strokes go into the stack's Sculpt Target, else the last sculpt layer in the stack, else a new layer made over the
/// whole terrain. Undo works through Unity's own terrain undo: it puts the heights back, and that change is captured
/// the same way. A stroke outside the target layer's footprint, or covered by stamps after it in the stack, does not
/// stick: the rebuild puts the stack's result back there.
///
/// The layer's sculpting is a float texture asset next to the scene, saved with the scene.
/// </summary>
[InitializeOnLoad]
public static class TerrainStackSculpt
{
    private const double Settle = 0.2;          // seconds after the last change before it is captured
    private const float NoChange = 1e-4f;       // metres; smaller differences are rounding
    private const int MaxResolution = 4097;

    private static readonly Dictionary<Terrain, double> s_Changed = new Dictionary<Terrain, double>();
    private static readonly List<Terrain> s_Due = new List<Terrain>();
    private static readonly List<HeightStamp> s_Stamps = new List<HeightStamp>();
    private static Material s_Material;
    private static bool s_Capturing;
    private static bool s_WarnedStale;
    private static int s_StrokeGroup = -1;      // undo group of the first uncaptured change, -1 if none
    private static bool s_AfterUndo;            // the pending changes came from an undo / redo

    /// <summary>Raised after strokes were captured into a layer.</summary>
    public static event System.Action<SculptStamp> Captured;

    static TerrainStackSculpt()
    {
        TerrainCallbacks.heightmapChanged += (terrain, region, synched) =>
        {
            if (terrain == null || s_Capturing || TerrainStackCompositor.Writing > 0) return;
            // The undo group the stroke's own terrain undo is in, so the capture can join it.
            if (s_StrokeGroup < 0) s_StrokeGroup = Undo.GetCurrentGroup();
            s_Changed[terrain] = EditorApplication.timeSinceStartup;
        };
        // Undo restores the layer's texels (recorded with the stroke) and the terrain's heights together, so the stack
        // rebuilds to exactly what it was. Look again after any undo in case something is left (a stroke from before
        // texels were recorded); such a capture must not record undo of its own, which would wipe the redo.
        Undo.undoRedoPerformed += () =>
        {
            s_AfterUndo = true;
            foreach (TerrainStack stack in TerrainStack.Active)
                if (stack != null)
                    foreach (Terrain terrain in stack.terrains)
                        if (terrain != null) s_Changed[terrain] = EditorApplication.timeSinceStartup;
        };
        EditorApplication.update += Update;
        EditorSceneManager.sceneSaving += (_, __) => SaveAll();
        AssemblyReloadEvents.beforeAssemblyReload += SaveAll;
    }

    private static void Update()
    {
        if (s_Changed.Count == 0 || EditorApplication.isPlayingOrWillChangePlaymode) return;
        if (GUIUtility.hotControl != 0) return; // mid-stroke
        double now = EditorApplication.timeSinceStartup;
        s_Due.Clear();
        foreach (var pair in s_Changed)
            if (now >= pair.Value + Settle) s_Due.Add(pair.Key);
        if (s_Due.Count == 0) return;
        foreach (Terrain terrain in s_Due) s_Changed.Remove(terrain);

        var byStack = new Dictionary<TerrainStack, List<Terrain>>();
        foreach (Terrain terrain in s_Due)
        {
            TerrainStack stack = StackOf(terrain);
            if (stack == null) continue;
            if (!byStack.TryGetValue(stack, out List<Terrain> list)) byStack[stack] = list = new List<Terrain>();
            list.Add(terrain);
        }
        bool fromUndo = s_AfterUndo;
        int group = s_StrokeGroup;
        if (s_Changed.Count == 0) { s_AfterUndo = false; s_StrokeGroup = -1; }
        foreach (var pair in byStack) Capture(pair.Key, pair.Value, false, fromUndo ? -2 : group);
    }

    private static TerrainStack StackOf(Terrain terrain)
    {
        foreach (TerrainStack stack in TerrainStack.Active)
            if (stack != null && stack.terrains.Contains(terrain)) return stack;
        return null;
    }

    private static Material CaptureMaterial()
    {
        if (s_Material == null)
        {
            Shader shader = Shader.Find("Hidden/TerrainStack/HeightStamp");
            if (shader != null) s_Material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        }
        return s_Material;
    }

    // ------------------------------------------------------------------ capture

    /// <summary>
    /// Add how far the terrains differ from what the stack makes into the stack's sculpt target (made if needed when
    /// there is a difference). Returns what happened, for the command line.
    /// The layer's old texels go into the undo, in <paramref name="undoGroup"/> (the stroke's own group, so one undo
    /// takes back the stroke and its capture together; -1 a group of its own); -2 (a capture after an undo or redo)
    /// records nothing, so the redo stays.
    /// </summary>
    public static string Capture(TerrainStack stack, List<Terrain> terrains, bool report, int undoGroup = -1)
    {
        if (stack == null) return "no stack";
        bool fromUndo = undoGroup == -2;
        if (!TerrainStackCompositor.IsCurrent(stack))
        {
            // After an undo the stack is often just not rebuilt yet; then the terrain matches it once it is.
            if (fromUndo) return "the stack has changes it has not applied; nothing captured";
            // The terrain still shows an older stack: the difference would not be sculpting.
            if (!s_WarnedStale)
                Debug.LogWarning("Terrain Stack: the terrain was sculpted while the stack had changes it had not applied yet, so the stroke was not kept. Rebuild the stack (or turn Auto on) before sculpting.");
            s_WarnedStale = true;
            return "the stack has changes it has not applied (rebuild first); nothing captured";
        }
        s_WarnedStale = false;
        Material mat = CaptureMaterial();
        if (mat == null) return "composite shader missing";

        SculptStamp layer = Target(stack);
        bool created = false;
        if (layer == null)
        {
            // Only make a layer when there is something to keep.
            if (!AnyDifference(stack, terrains)) return "no difference to capture";
            layer = AddLayer(stack, "Sculpt");
            created = true;
        }
        float strength = layer.Strength * layer.opacity;
        if (Mathf.Abs(strength) < 0.01f)
        {
            Debug.LogWarning("Terrain Stack: sculpt layer '" + layer.name + "' has no strength (scale Y or opacity is 0), so strokes cannot go into it.");
            return "layer has no strength";
        }

        Texture2D tex = layer.sculpt;
        float[] before = tex.GetPixelData<float>(0).ToArray();
        // The capture undoes the layer's cap exactly (and keeps nothing past it), so it needs the cap as the composite applies it.
        var limit = layer.limitChange
            ? new Vector4(1f, Mathf.Max(0f, layer.maxLower), Mathf.Max(0f, layer.maxRaise), Mathf.Max(0f, layer.limitSoftness))
            : Vector4.zero;
        float[] after = AddDifference(stack, terrains, tex, layer.Footprint, layer.opacity, layer.falloff, layer.falloffRange, layer.Strength, limit);
        float biggest = 0f;
        int changed = 0;
        for (int i = 0; i < after.Length; i++)
        {
            float d = Mathf.Abs(after[i] - before[i]);
            if (d <= NoChange) { after[i] = before[i]; continue; } // keep rounding out of the layer
            changed++;
            if (d > biggest) biggest = d;
        }
        if (changed == 0)
        {
            if (created) Undo.DestroyObjectImmediate(layer.gameObject);
            return "no difference to capture";
        }

        // Undo puts these texels back as they were, rather than capturing the difference the undone heights make: off
        // the heightmap's grid (a moved or scaled layer) capture and rebuild resample, so that difference would not
        // cancel the stroke exactly and leave its edge behind.
        if (!fromUndo) Undo.RegisterCompleteObjectUndo(new Object[] { tex, layer }, "Sculpt");
        tex.SetPixelData(after, 0);
        tex.Apply(false);
        EditorUtility.SetDirty(tex);
        layer.revision++;
        EditorUtility.SetDirty(layer);
        EditorSceneManager.MarkSceneDirty(layer.gameObject.scene);
        if (undoGroup >= 0 && undoGroup <= Undo.GetCurrentGroup()) Undo.CollapseUndoOperations(undoGroup);
        // Rebuild now: the terrain then shows the stack again, with the stroke in it.
        s_Capturing = true;
        try { TerrainStackCompositor.Rebuild(stack); }
        finally { s_Capturing = false; }
        Captured?.Invoke(layer);
        return "captured into '" + layer.name + "' (" + layer.id + "): " + changed + " texels changed, up to " + biggest.ToString("0.###") + " m" +
               (created ? " (new layer)" : "");
    }

    /// <summary>
    /// The texels of <paramref name="layerTex"/> (a layer placed by <paramref name="footprint"/>, with that opacity,
    /// falloff and strength) plus how far each terrain differs from what the stack makes there, in metres before the
    /// strength. All on the GPU but the final readback.
    /// </summary>
    private static float[] AddDifference(TerrainStack stack, List<Terrain> terrains, Texture layerTex, Matrix4x4 footprint,
        float opacity, HeightStamp.FalloffShape falloff, float falloffRange, float strength, Vector4 limitMetres)
    {
        Material mat = CaptureMaterial();
        int w = layerTex.width, h = layerTex.height;
        RenderTexture active = RenderTexture.active;
        RenderTexture src = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear);
        src.filterMode = FilterMode.Point;
        Graphics.Blit(layerTex, src);

        foreach (Terrain terrain in terrains)
        {
            if (terrain == null || terrain.terrainData == null) continue;
            TerrainData data = terrain.terrainData;
            Vector3 origin = terrain.transform.position, size = data.size;
            int res = data.heightmapResolution;
            RenderTexture heights = TerrainStackCompositor.Heights(stack, terrain);
            if (heights == null) continue;
            // Encoded exactly as the terrain stores it (the compositor's encode pass), so it matches the terrain bit for bit.
            RenderTexture baseline = RenderTexture.GetTemporary(res, res, 0, Terrain.heightmapRenderTextureFormat, RenderTextureReadWrite.Linear);
            Graphics.Blit(heights, baseline, mat, 1);
            RenderTexture.ReleaseTemporary(heights);
            baseline.filterMode = FilterMode.Bilinear;
            mat.SetTexture("_CurTex", data.heightmapTexture);
            mat.SetTexture("_BaseTex", baseline);
            mat.SetMatrix("_StampToWorld", footprint);
            mat.SetVector("_TerrainOrigin", new Vector4(origin.x, origin.y, origin.z, res));
            mat.SetVector("_TerrainSize", size);
            mat.SetVector("_StampHeight", new Vector4(0f, 0f, opacity, 0f));
            mat.SetVector("_StampBlend", new Vector4(0f, (int)falloff, falloffRange, 0f));
            mat.SetVector("_Capture", new Vector4(size.y, 1f / strength, res, 0f));
            mat.SetVector("_LimitMetres", limitMetres);
            RenderTexture dst = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear);
            dst.filterMode = FilterMode.Point;
            Graphics.Blit(src, dst, mat, 5);
            RenderTexture.ReleaseTemporary(src);
            RenderTexture.ReleaseTemporary(baseline);
            src = dst;
        }

        var read = new Texture2D(w, h, TextureFormat.RFloat, false, true);
        RenderTexture.active = src;
        read.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
        read.Apply(false);
        RenderTexture.active = active;
        RenderTexture.ReleaseTemporary(src);
        float[] result = read.GetPixelData<float>(0).ToArray();
        Object.DestroyImmediate(read);
        return result;
    }

    /// <summary>Whether any terrain differs from what the stack makes: the same capture into a blank, terrain-sized scratch layer.</summary>
    private static bool AnyDifference(TerrainStack stack, List<Terrain> terrains)
    {
        foreach (Terrain terrain in terrains)
        {
            if (terrain == null || terrain.terrainData == null) continue;
            TerrainData data = terrain.terrainData;
            int res = data.heightmapResolution;
            Vector3 o = terrain.transform.position, s = data.size;
            float spacing = s.x / (res - 1);
            var footprint = Matrix4x4.TRS(new Vector3(o.x + s.x * 0.5f, 0f, o.z + s.z * 0.5f), Quaternion.identity,
                new Vector3(res * spacing, 1f, res * s.z / (res - 1)));
            var blank = RenderTexture.GetTemporary(res, res, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear);
            RenderTexture active = RenderTexture.active;
            RenderTexture.active = blank;
            GL.Clear(false, true, Color.clear);
            RenderTexture.active = active;
            float[] diff = AddDifference(stack, new List<Terrain> { terrain }, blank, footprint, 1f, HeightStamp.FalloffShape.None, 0.1f, 1f, Vector4.zero);
            RenderTexture.ReleaseTemporary(blank);
            foreach (float d in diff) if (Mathf.Abs(d) > NoChange) return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ layers

    /// <summary>The layer strokes go into: the stack's sculpt target, else the last sculpt layer in the stack. Null if none.</summary>
    public static SculptStamp Target(TerrainStack stack)
    {
        SculptStamp t = stack.sculptTarget;
        if (t != null && t.isActiveAndEnabled && t.sculpt != null && TerrainStack.Owner(t) == stack) return t;
        stack.GetStamps(s_Stamps);
        for (int i = s_Stamps.Count - 1; i >= 0; i--)
            if (s_Stamps[i] is SculptStamp s && s.sculpt != null) return s;
        return null;
    }

    /// <summary>
    /// A new, empty sculpt layer at the end of the stack's height stamps, covering all its terrains with one texel per
    /// heightmap vertex (so sculpting keeps the brush's detail).
    /// </summary>
    public static SculptStamp AddLayer(TerrainStack stack, string name)
    {
        float x0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, z1 = float.MinValue, spacing = 1f;
        bool any = false;
        foreach (Terrain terrain in stack.terrains)
        {
            if (terrain == null || terrain.terrainData == null) continue;
            Vector3 o = terrain.transform.position, s = terrain.terrainData.size;
            if (!any) spacing = s.x / (terrain.terrainData.heightmapResolution - 1);
            any = true;
            x0 = Mathf.Min(x0, o.x); z0 = Mathf.Min(z0, o.z); x1 = Mathf.Max(x1, o.x + s.x); z1 = Mathf.Max(z1, o.z + s.z);
        }
        if (!any) { x0 = z0 = -50f; x1 = z1 = 50f; }
        // Texel centres on the heightmap's vertices: the footprint reaches half a texel past the terrain's edge.
        int resX = Mathf.Clamp(Mathf.RoundToInt((x1 - x0) / spacing) + 1, 2, MaxResolution);
        int resZ = Mathf.Clamp(Mathf.RoundToInt((z1 - z0) / spacing) + 1, 2, MaxResolution);
        float sx = (x1 - x0) / (resX - 1), sz = (z1 - z0) / (resZ - 1);

        var go = new GameObject(name);
        Undo.RegisterCreatedObjectUndo(go, "Add Sculpt Layer");
        Transform folder = TerrainStackOrganizer.EnsureFolder(stack, TerrainStackFolder.Kind.Height);
        go.transform.SetParent(folder, false);
        go.transform.SetAsLastSibling();
        go.transform.position = new Vector3((x0 + x1) * 0.5f, stack.groundLevel, (z0 + z1) * 0.5f);
        go.transform.rotation = Quaternion.identity;
        Vector3 parentScale = folder.lossyScale;
        go.transform.localScale = new Vector3(resX * sx / parentScale.x, 1f / parentScale.y, resZ * sz / parentScale.z);
        var layer = go.AddComponent<SculptStamp>();
        layer.mode = HeightStamp.BlendMode.Add;
        layer.falloff = HeightStamp.FalloffShape.None;
        TerrainStackSetup.EnsureIds(stack);
        layer.sculpt = NewTexture(layer, resX, resZ);
        EditorUtility.SetDirty(layer);
        EditorSceneManager.MarkSceneDirty(go.scene);
        return layer;
    }

    private static Texture2D NewTexture(SculptStamp layer, int w, int h)
    {
        var tex = new Texture2D(w, h, TextureFormat.RFloat, false, true)
        {
            name = layer.name + " Sculpt", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
        };
        tex.SetPixelData(new float[w * h], 0);
        tex.Apply(false);
        string scenePath = layer.gameObject.scene.path;
        string folder = string.IsNullOrEmpty(scenePath) ? "Assets/TerrainStack" : Path.GetDirectoryName(scenePath).Replace('\\', '/');
        string scene = string.IsNullOrEmpty(scenePath) ? "Untitled" : Path.GetFileNameWithoutExtension(scenePath);
        string path = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + scene + "_Sculpt_" + layer.id + ".asset");
        AssetDatabase.CreateAsset(tex, path);
        return tex;
    }

    /// <summary>Empty a layer: its sculpting is gone, the layer stays.</summary>
    public static void Clear(SculptStamp layer)
    {
        if (layer == null || layer.sculpt == null) return;
        Texture2D tex = layer.sculpt;
        tex.SetPixelData(new float[tex.width * tex.height], 0);
        tex.Apply(false);
        EditorUtility.SetDirty(tex);
        Undo.RecordObject(layer, "Clear Sculpt Layer");
        layer.revision++;
        EditorUtility.SetDirty(layer);
    }

    /// <summary>Make a layer the one strokes go into.</summary>
    public static void SetTarget(TerrainStack stack, SculptStamp layer)
    {
        Undo.RecordObject(stack, "Sculpt Target");
        stack.sculptTarget = layer;
        EditorUtility.SetDirty(stack);
    }

    /// <summary>Select the stack's first terrain so Unity's sculpt brushes are at hand, with strokes going into this layer.</summary>
    public static void SculptInto(SculptStamp layer)
    {
        TerrainStack stack = TerrainStack.Owner(layer);
        if (stack == null) return;
        SetTarget(stack, layer);
        foreach (Terrain terrain in stack.terrains)
            if (terrain != null) { Selection.activeGameObject = terrain.gameObject; break; }
    }

    /// <summary>Lowest and highest change in a layer, in metres (before its strength).</summary>
    public static Vector2 Range(SculptStamp layer)
    {
        if (layer == null || layer.sculpt == null) return Vector2.zero;
        var data = layer.sculpt.GetPixelData<float>(0);
        float lo = 0f, hi = 0f;
        for (int i = 0; i < data.Length; i++) { lo = Mathf.Min(lo, data[i]); hi = Mathf.Max(hi, data[i]); }
        return new Vector2(lo, hi);
    }

    private static void SaveAll()
    {
        foreach (SculptStamp layer in Object.FindObjectsByType<SculptStamp>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (layer.sculpt != null && EditorUtility.IsDirty(layer.sculpt)) AssetDatabase.SaveAssetIfDirty(layer.sculpt);
    }
}
