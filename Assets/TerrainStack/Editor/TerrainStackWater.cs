using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Water for a <see cref="TerrainStack"/>: a flat plane whose Y is the water level, with a material that shades from
/// shallow to deep. How deep the water is at each point (water level minus ground height) is baked from the terrain
/// into a small single-channel texture the material reads, so the water needs no camera depth texture, which is
/// costly on Quest. The bake runs again a moment after the terrain is rebuilt or the water is moved.
///
/// The water object itself has only a MeshRenderer and a material, nothing VRChat would strip; it sits outside the
/// stack because the stack is EditorOnly.
/// </summary>
[InitializeOnLoad]
public static class TerrainStackWater
{
    public const string Folder = "Assets/SpookyFalls/Water";
    public const string MaterialPath = Folder + "/WaterLake.mat";
    public const string ShaderName = "Spooky Falls/Water Lake (Mobile)";
    private const string RippleTexturePath = Folder + "/WaterLake_RippleNormal.png";
    private const int Resolution = 512;
    private const float DepthRange = 16f; // metres at white; deeper reads as 16
    private const double BakeDelay = 0.6;  // after the last rebuild, once the terrain's CPU heights are synced

    private static readonly Dictionary<TerrainStack, double> s_Pending = new Dictionary<TerrainStack, double>();
    // Terrains sculpted by hand whose CPU heights are not synced yet, and when they last changed.
    private static readonly Dictionary<Terrain, double> s_Unsynced = new Dictionary<Terrain, double>();

    static TerrainStackWater()
    {
        TerrainStackCompositor.Rebuilt += stack =>
        {
            if (stack != null && stack.water != null) s_Pending[stack] = EditorApplication.timeSinceStartup + BakeDelay;
        };
        // Sculpting the terrain with Unity's brushes changes the heights without a stack rebuild. While a stroke runs
        // only the GPU copy changes (synched false); once it settles the CPU heights are synced, and that schedules a
        // bake like a rebuild does. The bake itself never syncs, so it cannot set this off again.
        TerrainCallbacks.heightmapChanged += (terrain, region, synched) =>
        {
            if (terrain == null || TerrainStackCompositor.Writing > 0) return; // the stack's own writes bake via Rebuilt
            if (!synched) { s_Unsynced[terrain] = EditorApplication.timeSinceStartup; return; }
            s_Unsynced.Remove(terrain);
            foreach (TerrainStack stack in Object.FindObjectsByType<TerrainStack>(FindObjectsSortMode.None))
                if (stack.water != null && stack.terrains.Contains(terrain))
                    s_Pending[stack] = EditorApplication.timeSinceStartup + BakeDelay;
        };
        EditorApplication.update += () =>
        {
            if (s_Unsynced.Count > 0 && !TerrainStackIdle.Busy && GUIUtility.hotControl == 0)
            {
                double t = EditorApplication.timeSinceStartup;
                foreach (Terrain terrain in s_Unsynced.Where(p => t >= p.Value + BakeDelay).Select(p => p.Key).ToList())
                {
                    s_Unsynced.Remove(terrain);
                    if (terrain == null || terrain.terrainData == null) continue;
                    terrain.terrainData.SyncHeightmap(); // fires synched -> bake (not flagged: it is the sculpt's own sync)
                }
            }
            if (s_Pending.Count == 0 || TerrainStackIdle.Busy) return;
            double now = EditorApplication.timeSinceStartup;
            foreach (TerrainStack stack in s_Pending.Where(p => now >= p.Value).Select(p => p.Key).ToList())
            {
                s_Pending.Remove(stack);
                if (stack != null && stack.water != null) Bake(stack);
            }
        };
    }

    /// <summary>
    /// Give the stack water at a level: makes the plane (covering the terrain) and the material the first time,
    /// otherwise moves the existing water. Then bakes the depth.
    /// </summary>
    public static Renderer CreateOrMove(TerrainStack stack, float level)
    {
        Renderer water = stack.water;
        Terrain terrain = stack.terrains.FirstOrDefault(t => t != null && t.terrainData != null);
        if (water == null)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Plane);
            go.name = "Water";
            Object.DestroyImmediate(go.GetComponent<Collider>()); // nothing to stand on
            Undo.RegisterCreatedObjectUndo(go, "Add Water");
            water = go.GetComponent<MeshRenderer>();
            water.sharedMaterial = WaterMaterial();
            water.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            water.receiveShadows = false;
            water.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            if (terrain != null)
            {
                Vector3 size = terrain.terrainData.size;
                go.transform.position = terrain.transform.position + new Vector3(size.x * 0.5f, 0f, size.z * 0.5f);
                go.transform.localScale = new Vector3(size.x / 10f, 1f, size.z / 10f); // Unity's plane is 10 m across
            }
            Undo.RecordObject(stack, "Add Water");
            stack.water = water;
            EditorUtility.SetDirty(stack);
        }
        Undo.RecordObject(water.transform, "Water Level");
        Vector3 p = water.transform.position;
        water.transform.position = new Vector3(p.x, level, p.z);
        EditorSceneManager.MarkSceneDirty(water.gameObject.scene);
        Bake(stack);
        return water;
    }

    /// <summary>The shared water material, made from the shader and the ripple texture the first time.</summary>
    public static Material WaterMaterial()
    {
        var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
        if (material != null) return material;
        Shader shader = Shader.Find(ShaderName);
        if (shader == null) throw new System.InvalidOperationException("Shader '" + ShaderName + "' is missing.");

        // The ripple map is read as raw data (RG = direction), like the sample's: no sRGB, repeating.
        if (AssetImporter.GetAtPath(RippleTexturePath) is TextureImporter ripple && (ripple.sRGBTexture || ripple.wrapMode != TextureWrapMode.Repeat))
        {
            ripple.sRGBTexture = false;
            ripple.wrapMode = TextureWrapMode.Repeat;
            ripple.SaveAndReimport();
        }
        material = new Material(shader) { name = "WaterLake" };
        material.SetTexture("_RippleTex", AssetDatabase.LoadAssetAtPath<Texture2D>(RippleTexturePath));
        Directory.CreateDirectory(Folder);
        AssetDatabase.CreateAsset(material, MaterialPath);
        return material;
    }

    /// <summary>Where a stack's depth map is saved: next to the scene.</summary>
    private static string DepthPath(TerrainStack stack)
    {
        string scenePath = stack.gameObject.scene.path;
        string folder = string.IsNullOrEmpty(scenePath) ? Folder : Path.GetDirectoryName(scenePath).Replace('\\', '/');
        string name = string.IsNullOrEmpty(scenePath) ? "Untitled" : Path.GetFileNameWithoutExtension(scenePath);
        return folder + "/" + name + "_WaterDepth.png";
    }

    /// <summary>Bake how deep the water is over the stack's terrains into the water material. Returns the depth map's path.</summary>
    public static string Bake(TerrainStack stack)
    {
        Renderer water = stack.water;
        if (water == null) return null;
        List<Terrain> terrains = stack.terrains.Where(t => t != null && t.terrainData != null).ToList();
        if (terrains.Count == 0) return null;

        // The area the map covers: every terrain of the stack.
        float x0 = terrains.Min(t => t.transform.position.x), z0 = terrains.Min(t => t.transform.position.z);
        float x1 = terrains.Max(t => t.transform.position.x + t.terrainData.size.x), z1 = terrains.Max(t => t.transform.position.z + t.terrainData.size.z);
        float level = water.transform.position.y;

        // Each terrain's heightmap is read once and sampled bilinearly here: calling SampleHeight per pixel, with a
        // search for the terrain under it, took over half a second and froze the Scene view after every change.
        var pixels = new byte[Resolution * Resolution];
        foreach (Terrain t in terrains)
        {
            TerrainData data = t.terrainData;
            Vector3 o = t.transform.position, size = data.size;
            int res = data.heightmapResolution;
            float[,] heights = data.GetHeights(0, 0, res, res); // [z, x], 0..1 of size.y
            for (int z = 0; z < Resolution; z++)
            {
                float wz = Mathf.Lerp(z0, z1, (z + 0.5f) / Resolution);
                float vz = (wz - o.z) / size.z;
                if (vz < 0f || vz > 1f) continue;
                float hz = vz * (res - 1);
                int iz = Mathf.Min((int)hz, res - 2);
                float fz = hz - iz;
                for (int x = 0; x < Resolution; x++)
                {
                    float wx = Mathf.Lerp(x0, x1, (x + 0.5f) / Resolution);
                    float vx = (wx - o.x) / size.x;
                    if (vx < 0f || vx > 1f) continue;
                    float hx = vx * (res - 1);
                    int ix = Mathf.Min((int)hx, res - 2);
                    float fx = hx - ix;
                    float h = Mathf.Lerp(Mathf.Lerp(heights[iz, ix], heights[iz, ix + 1], fx),
                                         Mathf.Lerp(heights[iz + 1, ix], heights[iz + 1, ix + 1], fx), fz);
                    float depth = Mathf.Clamp(level - (h * size.y + o.y), 0f, DepthRange);
                    pixels[z * Resolution + x] = (byte)Mathf.RoundToInt(depth / DepthRange * 255f);
                }
            }
        }

        string path = DepthPath(stack);
        var texture = new Texture2D(Resolution, Resolution, TextureFormat.R8, false, true);
        texture.SetPixelData(pixels, 0);
        texture.Apply();
        File.WriteAllBytes(path, texture.EncodeToPNG());
        Object.DestroyImmediate(texture);
        AssetDatabase.ImportAsset(path);

        // Raw single-channel data, smooth between texels, no tiling, no mipmaps; R8 keeps it small on Quest.
        if (AssetImporter.GetAtPath(path) is TextureImporter importer && (importer.sRGBTexture || importer.mipmapEnabled || importer.wrapMode != TextureWrapMode.Clamp))
        {
            importer.textureType = TextureImporterType.Default;
            importer.sRGBTexture = false;
            importer.mipmapEnabled = false;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.filterMode = FilterMode.Bilinear;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            foreach (string platform in new[] { "Standalone", "Android", "iPhone" })
                importer.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = platform, overridden = true, format = TextureImporterFormat.R8, maxTextureSize = Resolution });
            importer.SaveAndReimport();
        }

        Material material = water.sharedMaterial;
        if (material != null)
        {
            material.SetTexture("_DepthTex", AssetDatabase.LoadAssetAtPath<Texture2D>(path));
            material.SetVector("_DepthArea", new Vector4(x0, z0, 1f / (x1 - x0), 1f / (z1 - z0)));
            material.SetFloat("_DepthRange", DepthRange);
            EditorUtility.SetDirty(material);
        }
        return path;
    }
}
