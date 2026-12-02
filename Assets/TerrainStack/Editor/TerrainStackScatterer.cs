using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Places the trees of a <see cref="TerrainStack"/>'s <see cref="TreeScatter"/>s into its terrains, as terrain tree
/// instances. Runs a moment after each rebuild, once the terrain's heights and paint are synced to the CPU, so it reads
/// the finished ground; the command line runs it straight away.
///
/// Each candidate spot draws all its random numbers up front (jitter, keep roll, which prefab, size, turn), so changing
/// a filter only removes or brings back trees; it does not shuffle the ones that stay. The area falloff, height and
/// slope bands and noise are the same maths as the texture stamps (TextureStampComposite.shader), so a scatter and a
/// texture stamp with the same settings cover the same ground.
/// </summary>
[InitializeOnLoad]
public static class TerrainStackScatterer
{
    private const double Delay = 0.35; // after the compositor's CPU sync (0.25 s)
    private const int MaxTrees = 100000;

    private static readonly Dictionary<TerrainStack, double> s_Pending = new Dictionary<TerrainStack, double>();

    /// <summary>How long the last scatter pass took, in milliseconds.</summary>
    public static double LastMilliseconds { get; private set; }

    /// <summary>
    /// A line other tools want kept free of trees, like a path's clearing: every tree within <see cref="clear"/> metres
    /// of it goes, then fewer over <see cref="fade"/> metres. <see cref="line"/> is world points (X/Z used).
    /// </summary>
    public struct LineClearing
    {
        public List<Vector3> line;
        public float clear, fade;
        public int seed;
    }

    /// <summary>
    /// Tools outside the stack (the marsh bridges) add the lines they keep clear here; the tree pass takes their trees
    /// away after the paths'. Call <see cref="Schedule"/> when one of those lines changes.
    /// </summary>
    public static readonly List<Func<TerrainStack, IEnumerable<LineClearing>>> ExtraClearings = new List<Func<TerrainStack, IEnumerable<LineClearing>>>();

    /// <summary>Run the tree pass for a stack a moment from now (several calls in a row run it once).</summary>
    public static void Schedule(TerrainStack stack)
    {
        if (stack != null) s_Pending[stack] = EditorApplication.timeSinceStartup + Delay;
    }

    static TerrainStackScatterer()
    {
        TerrainStackCompositor.Rebuilt += stack =>
        {
            if (stack != null) s_Pending[stack] = EditorApplication.timeSinceStartup + Delay;
        };
        EditorApplication.update += () =>
        {
            if (s_Pending.Count == 0 || TerrainStackIdle.Busy) return;
            double now = EditorApplication.timeSinceStartup;
            foreach (TerrainStack stack in s_Pending.Where(p => now >= p.Value).Select(p => p.Key).ToList())
            {
                s_Pending.Remove(stack);
                if (stack != null) Run(stack);
            }
        };
    }

    /// <summary>A prefab Unity's terrain can use as a tree: an LODGroup or a MeshRenderer at its root.</summary>
    public static bool IsTreePrefab(GameObject prefab) =>
        prefab != null && (prefab.GetComponent<LODGroup>() != null || prefab.GetComponent<MeshRenderer>() != null);

    /// <summary>Place every scatter's trees now, then the details (<see cref="TerrainStackDetails"/>). Returns how many trees were placed.</summary>
    public static int Run(TerrainStack stack)
    {
        int trees = RunTrees(stack);
        TerrainStackDetails.Run(stack);
        return trees;
    }

    private static int RunTrees(TerrainStack stack)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        s_Pending.Remove(stack);
        TerrainStackCompositor.FlushPendingSync(); // read the finished heights and paint

        var scatters = new List<TreeScatter>();
        stack.GetScatters(scatters);
        List<Terrain> terrains = stack.terrains.Where(t => t != null && t.terrainData != null).ToList();
        bool anyScatter = stack.GetComponentInChildren<TreeScatter>(true) != null;

        if (scatters.Count == 0)
        {
            // Hand-painted trees stay until the stack has placed some; after that the trees are the stack's.
            if (stack.ownsTrees)
            {
                foreach (Terrain t in terrains) Write(t, Array.Empty<TreePrototype>(), new List<TreeInstance>());
                if (!anyScatter) { stack.ownsTrees = false; EditorUtility.SetDirty(stack); }
            }
            LastMilliseconds = watch.Elapsed.TotalMilliseconds;
            return 0;
        }
        if (!stack.ownsTrees) { stack.ownsTrees = true; EditorUtility.SetDirty(stack); }

        // ---- prototypes: every prefab in use, once, in order
        var prefabs = new List<GameObject>();
        foreach (TreeScatter s in scatters)
            foreach (TreeScatter.Item item in s.items)
                if (IsTreePrefab(item.prefab) && item.weight > 0f && !prefabs.Contains(item.prefab)) prefabs.Add(item.prefab);
        TreePrototype[] prototypes = prefabs.Select(p => new TreePrototype { prefab = p }).ToArray();

        // ---- what the filters read, per terrain
        var paint = new Dictionary<Terrain, (float[,,] maps, TerrainLayer[] layers)>();
        if (scatters.Any(s => s.textureFilter != TreeScatter.TextureMode.Off))
            foreach (Terrain t in terrains)
            {
                TerrainData d = t.terrainData;
                paint[t] = d.alphamapLayers > 0 ? (d.GetAlphamaps(0, 0, d.alphamapWidth, d.alphamapHeight), d.terrainLayers) : (null, Array.Empty<TerrainLayer>());
            }
        float waterLevel = stack.water != null ? stack.water.transform.position.y : float.NegativeInfinity;

        var placed = terrains.ToDictionary(t => t, t => new List<TreeInstance>());
        var owners = terrains.ToDictionary(t => t, t => new List<int>()); // which scatter placed each tree
        var blockers = new List<Clearing>(); // areas the scatters still to come may not plant in ("Later" / "All")
        foreach (TerrainStamp item in TreeOrder(stack, scatters))
        {
            if (item is TreeScatter s)
            {
                if (s.MigrateClearing()) EditorUtility.SetDirty(s);
                Clearing area = s.clearTrees != TreeClearing.Off ? Clearing.Of(s) : null;
                if (ClearsEarlier(s.clearTrees)) Clear(area, terrains, placed, owners);
                Scatter(s, scatters.IndexOf(s), terrains, prefabs, paint, waterLevel, placed, owners, blockers, MaxTrees - placed.Values.Sum(l => l.Count));
                if (ClearsLater(s.clearTrees)) blockers.Add(area);
            }
            else if (item is HeightStamp h)
            {
                Clearing area = Clearing.Of(h);
                if (ClearsEarlier(h.clearTrees)) Clear(area, terrains, placed, owners);
                if (ClearsLater(h.clearTrees)) blockers.Add(area);
            }
        }
        // Paths last: they keep every scatter's trees off themselves.
        var paths = new List<PathStamp>();
        stack.GetPaths(paths);
        foreach (PathStamp path in paths)
            if (path.clearTrees) ClearPath(path, terrains, placed, owners);
        // Then the lines other tools keep clear (bridges).
        foreach (Func<TerrainStack, IEnumerable<LineClearing>> source in ExtraClearings)
            foreach (LineClearing c in source(stack))
                ClearLine(c.line, c.clear, c.fade, c.seed, terrains, placed, owners);

        var counts = new int[scatters.Count];
        foreach (List<int> list in owners.Values) foreach (int owner in list) counts[owner]++;
        int total = counts.Sum();
        for (int i = 0; i < scatters.Count; i++)
            if (scatters[i].placed != counts[i]) { scatters[i].placed = counts[i]; EditorUtility.SetDirty(scatters[i]); }
        if (total >= MaxTrees) Debug.LogWarning("Terrain Stack: stopped at " + MaxTrees + " trees. Lower the scatters' density.");

        foreach (Terrain t in terrains)
        {
            Write(t, prototypes, placed[t]);
            ApplyTreeDistance(stack, t);
        }
        LastMilliseconds = watch.Elapsed.TotalMilliseconds;
        return total;
    }

    private static bool ClearsEarlier(TreeClearing c) => c == TreeClearing.Earlier || c == TreeClearing.All;
    private static bool ClearsLater(TreeClearing c) => c == TreeClearing.Later || c == TreeClearing.All;

    /// <summary>
    /// The order the tree pass runs in: the scatters and the height stamps that clear trees, the stack's own first and
    /// then the ones outside it (like <see cref="TerrainStack.GetAll{T}"/>), each part in Hierarchy order.
    /// </summary>
    public static List<TerrainStamp> TreeOrder(TerrainStack stack, List<TreeScatter> scatters)
    {
        var order = new List<TerrainStamp>(scatters);
        var stamps = new List<HeightStamp>();
        stack.GetStamps(stamps);
        order.AddRange(stamps.Where(h => h.clearTrees != TreeClearing.Off));
        order.Sort((a, b) =>
        {
            int outside = TerrainStack.IsOutside(a).CompareTo(TerrainStack.IsOutside(b));
            if (outside != 0) return outside;
            int c = TerrainStack.CompareHierarchy(a.transform, b.transform);
            return c != 0 ? c : (a is HeightStamp ? 0 : 1).CompareTo(b is HeightStamp ? 0 : 1); // same object: the clearing first
        });
        return order;
    }

    /// <summary>
    /// An area that takes trees away: how fully each spot is cleared (0..1), and a seed for the steady roll that
    /// decides which trees go where it is partly cleared, so the same trees go every time.
    /// </summary>
    private sealed class Clearing
    {
        public Func<Vector2, float> Mask;
        public Rect Bounds = new Rect(float.MinValue / 2f, float.MinValue / 2f, float.MaxValue, float.MaxValue);
        public int Seed;

        public static Clearing Of(TreeScatter s)
        {
            TerrainSpline.Area shape = s.UsesSpline ? s.spline.GetArea() : null;
            Matrix4x4 toLocal = s.Footprint.inverse;
            return new Clearing { Mask = p => AreaMask(s, shape, toLocal, p), Seed = s.seed ^ 0x5f3759df };
        }

        public static Clearing Of(HeightStamp h)
        {
            int seed = 0x1b873593; // from the stamp's id, which stays the same between sessions
            foreach (char ch in h.id ?? "") seed = unchecked(seed * 31 + ch);
            return new Clearing { Mask = h.ClearMask, Bounds = h.ClearBounds, Seed = seed };
        }

        /// <summary>Whether the tree (or candidate spot) at p goes.</summary>
        public bool Takes(Vector2 p)
        {
            if (!Bounds.Contains(p)) return false;
            float mask = Mask(p);
            if (mask <= 0f) return false;
            float roll = (Hash(Seed, Mathf.RoundToInt(p.x * 10f), Mathf.RoundToInt(p.y * 10f)) & 0xffff) / 65536f;
            return roll < mask;
        }
    }

    /// <summary>
    /// Takes away the trees placed so far inside an area: all of them where it is full, fewer towards its edge, so the
    /// forests blend instead of meeting at a hard line.
    /// </summary>
    private static void Clear(Clearing area, List<Terrain> terrains, Dictionary<Terrain, List<TreeInstance>> placed, Dictionary<Terrain, List<int>> owners)
    {
        foreach (Terrain t in terrains)
        {
            List<TreeInstance> trees = placed[t];
            List<int> who = owners[t];
            Vector3 o = t.transform.position, size = t.terrainData.size;
            int kept = 0;
            for (int i = 0; i < trees.Count; i++)
            {
                var p = new Vector2(o.x + trees[i].position.x * size.x, o.z + trees[i].position.z * size.z);
                if (area.Takes(p)) continue;
                trees[kept] = trees[i];
                who[kept] = who[i];
                kept++;
            }
            trees.RemoveRange(kept, trees.Count - kept);
            who.RemoveRange(kept, who.Count - kept);
        }
    }

    /// <summary>
    /// Take the trees off a path: all of them within its width plus the margin, then fewer and fewer over the falloff,
    /// with a steady roll per spot so the same trees go each time.
    /// </summary>
    private static void ClearPath(PathStamp path, List<Terrain> terrains, Dictionary<Terrain, List<TreeInstance>> placed, Dictionary<Terrain, List<int>> owners)
    {
        int seed = 0x2c1b3c6d; // from the path's id, which stays the same between sessions (instance ids do not)
        foreach (char ch in path.id ?? "") seed = unchecked(seed * 31 + ch);
        ClearLine(path.Samples(1024), path.width * 0.5f + path.clearMargin, path.clearFalloff, seed, terrains, placed, owners);
    }

    /// <summary>Take the trees off a line: all within <paramref name="clear"/> metres, fewer over <paramref name="fade"/> beyond.</summary>
    private static void ClearLine(List<Vector3> samples, float clear, float fade, int seed, List<Terrain> terrains,
        Dictionary<Terrain, List<TreeInstance>> placed, Dictionary<Terrain, List<int>> owners)
    {
        fade = Mathf.Max(fade, 0.0001f);
        if (samples == null || samples.Count < 2) return;
        var line = new TerrainSpline.Area(samples, false, clear + fade, 1f);
        foreach (Terrain t in terrains)
        {
            List<TreeInstance> trees = placed[t];
            List<int> who = owners[t];
            Vector3 o = t.transform.position, size = t.terrainData.size;
            int kept = 0;
            for (int i = 0; i < trees.Count; i++)
            {
                var p = new Vector2(o.x + trees[i].position.x * size.x, o.z + trees[i].position.z * size.z);
                bool near = p.x >= line.Bounds.xMin && p.x <= line.Bounds.xMax && p.y >= line.Bounds.yMin && p.y <= line.Bounds.yMax;
                if (near)
                {
                    float m = 1f - Mathf.Clamp01((line.Distance(p) - clear) / fade);
                    m = m * m * (3f - 2f * m);
                    float roll = (Hash(seed, Mathf.RoundToInt(p.x * 10f), Mathf.RoundToInt(p.y * 10f)) & 0xffff) / 65536f;
                    if (m > 0f && roll < m) continue;
                }
                trees[kept] = trees[i];
                who[kept] = who[i];
                kept++;
            }
            trees.RemoveRange(kept, trees.Count - kept);
            who.RemoveRange(kept, who.Count - kept);
        }
    }

    /// <summary>0..1: how far a world X/Z spot is inside a scatter's area (its drawn shape, box, radial or everywhere).</summary>
    private static float AreaMask(TreeScatter s, TerrainSpline.Area shape, Matrix4x4 toLocal, Vector2 p)
    {
        if (shape != null) return shape.Mask(p);
        if (s.area == TextureStamp.Area.Everywhere) return 1f;
        Vector3 l = toLocal.MultiplyPoint3x4(new Vector3(p.x, 0f, p.y));
        float edge = s.area == TextureStamp.Area.Radial ? new Vector2(l.x, l.z).magnitude * 2f : Mathf.Max(Mathf.Abs(l.x), Mathf.Abs(l.z)) * 2f;
        float mask = Mathf.Clamp01((1f - edge) / Mathf.Max(s.falloffRange, 0.0001f));
        return mask * mask * (3f - 2f * mask);
    }

    private static int Scatter(TreeScatter s, int index, List<Terrain> terrains, List<GameObject> prefabs,
        Dictionary<Terrain, (float[,,] maps, TerrainLayer[] layers)> paint, float waterLevel, Dictionary<Terrain, List<TreeInstance>> placed,
        Dictionary<Terrain, List<int>> owners, List<Clearing> blockers, int budget)
    {
        List<TreeScatter.Item> items = s.items.Where(i => IsTreePrefab(i.prefab) && i.weight > 0f).ToList();
        MigrateDensity(s);
        if (items.Count == 0 || s.density <= 0f || terrains.Count == 0 || budget <= 0) return 0;
        float totalWeight = items.Sum(i => i.weight);

        // ---- where to look: the terrain, or the footprint's bounds on it
        float x0 = terrains.Min(t => t.transform.position.x), z0 = terrains.Min(t => t.transform.position.z);
        float x1 = terrains.Max(t => t.transform.position.x + t.terrainData.size.x), z1 = terrains.Max(t => t.transform.position.z + t.terrainData.size.z);
        Matrix4x4 footprint = s.Footprint, toLocal = footprint.inverse;
        TerrainSpline.Area shape = s.UsesSpline ? s.spline.GetArea() : null;
        if (shape != null)
        {
            x0 = Mathf.Max(x0, shape.Bounds.xMin); x1 = Mathf.Min(x1, shape.Bounds.xMax);
            z0 = Mathf.Max(z0, shape.Bounds.yMin); z1 = Mathf.Min(z1, shape.Bounds.yMax);
            if (x1 <= x0 || z1 <= z0) return 0;
        }
        else if (s.area != TextureStamp.Area.Everywhere)
        {
            Vector3[] corners = { new Vector3(-0.5f, 0, -0.5f), new Vector3(0.5f, 0, -0.5f), new Vector3(0.5f, 0, 0.5f), new Vector3(-0.5f, 0, 0.5f) };
            Vector3[] world = corners.Select(c => footprint.MultiplyPoint3x4(c)).ToArray();
            x0 = Mathf.Max(x0, world.Min(w => w.x)); x1 = Mathf.Min(x1, world.Max(w => w.x));
            z0 = Mathf.Max(z0, world.Min(w => w.z)); z1 = Mathf.Min(z1, world.Max(w => w.z));
            if (x1 <= x0 || z1 <= z0) return 0;
        }

        // ---- a jittered grid one spacing across, one candidate per cell; density is the share of candidates kept, so
        // the whole 0..1 range does something and 1 is as full as the spacing allows. The grid is anchored to the world,
        // not the area, so moving or resizing a scatter keeps the trees that stay inside it where they are.
        // Above 1, trees stand closer than the spacing: the spacing shrinks by the square root, so density 2 is twice the trees.
        float density = Mathf.Clamp(s.density, 0f, TreeScatter.MaxDensity);
        float cell = Mathf.Max(s.spacing / Mathf.Sqrt(Mathf.Max(density, 1f)), 0.5f);
        int gx0 = Mathf.FloorToInt(x0 / cell), gx1 = Mathf.CeilToInt(x1 / cell);
        int gz0 = Mathf.FloorToInt(z0 / cell), gz1 = Mathf.CeilToInt(z1 / cell);
        if ((long)(gx1 - gx0) * (gz1 - gz0) > 4_000_000) { Debug.LogWarning("Terrain Stack: '" + s.name + "' is too dense to place."); return 0; }
        float spacing = cell, spacing2 = spacing * spacing;
        var near = new Dictionary<long, List<Vector2>>(); // spacing check, bucketed by spacing-sized cells
        int count = 0;

        var layerSet = new HashSet<TerrainLayer>(s.layers.Where(l => l != null));
        float keepChance = KeepChance(Mathf.Min(density, 1f));
        for (int gz = gz0; gz < gz1; gz++)
        for (int gx = gx0; gx < gx1; gx++)
        {
            // All of a spot's random numbers, drawn whether or not it is kept, so the others never shift.
            // A small hash-based generator: no allocation, unlike a System.Random per spot, which was ~40% of the pass.
            var rng = new SpotRandom(Hash(s.seed, gx, gz));
            float jx = rng.Next(), jz = rng.Next();
            double keep = rng.Next(), pick = rng.Next() * totalWeight, size = rng.Next(), turn = rng.Next();

            var p = new Vector2((gx + jx) * cell, (gz + jz) * cell);
            if (p.x < x0 || p.x >= x1 || p.y < z0 || p.y >= z1) continue;
            bool blocked = false;
            for (int b = 0; b < blockers.Count && !blocked; b++) blocked = blockers[b].Takes(p);
            if (blocked) continue;
            Terrain t = TerrainAt(terrains, p);
            if (t == null) continue;
            TerrainData d = t.terrainData;
            Vector3 o = t.transform.position;
            float u = (p.x - o.x) / d.size.x, v = (p.y - o.z) / d.size.z;
            float ground = d.GetInterpolatedHeight(u, v) + o.y;
            if (s.avoidWater && ground < waterLevel) continue;

            float w = AreaMask(s, shape, toLocal, p);
            if (w <= 0f) continue;
            if (s.heightFilter) w *= Band(ground, Mathf.Min(s.heightRange.x, s.heightRange.y), Mathf.Max(s.heightRange.x, s.heightRange.y), s.heightSmoothing);
            if (s.slopeFilter) w *= Band(d.GetSteepness(u, v), Mathf.Min(s.slopeRange.x, s.slopeRange.y), Mathf.Max(s.slopeRange.x, s.slopeRange.y), s.slopeSmoothing);
            if (s.noise && w > 0f)
            {
                Vector2 q = p / Mathf.Max(s.noiseScale, 0.1f) + new Vector2(17.3f, 17.3f);
                float n = ValueNoise(q) * 0.55f + ValueNoise(q * 2.03f + new Vector2(5.1f, 5.1f)) * 0.3f + ValueNoise(q * 4.01f + new Vector2(9.7f, 9.7f)) * 0.15f;
                n = Mathf.Clamp01((n - 0.5f) * 4f + 0.5f); // patches, not haze
                w *= Mathf.Lerp(1f, n, s.noiseAmount);
            }
            if (s.textureFilter != TreeScatter.TextureMode.Off && w > 0f && paint.TryGetValue(t, out var pt))
            {
                float cover = 0f;
                if (pt.maps != null)
                {
                    int ax = Mathf.Clamp(Mathf.RoundToInt(u * (d.alphamapWidth - 1)), 0, d.alphamapWidth - 1);
                    int az = Mathf.Clamp(Mathf.RoundToInt(v * (d.alphamapHeight - 1)), 0, d.alphamapHeight - 1);
                    for (int i = 0; i < pt.layers.Length; i++)
                        if (pt.layers[i] != null && layerSet.Contains(pt.layers[i])) cover += pt.maps[az, ax, i];
                }
                float on = Mathf.Clamp01(cover / s.layerThreshold);
                w *= s.textureFilter == TreeScatter.TextureMode.OnlyOn ? on : 1f - on;
            }
            if (keep >= w * keepChance) continue;

            // Keep clear of this scatter's other trees.
            if (spacing > 0f)
            {
                int bx = Mathf.FloorToInt(p.x / spacing), bz = Mathf.FloorToInt(p.y / spacing);
                bool crowded = false;
                for (int dz = -1; dz <= 1 && !crowded; dz++)
                for (int dx = -1; dx <= 1 && !crowded; dx++)
                    if (near.TryGetValue(Key(bx + dx, bz + dz), out List<Vector2> others))
                        for (int i = 0; i < others.Count && !crowded; i++) crowded = (others[i] - p).sqrMagnitude < spacing2;
                if (crowded) continue;
                long k = Key(bx, bz);
                if (!near.TryGetValue(k, out List<Vector2> bucket)) near[k] = bucket = new List<Vector2>();
                bucket.Add(p);
            }

            TreeScatter.Item item = items[items.Count - 1];
            for (int i = 0; i < items.Count; i++) { pick -= items[i].weight; if (pick < 0) { item = items[i]; break; } }
            float scale = Mathf.Lerp(Mathf.Min(item.scale.x, item.scale.y), Mathf.Max(item.scale.x, item.scale.y), (float)size);
            owners[t].Add(index);
            placed[t].Add(new TreeInstance
            {
                position = new Vector3(u, (ground - o.y) / d.size.y, v),
                prototypeIndex = prefabs.IndexOf(item.prefab),
                widthScale = scale,
                heightScale = scale,
                rotation = (float)(turn * Math.PI * 2.0),
                color = Color.white,
                lightmapColor = Color.white,
            });
            if (++count >= budget) return count;
        }
        return count;
    }

    /// <summary>
    /// Share of the spacing grid's cells that end up with a tree at density 1, with no filters: jittered cells one
    /// spacing across, kept apart by the spacing. Measured on a 1024 m terrain at 3, 5 and 10 m spacing: 0.466-0.47.
    /// </summary>
    public const float PackingAtFull = 0.466f;

    // Fill (share of cells with a tree) for each chance of keeping a candidate, measured at 5 m spacing with no filters
    // over 41,943 cells. Spacing rejects more as the grid fills, so the curve bends; KeepChance undoes the bend so that
    // density is proportional to the number of trees.
    private static readonly float[] s_Chance = { 0f, 0.05f, 0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f, 0.8f, 0.9f, 1f };
    private static readonly float[] s_Fill = { 0f, 0.0491f, 0.0923f, 0.1649f, 0.2254f, 0.2774f, 0.3203f, 0.3582f, 0.3901f, 0.4197f, 0.4436f, 0.4662f };

    /// <summary>The chance of keeping a candidate that gives density x the full fill: 0.5 gives half the trees of 1.</summary>
    public static float KeepChance(float density)
    {
        float target = Mathf.Clamp01(density) * s_Fill[s_Fill.Length - 1];
        for (int i = 1; i < s_Fill.Length; i++)
            if (target <= s_Fill[i])
                return Mathf.Lerp(s_Chance[i - 1], s_Chance[i], Mathf.InverseLerp(s_Fill[i - 1], s_Fill[i], target));
        return 1f;
    }

    /// <summary>About how many trees per hectare a scatter places where its filters let everything through.</summary>
    public static float PerHectare(float density, float spacing)
    {
        float cell = Mathf.Max(spacing, 0.5f);
        return Mathf.Clamp(density, 0f, TreeScatter.MaxDensity) * PackingAtFull * 10000f / (cell * cell);
    }

    /// <summary>Scatters saved when density was trees per hectare: turn that into the same share of the spacing's fill.</summary>
    public static void MigrateDensity(TreeScatter s)
    {
        if (s.density <= TreeScatter.MaxDensity) return;
        float full = PerHectare(1f, s.spacing);
        s.density = Mathf.Clamp01(s.density / full);
        EditorUtility.SetDirty(s);
    }

    /// <summary>The stack's tree draw distance onto a terrain.</summary>
    public static void ApplyTreeDistance(TerrainStack stack, Terrain terrain)
    {
        if (Mathf.Approximately(terrain.treeDistance, stack.treeDistance)) return;
        Undo.RecordObject(terrain, "Tree Distance");
        terrain.treeDistance = stack.treeDistance;
        EditorUtility.SetDirty(terrain);
    }

    private static void Write(Terrain terrain, TreePrototype[] prototypes, List<TreeInstance> instances)
    {
        TerrainData d = terrain.terrainData;
        TreePrototype[] current = d.treePrototypes;
        bool same = current.Length == prototypes.Length;
        for (int i = 0; same && i < current.Length; i++) same = current[i].prefab == prototypes[i].prefab;
        if (!same)
        {
            d.SetTreeInstances(Array.Empty<TreeInstance>(), false); // before the prototypes change, so no tree points past the list
            d.treePrototypes = prototypes;
        }
        d.RefreshPrototypes(); // also picks up changes inside the prefabs, such as a newly baked billboard LOD
        if (instances.Count == 0 && d.treeInstanceCount == 0) return;
        d.SetTreeInstances(instances.ToArray(), true);
        terrain.Flush();
        EditorUtility.SetDirty(d);
    }

    private static Terrain TerrainAt(List<Terrain> terrains, Vector2 p)
    {
        foreach (Terrain t in terrains)
        {
            Vector3 o = t.transform.position, s = t.terrainData.size;
            if (p.x >= o.x && p.x <= o.x + s.x && p.y >= o.z && p.y <= o.z + s.z) return t;
        }
        return null;
    }

    /// <summary>
    /// A spot's own random numbers in 0..1, the same every time for the same seed (SplitMix32 steps from the spot's hash).
    /// A struct, so drawing them allocates nothing.
    /// </summary>
    private struct SpotRandom
    {
        private uint m_State;

        public SpotRandom(int seed) { m_State = unchecked((uint)seed); }

        public float Next()
        {
            unchecked
            {
                m_State += 0x9E3779B9u;
                uint z = m_State;
                z = (z ^ (z >> 16)) * 0x85EBCA6Bu;
                z = (z ^ (z >> 13)) * 0xC2B2AE35u;
                z ^= z >> 16;
                return (z >> 8) * (1f / 16777216f); // 24 bits: 0 <= x < 1
            }
        }
    }

    private static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;

    private static int Hash(int seed, int x, int z)
    {
        unchecked
        {
            int h = seed * 73856093 ^ x * 19349663 ^ z * 83492791;
            h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
            return h;
        }
    }

    // ---- the texture stamps' maths (TextureStampComposite.shader), on the CPU

    /// <summary>1 between lo and hi, fading to 0 over 'fade' outside them.</summary>
    private static float Band(float v, float lo, float hi, float fade)
    {
        fade = Mathf.Max(fade, 0.0001f);
        float a = Mathf.Clamp01((v - lo) / fade + 1f), b = Mathf.Clamp01((hi - v) / fade + 1f);
        a = a * a * (3f - 2f * a);
        b = b * b * (3f - 2f * b);
        return a * b;
    }

    private static float Frac(float x) => x - Mathf.Floor(x);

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
