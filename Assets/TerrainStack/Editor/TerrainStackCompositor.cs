using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Keeps every <see cref="TerrainStack"/>'s terrain in step with its stamps. Each editor tick it fingerprints the
/// stack (stamp placement, settings, order, the terrain itself); when that changes, the heightmap is rebuilt from
/// scratch on the GPU: ground level first, then each stamp in hierarchy order. Polling a fingerprint rather than
/// listening for edits means Undo, reordering, reparenting, enabling and deleting all just work.
///
/// While a stamp is being dragged only the GPU heightmap is updated, which is what the terrain draws from; the CPU
/// copy (collider, LOD, what gets saved) is synced a moment after the last change.
/// </summary>
[InitializeOnLoad]
public static class TerrainStackCompositor
{
    private const double SyncDelay = 0.25;
    private const string ShaderName = "Hidden/TerrainStack/HeightStamp";

    private static readonly int s_StampTex = Shader.PropertyToID("_StampTex");
    private static readonly int s_WorldToStamp = Shader.PropertyToID("_WorldToStamp");
    private static readonly int s_TerrainOrigin = Shader.PropertyToID("_TerrainOrigin");
    private static readonly int s_TerrainSize = Shader.PropertyToID("_TerrainSize");
    private static readonly int s_StampHeight = Shader.PropertyToID("_StampHeight");
    private static readonly int s_StampBlend = Shader.PropertyToID("_StampBlend");
    private static readonly int s_BaseHeight = Shader.PropertyToID("_BaseHeight");
    private static readonly int s_Limit = Shader.PropertyToID("_Limit");
    private static readonly int s_NoiseXform = Shader.PropertyToID("_NoiseXform");
    private static readonly int s_SpacingTex = Shader.PropertyToID("_SpacingTex");
    private static readonly int s_Spacing = Shader.PropertyToID("_Spacing");
    private static readonly int s_BeforeTex = Shader.PropertyToID("_BeforeTex");
    private static readonly int s_AfterTex = Shader.PropertyToID("_AfterTex");
    private static readonly int s_RoomThreshold = Shader.PropertyToID("_RoomThreshold");
    private static readonly int s_Jump = Shader.PropertyToID("_Jump");
    private static readonly int s_NoiseA = Shader.PropertyToID("_NoiseA");
    private static readonly int s_NoiseB = Shader.PropertyToID("_NoiseB");
    private static readonly int s_NoiseTex = Shader.PropertyToID("_NoiseTex");

    private static readonly Dictionary<int, int> s_Fingerprints = new Dictionary<int, int>();
    private static readonly Dictionary<TerrainData, double> s_PendingSync = new Dictionary<TerrainData, double>();
    private static readonly List<HeightStamp> s_Stamps = new List<HeightStamp>();
    private static readonly List<TerrainData> s_Due = new List<TerrainData>();
    private static Material s_Material;

    private const string TextureShaderName = "Hidden/TerrainStack/TextureStamp";
    private static readonly int s_HeightTex = Shader.PropertyToID("_HeightTex");
    private static readonly int s_HeightRes = Shader.PropertyToID("_HeightRes");
    private static readonly int s_Channels = Shader.PropertyToID("_Channels");
    private static readonly int s_Area = Shader.PropertyToID("_Area");
    private static readonly int s_HeightFilter = Shader.PropertyToID("_HeightFilter");
    private static readonly int s_SlopeFilter = Shader.PropertyToID("_SlopeFilter");
    private static readonly int s_Noise = Shader.PropertyToID("_Noise");
    private static readonly List<TextureStamp> s_TextureStamps = new List<TextureStamp>();
    private static readonly List<TreeScatter> s_Scatters = new List<TreeScatter>();
    private static readonly List<DetailScatter> s_Details = new List<DetailScatter>();
    private static readonly List<TerrainLayer> s_Layers = new List<TerrainLayer>();
    private static readonly HashSet<TerrainData> s_PendingSplat = new HashSet<TerrainData>();
    private static Material s_TextureMaterial;

    private const int PathMax = 256; // TS_PATH_MAX in TerrainStackPath.cginc
    private static readonly int s_PathPts = Shader.PropertyToID("_PathPts");
    private static readonly int s_PathCount = Shader.PropertyToID("_PathCount");
    private static readonly int s_PathBounds = Shader.PropertyToID("_PathBounds");
    private static readonly int s_PathShape = Shader.PropertyToID("_PathShape");
    private static readonly int s_PathBand = Shader.PropertyToID("_PathBand");
    private static readonly List<PathStamp> s_Paths = new List<PathStamp>();
    private static readonly Vector4[] s_PathArray = new Vector4[PathMax];

    /// <summary>Raised after a stack's terrains were rebuilt.</summary>
    public static event Action<TerrainStack> Rebuilt;

    /// <summary>How long the last rebuild took, in milliseconds.</summary>
    public static double LastMilliseconds { get; private set; }

    /// <summary>How many stamps went into the last rebuild.</summary>
    public static int LastStampCount { get; private set; }

    static TerrainStackCompositor()
    {
        EditorApplication.update += Update;
        AssemblyReloadEvents.beforeAssemblyReload += SyncAll;
        UnityEditor.SceneManagement.EditorSceneManager.sceneSaving += (_, __) => SyncAll();
    }

    private static void Update()
    {
        if (!EditorApplication.isPlayingOrWillChangePlaymode)
        {
            for (int i = TerrainStack.Active.Count - 1; i >= 0; i--)
            {
                TerrainStack stack = TerrainStack.Active[i];
                if (stack == null) { TerrainStack.Active.RemoveAt(i); continue; }
                if (!stack.autoUpdate) continue;
                int print = Fingerprint(stack);
                int id = stack.GetInstanceID();
                // A stack seen for the first time (scene opened, scripts reloaded) is taken to be up to date.
                bool known = s_Fingerprints.TryGetValue(id, out int old);
                s_Fingerprints[id] = print;
                if (known && old != print) Composite(stack, false);
            }
        }

        if (s_PendingSync.Count == 0 || TerrainStackIdle.Busy) return;
        double now = EditorApplication.timeSinceStartup;
        s_Due.Clear();
        foreach (var pair in s_PendingSync)
            if (now >= pair.Value) s_Due.Add(pair.Key);
        foreach (TerrainData data in s_Due) Sync(data);
    }

    /// <summary>Rebuild a stack's terrains now, whether or not anything changed.</summary>
    public static void Rebuild(TerrainStack stack)
    {
        if (stack == null) return;
        s_Fingerprints[stack.GetInstanceID()] = Fingerprint(stack);
        Composite(stack, true);
    }

    private static int Fingerprint(TerrainStack stack)
    {
        var hash = new HashCode();
        hash.Add(stack.groundLevel);
        foreach (Terrain terrain in stack.terrains)
        {
            if (terrain == null || terrain.terrainData == null) continue;
            hash.Add(terrain.GetInstanceID());
            hash.Add(terrain.transform.position);
            hash.Add(terrain.terrainData.size);
            hash.Add(terrain.terrainData.heightmapResolution);
            hash.Add(terrain.terrainData.alphamapResolution);
        }
        hash.Add(stack.water != null ? stack.water.GetInstanceID() : 0);
        if (stack.water != null) hash.Add(stack.water.transform.position.y); // moving the water re-bakes its depth
        hash.Add(stack.baseLayer != null ? stack.baseLayer.GetInstanceID() : 0);
        stack.GetTextureStamps(s_TextureStamps);
        foreach (TextureStamp stamp in s_TextureStamps)
        {
            hash.Add(stamp.GetInstanceID());
            hash.Add(stamp.layer.GetInstanceID());
            hash.Add(stamp.EffectiveWeight);
            TextureStamp.Area area = stamp.EffectiveArea;
            hash.Add((int)area);
            if (area != TextureStamp.Area.Everywhere)
            {
                hash.Add(stamp.EffectiveFootprint);
                hash.Add(stamp.EffectiveFalloff);
            }
            hash.Add(stamp.heightFilter);
            hash.Add(stamp.heightRange);
            hash.Add(stamp.heightSmoothing);
            hash.Add(stamp.slopeFilter);
            hash.Add(stamp.slopeRange);
            hash.Add(stamp.slopeSmoothing);
            hash.Add(stamp.noise);
            hash.Add(stamp.noiseScale);
            hash.Add(stamp.noiseAmount);
        }
        // Scatters: any change re-places the trees (TerrainStackScatterer runs after each rebuild).
        stack.GetScatters(s_Scatters);
        hash.Add(s_Scatters.Count);
        hash.Add(stack.GetComponentInChildren<TreeScatter>(true) != null);
        foreach (TreeScatter sc in s_Scatters)
        {
            hash.Add(sc.GetInstanceID());
            foreach (TreeScatter.Item item in sc.items)
            {
                hash.Add(item.prefab != null ? item.prefab.GetInstanceID() : 0);
                hash.Add(item.weight);
                hash.Add(item.scale);
            }
            hash.Add(sc.density); hash.Add(sc.spacing); hash.Add(sc.seed); hash.Add((int)sc.area);
            if (sc.area != TextureStamp.Area.Everywhere) { hash.Add(sc.Footprint); hash.Add(sc.falloffRange); }
            hash.Add(sc.UsesSpline);
            if (sc.UsesSpline) hash.Add(sc.spline.Fingerprint());
            hash.Add((int)sc.clearTrees); hash.Add(sc.clearEarlier);
            hash.Add(sc.heightFilter); hash.Add(sc.heightRange); hash.Add(sc.heightSmoothing);
            hash.Add(sc.slopeFilter); hash.Add(sc.slopeRange); hash.Add(sc.slopeSmoothing);
            hash.Add(sc.noise); hash.Add(sc.noiseScale); hash.Add(sc.noiseAmount);
            hash.Add((int)sc.textureFilter); hash.Add(sc.layerThreshold); hash.Add(sc.avoidWater);
            foreach (TerrainLayer l in sc.layers) hash.Add(l != null ? l.GetInstanceID() : 0);
        }
        // Detail scatters (grass): any change rewrites the detail layers (TerrainStackDetails, at the end of the tree pass).
        stack.GetDetailScatters(s_Details);
        hash.Add(s_Details.Count);
        hash.Add(stack.GetComponentInChildren<DetailScatter>(true) != null);
        hash.Add(stack.detailDistance); hash.Add(stack.detailResolution);
        foreach (DetailScatter d in s_Details)
        {
            hash.Add(d.GetInstanceID());
            hash.Add(d.prefab != null ? d.prefab.GetInstanceID() : 0);
            hash.Add(d.amount); hash.Add(d.density); hash.Add(d.width); hash.Add(d.height); hash.Add(d.noiseSpread); hash.Add(d.alignToGround);
            hash.Add(d.seed); hash.Add((int)d.area);
            if (d.area != TextureStamp.Area.Everywhere) { hash.Add(d.Footprint); hash.Add(d.falloffRange); }
            hash.Add(d.UsesSpline);
            if (d.UsesSpline) hash.Add(d.spline.Fingerprint());
            hash.Add(d.heightFilter); hash.Add(d.heightRange); hash.Add(d.heightSmoothing);
            hash.Add(d.slopeFilter); hash.Add(d.slopeRange); hash.Add(d.slopeSmoothing);
            hash.Add(d.noise); hash.Add(d.noiseScale); hash.Add(d.noiseAmount);
            hash.Add((int)d.textureFilter); hash.Add(d.layerThreshold); hash.Add(d.avoidWater);
            foreach (TerrainLayer l in d.layers) hash.Add(l != null ? l.GetInstanceID() : 0);
        }
        stack.GetPaths(s_Paths);
        foreach (PathStamp path in s_Paths) { hash.Add(path.GetInstanceID()); hash.Add(path.Fingerprint()); }
        stack.GetStamps(s_Stamps);
        foreach (HeightStamp stamp in s_Stamps)
        {
            Transform t = stamp.transform;
            hash.Add(stamp.GetInstanceID());
            hash.Add(t.position);
            hash.Add(t.eulerAngles.y);
            hash.Add(t.lossyScale);
            hash.Add(stamp.heightmap != null ? stamp.heightmap.GetInstanceID() : 0);
            hash.Add((int)stamp.mode);
            hash.Add(stamp.opacity);
            hash.Add(stamp.invert);
            hash.Add((int)stamp.falloff);
            hash.Add(stamp.falloffRange);
            hash.Add(stamp.limitChange);
            hash.Add((int)stamp.clearTrees);
            if (stamp.clearTrees != TreeClearing.Off) { hash.Add(stamp.clearMargin); hash.Add(stamp.clearFalloff); }
            if (stamp.limitChange) { hash.Add(stamp.limitFromGround); hash.Add(stamp.maxLower); hash.Add(stamp.maxRaise); hash.Add(stamp.limitSoftness); }
            hash.Add(stamp.makeRoom); hash.Add(stamp.keepSpacing);
            if (stamp.makeRoom) hash.Add(stamp.roomThreshold);
            if (stamp.keepSpacing) { hash.Add(stamp.spacing); hash.Add(stamp.spacingFade); }
            if (stamp is SculptStamp sculpt)
            {
                hash.Add(sculpt.sculpt != null ? sculpt.sculpt.GetInstanceID() : 0);
                hash.Add(sculpt.revision);
            }
            if (stamp is NoiseStamp noiseStamp) noiseStamp.noise.AddTo(ref hash);
        }
        return hash.ToHashCode();
    }

    /// <summary>
    /// Non-zero while the stack itself writes or syncs a terrain's heights, so heightmap callbacks can tell its own
    /// writes from someone sculpting.
    /// </summary>
    public static int Writing { get; private set; }

    /// <summary>Whether the terrain shows what the stack makes now (nothing changed since the last rebuild).</summary>
    public static bool IsCurrent(TerrainStack stack) =>
        stack != null && s_Fingerprints.TryGetValue(stack.GetInstanceID(), out int print) && print == Fingerprint(stack);

    /// <summary>
    /// What the stack makes for one terrain, as 0..1 of its height in a temporary float render texture the size of its
    /// heightmap (release it with RenderTexture.ReleaseTemporary). Null if the composite shader is missing.
    /// </summary>
    public static RenderTexture Heights(TerrainStack stack, Terrain terrain)
    {
        Material mat = CompositeMaterial();
        if (mat == null) return null;
        stack.GetStamps(s_Stamps);
        RenderTexture active = RenderTexture.active;
        RenderTexture heights = BuildHeights(stack, terrain, mat);
        RenderTexture.active = active;
        return heights;
    }

    /// <summary>Ground level, then every height stamp in order, then the paths. Returns a temporary RT (0..1 of the terrain's height).</summary>
    private static RenderTexture BuildHeights(TerrainStack stack, Terrain terrain, Material mat)
    {
        TerrainData data = terrain.terrainData;
        int res = data.heightmapResolution;
        Vector3 origin = terrain.transform.position, size = data.size;

        RenderTexture from = RenderTexture.GetTemporary(res, res, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear);
        RenderTexture to = RenderTexture.GetTemporary(res, res, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear);
        from.filterMode = to.filterMode = FilterMode.Point;

        mat.SetFloat(s_BaseHeight, Mathf.Clamp01((stack.groundLevel - origin.y) / size.y));
        Graphics.Blit(null, from, mat, 2);

        mat.SetVector(s_TerrainOrigin, new Vector4(origin.x, origin.y, origin.z, res));
        mat.SetVector(s_TerrainSize, size);

        // Spacing: stamps with Make room mark the ground they move; a later stamp with Keep spacing gets the distance to
        // the nearest marked ground (a jump flood over the mark), made again only when something new was marked.
        float reach = 0f;
        foreach (HeightStamp s in s_Stamps)
            if (s.keepSpacing && !(s is SculptStamp)) reach = Mathf.Max(reach, s.spacing + s.spacingFade);
        RenderTexture room = null, distance = null;
        bool roomChanged = false;
        mat.SetVector(s_Spacing, Vector4.zero);

        foreach (HeightStamp stamp in s_Stamps)
        {
            // A cap on how far the stamp moves the ground, as shares of the terrain's height.
            mat.SetVector(s_Limit, stamp.limitChange
                ? new Vector4(stamp.limitFromGround && !(stamp is SculptStamp) ? 2f : 1f, Mathf.Max(0f, stamp.maxLower) / size.y, Mathf.Max(0f, stamp.maxRaise) / size.y, Mathf.Max(0f, stamp.limitSoftness) / size.y)
                : Vector4.zero);
            if (stamp is SculptStamp sculpt)
            {
                // A sculpt layer adds its metres (times its strength) to whatever the stamps above it made.
                if (sculpt.sculpt == null) continue;
                mat.SetMatrix(s_WorldToStamp, sculpt.Footprint.inverse);
                mat.SetTexture(s_StampTex, sculpt.sculpt);
                mat.SetVector(s_StampHeight, new Vector4(0f, sculpt.Strength / size.y, sculpt.opacity, 0f));
                mat.SetVector(s_StampBlend, new Vector4(0f, (int)sculpt.falloff, sculpt.falloffRange, 0f));
                Graphics.Blit(from, to, mat, 4);
                (from, to) = (to, from);
                continue;
            }
            Matrix4x4 placement = stamp.Placement;
            Vector3 at = stamp.transform.position;
            // Only the footprint goes to the shader; height is passed separately, as a share of the terrain's height.
            var footprint = Matrix4x4.TRS(new Vector3(at.x, 0f, at.z), Quaternion.Euler(0f, stamp.transform.eulerAngles.y, 0f),
                new Vector3(placement.lossyScale.x, 1f, placement.lossyScale.z));
            mat.SetMatrix(s_WorldToStamp, footprint.inverse);
            mat.SetTexture(s_StampTex, stamp.heightmap != null ? stamp.heightmap : Texture2D.whiteTexture);
            if (stamp is NoiseStamp noiseStamp) SetNoise(mat, noiseStamp.noise, noiseStamp.Footprint);
            else mat.SetVector(s_NoiseA, Vector4.zero);
            mat.SetVector(s_StampHeight, new Vector4((stamp.Base - origin.y) / size.y, stamp.Height / size.y, stamp.opacity, stamp.invert ? 1f : 0f));
            mat.SetVector(s_StampBlend, new Vector4((int)stamp.mode, (int)stamp.falloff, stamp.falloffRange, 0f));
            bool keep = stamp.keepSpacing && room != null;
            if (keep)
            {
                if (roomChanged || distance == null)
                {
                    if (distance != null) RenderTexture.ReleaseTemporary(distance);
                    distance = DistanceField(room, res, size, reach);
                    roomChanged = false;
                }
                mat.SetTexture(s_SpacingTex, distance);
                mat.SetVector(s_Spacing, new Vector4(1f, Mathf.Max(0f, stamp.spacing), Mathf.Max(0f, stamp.spacingFade), 0f));
            }
            KeepSpacingField(stamp, terrain, keep ? distance : null);
            Graphics.Blit(from, to, mat, 0);
            mat.SetVector(s_Spacing, Vector4.zero);
            if (stamp.makeRoom && reach > 0f)
            {
                if (room == null)
                {
                    room = RenderTexture.GetTemporary(res, res, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear);
                    room.filterMode = FilterMode.Point;
                    RenderTexture.active = room;
                    GL.Clear(false, true, Color.clear);
                }
                RenderTexture marked = RenderTexture.GetTemporary(res, res, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear);
                marked.filterMode = FilterMode.Point;
                mat.SetTexture(s_BeforeTex, from);
                mat.SetTexture(s_AfterTex, to);
                mat.SetFloat(s_RoomThreshold, Mathf.Max(stamp.roomThreshold, 0.001f) / size.y);
                Graphics.Blit(room, marked, mat, 6);
                RenderTexture.ReleaseTemporary(room);
                room = marked;
                roomChanged = true;
            }
            (from, to) = (to, from);
        }
        if (room != null) RenderTexture.ReleaseTemporary(room);
        if (distance != null) RenderTexture.ReleaseTemporary(distance);

        mat.SetVector(s_Limit, Vector4.zero);
        // Paths last: each flattens the ground along its line, over whatever the stamps made.
        stack.GetPaths(s_Paths);
        foreach (PathStamp path in s_Paths)
        {
            if (!path.shapeHeight) continue;
            float half = path.width * 0.5f;
            if (!SetPath(mat, path, half + path.heightFalloff)) continue;
            mat.SetVector(s_PathShape, new Vector4(half, path.heightFalloff, path.heightOffset, 1f));
            Graphics.Blit(from, to, mat, 3);
            (from, to) = (to, from);
        }
        RenderTexture.ReleaseTemporary(to);
        return from;
    }

    private static Material s_JumpFlood;

    /// <summary>
    /// Metres from each heightmap texel to the nearest marked one (a temporary RFloat RT; 1e6 where none is near), by
    /// jump flooding. Steps start at the power of two that covers <paramref name="reach"/> metres, so distances out to
    /// there are right and farther ones only need to read as far.
    /// </summary>
    private static RenderTexture DistanceField(RenderTexture marked, int res, Vector3 size, float reach)
    {
        if (s_JumpFlood == null)
        {
            Shader shader = Shader.Find("Hidden/TerrainStack/JumpFlood");
            if (shader == null) { UnityEngine.Debug.LogError("Terrain Stack: shader 'Hidden/TerrainStack/JumpFlood' is missing."); return null; }
            s_JumpFlood = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        }
        Vector2 texel = new Vector2(size.x / (res - 1), size.z / (res - 1));
        int needed = Mathf.CeilToInt(reach / Mathf.Max(Mathf.Min(texel.x, texel.y), 0.0001f)) + 2;
        int step = Mathf.Min(Mathf.NextPowerOfTwo(Mathf.Max(needed, 1)), Mathf.NextPowerOfTwo(res));

        RenderTexture a = RenderTexture.GetTemporary(res, res, 0, RenderTextureFormat.RGFloat, RenderTextureReadWrite.Linear);
        RenderTexture b = RenderTexture.GetTemporary(res, res, 0, RenderTextureFormat.RGFloat, RenderTextureReadWrite.Linear);
        a.filterMode = b.filterMode = FilterMode.Point;
        s_JumpFlood.SetVector(s_Jump, new Vector4(res, 1f, texel.x, texel.y));
        Graphics.Blit(marked, a, s_JumpFlood, 0);
        // N/2, N/4 ... 1, then one more step of 1 (JFA+1), which mends most of the flood's rare misses.
        for (int s = step; ; s /= 2)
        {
            s_JumpFlood.SetVector(s_Jump, new Vector4(res, Mathf.Max(s, 1), texel.x, texel.y));
            Graphics.Blit(a, b, s_JumpFlood, 1);
            (a, b) = (b, a);
            if (s <= 1) break;
        }
        s_JumpFlood.SetVector(s_Jump, new Vector4(res, 1f, texel.x, texel.y));
        Graphics.Blit(a, b, s_JumpFlood, 1);
        (a, b) = (b, a);
        RenderTexture result = RenderTexture.GetTemporary(res, res, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear);
        result.filterMode = FilterMode.Bilinear;
        Graphics.Blit(a, result, s_JumpFlood, 2);
        RenderTexture.ReleaseTemporary(a);
        RenderTexture.ReleaseTemporary(b);
        return result;
    }

    private static readonly Dictionary<(int stamp, int terrain), RenderTexture> s_SpacingFields = new Dictionary<(int, int), RenderTexture>();

    /// <summary>Keep a copy of the distance field a Keep spacing stamp was built with, for its overlay; null drops it.</summary>
    private static void KeepSpacingField(HeightStamp stamp, Terrain terrain, RenderTexture field)
    {
        var key = (stamp.GetInstanceID(), terrain.GetInstanceID());
        s_SpacingFields.TryGetValue(key, out RenderTexture kept);
        if (field == null)
        {
            if (kept != null) { kept.Release(); UnityEngine.Object.DestroyImmediate(kept); }
            s_SpacingFields.Remove(key);
            return;
        }
        if (kept == null || kept.width != field.width)
        {
            if (kept != null) { kept.Release(); UnityEngine.Object.DestroyImmediate(kept); }
            kept = new RenderTexture(field.width, field.height, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear)
                { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, name = "Spacing " + stamp.name };
            s_SpacingFields[key] = kept;
        }
        Graphics.Blit(field, kept);
    }

    /// <summary>
    /// The distance field (metres to the nearest ground an earlier Make room stamp took, one texel per heightmap
    /// texel) a Keep spacing stamp was last built with on a terrain; null if it keeps no spacing there.
    /// </summary>
    public static RenderTexture SpacingField(HeightStamp stamp, Terrain terrain) =>
        stamp != null && terrain != null && stamp.keepSpacing && s_SpacingFields.TryGetValue((stamp.GetInstanceID(), terrain.GetInstanceID()), out RenderTexture rt) ? rt : null;

    /// <summary>
    /// A noise onto a material that includes TerrainStackNoise.cginc. <paramref name="footprint"/> (footprint to world,
    /// X/Z -0.5..0.5) places it in Stamp space.
    /// </summary>
    public static void SetNoise(Material mat, NoiseSettings noise, Matrix4x4 footprint)
    {
        mat.SetMatrix(s_NoiseXform, noise.WorldToNoise(footprint));
        mat.SetVector(s_NoiseA, new Vector4((int)noise.type + 1, noise.amplitude, noise.balance, Mathf.Clamp(noise.octaves, 1, 8)));
        mat.SetVector(s_NoiseB, new Vector4(Mathf.Max(noise.lacunarity, 1.01f), noise.gain, Mathf.Clamp01(noise.jitter), 0f));
        mat.SetTexture(s_NoiseTex, noise.texture != null ? noise.texture : Texture2D.grayTexture);
    }

    private static Material CompositeMaterial()
    {
        if (s_Material == null)
        {
            Shader shader = Shader.Find(ShaderName);
            if (shader == null) return null;
            s_Material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        }
        return s_Material;
    }

    private static void Composite(TerrainStack stack, bool syncNow)
    {
        Material mat = CompositeMaterial();
        if (mat == null)
        {
            UnityEngine.Debug.LogError("Terrain Stack: shader '" + ShaderName + "' is missing.");
            return;
        }

        var watch = Stopwatch.StartNew();
        stack.GetStamps(s_Stamps);
        RenderTexture active = RenderTexture.active;

        foreach (Terrain terrain in stack.terrains)
        {
            if (terrain == null || terrain.terrainData == null) continue;
            TerrainData data = terrain.terrainData;
            int res = data.heightmapResolution;

            RenderTexture from = BuildHeights(stack, terrain, mat);

            RenderTexture encoded = RenderTexture.GetTemporary(res, res, 0, Terrain.heightmapRenderTextureFormat, RenderTextureReadWrite.Linear);
            Graphics.Blit(from, encoded, mat, 1);
            RenderTexture.active = encoded;
            // Without instanced drawing the terrain renders from the CPU heightmap, so that has to be synced every time.
            bool defer = !syncNow && terrain.drawInstanced;
            Writing++;
            try
            {
                data.CopyActiveRenderTextureToHeightmap(new RectInt(0, 0, res, res), Vector2Int.zero,
                    defer ? TerrainHeightmapSyncControl.None : TerrainHeightmapSyncControl.HeightAndLod);
            }
            finally { Writing--; }
            if (defer) s_PendingSync[data] = EditorApplication.timeSinceStartup + SyncDelay;
            else { s_PendingSync.Remove(data); EditorUtility.SetDirty(data); }

            // Texturing reads the finished heights, so it goes last.
            from.filterMode = FilterMode.Bilinear;
            CompositeTextures(stack, terrain, from, defer);

            RenderTexture.active = active;
            RenderTexture.ReleaseTemporary(from);
            RenderTexture.ReleaseTemporary(encoded);
        }

        RenderTexture.active = active;
        watch.Stop();
        LastMilliseconds = watch.Elapsed.TotalMilliseconds;
        LastStampCount = s_Stamps.Count + s_TextureStamps.Count;
        Rebuilt?.Invoke(stack);
        SceneView.RepaintAll();
    }

    /// <summary>
    /// The terrain layers a stack puts on its terrains, in control map order: the base layer (or, without one, the
    /// first texture stamp's layer), then each stamp's layer the first time it appears. Empty when the stack does no
    /// texturing, in which case the terrain's layers are cleared, back to a fresh terrain's default look.
    /// </summary>
    public static void GetLayers(TerrainStack stack, List<TerrainLayer> into)
    {
        into.Clear();
        stack.GetTextureStamps(s_TextureStamps);
        if (stack.baseLayer != null) into.Add(stack.baseLayer);
        foreach (TextureStamp stamp in s_TextureStamps)
            if (!into.Contains(stamp.layer)) into.Add(stamp.layer);
        stack.GetPaths(s_Paths);
        // Path paint goes over the ground's own paint. With none (no base layer, no texture stamps) the first layer
        // would become the whole terrain's ground, so paths paint nothing then.
        if (into.Count == 0) s_Paths.Clear();
        foreach (PathStamp path in s_Paths)
        {
            if (path.embankmentLayer != null && !into.Contains(path.embankmentLayer)) into.Add(path.embankmentLayer);
            if (path.layer != null && !into.Contains(path.layer)) into.Add(path.layer);
        }
    }

    /// <summary>
    /// A path's line onto a composite material: its points (world X, Z, height) and the box it can reach, the line's
    /// bounds grown by <paramref name="reach"/> metres. False when it has no line.
    /// </summary>
    private static bool SetPath(Material mat, PathStamp path, float reach)
    {
        List<Vector3> pts = path.Samples(PathMax);
        if (pts.Count < 2) return false;
        float x0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, z1 = float.MinValue;
        for (int i = 0; i < PathMax; i++)
        {
            Vector3 p = pts[Mathf.Min(i, pts.Count - 1)];
            s_PathArray[i] = new Vector4(p.x, p.z, p.y, 0f);
            if (i >= pts.Count) continue;
            x0 = Mathf.Min(x0, p.x); z0 = Mathf.Min(z0, p.z); x1 = Mathf.Max(x1, p.x); z1 = Mathf.Max(z1, p.z);
        }
        mat.SetVectorArray(s_PathPts, s_PathArray);
        mat.SetFloat(s_PathCount, pts.Count);
        mat.SetVector(s_PathBounds, new Vector4(x0 - reach, z0 - reach, x1 + reach, z1 + reach));
        return true;
    }

    private static void CompositeTextures(TerrainStack stack, Terrain terrain, RenderTexture heights, bool defer)
    {
        GetLayers(stack, s_Layers);
        if (s_Layers.Count == 0)
        {
            // No texturing left in the stack: put the terrain back to its default, untextured look.
            if (terrain.terrainData.terrainLayers.Length > 0)
            {
                terrain.terrainData.terrainLayers = Array.Empty<TerrainLayer>();
                EditorUtility.SetDirty(terrain.terrainData);
            }
            return;
        }
        if (s_TextureMaterial == null)
        {
            Shader shader = Shader.Find(TextureShaderName);
            if (shader == null)
            {
                UnityEngine.Debug.LogError("Terrain Stack: shader '" + TextureShaderName + "' is missing.");
                return;
            }
            s_TextureMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        }

        TerrainData data = terrain.terrainData;
        TerrainLayer[] current = data.terrainLayers;
        bool same = current.Length == s_Layers.Count;
        for (int i = 0; same && i < current.Length; i++) same = current[i] == s_Layers[i];
        if (!same) data.terrainLayers = s_Layers.ToArray(); // only the layers the stamps use, as MicroVerse does

        Material mat = s_TextureMaterial;
        int res = data.alphamapResolution;
        Vector3 origin = terrain.transform.position, size = data.size;
        mat.SetTexture(s_HeightTex, heights);
        mat.SetFloat(s_HeightRes, data.heightmapResolution);
        mat.SetVector(s_TerrainOrigin, new Vector4(origin.x, origin.y, origin.z, res));
        mat.SetVector(s_TerrainSize, size);

        for (int map = 0; map < data.alphamapTextureCount; map++)
        {
            RenderTexture from = RenderTexture.GetTemporary(res, res, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            RenderTexture to = RenderTexture.GetTemporary(res, res, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            from.filterMode = to.filterMode = FilterMode.Point;

            mat.SetVector(s_Channels, Channel(0, map)); // the bare ground is all the first layer
            Graphics.Blit(null, from, mat, 1);

            foreach (TextureStamp stamp in s_TextureStamps)
            {
                mat.SetVector(s_Channels, Channel(s_Layers.IndexOf(stamp.layer), map));
                // A group that sets the area replaces the stamp's own area, falloff and footprint.
                mat.SetMatrix(s_WorldToStamp, stamp.EffectiveFootprint.inverse);
                mat.SetVector(s_Area, new Vector4((int)stamp.EffectiveArea, stamp.EffectiveFalloff, stamp.EffectiveWeight, 0f));
                mat.SetVector(s_HeightFilter, new Vector4(stamp.heightFilter ? 1f : 0f, Mathf.Min(stamp.heightRange.x, stamp.heightRange.y),
                    Mathf.Max(stamp.heightRange.x, stamp.heightRange.y), stamp.heightSmoothing));
                mat.SetVector(s_SlopeFilter, new Vector4(stamp.slopeFilter ? 1f : 0f, Mathf.Min(stamp.slopeRange.x, stamp.slopeRange.y),
                    Mathf.Max(stamp.slopeRange.x, stamp.slopeRange.y), stamp.slopeSmoothing));
                mat.SetVector(s_Noise, new Vector4(stamp.noise ? 1f : 0f, 1f / Mathf.Max(stamp.noiseScale, 0.1f), stamp.noiseAmount, 0f));
                Graphics.Blit(from, to, mat, 0);
                (from, to) = (to, from);
            }

            // Paths over everything: the embankment strips either side, then the path itself.
            foreach (PathStamp path in s_Paths)
            {
                float half = path.width * 0.5f, ragged = 1.5f * path.noise;
                float reach = half + path.embankmentWidth + path.textureFalloff + ragged + 1f;
                if (!SetPath(mat, path, reach)) continue;
                if (path.embankmentLayer != null && path.embankmentWidth > 0f)
                {
                    mat.SetVector(s_Channels, Channel(s_Layers.IndexOf(path.embankmentLayer), map));
                    mat.SetVector(s_PathBand, new Vector4(half, half + path.embankmentWidth, path.textureFalloff, path.noise));
                    Graphics.Blit(from, to, mat, 2);
                    (from, to) = (to, from);
                }
                if (path.layer != null)
                {
                    mat.SetVector(s_Channels, Channel(s_Layers.IndexOf(path.layer), map));
                    mat.SetVector(s_PathBand, new Vector4(-1f, half, path.textureFalloff, path.noise));
                    Graphics.Blit(from, to, mat, 2);
                    (from, to) = (to, from);
                }
            }

            RenderTexture.active = from;
            data.CopyActiveRenderTextureToTexture(TerrainData.AlphamapTextureName, map, new RectInt(0, 0, res, res), Vector2Int.zero, defer);
            RenderTexture.active = null;
            RenderTexture.ReleaseTemporary(from);
            RenderTexture.ReleaseTemporary(to);
        }

        if (defer) s_PendingSplat.Add(data);
        else { s_PendingSplat.Remove(data); EditorUtility.SetDirty(data); }
    }

    private static Vector4 Channel(int layer, int map)
    {
        var v = Vector4.zero;
        if (layer >= 0 && layer / 4 == map) v[layer % 4] = 1f;
        return v;
    }

    private static void Sync(TerrainData data)
    {
        s_PendingSync.Remove(data);
        bool splat = s_PendingSplat.Remove(data);
        if (data == null) return;
        if (splat) data.SyncTexture(TerrainData.AlphamapTextureName);
        SyncHeightmap(data);
        EditorUtility.SetDirty(data);
    }

    /// <summary>Copy a terrain's GPU heights to the CPU, marked as the stack's own write (not sculpting).</summary>
    public static void SyncHeightmap(TerrainData data)
    {
        Writing++;
        try { data.SyncHeightmap(); }
        finally { Writing--; }
    }

    /// <summary>Copy any heights and paint still only on the GPU to the CPU now, so they can be read (tree placement does).</summary>
    public static void FlushPendingSync() => SyncAll();

    private static void SyncAll()
    {
        s_Due.Clear();
        s_Due.AddRange(s_PendingSync.Keys);
        foreach (TerrainData data in s_Due) Sync(data);
    }
}
