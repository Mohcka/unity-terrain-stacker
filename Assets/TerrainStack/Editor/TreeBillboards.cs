using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

/// <summary>
/// Bakes a billboard for a tree prefab from its own full-detail model and adds it as the prefab's last LOD: how distant
/// trees are drawn cheaply, as SpeedTree, Unity's Tree Creator and impostor tools do.
///
/// The billboard is two crossed cards (8 triangles) showing the tree from the front and from the side, one 512 x 512
/// texture holding both views. Crossed cards rather than a camera-facing quad, because a quad that turns to face you
/// swims as you move your head in VR. The textures are compressed for Quest (ASTC 6x6, about 80 KB each with mipmaps)
/// and the material is GPU-instanced, so thousands of far trees draw in a handful of batches.
///
/// Next to the colour, a normal map is baked from the same views: which way the model's surface faces at each pixel.
/// With it the sun lights a billboard pixel by pixel like the model, bright on the sunny side and darker away from it,
/// instead of the whole card at one brightness. The colour is also darkened a little where the surface sits deep in
/// the tree (seen through gaps), which the flat card cannot show by itself.
///
/// The billboard takes over at <see cref="BillboardDistance"/> metres (at LOD bias 1, in VR's 90 degree view); the
/// prefab's own detail levels are moved closer if they ran further than that. A baked prefab gets the asset label
/// <see cref="Label"/> (editor-only, nothing in the build), which the Terrain Stack shows as a badge on its tile.
/// Baking again replaces the billboard. Generated files go in <see cref="Folder"/>.
/// </summary>
public static class TreeBillboards
{
    public const string Label = "TS_Billboard";
    public const string Folder = "Assets/TerrainStack/Billboards";

    /// <summary>Distance in metres at which a tree becomes its billboard, at LOD bias 1 and a 90 degree field of view.</summary>
    public const float BillboardDistance = 60f;

    /// <summary>Below this share of the screen's height the billboard is culled too (the terrain's tree distance usually comes first).</summary>
    private const float CullHeight = 0.002f;

    /// <summary>Prefabs at least this tall get a billboard on their own when scattered; smaller props do not need one.</summary>
    public const float AutoBakeHeight = 3f;

    private const int Size = 512; // atlas: front view on the left half, side view on the right
    private const string ChildName = "Billboard";
    private const float Cutoff = 0.45f;
    private const string NormalShader = "Hidden/TerrainStack/BillboardNormals";
    private const string AlbedoShader = "Hidden/TerrainStack/BillboardAlbedo";

    /// <summary>
    /// How much darker the back of the tree is than its front, in the baked colour. Off (0) by default: compared side by
    /// side it only dimmed the billboards without adding contrast. Crossed cards only; the Facing style never darkens.
    /// Kept per user (EditorPrefs); takes effect at the next bake.
    /// </summary>
    public static float DepthShade
    {
        get => EditorPrefs.GetFloat("TerrainStack.BillboardDepthShade", 0f);
        set => EditorPrefs.SetFloat("TerrainStack.BillboardDepthShade", Mathf.Clamp01(value));
    }

    /// <summary>
    /// How far the baked normals are tilted upward (0 = as baked). Two crossed cards only hold the tree as seen along two
    /// axes, so from most angles the normals you see point partly away from the sun and the billboard drew darker than
    /// the model (about 75% of its sunlight front-lit, 52% backlit). Leaning them up, where the sky and a high sun are,
    /// brings the brightness back while keeping the light and dark across the tree.
    /// </summary>
    public static float UpBias = 0.6f;

    /// <summary>
    /// Baked into the colour to make up for the light the cards cannot catch: tree generators often give both faces of a
    /// needle card the same outward normal, so the model shows sunlit needles on the far side of the crown through its
    /// gaps, and a normal map cannot hold a normal facing away from the viewer. SpeedTree and Unity's tree tools have the
    /// same "billboard brightness" setting.
    /// </summary>
    public static float Brightness = 1.45f;

    /// <summary>The same for the Facing style: one card always turned to you catches more of the sun than crossed cards do.</summary>
    public static float FacingBrightness = 1.2f;

    /// <summary>
    /// Crossed: two fixed cards (the front and side views), steady in VR. Facing: one card that turns round its upright
    /// axis to face the camera (front view only, no depth shading), which never shows a card edge-on but turns as you
    /// walk past. Kept per user (EditorPrefs); takes effect at the next bake.
    /// </summary>
    public enum Style { Crossed, Facing }

    private const string FacingShader = "TerrainStack/Billboard Facing";

    public static Style CurrentStyle
    {
        get => (Style)EditorPrefs.GetInt("TerrainStack.BillboardStyle", (int)Style.Crossed);
        set => EditorPrefs.SetInt("TerrainStack.BillboardStyle", (int)value);
    }

    /// <summary>True if the prefab carries a billboard baked here.</summary>
    public static bool HasBillboard(GameObject prefab) =>
        prefab != null && AssetDatabase.GetLabels(prefab).Contains(Label);

    /// <summary>The prefab's height in metres, from its renderers.</summary>
    public static float Height(GameObject prefab)
    {
        Bounds? b = null;
        foreach (Renderer r in prefab.GetComponentsInChildren<Renderer>())
        {
            if (r.transform.name == ChildName) continue;
            if (b == null) b = r.bounds;
            else { Bounds e = b.Value; e.Encapsulate(r.bounds); b = e; }
        }
        return b?.size.y ?? 0f;
    }

    /// <summary>Bake billboards for the prefabs that are tall enough and have none yet. Returns one line per bake.</summary>
    public static List<string> BakeMissing(IEnumerable<GameObject> prefabs)
    {
        var log = new List<string>();
        foreach (GameObject prefab in prefabs.Where(p => p != null).Distinct())
            if (!HasBillboard(prefab) && Height(prefab) >= AutoBakeHeight) log.Add(Bake(prefab));
        return log;
    }

    /// <summary>Bake (or bake again) a prefab's billboard and make it the prefab's last LOD. Returns a line saying what was done.</summary>
    public static string Bake(GameObject prefabAsset)
    {
        string prefabPath = AssetDatabase.GetAssetPath(prefabAsset);
        if (string.IsNullOrEmpty(prefabPath) || !prefabPath.EndsWith(".prefab")) return "skipped " + prefabAsset.name + ": not a prefab asset";
        Directory.CreateDirectory(Folder);
        string name = prefabAsset.name;

        GameObject root = PrefabUtility.LoadPrefabContents(prefabPath);
        try
        {
            // ---- the levels the prefab already has, without a billboard from an earlier bake
            var group = root.GetComponent<LODGroup>();
            var lods = new List<LOD>();
            if (group != null) lods.AddRange(group.GetLODs());
            else
            {
                // A plain MeshRenderer prefab: its renderers become LOD0 of a new group.
                group = root.AddComponent<LODGroup>();
                lods.Add(new LOD(0.5f, root.GetComponentsInChildren<Renderer>()));
            }
            Transform old = root.transform.Find(ChildName);
            if (old != null)
            {
                lods.RemoveAll(l => l.renderers.All(r => r == null || r.transform.IsChildOf(old)));
                Object.DestroyImmediate(old.gameObject);
            }
            if (lods.Count == 0) return "skipped " + name + ": no renderers";
            Renderer[] detail = lods[0].renderers.Where(r => r != null).ToArray();
            if (detail.Length == 0) return "skipped " + name + ": its first LOD has no renderers";

            // ---- what to frame: the full-detail model, in the prefab's own space
            Bounds bounds = detail[0].bounds;
            foreach (Renderer r in detail) bounds.Encapsulate(r.bounds);
            bounds = new Bounds(root.transform.InverseTransformPoint(bounds.center), bounds.size);

            // Each view is half the atlas wide and all of it high; frame the model so it fits either way.
            const float aspect = 0.5f;
            float viewHeight = Mathf.Max(bounds.size.y, Mathf.Max(bounds.size.x, bounds.size.z) / aspect) * 1.02f;
            float viewWidth = viewHeight * aspect;

            Style style = CurrentStyle;
            (Texture2D atlas, Texture2D normals) = Render(detail, bounds, viewHeight, style == Style.Facing ? 0f : DepthShade,
                style == Style.Facing ? FacingBrightness : Brightness);
            string texturePath = Folder + "/" + name + "_Billboard.png";
            string normalPath = Folder + "/" + name + "_Billboard_Normal.png";
            File.WriteAllBytes(texturePath, atlas.EncodeToPNG());
            File.WriteAllBytes(normalPath, normals.EncodeToPNG());
            Object.DestroyImmediate(atlas);
            Object.DestroyImmediate(normals);
            AssetDatabase.ImportAsset(texturePath);
            AssetDatabase.ImportAsset(normalPath);
            ImportForQuest(texturePath, false);
            ImportForQuest(normalPath, true);

            Material material = BillboardMaterial(name, AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath), AssetDatabase.LoadAssetAtPath<Texture2D>(normalPath), style);
            Mesh mesh = style == Style.Facing ? FacingMesh(name, bounds, viewWidth, viewHeight) : CardMesh(name, bounds, viewWidth, viewHeight);

            // ---- the billboard child and its LOD level
            var card = new GameObject(ChildName);
            card.transform.SetParent(root.transform, false);
            card.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = card.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.BlendProbes; // the same ambient as the model it stands in for
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

            // Where the billboard takes over, as a share of the screen's height: the tree's size over the width a
            // 90 degree view spans at that distance (2 * d * tan 45 = 2d).
            float takeOver = Mathf.Clamp(group.size / (2f * BillboardDistance), 0.01f, 0.6f);
            var heights = lods.Select(l => l.screenRelativeTransitionHeight).ToList();
            // Detail levels end no later than the billboard starts; earlier ones stay above it, in order.
            heights[heights.Count - 1] = Mathf.Max(heights[heights.Count - 1], takeOver);
            for (int i = heights.Count - 2; i >= 0; i--) heights[i] = Mathf.Max(heights[i], heights[i + 1] + 0.02f);
            var result = new List<LOD>();
            for (int i = 0; i < lods.Count; i++) result.Add(new LOD(Mathf.Min(heights[i], 0.99f - 0.02f * i), lods[i].renderers));
            result.Add(new LOD(CullHeight, new Renderer[] { renderer }));
            group.SetLODs(result.ToArray());
            group.RecalculateBounds();
            UseCrossFade(group);

            PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }

        GameObject saved = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
        var labels = AssetDatabase.GetLabels(saved).ToList();
        if (!labels.Contains(Label)) { labels.Add(Label); AssetDatabase.SetLabels(saved, labels.ToArray()); }
        AssetDatabase.SaveAssets();
        var levels = saved.GetComponent<LODGroup>().GetLODs();
        return name + ": billboard from " + Mathf.RoundToInt(saved.GetComponent<LODGroup>().size / (2f * levels[levels.Length - 2].screenRelativeTransitionHeight)) +
               " m (LOD bias 1), " + levels.Length + " LODs, " + Folder + "/" + name + "_Billboard.png";
    }

    /// <summary>
    /// The front view into the left half of each atlas and the side view into the right. Colour is the plain albedo, so
    /// the runtime light does all the shading, darkened a little with depth; normals are turned into each card's own frame.
    /// </summary>
    private static (Texture2D colour, Texture2D normals) Render(Renderer[] detail, Bounds bounds, float viewHeight, float depthShade, float brightness)
    {
        const int layer = 31;
        var holder = new GameObject("Billboard Bake") { hideFlags = HideFlags.HideAndDontSave };
        var copies = new List<GameObject>();
        var offset = new Vector3(0f, -2000f, 0f);
        foreach (Renderer r in detail)
        {
            var filter = r.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) continue;
            var copy = new GameObject("part") { hideFlags = HideFlags.HideAndDontSave, layer = layer };
            copy.transform.SetPositionAndRotation(r.transform.position + offset, r.transform.rotation);
            copy.transform.localScale = r.transform.lossyScale;
            copy.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            var mr = copy.AddComponent<MeshRenderer>();
            mr.sharedMaterials = r.sharedMaterials;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            copies.Add(copy);
        }

        var cam = holder.AddComponent<Camera>();
        cam.orthographic = true;
        cam.orthographicSize = viewHeight * 0.5f;
        cam.aspect = 0.5f;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.cullingMask = 1 << layer;
        cam.nearClipPlane = 0.1f;
        cam.farClipPlane = 1000f;
        // Both passes swap the tree's shaders for bake shaders: plain albedo (no lighting, so the billboard is lit once,
        // at runtime, like the model) and the surface normals.
        Shader normalShader = Shader.Find(NormalShader);
        Shader albedoShader = Shader.Find(AlbedoShader);

        var atlas = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
        var normals = new Texture2D(Size, Size, TextureFormat.RGBA32, false, true);
        var rt = new RenderTexture(Size / 2, Size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { antiAliasing = 4 };
        var colourRt = new RenderTexture(Size / 2, Size, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
        Vector3 centre = bounds.center + offset;
        float bottom = bounds.min.y + offset.y;
        float distance = bounds.extents.magnitude + 10f;
        // Front: looking along +z, the card faces -z. Side: looking along -x (from the tree's right), the card faces +x.
        // The camera's right is the texture's +u: +x for the front, +z for the side.
        (Vector3 dir, Vector3 right, int x)[] views = { (Vector3.forward, Vector3.right, 0), (Vector3.left, Vector3.forward, Size / 2) };
        foreach (var (dir, right, x) in views)
        {
            var target = new Vector3(centre.x, bottom + viewHeight * 0.5f, centre.z);
            cam.transform.SetPositionAndRotation(target - dir * distance, Quaternion.LookRotation(dir, Vector3.up));

            cam.targetTexture = colourRt;
            cam.backgroundColor = new Color(0.12f, 0.16f, 0.1f, 0f); // dark green fringe, not black, where alpha cuts
            cam.RenderWithShader(albedoShader, "RenderType");
            RenderTexture.active = colourRt;
            atlas.ReadPixels(new Rect(0, 0, Size / 2, Size), x, 0);

            // How deep each pixel's surface is, measured across the tree's bounds along the view.
            float reach = Mathf.Abs(Vector3.Dot(bounds.extents, new Vector3(Mathf.Abs(dir.x), Mathf.Abs(dir.y), Mathf.Abs(dir.z))));
            float along = Vector3.Dot(bounds.center + offset - cam.transform.position, dir);
            Shader.SetGlobalFloat("_BakeNear", along - reach);
            Shader.SetGlobalFloat("_BakeFar", along + reach);
            cam.targetTexture = rt;
            Vector3 facing = -dir;
            cam.backgroundColor = new Color(facing.x * 0.5f + 0.5f, facing.y * 0.5f + 0.5f, facing.z * 0.5f + 0.5f, 0f);
            cam.RenderWithShader(normalShader, "RenderType");
            RenderTexture.active = rt;
            normals.ReadPixels(new Rect(0, 0, Size / 2, Size), x, 0);
            RenderTexture.active = null;

            ToCardSpace(atlas, normals, x, right, Vector3.up, facing, depthShade, brightness);
        }
        atlas.Apply();
        normals.Apply();
        cam.targetTexture = null;

        rt.Release();
        colourRt.Release();
        Object.DestroyImmediate(rt);
        Object.DestroyImmediate(colourRt);
        foreach (GameObject c in copies) Object.DestroyImmediate(c);
        Object.DestroyImmediate(holder);
        return (atlas, normals);
    }

    /// <summary>
    /// One view of the bake, in place: world-space normals become the card's tangent space (x along the texture's u,
    /// y up, z out of the card towards the viewer), which is what the Standard shader's normal map reads. Where the
    /// tree is, the colour is darkened by how deep the surface sits.
    /// </summary>
    private static void ToCardSpace(Texture2D colour, Texture2D normals, int x0, Vector3 tangent, Vector3 bitangent, Vector3 facing, float depthShade, float brightness)
    {
        Color[] n = normals.GetPixels(x0, 0, Size / 2, Size);
        Color[] c = colour.GetPixels(x0, 0, Size / 2, Size);
        for (int i = 0; i < n.Length; i++)
        {
            float depth = n[i].a;
            var world = new Vector3(n[i].r * 2f - 1f, n[i].g * 2f - 1f, n[i].b * 2f - 1f);
            var t = new Vector3(Vector3.Dot(world, tangent), Vector3.Dot(world, bitangent), Vector3.Dot(world, facing));
            // Anti-aliased edges average with the background; a surface seen edge-on still leans a little towards the viewer.
            t.z = Mathf.Max(t.z, 0.15f);
            t = t.sqrMagnitude > 1e-6f ? t.normalized : Vector3.forward;
            t = (t + new Vector3(0f, UpBias, 0f)).normalized; // y is up in the card's frame
            if (depth <= 0f) t = Vector3.forward; // nothing here: flat, so mipmaps do not pull odd normals into the edges
            n[i] = new Color(t.x * 0.5f + 0.5f, t.y * 0.5f + 0.5f, t.z * 0.5f + 0.5f, 1f);
            if (depth > 0f)
            {
                float shade = (1f - depthShade * Mathf.Clamp01(depth)) * brightness;
                c[i] = new Color(Mathf.Clamp01(c[i].r * shade), Mathf.Clamp01(c[i].g * shade), Mathf.Clamp01(c[i].b * shade), c[i].a);
            }
        }
        normals.SetPixels(x0, 0, Size / 2, Size, n);
        colour.SetPixels(x0, 0, Size / 2, Size, c);
    }

    /// <summary>
    /// One card standing on the model's base, showing the front view (left half of the atlas). The shader turns it to face
    /// the camera: vertex X is the corner's offset plus the centre, and the centre's X/Z goes in UV1 for the shader.
    /// </summary>
    private static Mesh FacingMesh(string name, Bounds bounds, float width, float height)
    {
        string path = Folder + "/" + name + "_Billboard.asset";
        var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        bool created = mesh == null;
        if (created) mesh = new Mesh();
        mesh.Clear();
        mesh.name = name + "_Billboard";
        float x = bounds.center.x, z = bounds.center.z, y0 = bounds.min.y, y1 = y0 + height, h = width * 0.5f;
        mesh.SetVertices(new List<Vector3> { new Vector3(x - h, y0, z), new Vector3(x + h, y0, z), new Vector3(x + h, y1, z), new Vector3(x - h, y1, z) });
        mesh.SetUVs(0, new List<Vector2> { new Vector2(0f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 1f), new Vector2(0f, 1f) });
        mesh.SetUVs(1, Enumerable.Repeat(new Vector2(x, z), 4).ToList());
        mesh.SetNormals(Enumerable.Repeat(Vector3.back, 4).ToList()); // the shader sets the real ones
        mesh.SetTangents(Enumerable.Repeat(new Vector4(1f, 0f, 0f, -1f), 4).ToList());
        mesh.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
        // Turning, the card sweeps a circle round the centre: bounds wide enough for every turn, so it is never culled early.
        mesh.bounds = new Bounds(new Vector3(x, (y0 + y1) * 0.5f, z), new Vector3(width, height, width));
        if (created) AssetDatabase.CreateAsset(mesh, path);
        else EditorUtility.SetDirty(mesh);
        return mesh;
    }

    /// <summary>Two crossed cards, both faces, standing on the model's base: the front view facing z, the side view facing x.</summary>
    private static Mesh CardMesh(string name, Bounds bounds, float width, float height)
    {
        string path = Folder + "/" + name + "_Billboard.asset";
        var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        bool created = mesh == null;
        if (created) mesh = new Mesh();
        mesh.Clear();
        mesh.name = name + "_Billboard";

        float x = bounds.center.x, z = bounds.center.z, y0 = bounds.min.y, y1 = y0 + height, h = width * 0.5f;
        Vector3[] front = { new Vector3(x - h, y0, z), new Vector3(x + h, y0, z), new Vector3(x + h, y1, z), new Vector3(x - h, y1, z) };
        Vector3[] side = { new Vector3(x, y0, z - h), new Vector3(x, y0, z + h), new Vector3(x, y1, z + h), new Vector3(x, y1, z - h) };
        Vector2[] frontUv = { new Vector2(0f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 1f), new Vector2(0f, 1f) };
        Vector2[] sideUv = { new Vector2(0.5f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0.5f, 1f) };

        // Each card twice, once per face, so each face has its own normal: the way it faces. The normal map was baked
        // with x along the texture's u, y up and z towards the viewer; the tangent (u) and its sign set that frame up.
        // Seen from behind, a card shows the same picture mirrored, lit as if the tree's hidden side looked like its front.
        var v = new List<Vector3>();
        var uv = new List<Vector2>();
        var n = new List<Vector3>();
        var tangents = new List<Vector4>();
        var tris = new List<int>();
        void Face(Vector3[] quad, Vector2[] quadUv, Vector3 normal, Vector3 u, bool flip)
        {
            int b = v.Count;
            v.AddRange(quad);
            uv.AddRange(quadUv);
            // Unity's bitangent is cross(normal, tangent) * w: pick w so it points up, like the texture's v.
            float w = Vector3.Dot(Vector3.Cross(normal, u), Vector3.up) > 0f ? 1f : -1f;
            for (int i = 0; i < 4; i++) { n.Add(normal); tangents.Add(new Vector4(u.x, u.y, u.z, w)); }
            if (flip) tris.AddRange(new[] { b, b + 2, b + 1, b, b + 3, b + 2 });
            else tris.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
        }
        Face(front, frontUv, Vector3.back, Vector3.right, true);     // seen from -z, the bake's front view
        Face(front, frontUv, Vector3.forward, Vector3.right, false); // seen from +z
        Face(side, sideUv, Vector3.right, Vector3.forward, true);    // seen from +x, the bake's side view
        Face(side, sideUv, Vector3.left, Vector3.forward, false);    // seen from -x
        mesh.SetVertices(v);
        mesh.SetNormals(n);
        mesh.SetTangents(tangents);
        mesh.SetUVs(0, uv);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        if (created) AssetDatabase.CreateAsset(mesh, path);
        else EditorUtility.SetDirty(mesh);
        return mesh;
    }

    /// <summary>
    /// How gradually trees dissolve from one level into the next, as a share of each level's distance range (0..1). The
    /// fade runs over the near end of the range: at 0.5 a level starts dissolving into the next halfway through its range
    /// and is gone at the switch point, so the change follows the distance as you walk. Trees inside the fade band draw
    /// both levels, so a wider band costs more draws. 0 = no band: a short timed fade (about half a second) at the
    /// switch point instead. Kept per user (EditorPrefs); applied at the next bake or with the lod_fade command.
    /// </summary>
    public static float FadeWidth
    {
        get => EditorPrefs.GetFloat("TerrainStack.LodFadeWidth", 0.5f);
        set => EditorPrefs.SetFloat("TerrainStack.LodFadeWidth", Mathf.Clamp01(value));
    }

    /// <summary>
    /// Makes the group dissolve between its levels instead of popping, over a distance band (<see cref="FadeWidth"/>),
    /// or as a timed fade if that is 0. The last level (the billboard) does not fade out; the terrain's tree distance
    /// ends it. The renderers' Standard materials move to <see cref="CrossFadeShader"/>, which has the fade (Standard
    /// has none).
    /// </summary>
    public static void UseCrossFade(LODGroup group) => UseCrossFade(group, FadeWidth);

    public static void UseCrossFade(LODGroup group, float width)
    {
        width = Mathf.Clamp01(width);
        group.fadeMode = LODFadeMode.CrossFade;
        group.animateCrossFading = width <= 0f;
        LOD[] levels = group.GetLODs();
        for (int i = 0; i < levels.Length; i++) levels[i].fadeTransitionWidth = i < levels.Length - 1 ? width : 0f;
        group.SetLODs(levels);
        foreach (LOD lod in levels)
            foreach (Renderer r in lod.renderers)
                if (r != null)
                    foreach (Material m in r.sharedMaterials)
                        ToCrossFade(m);
        CardShadows(group);
    }

    /// <summary>Name of the shadow-only billboard copy added to each detail level after LOD0 (suffixed with the level).</summary>
    private const string ShadowCardName = "ShadowCard";

    /// <summary>
    /// If the full-detail level throws a shadow, the tree keeps one out to the shadow distance, cheaply. LOD0 casts from
    /// its own mesh. Every later detail level casts nothing from its own mesh and carries instead a shadow-only copy of
    /// the billboard (two crossed cards, 8 triangles, cut out by the billboard texture, so the shadow keeps the tree's
    /// outline), and the billboard itself casts the same cards. The change from LOD0's shadow to the cards dissolves in
    /// the shadow pass like the levels do, and from the cards to the billboard nothing changes, so no shadow pops or
    /// ends at a level switch; Unity fades it out at the shadow distance. Renderers of LOD0 that cast nothing (a
    /// ground-hugging base) are left as they are. Without a billboard, every detail level casts from its own mesh.
    /// </summary>
    private static void CardShadows(LODGroup group)
    {
        LOD[] levels = group.GetLODs();
        if (levels.Length < 2) return;
        Renderer caster = levels[0].renderers.FirstOrDefault(r => r != null && r.shadowCastingMode != ShadowCastingMode.Off);
        if (caster == null) return;
        Renderer billboard = levels[levels.Length - 1].renderers.FirstOrDefault(r => r != null && r.name == ChildName);
        if (billboard == null)
        {
            for (int i = 1; i < levels.Length; i++)
                foreach (Renderer r in levels[i].renderers)
                    if (r != null && r.shadowCastingMode == ShadowCastingMode.Off) r.shadowCastingMode = caster.shadowCastingMode;
            return;
        }
        Mesh cardMesh = billboard.GetComponent<MeshFilter>().sharedMesh;
        for (int i = 1; i < levels.Length - 1; i++)
        {
            string name = ShadowCardName + "_LOD" + i;
            var renderers = levels[i].renderers.Where(r => r != null).ToList();
            foreach (Renderer r in renderers)
                if (!r.name.StartsWith(ShadowCardName)) r.shadowCastingMode = ShadowCastingMode.Off;
            Transform t = group.transform.Find(name);
            if (t == null)
            {
                t = new GameObject(name).transform;
                t.SetParent(group.transform, false);
            }
            t.SetLocalPositionAndRotation(billboard.transform.localPosition, billboard.transform.localRotation);
            t.localScale = billboard.transform.localScale;
            var mf = t.GetComponent<MeshFilter>();
            if (mf == null) mf = t.gameObject.AddComponent<MeshFilter>();
            mf.sharedMesh = cardMesh;
            var mr = t.GetComponent<MeshRenderer>();
            if (mr == null) mr = t.gameObject.AddComponent<MeshRenderer>();
            mr.sharedMaterial = billboard.sharedMaterial;
            mr.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            if (!renderers.Contains(mr)) renderers.Add(mr);
            levels[i].renderers = renderers.ToArray();
        }
        billboard.shadowCastingMode = ShadowCastingMode.On;
        group.SetLODs(levels);
    }

    /// <summary>
    /// Where each change of level fades, in metres at LOD bias 1 in VR's 90 degree view: "LOD0>LOD1 12-20 m" means the
    /// tree starts dissolving into its next level at 12 m and has finished at 20 m.
    /// </summary>
    public static string FadeBands(LODGroup group)
    {
        LOD[] levels = group.GetLODs();
        var parts = new List<string>();
        for (int i = 0; i < levels.Length - 1; i++)
        {
            float lower = levels[i].screenRelativeTransitionHeight;
            float upper = i == 0 ? 1f : levels[i - 1].screenRelativeTransitionHeight;
            float start = lower + levels[i].fadeTransitionWidth * (upper - lower);
            string near = Mathf.RoundToInt(group.size / (2f * start)).ToString(), far = Mathf.RoundToInt(group.size / (2f * lower)).ToString();
            parts.Add("LOD" + i + ">" + (i + 1 == levels.Length - 1 && levels[i + 1].renderers.Any(r => r != null && r.name == ChildName) ? "billboard" : "LOD" + (i + 1)) +
                      (group.animateCrossFading ? " at " + far + " m (timed)" : " " + near + "-" + far + " m"));
        }
        return string.Join(", ", parts);
    }

    /// <summary>The shared cross-fade shader (Assets/Shared/Shaders/LODCrossfade.shader; the footbridges use it too).</summary>
    public const string CrossFadeShader = "Shared/LOD Crossfade";

    /// <summary>
    /// Moves a Standard material to the cross-fade shader, keeping its settings: the property names match, and cutout,
    /// normal map, specular and reflection switches carry over. Any other shader is left alone. Returns true if changed.
    /// </summary>
    public static bool ToCrossFade(Material m)
    {
        if (m == null || m.shader == null || m.shader.name != "Standard" || !AssetDatabase.Contains(m)) return false;
        bool cutout = m.HasProperty("_Mode") && Mathf.RoundToInt(m.GetFloat("_Mode")) == 1;
        bool normalMap = m.HasProperty("_BumpMap") && m.GetTexture("_BumpMap") != null;
        bool metallicMap = m.HasProperty("_MetallicGlossMap") && m.GetTexture("_MetallicGlossMap") != null;
        bool occlusionMap = m.HasProperty("_OcclusionMap") && m.GetTexture("_OcclusionMap") != null;
        bool noSpecular = m.IsKeywordEnabled("_SPECULARHIGHLIGHTS_OFF");
        bool noReflections = m.IsKeywordEnabled("_GLOSSYREFLECTIONS_OFF");
        int queue = m.renderQueue;
        m.shader = Shader.Find(CrossFadeShader);
        SetToggle(m, "_AlphaTest", "_ALPHATEST_ON", cutout);
        SetToggle(m, null, "_NORMALMAP", normalMap);
        SetToggle(m, "_UseMetallicGlossMap", "_METALLICGLOSSMAP", metallicMap);
        SetToggle(m, "_UseOcclusionMap", "_OCCLUSIONMAP", occlusionMap);
        SetToggle(m, "_SpecularHighlights", "_SPECULARHIGHLIGHTS_OFF", noSpecular, true);
        SetToggle(m, "_GlossyReflections", "_GLOSSYREFLECTIONS_OFF", noReflections, true);
        m.SetOverrideTag("RenderType", cutout ? "TransparentCutout" : "");
        m.renderQueue = cutout ? (int)RenderQueue.AlphaTest : queue;
        m.enableInstancing = true;
        EditorUtility.SetDirty(m);
        return true;
    }

    private static void SetToggle(Material m, string property, string keyword, bool keywordOn, bool inverted = false)
    {
        if (keywordOn) m.EnableKeyword(keyword); else m.DisableKeyword(keyword);
        if (property != null) m.SetFloat(property, keywordOn != inverted ? 1f : 0f);
    }

    /// <summary>Cutout, unglossy, instanced, normal-mapped, lit like Standard (the trees' own materials) and cross-fading.</summary>
    private static Material BillboardMaterial(string name, Texture2D texture, Texture2D normals, Style style)
    {
        string path = Folder + "/" + name + "_Billboard.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(Shader.Find("Standard"));
            AssetDatabase.CreateAsset(mat, path);
        }
        mat.shader = Shader.Find(style == Style.Facing ? FacingShader : "Standard");
        mat.mainTexture = texture;
        mat.SetTexture("_BumpMap", normals);
        mat.SetFloat("_BumpScale", 1f);
        mat.EnableKeyword("_NORMALMAP");
        mat.SetFloat("_Mode", 1);
        mat.SetFloat("_Cutoff", Cutoff);
        mat.SetOverrideTag("RenderType", "TransparentCutout");
        mat.EnableKeyword("_ALPHATEST_ON");
        mat.renderQueue = (int)RenderQueue.AlphaTest;
        mat.SetFloat("_Glossiness", 0f);
        mat.SetFloat("_SpecularHighlights", 0f);
        mat.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
        // No sky reflection: with the baked normals leaning, much of the card is seen at a grazing angle, where even a
        // rough surface reflects the sky, and the billboard went grey-blue and lost its contrast. Cheaper on Quest too.
        mat.SetFloat("_GlossyReflections", 0f);
        mat.EnableKeyword("_GLOSSYREFLECTIONS_OFF");
        mat.enableInstancing = true;
        EditorUtility.SetDirty(mat);
        if (style == Style.Crossed) ToCrossFade(mat);
        return mat;
    }

    /// <summary>Cutout-friendly mipmaps (or a normal map), clamped, and ASTC 6x6 at 512 on Quest (about 80 KB with mipmaps).</summary>
    private static void ImportForQuest(string path, bool normalMap)
    {
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        if (normalMap) importer.textureType = TextureImporterType.NormalMap;
        else
        {
            importer.alphaIsTransparency = true;
            importer.mipMapsPreserveCoverage = true;
            importer.alphaTestReferenceValue = Cutoff;
        }
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.maxTextureSize = Size;
        importer.SetPlatformTextureSettings(new TextureImporterPlatformSettings
        {
            name = "Android", overridden = true, maxTextureSize = Size, format = TextureImporterFormat.ASTC_6x6,
        });
        importer.SaveAndReimport();
    }
}
