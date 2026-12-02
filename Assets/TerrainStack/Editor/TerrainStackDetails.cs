using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Writes a <see cref="TerrainStack"/>'s <see cref="DetailScatter"/>s into its terrains' detail layers (grass and small
/// plants). Runs at the end of every tree pass (<see cref="TerrainStackScatterer.Run"/>), so it reads the finished
/// heights and paint, the paths included.
///
/// Each scatter is one detail prototype (scatters with the same mesh and prototype settings share one; their coverage
/// adds up). For every detail texel the scatter writes amount x area x filters x (1 - clearing) as coverage, 0..255.
/// The terrains are put in Coverage scatter mode (MicroVerse's docs, "Unity's detail system": low values spread
/// instances apart instead of one per texel) at the stack's detail resolution, and draw details up to the stack's detail
/// distance, which is also written into each prototype material's _FadeEnd so the grass dissolves before it stops.
/// </summary>
public static class TerrainStackDetails
{
    /// <summary>How long the last detail pass took, in milliseconds.</summary>
    public static double LastMilliseconds { get; private set; }

    /// <summary>Where the last pass spent its time, for tuning.</summary>
    public static string LastBreakdown { get; private set; } = "";
    private static readonly System.Text.StringBuilder s_Times = new System.Text.StringBuilder();
    private static void Mark(System.Diagnostics.Stopwatch w, string what) => s_Times.Append(what).Append(' ').Append(w.ElapsedMilliseconds).Append("  ");

    /// <summary>A prefab Unity's detail system can draw as an instanced mesh: a MeshFilter with a mesh and a MeshRenderer at its root.</summary>
    public static bool IsDetailPrefab(GameObject prefab) =>
        prefab != null && prefab.TryGetComponent(out MeshFilter f) && f.sharedMesh != null && prefab.GetComponent<MeshRenderer>() != null;

    /// <summary>The instances per square metre a scatter draws where it covers the ground fully, from the last pass (0 if not measured).</summary>
    public static float PerSquareMetre(DetailScatter s) => s.perSquareMetre;

    /// <summary>Write every detail scatter now. Returns about how many instances the terrains draw in all.</summary>
    public static int Run(TerrainStack stack)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        s_Times.Clear();
        var scatters = new List<DetailScatter>();
        stack.GetDetailScatters(scatters);
        List<Terrain> terrains = stack.terrains.Where(t => t != null && t.terrainData != null).ToList();

        if (scatters.Count == 0)
        {
            // Hand-painted details stay until the stack has placed some; after that the details are the stack's.
            if (stack.ownsDetails)
            {
                foreach (Terrain t in terrains) { t.terrainData.detailPrototypes = Array.Empty<DetailPrototype>(); EditorUtility.SetDirty(t.terrainData); }
                if (stack.GetComponentInChildren<DetailScatter>(true) == null) { stack.ownsDetails = false; EditorUtility.SetDirty(stack); }
            }
            LastMilliseconds = watch.Elapsed.TotalMilliseconds;
            return 0;
        }
        if (!stack.ownsDetails) { stack.ownsDetails = true; EditorUtility.SetDirty(stack); }

        // ---- prototypes: one per distinct mesh + settings
        var keys = new List<string>();
        var prototypes = new List<DetailPrototype>();
        var layerOf = new int[scatters.Count];
        for (int i = 0; i < scatters.Count; i++)
        {
            DetailScatter s = scatters[i];
            if (!IsDetailPrefab(s.prefab) || s.amount <= 0f) { layerOf[i] = -1; continue; }
            string key = Key(s);
            int index = keys.IndexOf(key);
            if (index < 0)
            {
                index = keys.Count;
                keys.Add(key);
                prototypes.Add(Prototype(s));
            }
            layerOf[i] = index;
        }
        foreach (DetailPrototype p in prototypes)
            if (!p.Validate(out string message)) Debug.LogWarning("Terrain Stack: detail '" + p.prototype.name + "': " + message, p.prototype);

        // ---- what keeps details off: height stamps that clear trees (pads), paths, and other tools' lines (bridges)
        var areaClearings = new List<(Rect bounds, Func<Vector2, float> mask)>();
        var lineClearings = new List<(List<Vector3> line, float clear, float fade)>();
        var stamps = new List<HeightStamp>();
        stack.GetStamps(stamps);
        foreach (HeightStamp h in stamps)
            if (h.clearTrees != TreeClearing.Off) areaClearings.Add((h.ClearBounds, h.ClearMask));
        var paths = new List<PathStamp>();
        stack.GetPaths(paths);
        foreach (PathStamp path in paths)
            if (path.clearTrees) lineClearings.Add((path.Samples(1024), path.width * 0.5f + path.clearMargin, path.clearFalloff));
        foreach (Func<TerrainStack, IEnumerable<TerrainStackScatterer.LineClearing>> source in TerrainStackScatterer.ExtraClearings)
            foreach (TerrainStackScatterer.LineClearing c in source(stack))
                lineClearings.Add((c.line, c.clear, c.fade));

        float waterLevel = stack.water != null ? stack.water.transform.position.y : float.NegativeInfinity;
        var covered = new double[scatters.Count];
        var layerCoverage = new double[prototypes.Count]; // texel-weights summed over all terrains
        var counted = new (double coverage, int instances)[prototypes.Count];

        foreach (Terrain terrain in terrains)
        {
            TerrainData d = terrain.terrainData;
            EnsureSettings(stack, terrain);
            int res = d.detailResolution, count = res * res;
            Vector3 o = terrain.transform.position, size = d.size;
            float texel = size.x / res; // metres per detail texel (square terrains)

            // ---- per texel, once for every scatter: ground height, slope, the paint
            Mark(watch, "start");
            float[,] h2 = d.GetInterpolatedHeights(0.5f / res, 0.5f / res, res, res, 1f / res, 1f / res);
            var ground = new float[count];
            for (int z = 0; z < res; z++)
            for (int x = 0; x < res; x++) ground[z * res + x] = h2[z, x] + o.y;
            float[] slope = null;
            if (scatters.Any(s => s.slopeFilter))
            {
                slope = new float[count];
                for (int z = 0; z < res; z++)
                for (int x = 0; x < res; x++)
                {
                    int xa = x > 0 ? x - 1 : 0, xb = x < res - 1 ? x + 1 : x, za = z > 0 ? z - 1 : 0, zb = z < res - 1 ? z + 1 : z;
                    float dx = (ground[z * res + xb] - ground[z * res + xa]) / ((xb - xa) * texel);
                    float dz = (ground[zb * res + x] - ground[za * res + x]) / ((zb - za) * texel);
                    slope[z * res + x] = Mathf.Atan(Mathf.Sqrt(dx * dx + dz * dz)) * Mathf.Rad2Deg;
                }
            }
            Mark(watch, "heights");
            float[][] alpha = null; // per terrain layer, per detail texel
            TerrainLayer[] terrainLayers = d.terrainLayers;
            if (scatters.Any(s => s.textureFilter != TreeScatter.TextureMode.Off) && d.alphamapLayers > 0)
            {
                float[,,] m = d.GetAlphamaps(0, 0, d.alphamapWidth, d.alphamapHeight);
                int aw = d.alphamapWidth, ah = d.alphamapHeight, n = m.GetLength(2);
                alpha = new float[n][];
                for (int i = 0; i < n; i++) alpha[i] = new float[count];
                for (int z = 0; z < res; z++)
                {
                    int az = Mathf.Min((int)((z + 0.5f) / res * ah), ah - 1);
                    for (int x = 0; x < res; x++)
                    {
                        int ax = Mathf.Min((int)((x + 0.5f) / res * aw), aw - 1);
                        for (int i = 0; i < n; i++) alpha[i][z * res + x] = m[az, ax, i];
                    }
                }
            }
            Mark(watch, "alpha");

            // ---- clearing: 1 = details may grow, 0 = cleared
            var keep = new float[count];
            for (int i = 0; i < count; i++) keep[i] = 1f;
            foreach (var c in areaClearings)
            {
                int cx0 = Mathf.Max(0, Mathf.FloorToInt((c.bounds.xMin - o.x) / texel)), cx1 = Mathf.Min(res - 1, Mathf.CeilToInt((c.bounds.xMax - o.x) / texel));
                int cz0 = Mathf.Max(0, Mathf.FloorToInt((c.bounds.yMin - o.z) / texel)), cz1 = Mathf.Min(res - 1, Mathf.CeilToInt((c.bounds.yMax - o.z) / texel));
                for (int z = cz0; z <= cz1; z++)
                for (int x = cx0; x <= cx1; x++)
                {
                    float m = c.mask(new Vector2(o.x + (x + 0.5f) * texel, o.z + (z + 0.5f) * texel));
                    if (m > 0f) keep[z * res + x] *= 1f - m;
                }
            }
            ClearLines(lineClearings, keep, o, texel, res);
            Mark(watch, "clear");

            // ---- each scatter's coverage
            var layerMaps = new int[prototypes.Count][];
            for (int i = 0; i < layerMaps.Length; i++) layerMaps[i] = new int[count];
            for (int si = 0; si < scatters.Count; si++)
            {
                int layer = layerOf[si];
                if (layer < 0) continue;
                DetailScatter s = scatters[si];
                if (!Range(s, o, texel, res, out int x0, out int x1, out int z0, out int z1)) continue;
                TerrainSpline.Area shape = s.UsesSpline ? s.spline.GetArea() : null;
                Matrix4x4 toLocal = s.Footprint.inverse;
                bool everywhere = shape == null && s.area == TextureStamp.Area.Everywhere;
                // The terrain layers the ground filter counts, as indices into the paint.
                bool texture = s.textureFilter != TreeScatter.TextureMode.Off && alpha != null;
                int[] counts = texture
                    ? Enumerable.Range(0, Mathf.Min(terrainLayers.Length, alpha.Length)).Where(i => terrainLayers[i] != null && s.layers.Contains(terrainLayers[i])).ToArray()
                    : null;
                int[] map = layerMaps[layer];
                float hLo = Mathf.Min(s.heightRange.x, s.heightRange.y), hHi = Mathf.Max(s.heightRange.x, s.heightRange.y);
                float sLo = Mathf.Min(s.slopeRange.x, s.slopeRange.y), sHi = Mathf.Max(s.slopeRange.x, s.slopeRange.y);
                float invNoise = 1f / Mathf.Max(s.noiseScale, 0.1f);
                Vector2 noiseOffset = new Vector2(17.3f + (s.seed % 997) * 1.37f, 17.3f + (s.seed % 991) * 0.71f);
                float invThreshold = 1f / Mathf.Max(s.layerThreshold, 0.0001f);
                bool onlyOn = s.textureFilter == TreeScatter.TextureMode.OnlyOn;
                // The patch noise is smooth over many texels: sample it on a coarser grid (an eighth of a patch, at most
                // 16 texels) and interpolate, instead of three octaves at every texel.
                float[] noiseGrid = null;
                int step = 1, gw = 0;
                if (s.noise)
                {
                    step = Mathf.Clamp(Mathf.FloorToInt(s.noiseScale / 8f / texel), 1, 16);
                    gw = (x1 - x0) / step + 2;
                    int gh = (z1 - z0) / step + 2;
                    noiseGrid = new float[gw * gh];
                    for (int gz = 0; gz < gh; gz++)
                    for (int gx = 0; gx < gw; gx++)
                    {
                        float qx = (o.x + (x0 + gx * step + 0.5f) * texel) * invNoise + noiseOffset.x;
                        float qz = (o.z + (z0 + gz * step + 0.5f) * texel) * invNoise + noiseOffset.y;
                        float n = ValueNoise(qx, qz) * 0.55f + ValueNoise(qx * 2.03f + 5.1f, qz * 2.03f + 5.1f) * 0.3f + ValueNoise(qx * 4.01f + 9.7f, qz * 4.01f + 9.7f) * 0.15f;
                        n = Mathf.Clamp01((n - 0.5f) * 4f + 0.5f);
                        noiseGrid[gz * gw + gx] = 1f + (n - 1f) * s.noiseAmount;
                    }
                }
                double sum = 0;
                // The scatter's settings as locals: the inner loop runs a million times per scatter, and the Editor's
                // Debug code mode does not hoist field reads.
                float amount = s.amount, floor = s.avoidWater ? waterLevel : float.NegativeInfinity;
                bool heightFilter = s.heightFilter, slopeFilter = s.slopeFilter;
                float hFade = 1f / Mathf.Max(s.heightSmoothing, 0.0001f), sFade = 1f / Mathf.Max(s.slopeSmoothing, 0.0001f);
                for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    int i = z * res + x;
                    float k = keep[i];
                    if (k <= 0f) continue;
                    float g = ground[i];
                    if (g < floor) continue;
                    float w = amount * k;
                    if (heightFilter) w *= BandInv(g, hLo, hHi, hFade);
                    if (slopeFilter && w > 0f) w *= BandInv(slope[i], sLo, sHi, sFade);
                    if (texture && w > 0f)
                    {
                        float cover = 0f;
                        for (int c = 0; c < counts.Length; c++) cover += alpha[counts[c]][i];
                        float on = cover * invThreshold;
                        if (on > 1f) on = 1f;
                        w *= onlyOn ? on : 1f - on;
                    }
                    if (w <= 0.002f) continue;
                    if (!everywhere)
                    {
                        w *= AreaMask(s, shape, toLocal, new Vector2(o.x + (x + 0.5f) * texel, o.z + (z + 0.5f) * texel));
                        if (w <= 0.002f) continue;
                    }
                    if (noiseGrid != null)
                    {
                        int lx = x - x0, lz = z - z0, gx = lx / step, gz = lz / step;
                        float fx = (lx - gx * step) / (float)step, fz = (lz - gz * step) / (float)step;
                        int g0 = gz * gw + gx;
                        float a0 = noiseGrid[g0] + (noiseGrid[g0 + 1] - noiseGrid[g0]) * fx;
                        float a1 = noiseGrid[g0 + gw] + (noiseGrid[g0 + gw + 1] - noiseGrid[g0 + gw]) * fx;
                        w *= a0 + (a1 - a0) * fz;
                        if (w <= 0.002f) continue;
                    }
                    int v = map[i] + (int)(w * 255f + 0.5f);
                    map[i] = v > 255 ? 255 : v;
                    sum += w;
                }
                covered[si] += sum * texel * texel;
            }

            Mark(watch, "maps");
            d.detailPrototypes = prototypes.ToArray();
            var grid = new int[res, res];
            for (int i = 0; i < layerMaps.Length; i++)
            {
                int[] map = layerMaps[i];
                double c = 0;
                for (int z = 0; z < res; z++)
                for (int x = 0; x < res; x++) { int v = map[z * res + x]; grid[z, x] = v; c += v; }
                d.SetDetailLayer(0, 0, i, grid);
                layerCoverage[i] += c / 255.0 * texel * texel;
            }
            EditorUtility.SetDirty(d);
            Mark(watch, "write");

            // Measure instances per square metre of coverage on the busiest patches (counting every patch would build
            // millions of transforms on a dense terrain).
            int patches = res / d.detailResolutionPerPatch;
            for (int i = 0; i < layerMaps.Length; i++)
            {
                var busiest = new List<(int px, int pz, double c)>();
                for (int pz = 0; pz < patches; pz++)
                for (int px = 0; px < patches; px++)
                {
                    double c = 0;
                    int n = d.detailResolutionPerPatch;
                    for (int z = pz * n; z < (pz + 1) * n; z++)
                    for (int x = px * n; x < (px + 1) * n; x++) c += layerMaps[i][z * res + x];
                    if (c > 0) busiest.Add((px, pz, c));
                }
                foreach (var b in busiest.OrderByDescending(b => b.c).Take(6))
                {
                    DetailInstanceTransform[] inst = d.ComputeDetailInstanceTransforms(b.px, b.pz, i, terrain.detailObjectDensity, out Bounds _);
                    counted[i].coverage += b.c / 255.0 * texel * texel;
                    counted[i].instances += inst.Length;
                }
            }
        }

        Mark(watch, "count");
        // ---- per scatter: its share of its prototype's instances
        int total = 0;
        var perM2 = new float[prototypes.Count];
        for (int i = 0; i < prototypes.Count; i++)
        {
            perM2[i] = counted[i].coverage > 0 ? (float)(counted[i].instances / counted[i].coverage) : 0f;
            total += Mathf.RoundToInt((float)(perM2[i] * layerCoverage[i]));
        }
        for (int i = 0; i < scatters.Count; i++)
        {
            DetailScatter s = scatters[i];
            float density = layerOf[i] < 0 ? 0f : perM2[layerOf[i]];
            int placed = Mathf.RoundToInt((float)(covered[i] * density));
            if (s.placed != placed || !Mathf.Approximately(s.coveredArea, (float)covered[i]) || !Mathf.Approximately(s.perSquareMetre, density))
            {
                s.placed = placed;
                s.coveredArea = (float)covered[i];
                s.perSquareMetre = density;
                EditorUtility.SetDirty(s);
            }
        }

        // ---- the grass dissolves before the detail distance
        foreach (Material m in prototypes.Select(p => p.prototype.GetComponent<MeshRenderer>().sharedMaterial).Where(m => m != null).Distinct())
            if (m.HasProperty("_FadeEnd") && !Mathf.Approximately(m.GetFloat("_FadeEnd"), stack.detailDistance))
            {
                m.SetFloat("_FadeEnd", stack.detailDistance);
                m.SetFloat("_FadeStart", stack.detailDistance * 0.7f);
                EditorUtility.SetDirty(m);
            }

        LastMilliseconds = watch.Elapsed.TotalMilliseconds;
        LastBreakdown = s_Times.ToString();
        return total;
    }

    /// <summary>Triangles a new detail scatter aims for within the detail distance where it is full (Quest).</summary>
    public const float StartingTriangleBudget = 40000f;

    /// <summary>
    /// A density to start a new scatter of this prefab at, so that where it is full about <see cref="StartingTriangleBudget"/>
    /// triangles stand within the detail distance. Unity's density is relative to the mesh's size and acts about squared:
    /// measured in Coverage mode, instances per m² = c x density² / (the mesh's footprint x the mean width scale²), with c
    /// about 0.85 for grass clumps (0.06 and 0.17 m² footprints) and about 2 for a 6 cm flower stem. The larger c is used, so
    /// thin plants land near the budget and broad clumps start a little under it. Density 1 on the thin flower made 60 per m².
    /// </summary>
    public static float StartingDensity(GameObject prefab, Vector2 widthScale, float detailDistance)
    {
        if (!IsDetailPrefab(prefab)) return 0.3f;
        Mesh mesh = prefab.GetComponent<MeshFilter>().sharedMesh;
        int tris = 0;
        for (int i = 0; i < mesh.subMeshCount; i++) tris += (int)mesh.GetIndexCount(i) / 3;
        float scale = (widthScale.x + widthScale.y) * 0.5f;
        float footprint = Mathf.Max(mesh.bounds.size.x * mesh.bounds.size.z, 0.0004f) * scale * scale;
        float perM2 = StartingTriangleBudget / Mathf.Max(tris, 1) / (Mathf.PI * detailDistance * detailDistance);
        return Mathf.Clamp(Mathf.Sqrt(perM2 * footprint / 2f), 0.01f, 5f);
    }

    /// <summary>Instances the player sees around them at most: the full-coverage density over the detail distance's circle.</summary>
    public static float InViewAtFull(DetailScatter s, TerrainStack stack) => PerSquareMetre(s) * Mathf.PI * stack.detailDistance * stack.detailDistance * s.amount;

    /// <summary>The stack's detail resolution, scatter mode and distance on a terrain.</summary>
    public static void EnsureSettings(TerrainStack stack, Terrain terrain)
    {
        TerrainData d = terrain.terrainData;
        int perPatch = 32;
        int res = Mathf.Clamp(Mathf.RoundToInt(stack.detailResolution / (float)perPatch) * perPatch, perPatch, 4048);
        if (d.detailScatterMode != DetailScatterMode.CoverageMode) d.SetDetailScatterMode(DetailScatterMode.CoverageMode);
        if (d.detailResolution != res || d.detailResolutionPerPatch != perPatch) d.SetDetailResolution(res, perPatch);
        if (!Mathf.Approximately(terrain.detailObjectDistance, stack.detailDistance) || !terrain.drawInstanced)
        {
            Undo.RecordObject(terrain, "Detail Distance");
            terrain.detailObjectDistance = stack.detailDistance;
            EditorUtility.SetDirty(terrain);
        }
    }

    /// <summary>Scatters that would make the same prototype share one.</summary>
    private static string Key(DetailScatter s)
    {
        string guid = s.prefab != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(s.prefab, out string g, out long _) ? g : s.prefab != null ? s.prefab.GetInstanceID().ToString() : "";
        return string.Join("|", guid, s.density, s.width.x, s.width.y, s.height.x, s.height.y, s.noiseSpread, s.alignToGround, s.seed);
    }

    private static DetailPrototype Prototype(DetailScatter s) => new DetailPrototype
    {
        prototype = s.prefab,
        usePrototypeMesh = true,
        renderMode = DetailRenderMode.VertexLit,
        useInstancing = true,
        minWidth = Mathf.Min(s.width.x, s.width.y),
        maxWidth = Mathf.Max(s.width.x, s.width.y),
        minHeight = Mathf.Min(s.height.x, s.height.y),
        maxHeight = Mathf.Max(s.height.x, s.height.y),
        noiseSeed = s.seed,
        noiseSpread = s.noiseSpread,
        density = s.density,
        targetCoverage = 1f,
        alignToGround = s.alignToGround,
        positionJitter = 1f,
        holeEdgePadding = 0f,
        useDensityScaling = true,
    };

    /// <summary>Texel range a scatter can touch on one terrain (its shape's or footprint's bounds); false when none.</summary>
    private static bool Range(DetailScatter s, Vector3 o, float texel, int res, out int x0, out int x1, out int z0, out int z1)
    {
        x0 = z0 = 0; x1 = z1 = res - 1;
        Rect r;
        if (s.UsesSpline) r = s.spline.GetArea().Bounds;
        else if (s.area != TextureStamp.Area.Everywhere)
        {
            Matrix4x4 f = s.Footprint;
            Vector3[] w = { f.MultiplyPoint3x4(new Vector3(-0.5f, 0, -0.5f)), f.MultiplyPoint3x4(new Vector3(0.5f, 0, -0.5f)),
                f.MultiplyPoint3x4(new Vector3(0.5f, 0, 0.5f)), f.MultiplyPoint3x4(new Vector3(-0.5f, 0, 0.5f)) };
            r = Rect.MinMaxRect(w.Min(v => v.x), w.Min(v => v.z), w.Max(v => v.x), w.Max(v => v.z));
        }
        else return true;
        x0 = Mathf.Max(x0, Mathf.FloorToInt((r.xMin - o.x) / texel)); x1 = Mathf.Min(x1, Mathf.CeilToInt((r.xMax - o.x) / texel));
        z0 = Mathf.Max(z0, Mathf.FloorToInt((r.yMin - o.z) / texel)); z1 = Mathf.Min(z1, Mathf.CeilToInt((r.yMax - o.z) / texel));
        return x1 >= x0 && z1 >= z0;
    }

    /// <summary>
    /// Clear details along lines (paths, bridges): fully within <c>clear</c> metres, easing back over <c>fade</c>. Stamped
    /// segment by segment over the texels near each one, so a long path costs its length, not its bounding box.
    /// </summary>
    private static void ClearLines(List<(List<Vector3> line, float clear, float fade)> lines, float[] keep, Vector3 o, float texel, int res)
    {
        var mask = new Dictionary<int, float>(); // per line: the strongest clearing at each touched texel
        foreach (var (line, clear, rawFade) in lines)
        {
            if (line == null || line.Count < 2) continue;
            float fade = Mathf.Max(rawFade, 0.0001f), reach = clear + fade;
            mask.Clear();
            for (int k = 0; k + 1 < line.Count; k++)
            {
                var a = new Vector2(line[k].x, line[k].z);
                var b = new Vector2(line[k + 1].x, line[k + 1].z);
                Vector2 ab = b - a;
                float len2 = Mathf.Max(ab.sqrMagnitude, 1e-6f);
                int x0 = Mathf.Max(0, Mathf.FloorToInt((Mathf.Min(a.x, b.x) - reach - o.x) / texel)), x1 = Mathf.Min(res - 1, Mathf.CeilToInt((Mathf.Max(a.x, b.x) + reach - o.x) / texel));
                int z0 = Mathf.Max(0, Mathf.FloorToInt((Mathf.Min(a.y, b.y) - reach - o.z) / texel)), z1 = Mathf.Min(res - 1, Mathf.CeilToInt((Mathf.Max(a.y, b.y) + reach - o.z) / texel));
                for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    var p = new Vector2(o.x + (x + 0.5f) * texel, o.z + (z + 0.5f) * texel);
                    float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2);
                    float dist = (a + ab * t - p).magnitude;
                    if (dist >= reach) continue;
                    float m = 1f - Mathf.Clamp01((dist - clear) / fade);
                    m = m * m * (3f - 2f * m);
                    int i = z * res + x;
                    if (!mask.TryGetValue(i, out float old) || m > old) mask[i] = m;
                }
            }
            foreach (KeyValuePair<int, float> kv in mask) keep[kv.Key] *= 1f - kv.Value;
        }
    }

    // ---- the tree scatters' maths (TerrainStackScatterer), kept the same so a detail and a tree scatter with the same
    // settings cover the same ground

    private static float AreaMask(DetailScatter s, TerrainSpline.Area shape, Matrix4x4 toLocal, Vector2 p)
    {
        if (shape != null) return shape.Mask(p);
        if (s.area == TextureStamp.Area.Everywhere) return 1f;
        Vector3 l = toLocal.MultiplyPoint3x4(new Vector3(p.x, 0f, p.y));
        float edge = s.area == TextureStamp.Area.Radial ? new Vector2(l.x, l.z).magnitude * 2f : Mathf.Max(Mathf.Abs(l.x), Mathf.Abs(l.z)) * 2f;
        float mask = Mathf.Clamp01((1f - edge) / Mathf.Max(s.falloffRange, 0.0001f));
        return mask * mask * (3f - 2f * mask);
    }

    /// <summary><see cref="Band"/> with the fade given as 1 / fade.</summary>
    private static float BandInv(float v, float lo, float hi, float invFade)
    {
        float a = (v - lo) * invFade + 1f, b = (hi - v) * invFade + 1f;
        if (a >= 1f && b >= 1f) return 1f;
        if (a <= 0f || b <= 0f) return 0f;
        if (a > 1f) a = 1f;
        if (b > 1f) b = 1f;
        return a * a * (3f - 2f * a) * (b * b * (3f - 2f * b));
    }

    private static float Band(float v, float lo, float hi, float fade)
    {
        fade = Mathf.Max(fade, 0.0001f);
        float a = Mathf.Clamp01((v - lo) / fade + 1f), b = Mathf.Clamp01((hi - v) / fade + 1f);
        a = a * a * (3f - 2f * a);
        b = b * b * (3f - 2f * b);
        return a * b;
    }

    private static float Frac(float x) => x - Mathf.Floor(x);

    private static float HashNoise(float x, float y)
    {
        x = Frac(x * 0.1031f); y = Frac(y * 0.1030f);
        float dot = x * (y + 33.33f) + y * (x + 33.33f);
        x += dot; y += dot;
        return Frac((x + y) * x);
    }

    /// <summary>The same value noise as <see cref="ValueNoise(Vector2)"/>, without Vector2 maths (it runs per grid point).</summary>
    private static float ValueNoise(float px, float py)
    {
        float ix = Mathf.Floor(px), iy = Mathf.Floor(py);
        float fx = px - ix, fy = py - iy;
        fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy);
        float a = HashNoise(ix, iy), b = HashNoise(ix + 1f, iy), c = HashNoise(ix, iy + 1f), d = HashNoise(ix + 1f, iy + 1f);
        return (a + (b - a) * fx) + ((c + (d - c) * fx) - (a + (b - a) * fx)) * fy;
    }

    private static float HashNoise(Vector2 p)
    {
        p = new Vector2(Frac(p.x * 0.1031f), Frac(p.y * 0.1030f));
        float dot = p.x * (p.y + 33.33f) + p.y * (p.x + 33.33f);
        p += new Vector2(dot, dot);
        return Frac((p.x + p.y) * p.x);
    }

    private static float ValueNoise(Vector2 p)
    {
        var i = new Vector2(Mathf.Floor(p.x), Mathf.Floor(p.y));
        var f = new Vector2(p.x - i.x, p.y - i.y);
        f = new Vector2(f.x * f.x * (3f - 2f * f.x), f.y * f.y * (3f - 2f * f.y));
        return Mathf.Lerp(Mathf.Lerp(HashNoise(i), HashNoise(i + new Vector2(1, 0)), f.x),
            Mathf.Lerp(HashNoise(i + new Vector2(0, 1)), HashNoise(i + new Vector2(1, 1)), f.x), f.y);
    }
}
