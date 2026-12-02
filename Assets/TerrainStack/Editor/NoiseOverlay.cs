using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Shows a selected noise stamp's noise in the Scene view: a mesh draped over the terrain across the stamp's footprint,
/// coloured by the noise (dark low, teal middle, pale high, contour every tenth), fading where the falloff takes the
/// stamp away. It reads the noise the way the bake does (NoiseOverlay.shader), straight from the settings, so it follows
/// every change at once, even with Auto off. On or off with <see cref="Enabled"/> (kept per user), from the Scene view's
/// Noise Stamp panel, the window's stamp card or the Inspector. Also renders the window's top-down noise preview.
/// </summary>
[InitializeOnLoad]
public static class NoiseOverlay
{
    private const string EnabledPref = "TerrainStack.NoiseOverlay";
    private const string OpacityPref = "TerrainStack.NoiseOverlayOpacity";
    private const int Cells = 160;           // grid cells across the footprint; (Cells + 1)^2 vertices stays under 65k
    private const float Lift = 0.05f;        // metres above the ground, with the shader's depth offset against terrain LOD

    private static Material s_Material;
    private static Mesh s_Grid;

    private static readonly int s_WorldToStamp = Shader.PropertyToID("_WorldToStamp");
    private static readonly int s_StampToWorld = Shader.PropertyToID("_StampToWorld");
    private static readonly int s_Stamp = Shader.PropertyToID("_Stamp");
    private static readonly int s_Heightmap = Shader.PropertyToID("_Heightmap");
    private static readonly int s_TerrainOrigin = Shader.PropertyToID("_TerrainOrigin");
    private static readonly int s_TerrainSize = Shader.PropertyToID("_TerrainSize");
    private static readonly int s_SpacingTex = Shader.PropertyToID("_SpacingTex");
    private static readonly int s_Spacing = Shader.PropertyToID("_Spacing");

    /// <summary>Raised when <see cref="Enabled"/> or <see cref="Opacity"/> changes.</summary>
    public static event Action Changed;

    static NoiseOverlay()
    {
        SceneView.duringSceneGui += OnSceneGui;
        TerrainStackCompositor.Rebuilt += _ => SceneView.RepaintAll();
        Undo.undoRedoPerformed += SceneView.RepaintAll;
        AssemblyReloadEvents.beforeAssemblyReload += Clear;
    }

    /// <summary>Whether the selected noise stamps show their noise on the terrain.</summary>
    public static bool Enabled
    {
        get => EditorPrefs.GetBool(EnabledPref, true);
        set
        {
            if (value == Enabled) return;
            EditorPrefs.SetBool(EnabledPref, value);
            Changed?.Invoke();
            SceneView.RepaintAll();
        }
    }

    /// <summary>How solid the overlay is, 0..1.</summary>
    public static float Opacity
    {
        get => EditorPrefs.GetFloat(OpacityPref, 0.75f);
        set
        {
            value = Mathf.Clamp01(value);
            if (Mathf.Approximately(value, Opacity)) return;
            EditorPrefs.SetFloat(OpacityPref, value);
            Changed?.Invoke();
            SceneView.RepaintAll();
        }
    }

    /// <summary>The noise stamps in the selection.</summary>
    public static void Selected(List<NoiseStamp> into)
    {
        into.Clear();
        foreach (GameObject go in Selection.gameObjects)
        {
            var stamp = go != null ? go.GetComponent<NoiseStamp>() : null;
            if (stamp != null) into.Add(stamp);
        }
    }

    private static readonly List<NoiseStamp> s_Selected = new List<NoiseStamp>();

    private static void OnSceneGui(SceneView view)
    {
        if (Event.current.type != EventType.Repaint || !Enabled) return;
        Selected(s_Selected);
        if (s_Selected.Count == 0) return;
        Material mat = Material();
        if (mat == null) return;
        foreach (NoiseStamp stamp in s_Selected)
        {
            TerrainStack stack = TerrainStack.Owner(stamp);
            if (stack == null) continue;
            SetStamp(mat, stamp, Opacity);
            // Once per terrain under it, each drawing only its own part. Heights come from the terrain's GPU heightmap,
            // which the stack updates at once, even while a drag defers the CPU copy that Terrain.SampleHeight reads.
            Matrix4x4 footprint = stamp.Footprint;
            foreach (Terrain terrain in stack.terrains)
            {
                if (terrain == null || terrain.terrainData == null || terrain.terrainData.heightmapTexture == null) continue;
                TerrainData data = terrain.terrainData;
                Vector3 o = terrain.transform.position, size = data.size;
                if (!Overlaps(footprint, o, size)) continue;
                mat.SetTexture(s_Heightmap, data.heightmapTexture);
                mat.SetVector(s_TerrainOrigin, new Vector4(o.x, o.y, o.z, Lift));
                mat.SetVector(s_TerrainSize, new Vector4(size.x, size.y, size.z, data.heightmapResolution));
                RenderTexture spacing = TerrainStackCompositor.SpacingField(stamp, terrain);
                mat.SetTexture(s_SpacingTex, spacing != null ? spacing : (Texture)Texture2D.whiteTexture);
                mat.SetVector(s_Spacing, spacing != null ? new Vector4(1f, stamp.spacing, stamp.spacingFade, 0f) : Vector4.zero);
                mat.SetPass(0);
                Graphics.DrawMeshNow(Grid(), footprint);
            }
        }
    }

    /// <summary>
    /// Render the stamp's footprint seen from above into <paramref name="target"/>, as the bake would read it (noise,
    /// invert, falloff). For the window's preview.
    /// </summary>
    public static void RenderPreview(NoiseStamp stamp, RenderTexture target)
    {
        Material mat = Material();
        if (mat == null || stamp == null || target == null) return;
        SetStamp(mat, stamp, 1f);
        RenderTexture active = RenderTexture.active;
        Graphics.Blit(Texture2D.whiteTexture, target, mat, 1);
        RenderTexture.active = active;
    }

    private static void SetStamp(Material mat, NoiseStamp stamp, float opacity)
    {
        Matrix4x4 footprint = stamp.Footprint;
        TerrainStackCompositor.SetNoise(mat, stamp.noise, footprint);
        mat.SetMatrix(s_WorldToStamp, footprint.inverse);
        mat.SetMatrix(s_StampToWorld, footprint);
        mat.SetVector(s_Stamp, new Vector4((int)stamp.falloff, stamp.falloffRange, stamp.invert ? 1f : 0f, opacity));
    }

    private static Material Material()
    {
        if (s_Material != null) return s_Material;
        Shader shader = Shader.Find("Hidden/TerrainStack/NoiseOverlay");
        if (shader == null) return null;
        s_Material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        return s_Material;
    }

    /// <summary>A flat grid across the footprint (-0.5..0.5); the shader lifts each vertex onto the terrain.</summary>
    private static Mesh Grid()
    {
        if (s_Grid != null) return s_Grid;
        s_Grid = new Mesh { name = "Noise Overlay Grid", hideFlags = HideFlags.HideAndDontSave };
        int n = Cells + 1;
        var vertices = new Vector3[n * n];
        for (int z = 0; z < n; z++)
        for (int x = 0; x < n; x++)
            vertices[z * n + x] = new Vector3((float)x / Cells - 0.5f, 0f, (float)z / Cells - 0.5f);
        var triangles = new int[Cells * Cells * 6];
        int k = 0;
        for (int z = 0; z < Cells; z++)
        for (int x = 0; x < Cells; x++)
        {
            int a = z * n + x, b = a + 1, c = a + n, d = c + 1;
            triangles[k++] = a; triangles[k++] = c; triangles[k++] = b;
            triangles[k++] = b; triangles[k++] = c; triangles[k++] = d;
        }
        s_Grid.vertices = vertices;
        s_Grid.triangles = triangles;
        s_Grid.bounds = new Bounds(Vector3.zero, new Vector3(1f, 100000f, 1f)); // the shader moves vertices up and down
        return s_Grid;
    }

    /// <summary>Whether a footprint's bounding circle reaches onto a terrain.</summary>
    private static bool Overlaps(Matrix4x4 footprint, Vector3 origin, Vector3 size)
    {
        Vector3 c = footprint.MultiplyPoint3x4(Vector3.zero);
        float r = new Vector2(footprint.lossyScale.x, footprint.lossyScale.z).magnitude * 0.5f;
        return c.x + r >= origin.x && c.x - r <= origin.x + size.x && c.z + r >= origin.z && c.z - r <= origin.z + size.z;
    }

    private static void Clear()
    {
        if (s_Grid != null) UnityEngine.Object.DestroyImmediate(s_Grid);
        if (s_Material != null) UnityEngine.Object.DestroyImmediate(s_Material);
    }
}
