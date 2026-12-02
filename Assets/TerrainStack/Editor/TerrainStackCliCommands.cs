using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Unity.Pipeline.Commands;
using UnityEditor;
using UnityEngine;

/// <summary>
/// <c>unity command terrain ...</c>: the Terrain Stack from the command line, for agents and scripts. Everything the
/// window does goes through the same calls, so a terrain built here can be picked up in the window and the other way
/// round.
///
/// Start with <c>terrain describe</c>: it returns the whole stack as JSON, with an id for every stamp. The editing
/// commands take that id (or the stamp's index, or its name when only one stamp has it). To see the result, use
/// <c>terrain sample</c> for heights at points or <c>terrain preview</c> for a top-down picture.
/// </summary>
public static class TerrainStackCliCommands
{
    private const string G = "terrain";
    private const string NoStack = "error: no Terrain Stack in the scene; run terrain setup first";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ------------------------------------------------------------------ scene and stack

    [CliCommand(G, "open_scene", "Open (or create) the empty Terrain Stack sandbox scene.")]
    public static string OpenScene() => TerrainStackSetup.OpenSandboxScene();

    [CliCommand(G, "open_window", "Open the Terrain Stack window.")]
    public static string OpenWindow()
    {
        TerrainStackWindow.Open();
        return "opened";
    }

    [CliCommand(G, "setup", "Create a flat terrain and the Terrain Stack that drives it, in the active scene. The bare ground sits at world height 0.")]
    public static string Setup(
        [CliArg("size", "Terrain width and depth in metres")] float size = 1024f,
        [CliArg("height", "Terrain height range in metres")] float height = 600f,
        [CliArg("depth", "How far the terrain reaches below the ground, for carving down")] float depth = 100f,
        [CliArg("resolution", "Heightmap resolution: 513, 1025, 2049 ...")] int resolution = 1025)
    {
        TerrainStack stack = TerrainStackSetup.CreateTerrainAndStack(size, height, depth, resolution);
        return "created '" + stack.name + "' driving " + stack.terrains.Count + " terrain(s)";
    }

    [CliCommand(G, "set_stack", "Change the stack's own settings. Leave an argument out to keep its value.")]
    public static string SetStack(
        [CliArg("ground", "World height of the bare ground before any stamp")] string ground = "",
        [CliArg("auto_update", "true | false: rebuild as soon as a stamp changes")] string autoUpdate = "",
        [CliArg("base_layer", "Terrain layer on the bare ground under every texture stamp (see terrain layers), or 'none'")] string baseLayer = "",
        [CliArg("tree_distance", "How far away trees are drawn at all, in metres (Quest: a few hundred)")] string treeDistance = "",
        [CliArg("detail_distance", "How far away grass and other details are drawn, in metres (Quest: 30-60); the grass dissolves over the last 30%")] string detailDistance = "",
        [CliArg("detail_resolution", "Detail map texels across each terrain, a multiple of 32 (1024 on a 1024 m terrain = 1 m); rewrites every detail layer")] string detailResolution = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        TerrainLayer layer = null;
        if (baseLayer != "" && !IsNone(baseLayer) && !FindLayer(baseLayer, out layer)) return "error: no terrain layer named '" + baseLayer + "'; run terrain layers";
        Undo.RecordObject(stack, "Set Terrain Stack");
        if (baseLayer != "") stack.baseLayer = layer;
        if (ground != "") stack.groundLevel = float.Parse(ground, Inv);
        if (autoUpdate != "") stack.autoUpdate = bool.Parse(autoUpdate);
        if (treeDistance != "")
        {
            stack.treeDistance = Mathf.Max(10f, float.Parse(treeDistance, Inv));
            foreach (Terrain t in stack.terrains) if (t != null) TerrainStackScatterer.ApplyTreeDistance(stack, t);
        }
        if (detailDistance != "") stack.detailDistance = Mathf.Max(5f, float.Parse(detailDistance, Inv));
        if (detailResolution != "") stack.detailResolution = Mathf.Clamp(Mathf.RoundToInt(float.Parse(detailResolution, Inv) / 32f) * 32, 32, 4096);
        EditorUtility.SetDirty(stack);
        TerrainStackCompositor.Rebuild(stack);
        if (detailDistance != "" || detailResolution != "") TerrainStackScatterer.Run(stack);
        return "ground " + F(stack.groundLevel) + ", auto update " + (stack.autoUpdate ? "on" : "off") + ", base layer " + (stack.baseLayer != null ? stack.baseLayer.name : "none") + ", trees drawn to " + F(stack.treeDistance) + " m, details to " + F(stack.detailDistance) + " m at " + stack.detailResolution + " texels";
    }

    [CliCommand(G, "library", "List the heightmaps that can be stamped.")]
    public static string Library() => string.Join("\n", TerrainStackSetup.Library().Select(t => t.name + "  " + t.width + "x" + t.height + "  " + t.format));

    [CliCommand(G, "layers", "List the terrain layers that can be used for texturing.")]
    public static string Layers() => string.Join("\n", TerrainStackSetup.LayerLibrary().Select(l =>
        l.name + "  tiles every " + F(l.tileSize.x) + " m  [" + (l.diffuseTexture != null ? l.diffuseTexture.name : "no texture") + "]  " + AssetDatabase.GetAssetPath(l)));

    // ------------------------------------------------------------------ reading

    /// <summary>Where an object sits in the Hierarchy, "Town/Town Pad".</summary>
    private static bool TryClearing(string text, out TreeClearing clearing) =>
        System.Enum.TryParse(text.Trim(), true, out clearing) && System.Enum.IsDefined(typeof(TreeClearing), clearing) && !int.TryParse(text.Trim(), out _);

    private static string HierarchyPath(Transform t)
    {
        string path = t.name;
        for (t = t.parent; t != null; t = t.parent) path = t.name + "/" + path;
        return path;
    }

    [CliCommand(G, "describe", "The whole stack as JSON: settings, terrains, and every stamp with its id, in the order they are applied. Stamps kept outside the stack (a pad under the town) are listed too, with outsideStack. Start here.")]
    public static string Describe()
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return "{\"stack\":null}";
        List<HeightStamp> stamps = TerrainStackSetup.EnsureIds(stack);

        var sb = new StringBuilder();
        sb.Append("{\"stack\":{\"name\":").Append(Q(stack.name));
        sb.Append(",\"groundLevel\":").Append(F(stack.groundLevel));
        sb.Append(",\"autoUpdate\":").Append(stack.autoUpdate ? "true" : "false");
        sb.Append(",\"baseLayer\":").Append(stack.baseLayer != null ? Q(stack.baseLayer.name) : "null");
        sb.Append("},\n\"units\":\"metres, world space; x east, z north, y up; rotation in degrees round y\"");
        sb.Append(",\n\"terrains\":[");
        bool first = true;
        foreach (Terrain terrain in stack.terrains)
        {
            if (terrain == null || terrain.terrainData == null) continue;
            Vector3 o = terrain.transform.position, s = terrain.terrainData.size;
            sb.Append(first ? "" : ",").Append("\n  {\"name\":").Append(Q(terrain.name));
            sb.Append(",\"min\":").Append(V(o)).Append(",\"max\":").Append(V(o + s));
            sb.Append(",\"heightmapResolution\":").Append(terrain.terrainData.heightmapResolution);
            sb.Append(",\"layers\":[").Append(string.Join(",", terrain.terrainData.terrainLayers.Select(l => l != null ? Q(l.name) : "null"))).Append("]}");
            first = false;
        }
        sb.Append("],\n\"stamps\":[");
        for (int i = 0; i < stamps.Count; i++)
        {
            HeightStamp s = stamps[i];
            sb.Append(i == 0 ? "" : ",").Append("\n  {\"index\":").Append(i);
            sb.Append(",\"id\":").Append(Q(s.id));
            sb.Append(",\"name\":").Append(Q(s.name));
            sb.Append(",\"enabled\":").Append(s.isActiveAndEnabled ? "true" : "false");
            sb.Append(",\"heightmap\":").Append(s.heightmap != null ? Q(s.heightmap.name) : "null");
            sb.Append(",\"mode\":").Append(Q(s.mode.ToString().ToLowerInvariant()));
            sb.Append(",\"position\":").Append(V(s.transform.position));
            sb.Append(",\"size\":[").Append(F(s.Size.x)).Append(',').Append(F(s.Size.y)).Append(']');
            sb.Append(",\"height\":").Append(F(s.Height));
            sb.Append(",\"rotation\":").Append(F(s.transform.eulerAngles.y));
            sb.Append(",\"opacity\":").Append(F(s.opacity));
            sb.Append(",\"invert\":").Append(s.invert ? "true" : "false");
            sb.Append(",\"falloff\":").Append(Q(s.falloff.ToString().ToLowerInvariant()));
            sb.Append(",\"falloffRange\":").Append(F(s.falloffRange));
            if (s.limitChange)
                sb.Append(",\"limit\":{\"maxLower\":").Append(F(s.maxLower)).Append(",\"maxRaise\":").Append(F(s.maxRaise))
                  .Append(",\"softness\":").Append(F(s.limitSoftness))
                  .Append(",\"from\":").Append(Q(s.limitFromGround ? "ground" : "previous")).Append('}');
            if (s.makeRoom) sb.Append(",\"makeRoom\":{\"threshold\":").Append(F(s.roomThreshold)).Append('}');
            if (s.keepSpacing) sb.Append(",\"keepSpacing\":{\"gap\":").Append(F(s.spacing)).Append(",\"fade\":").Append(F(s.spacingFade)).Append('}');
            if (s.clearTrees != TreeClearing.Off)
                sb.Append(",\"clearTrees\":{\"mode\":").Append(Q(s.clearTrees.ToString().ToLowerInvariant()))
                  .Append(",\"margin\":").Append(F(s.clearMargin)).Append(",\"falloff\":").Append(F(s.clearFalloff)).Append('}');
            if (s is SculptStamp sculpt)
            {
                Vector2 range = TerrainStackSculpt.Range(sculpt);
                sb.Append(",\"kind\":\"sculpt\",\"strength\":").Append(F(sculpt.Strength));
                sb.Append(",\"sculptedMetres\":[").Append(F(range.x)).Append(',').Append(F(range.y)).Append(']');
                sb.Append(",\"sculptTarget\":").Append(TerrainStackSculpt.Target(stack) == sculpt ? "true" : "false");
            }
            if (s is NoiseStamp ns) sb.Append(",\"kind\":\"noise\",\"shapeTerrain\":").Append(ns.shapeTerrain ? "true" : "false").Append(",\"noise\":").Append(NoiseJson(ns.noise));
            if (TerrainStack.IsOutside(s)) sb.Append(",\"outsideStack\":").Append(Q(HierarchyPath(s.transform)));
            sb.Append('}');
        }
        sb.Append("],\n\"noiseStamps\":\"noise stamps (kind noise) use a procedural noise as their heightmap, clamped 0..1: black at position y, white height metres above; change the noise with terrain set_noise, the rest with set_stamp\"");
        sb.Append(",\n\"sculpting\":\"sculpt layers (kind sculpt) keep hand sculpting: brush strokes on the terrain go into the sculptTarget layer; mode, heightmap and invert do not apply to them; height is the strength\"");
        sb.Append(",\n\"textureOrder\":\"after all the height stamps, in index order; a later stamp goes over an earlier one\"");
        sb.Append(",\n\"textures\":[");
        List<TextureStamp> textures = TerrainStackSetup.TextureStamps(stack);
        for (int i = 0; i < textures.Count; i++)
        {
            TextureStamp s = textures[i];
            Vector3 scale = s.transform.lossyScale;
            sb.Append(i == 0 ? "" : ",").Append("\n  {\"index\":").Append(i);
            sb.Append(",\"id\":").Append(Q(s.id));
            sb.Append(",\"name\":").Append(Q(s.name));
            sb.Append(",\"enabled\":").Append(s.isActiveAndEnabled ? "true" : "false");
            TextureGroup inGroup = TerrainStackSetup.GroupOf(s.gameObject);
            sb.Append(",\"group\":").Append(inGroup != null ? Q(inGroup.id) : "null");
            if (s.AreaGroup != null) sb.Append(",\"areaFromGroup\":true");
            sb.Append(",\"layer\":").Append(s.layer != null ? Q(s.layer.name) : "null");
            sb.Append(",\"weight\":").Append(F(s.weight));
            sb.Append(",\"area\":").Append(Q(s.area.ToString().ToLowerInvariant()));
            if (s.area != TextureStamp.Area.Everywhere)
            {
                sb.Append(",\"position\":[").Append(F(s.transform.position.x)).Append(',').Append(F(s.transform.position.z)).Append(']');
                sb.Append(",\"size\":[").Append(F(Mathf.Abs(scale.x))).Append(',').Append(F(Mathf.Abs(scale.z))).Append(']');
                sb.Append(",\"rotation\":").Append(F(s.transform.eulerAngles.y));
                sb.Append(",\"falloffRange\":").Append(F(s.falloffRange));
            }
            sb.Append(",\"height\":").Append(s.heightFilter ? "{\"from\":" + F(s.heightRange.x) + ",\"to\":" + F(s.heightRange.y) + ",\"fade\":" + F(s.heightSmoothing) + "}" : "null");
            sb.Append(",\"slope\":").Append(s.slopeFilter ? "{\"from\":" + F(s.slopeRange.x) + ",\"to\":" + F(s.slopeRange.y) + ",\"fade\":" + F(s.slopeSmoothing) + "}" : "null");
            sb.Append(",\"noise\":").Append(s.noise ? "{\"patch\":" + F(s.noiseScale) + ",\"amount\":" + F(s.noiseAmount) + "}" : "null").Append('}');
        }
        sb.Append("],\n\"groupNote\":\"a group holds texture stamps (their 'group' field); with setsArea its area replaces theirs (areaFromGroup), and its weight scales theirs\"");
        sb.Append(",\n\"groups\":[");
        List<TextureGroup> groups = TerrainStackSetup.TextureGroups(stack);
        for (int i = 0; i < groups.Count; i++)
        {
            TextureGroup g = groups[i];
            Vector3 scale = g.transform.lossyScale;
            TextureGroup outer = g.transform.parent != null ? TerrainStackSetup.GroupOf(g.transform.parent.gameObject) : null;
            sb.Append(i == 0 ? "" : ",").Append("\n  {\"index\":").Append(i);
            sb.Append(",\"id\":").Append(Q(g.id));
            sb.Append(",\"name\":").Append(Q(g.name));
            sb.Append(",\"enabled\":").Append(g.isActiveAndEnabled ? "true" : "false");
            sb.Append(",\"group\":").Append(outer != null ? Q(outer.id) : "null");
            sb.Append(",\"weight\":").Append(F(g.weight));
            sb.Append(",\"setsArea\":").Append(g.overrideArea ? "true" : "false");
            sb.Append(",\"area\":").Append(Q(g.area.ToString().ToLowerInvariant()));
            if (g.area != TextureStamp.Area.Everywhere)
            {
                sb.Append(",\"position\":[").Append(F(g.transform.position.x)).Append(',').Append(F(g.transform.position.z)).Append(']');
                sb.Append(",\"size\":[").Append(F(Mathf.Abs(scale.x))).Append(',').Append(F(Mathf.Abs(scale.z))).Append(']');
                sb.Append(",\"rotation\":").Append(F(g.transform.eulerAngles.y));
                sb.Append(",\"falloffRange\":").Append(F(g.falloffRange));
            }
            sb.Append(",\"preset\":").Append(PrefabUtility.IsOutermostPrefabInstanceRoot(g.gameObject) ? Q(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(g.gameObject)) : "null");
            sb.Append(",\"items\":[").Append(string.Join(",", TerrainStackSetup.TextureItems(g.transform).Select(x => Q(x.id)))).Append("]}");
        }
        sb.Append("],\n\"scatterNote\":\"scatters place terrain trees after all height and texture stamps, in index order\"");
        sb.Append(",\n\"scatters\":[");
        List<TreeScatter> scatters = TerrainStackSetup.Scatters(stack);
        for (int i = 0; i < scatters.Count; i++)
        {
            TreeScatter sc = scatters[i];
            Vector3 scale = sc.transform.lossyScale;
            int placed = sc.placed;
            sb.Append(i == 0 ? "" : ",").Append("\n  {\"index\":").Append(i);
            sb.Append(",\"id\":").Append(Q(sc.id));
            sb.Append(",\"name\":").Append(Q(sc.name));
            sb.Append(",\"enabled\":").Append(sc.isActiveAndEnabled ? "true" : "false");
            sb.Append(",\"placed\":").Append(placed);
            sb.Append(",\"prefabs\":[").Append(string.Join(",", sc.items.Select(it => "{\"prefab\":" + (it.prefab != null ? Q(it.prefab.name) : "null") + ",\"weight\":" + F(it.weight) + ",\"scale\":[" + F(it.scale.x) + "," + F(it.scale.y) + "]}"))).Append(']');
            sb.Append(",\"density\":").Append(F(sc.density));
            sb.Append(",\"perHectare\":").Append(F(Mathf.Round(TerrainStackScatterer.PerHectare(sc.density, sc.spacing))));
            sb.Append(",\"spacing\":").Append(F(sc.spacing));
            sb.Append(",\"seed\":").Append(sc.seed);
            sb.Append(",\"area\":").Append(Q(sc.UsesSpline ? "shape" : sc.area.ToString().ToLowerInvariant()));
            if (sc.spline != null)
            {
                TerrainSpline sp = sc.spline;
                sb.Append(",\"shape\":{\"on\":").Append(sc.UsesSpline ? "true" : "false");
                sb.Append(",\"kind\":").Append(Q(sp.closed ? "area" : "line"));
                sb.Append(",\"points\":[").Append(string.Join(",", Enumerable.Range(0, sp.points.Count).Select(k => "[" + F(sp.WorldPoint(k).x) + "," + F(sp.WorldPoint(k).z) + "]"))).Append(']');
                if (!sp.closed) sb.Append(",\"width\":").Append(F(sp.width));
                sb.Append(",\"edgeFade\":").Append(F(sp.edgeFade)).Append(",\"tension\":").Append(F(sp.tension)).Append('}');
            }
            sb.Append(",\"clearTrees\":").Append(Q(sc.clearTrees.ToString().ToLowerInvariant()));
            if (sc.area != TextureStamp.Area.Everywhere && !sc.UsesSpline)
            {
                sb.Append(",\"position\":[").Append(F(sc.transform.position.x)).Append(',').Append(F(sc.transform.position.z)).Append(']');
                sb.Append(",\"size\":[").Append(F(Mathf.Abs(scale.x))).Append(',').Append(F(Mathf.Abs(scale.z))).Append(']');
                sb.Append(",\"falloffRange\":").Append(F(sc.falloffRange));
            }
            sb.Append(",\"height\":").Append(sc.heightFilter ? "{\"from\":" + F(sc.heightRange.x) + ",\"to\":" + F(sc.heightRange.y) + ",\"fade\":" + F(sc.heightSmoothing) + "}" : "null");
            sb.Append(",\"slope\":").Append(sc.slopeFilter ? "{\"from\":" + F(sc.slopeRange.x) + ",\"to\":" + F(sc.slopeRange.y) + ",\"fade\":" + F(sc.slopeSmoothing) + "}" : "null");
            sb.Append(",\"noise\":").Append(sc.noise ? "{\"patch\":" + F(sc.noiseScale) + ",\"amount\":" + F(sc.noiseAmount) + "}" : "null");
            sb.Append(",\"ground\":").Append(sc.textureFilter == TreeScatter.TextureMode.Off ? "null" :
                "{\"mode\":" + Q(sc.textureFilter == TreeScatter.TextureMode.OnlyOn ? "only" : "not") + ",\"layers\":[" + string.Join(",", sc.layers.Where(l => l != null).Select(l => Q(l.name))) + "],\"cover\":" + F(sc.layerThreshold) + "}");
            sb.Append(",\"avoidWater\":").Append(sc.avoidWater ? "true" : "false").Append('}');
        }
        sb.Append("],\n\"detailNote\":\"detail scatters (grass, small plants) write the terrain's detail layers after the trees and stay off pads that clear trees, paths and bridges; drawn up to detailDistance m; placed is about how many instances the whole terrain has, perM2 the instances per square metre where coverage is full, inViewWhereFull how many a player sees at once standing in full coverage\"");
        sb.Append(",\n\"detailDistance\":").Append(F(stack.detailDistance)).Append(",\"detailResolution\":").Append(stack.detailResolution);
        sb.Append(",\n\"details\":[");
        List<DetailScatter> details = TerrainStackSetup.DetailScatters(stack);
        for (int i = 0; i < details.Count; i++)
            sb.Append(i == 0 ? "" : ",").Append("\n  ").Append(DetailJson(details[i], i));
        sb.Append("],\n\"pathNote\":\"paths go on after everything else: their height after all height stamps, their paint after all texture stamps, their clearing after all scatters\"");
        sb.Append(",\n\"paths\":[");
        List<PathStamp> pathList = TerrainStackSetup.Paths(stack);
        for (int i = 0; i < pathList.Count; i++)
        {
            PathStamp ps = pathList[i];
            TerrainSpline line = ps.Spline;
            sb.Append(i == 0 ? "" : ",").Append("\n  {\"index\":").Append(i);
            sb.Append(",\"id\":").Append(Q(ps.id)).Append(",\"name\":").Append(Q(ps.name));
            sb.Append(",\"enabled\":").Append(ps.isActiveAndEnabled ? "true" : "false");
            sb.Append(",\"points\":[").Append(string.Join(",", Enumerable.Range(0, line.points.Count).Select(k => "[" + F(line.WorldPoint(k).x) + "," + F(line.WorldPoint(k).z) + "," + F(line.WorldPoint(k).y) + "]"))).Append(']');
            sb.Append(",\"tension\":").Append(F(line.tension)).Append(",\"width\":").Append(F(ps.width));
            sb.Append(",\"height\":").Append(ps.shapeHeight ? "{\"offset\":" + F(ps.heightOffset) + ",\"falloff\":" + F(ps.heightFalloff) + "}" : "null");
            sb.Append(",\"layer\":").Append(ps.layer != null ? Q(ps.layer.name) : "null").Append(",\"textureFalloff\":").Append(F(ps.textureFalloff));
            sb.Append(",\"embankment\":").Append(ps.embankmentLayer != null ? "{\"layer\":" + Q(ps.embankmentLayer.name) + ",\"width\":" + F(ps.embankmentWidth) + "}" : "null");
            sb.Append(",\"noise\":").Append(F(ps.noise));
            sb.Append(",\"clearTrees\":").Append(ps.clearTrees ? "{\"margin\":" + F(ps.clearMargin) + ",\"falloff\":" + F(ps.clearFalloff) + "}" : "null").Append('}');
        }
        sb.Append("]}");
        return sb.ToString();
    }

    [CliCommand(G, "list", "The stack's stamps as one readable line each, in the order they are applied. For JSON use terrain describe.")]
    public static string List()
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return "no Terrain Stack in the scene";
        List<HeightStamp> stamps = TerrainStackSetup.EnsureIds(stack);
        var sb = new StringBuilder();
        sb.AppendLine(stack.name + ": ground level " + F(stack.groundLevel) + ", " + stack.terrains.Count(t => t != null) + " terrain(s), auto update " + (stack.autoUpdate ? "on" : "off"));
        for (int i = 0; i < stamps.Count; i++)
        {
            HeightStamp s = stamps[i];
            Vector3 p = s.transform.position;
            sb.AppendLine(i + "  " + s.id + "  " + s.name + (s.isActiveAndEnabled ? "" : " (off)") + "  " + s.mode + "  at " + F(p.x) + "," + F(p.y) + "," + F(p.z) +
                          "  size " + F(s.Size.x) + "x" + F(s.Size.y) + "  height " + F(s.Height) + "  falloff " + s.falloff + " " + F(s.falloffRange) +
                          "  opacity " + F(s.opacity) + (s.invert ? "  inverted" : "") +
                          (s.clearTrees != TreeClearing.Off ? "  clears trees " + s.clearTrees.ToString().ToLowerInvariant() : "") +
                          "  [" + StampSource(s) + "]");
        }
        List<TextureStamp> textures = TerrainStackSetup.TextureStamps(stack);
        if (textures.Count > 0 || stack.baseLayer != null)
            sb.AppendLine("textures (base layer " + (stack.baseLayer != null ? stack.baseLayer.name : "none") + "):");
        for (int i = 0; i < textures.Count; i++)
        {
            TextureGroup inGroup = TerrainStackSetup.GroupOf(textures[i].gameObject);
            sb.AppendLine(i + "  " + Line(textures[i]) + (inGroup != null ? "  in group " + inGroup.id + " " + inGroup.name : ""));
        }
        foreach (TextureGroup g in TerrainStackSetup.TextureGroups(stack)) sb.AppendLine("group " + GroupLines(g).Split('\n')[0]);
        List<TreeScatter> scatterList = TerrainStackSetup.Scatters(stack);
        if (scatterList.Count > 0) sb.AppendLine("scatters:");
        for (int i = 0; i < scatterList.Count; i++) sb.AppendLine(i + "  " + ScatterLine(scatterList[i]));
        List<PathStamp> pathLines = TerrainStackSetup.Paths(stack);
        if (pathLines.Count > 0) sb.AppendLine("paths:");
        for (int i = 0; i < pathLines.Count; i++) sb.AppendLine(i + "  " + PathLine(pathLines[i]));
        return sb.ToString().TrimEnd();
    }

    [CliCommand(G, "sample", "World height of the terrain at one or more points, and the terrain layers there with their weights.")]
    public static string Sample([CliArg("points", "x,z;x,z;...", Required = true)] string points = "")
    {
        var sb = new StringBuilder();
        foreach (string point in points.Split(';'))
        {
            string[] p = point.Split(',');
            var at = new Vector3(float.Parse(p[0], Inv), 0f, float.Parse(p[1], Inv));
            Terrain terrain = Terrain.activeTerrains.FirstOrDefault(t =>
            {
                Vector3 o = t.transform.position, s = t.terrainData.size;
                return at.x >= o.x && at.x <= o.x + s.x && at.z >= o.z && at.z <= o.z + s.z;
            });
            if (terrain == null) { sb.AppendLine(point + " -> off the terrain"); continue; }
            TerrainData data = terrain.terrainData;
            string line = point + " -> " + (terrain.SampleHeight(at) + terrain.transform.position.y).ToString("0.00", Inv);
            if (data.alphamapLayers > 0)
            {
                Vector3 o = terrain.transform.position;
                int res = data.alphamapResolution;
                int ax = Mathf.Clamp(Mathf.RoundToInt((at.x - o.x) / data.size.x * (res - 1)), 0, res - 1);
                int az = Mathf.Clamp(Mathf.RoundToInt((at.z - o.z) / data.size.z * (res - 1)), 0, res - 1);
                float[,,] weights = data.GetAlphamaps(ax, az, 1, 1);
                TerrainLayer[] layers = data.terrainLayers;
                var parts = new List<string>();
                for (int l = 0; l < layers.Length; l++)
                    if (weights[0, 0, l] > 0.005f) parts.Add((layers[l] != null ? layers[l].name : "layer " + l) + " " + weights[0, 0, l].ToString("0.00", Inv));
                line += "  " + string.Join(", ", parts);
            }
            sb.AppendLine(line);
        }
        return sb.ToString().TrimEnd();
    }

    [CliCommand(G, "preview",
        "Write a top-down picture of the terrain as a PNG: height as colour (teal low, pale high) with hill shading, north up, " +
        "each enabled stamp's footprint outlined. Returns the path, the world area the picture covers and the height range.")]
    public static string Preview(
        [CliArg("path", "Where to write the PNG, relative to the project")] string path = "Screenshots/terrain-preview.png",
        [CliArg("size", "Picture width and height in pixels")] int size = 512,
        [CliArg("outlines", "Draw the stamp footprints")] bool outlines = true,
        [CliArg("view", "height: height as colour. texture: each terrain layer in its texture's average colour")] string view = "height")
    {
        bool textured = view.Equals("texture", System.StringComparison.OrdinalIgnoreCase);
        if (!textured && !view.Equals("height", System.StringComparison.OrdinalIgnoreCase)) return "error: unknown view '" + view + "'; use height or texture";
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        Terrain terrain = stack.terrains.FirstOrDefault(t => t != null && t.terrainData != null);
        if (terrain == null) return "error: the stack has no terrain";
        TerrainStackCompositor.Rebuild(stack); // so the heights read below are current

        size = Mathf.Clamp(size, 64, 2048);
        TerrainData data = terrain.terrainData;
        Vector3 origin = terrain.transform.position, extent = data.size;
        float[,] h = data.GetInterpolatedHeights(0f, 0f, size, size, 1f / (size - 1), 1f / (size - 1)); // [z, x], metres above the terrain's base
        float min = float.MaxValue, max = float.MinValue;
        foreach (float v in h) { min = Mathf.Min(min, v); max = Mathf.Max(max, v); }
        float range = Mathf.Max(max - min, 0.001f);
        float metresPerPixel = extent.x / (size - 1);

        float[,,] splat = null;
        Color[] layerColours = null;
        int splatRes = data.alphamapResolution;
        if (textured)
        {
            if (data.alphamapLayers == 0) return "error: the terrain has no layers yet; add a texture stamp or a base layer";
            splat = data.GetAlphamaps(0, 0, splatRes, splatRes); // [z, x, layer]
            layerColours = data.terrainLayers.Select(l => AverageColour(l != null ? l.diffuseTexture : null)).ToArray();
        }

        var pixels = new Color32[size * size];
        Color low = new Color(0.05f, 0.10f, 0.16f), mid = new Color(0.10f, 0.68f, 0.62f), high = new Color(0.88f, 0.98f, 0.92f);
        for (int z = 0; z < size; z++)
        for (int x = 0; x < size; x++)
        {
            float t = (h[z, x] - min) / range;
            Color c = t < 0.5f ? Color.Lerp(low, mid, t * 2f) : Color.Lerp(mid, high, t * 2f - 1f);
            if (textured)
            {
                int sx = Mathf.RoundToInt(x / (float)(size - 1) * (splatRes - 1)), sz = Mathf.RoundToInt(z / (float)(size - 1) * (splatRes - 1));
                c = Color.black;
                for (int l = 0; l < layerColours.Length; l++) c += layerColours[l] * splat[sz, sx, l];
            }
            float dx = h[z, Mathf.Min(x + 1, size - 1)] - h[z, Mathf.Max(x - 1, 0)];
            float dz = h[Mathf.Min(z + 1, size - 1), x] - h[Mathf.Max(z - 1, 0), x];
            float shade = Mathf.Clamp(0.85f + (dz - dx) / (metresPerPixel * 4f), 0.35f, 1.25f); // lit from the north-west
            pixels[z * size + x] = new Color(c.r * shade, c.g * shade, c.b * shade, 1f);
        }

        if (outlines)
        {
            var stamps = new List<HeightStamp>();
            if (!textured) stack.GetStamps(stamps);
            var corners = new[] { new Vector3(-0.5f, 0f, -0.5f), new Vector3(0.5f, 0f, -0.5f), new Vector3(0.5f, 0f, 0.5f), new Vector3(-0.5f, 0f, 0.5f) };
            foreach (HeightStamp stamp in stamps)
            {
                Matrix4x4 m = stamp.Placement;
                for (int i = 0; i < 4; i++)
                {
                    Vector3 a = m.MultiplyPoint3x4(corners[i]), b = m.MultiplyPoint3x4(corners[(i + 1) % 4]);
                    DrawLine(pixels, size, (a.x - origin.x) / metresPerPixel, (a.z - origin.z) / metresPerPixel,
                        (b.x - origin.x) / metresPerPixel, (b.z - origin.z) / metresPerPixel, new Color32(255, 170, 60, 255));
                }
            }
            var textureStamps = new List<TextureStamp>();
            if (textured) stack.GetTextureStamps(textureStamps);
            foreach (TextureStamp stamp in textureStamps)
            {
                if (stamp.area == TextureStamp.Area.Everywhere) continue;
                Matrix4x4 m = stamp.Footprint;
                for (int i = 0; i < 4; i++)
                {
                    Vector3 a = m.MultiplyPoint3x4(corners[i]), b = m.MultiplyPoint3x4(corners[(i + 1) % 4]);
                    DrawLine(pixels, size, (a.x - origin.x) / metresPerPixel, (a.z - origin.z) / metresPerPixel,
                        (b.x - origin.x) / metresPerPixel, (b.z - origin.z) / metresPerPixel, new Color32(255, 170, 60, 255));
                }
            }
        }

        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        texture.SetPixels32(pixels);
        texture.Apply();
        string directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllBytes(path, texture.EncodeToPNG());
        Object.DestroyImmediate(texture);

        return path + "  " + size + "x" + size + " px, north up" +
               "\ncovers x " + F(origin.x) + " to " + F(origin.x + extent.x) + " (left to right), z " + F(origin.z) + " to " + F(origin.z + extent.z) + " (bottom to top)" +
               (textured
                   ? "\nlayers: " + string.Join(", ", data.terrainLayers.Select((l, i) => (l != null ? l.name : "layer " + i) + " #" + ColorUtility.ToHtmlStringRGB(layerColours[i])))
                   : "\nheights " + F(min + origin.y) + " (darkest) to " + F(max + origin.y) + " (palest) metres; ground level " + F(stack.groundLevel));
    }

    /// <summary>A texture's overall colour, read through the GPU because project textures are not readable.</summary>
    private static Color AverageColour(Texture2D texture)
    {
        if (texture == null) return Color.grey;
        const int n = 16;
        RenderTexture rt = RenderTexture.GetTemporary(n, n, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        RenderTexture active = RenderTexture.active;
        Graphics.Blit(texture, rt);
        RenderTexture.active = rt;
        var read = new Texture2D(n, n, TextureFormat.RGBA32, false);
        read.ReadPixels(new Rect(0, 0, n, n), 0, 0);
        RenderTexture.active = active;
        RenderTexture.ReleaseTemporary(rt);
        Color sum = Color.clear;
        foreach (Color32 c in read.GetPixels32()) sum += (Color)c;
        Object.DestroyImmediate(read);
        sum /= n * n;
        sum.a = 1f;
        return sum;
    }

    private static void DrawLine(Color32[] pixels, int size, float x0, float y0, float x1, float y1, Color32 colour)
    {
        int steps = Mathf.CeilToInt(Mathf.Max(Mathf.Abs(x1 - x0), Mathf.Abs(y1 - y0))) + 1;
        for (int i = 0; i <= steps; i++)
        {
            int x = Mathf.RoundToInt(Mathf.Lerp(x0, x1, i / (float)steps)), y = Mathf.RoundToInt(Mathf.Lerp(y0, y1, i / (float)steps));
            if (x >= 0 && x < size && y >= 0 && y < size) pixels[y * size + x] = colour;
        }
    }

    // ------------------------------------------------------------------ stamps

    [CliCommand(G, "add_stamp", "Add a height stamp at the bottom of the stack (applied last). Returns its id and name.")]
    public static string AddStamp(
        [CliArg("heightmap", "Library heightmap name (see terrain library), or empty for a flat pad")] string heightmap = "",
        [CliArg("position", "World x,z of the centre; or x,y,z to set the height its black sits at (a flat pad: its top)")] string position = "",
        [CliArg("size", "Footprint in metres")] float size = 300f,
        [CliArg("height", "Metres from black to white")] float height = 120f,
        [CliArg("rotation", "Degrees round the vertical")] float rotation = 0f,
        [CliArg("mode", "override | add | subtract | max | min | multiply")] string mode = "max",
        [CliArg("falloff", "none | box | radial")] string falloff = "radial",
        [CliArg("falloff_range", "0 hard edge .. 1 fades to the centre")] float falloffRange = 0.35f,
        [CliArg("opacity", "0..1")] float opacity = 1f,
        [CliArg("invert", "Swap black and white")] bool invert = false,
        [CliArg("name", "Name for the stamp; default is the heightmap's")] string name = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        Texture2D tex = null;
        if (heightmap != "" && !FindHeightmap(heightmap, out tex)) return "error: no heightmap named '" + heightmap + "' in the library";
        Vector3 at = TerrainStackSetup.DefaultStampPosition(stack);
        if (position != "") at = ParsePosition(position, stack.groundLevel);
        if (!System.Enum.TryParse(mode, true, out HeightStamp.BlendMode blend)) return "error: unknown mode '" + mode + "'";
        if (!System.Enum.TryParse(falloff, true, out HeightStamp.FalloffShape shape)) return "error: unknown falloff '" + falloff + "'";

        HeightStamp stamp = TerrainStackSetup.AddStamp(stack, tex, at, size, height, blend);
        stamp.transform.rotation = Quaternion.Euler(0f, rotation, 0f);
        stamp.falloff = shape;
        stamp.falloffRange = Mathf.Clamp01(falloffRange);
        stamp.opacity = Mathf.Clamp01(opacity);
        stamp.invert = invert;
        if (name != "") stamp.name = name;
        TerrainStackCompositor.Rebuild(stack);
        return stamp.id + "  " + stamp.name;
    }

    [CliCommand(G, "set_stamp", "Change an existing stamp. Leave an argument out to keep its value. Returns the stamp's new state.")]
    public static string SetStamp(
        [CliArg("stamp", "The stamp's id (from terrain describe), its index, or its name if only one stamp has it", Required = true)] string stamp = "",
        [CliArg("name", "New name")] string name = "",
        [CliArg("heightmap", "Library heightmap name, or 'none' for a flat pad")] string heightmap = "",
        [CliArg("position", "World x,z of the centre (keeps its y); or x,y,z")] string position = "",
        [CliArg("size", "Footprint in metres: one number, or x,z for a rectangle")] string size = "",
        [CliArg("height", "Metres from black to white")] string height = "",
        [CliArg("rotation", "Degrees round the vertical")] string rotation = "",
        [CliArg("mode", "override | add | subtract | max | min | multiply")] string mode = "",
        [CliArg("falloff", "none | box | radial")] string falloff = "",
        [CliArg("falloff_range", "0 hard edge .. 1 fades to the centre")] string falloffRange = "",
        [CliArg("opacity", "0..1")] string opacity = "",
        [CliArg("invert", "true | false")] string invert = "",
        [CliArg("enabled", "true | false: switch the stamp on or off without deleting it")] string enabled = "",
        [CliArg("limit", "true | false: cap how far the stamp moves the ground from what the stamps above made (flat past the cap, following the ground)")] string limit = "",
        [CliArg("max_lower", "With limit: most it may lower the ground, metres")] string maxLower = "",
        [CliArg("max_raise", "With limit: most it may raise the ground, metres")] string maxRaise = "",
        [CliArg("limit_softness", "With limit: metres over which it eases into the cap (0 = hard)")] string limitSoftness = "",
        [CliArg("limit_from", "With limit: previous (the cap is measured from what the stamps above made) | ground (from the stack's ground level: overlapping digs don't add up)")] string limitFrom = "",
        [CliArg("clear_trees", "off | earlier | later | all: take the scatters' trees off its footprint (a town pad: all). earlier = trees of scatters before it, later = keep scatters after it out")] string clearTrees = "",
        [CliArg("clear_margin", "With clear_trees: metres past the footprint's edge cleared too (negative: inside it)")] string clearMargin = "",
        [CliArg("clear_falloff", "With clear_trees: metres over which trees come back beyond that")] string clearFalloff = "",
        [CliArg("make_room", "true | false: mark the ground this stamp moves so later stamps with keep_spacing stay away from it")] string makeRoom = "",
        [CliArg("room_threshold", "With make_room: metres the ground must move to count as taken")] string roomThreshold = "",
        [CliArg("keep_spacing", "true | false: fade this stamp out near what the stamps above it with make_room made (order matters)")] string keepSpacing = "",
        [CliArg("spacing", "With keep_spacing: metres of clear ground left round them")] string spacing = "",
        [CliArg("spacing_fade", "With keep_spacing: metres over which this stamp comes back beyond the gap")] string spacingFade = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (!Resolve(stack, stamp, out HeightStamp s, out string error)) return error;

        // Check everything before changing anything, so a bad argument leaves the stamp as it was.
        Texture2D tex = null;
        if (heightmap != "" && !IsNone(heightmap) && !FindHeightmap(heightmap, out tex)) return "error: no heightmap named '" + heightmap + "' in the library";
        HeightStamp.BlendMode blend = s.mode;
        if (mode != "" && !System.Enum.TryParse(mode, true, out blend)) return "error: unknown mode '" + mode + "'";
        HeightStamp.FalloffShape shape = s.falloff;
        if (falloff != "" && !System.Enum.TryParse(falloff, true, out shape)) return "error: unknown falloff '" + falloff + "'";
        TreeClearing clearing = s.clearTrees;
        if (clearTrees != "" && !TryClearing(clearTrees, out clearing)) return "error: clear_trees wants off, earlier, later or all";
        if (limitFrom != "" && limitFrom != "ground" && limitFrom != "previous") return "error: limit_from wants previous or ground";

        Transform t = s.transform;
        Undo.RecordObjects(new Object[] { s, t, s.gameObject }, "Set Height Stamp");
        if (name != "") s.name = name;
        if (heightmap != "") s.heightmap = tex;
        s.mode = blend;
        s.falloff = shape;
        if (limit != "") s.limitChange = bool.Parse(limit);
        if (maxLower != "") s.maxLower = Mathf.Max(0f, float.Parse(maxLower, Inv));
        if (maxRaise != "") s.maxRaise = Mathf.Max(0f, float.Parse(maxRaise, Inv));
        if (limitSoftness != "") s.limitSoftness = Mathf.Max(0f, float.Parse(limitSoftness, Inv));
        if (limitFrom != "") s.limitFromGround = limitFrom == "ground";
        s.clearTrees = clearing;
        if (clearMargin != "") s.clearMargin = float.Parse(clearMargin, Inv);
        if (clearFalloff != "") s.clearFalloff = Mathf.Max(0f, float.Parse(clearFalloff, Inv));
        if (makeRoom != "") s.makeRoom = bool.Parse(makeRoom);
        if (roomThreshold != "") s.roomThreshold = Mathf.Max(0f, float.Parse(roomThreshold, Inv));
        if (keepSpacing != "") s.keepSpacing = bool.Parse(keepSpacing);
        if (spacing != "") s.spacing = Mathf.Max(0f, float.Parse(spacing, Inv));
        if (spacingFade != "") s.spacingFade = Mathf.Max(0f, float.Parse(spacingFade, Inv));
        if (position != "") t.position = ParsePosition(position, t.position.y);
        Vector3 scale = t.localScale;
        if (size != "")
        {
            float[] v = size.Split(',').Select(p => float.Parse(p, Inv)).ToArray();
            scale.x = v[0];
            scale.z = v.Length > 1 ? v[1] : v[0];
        }
        if (height != "") scale.y = float.Parse(height, Inv);
        t.localScale = scale;
        if (rotation != "") t.rotation = Quaternion.Euler(0f, float.Parse(rotation, Inv), 0f);
        if (falloffRange != "") s.falloffRange = Mathf.Clamp01(float.Parse(falloffRange, Inv));
        if (opacity != "") s.opacity = Mathf.Clamp01(float.Parse(opacity, Inv));
        if (invert != "") s.invert = bool.Parse(invert);
        if (enabled != "") s.gameObject.SetActive(bool.Parse(enabled));
        EditorUtility.SetDirty(s);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(s.gameObject.scene);
        TerrainStackCompositor.Rebuild(stack);

        Vector3 p = t.position;
        return s.id + "  " + s.name + (s.isActiveAndEnabled ? "" : " (off)") + "  " + s.mode + "  at " + F(p.x) + "," + F(p.y) + "," + F(p.z) +
               "  size " + F(s.Size.x) + "x" + F(s.Size.y) + "  height " + F(s.Height) + "  rotation " + F(t.eulerAngles.y) +
               "  falloff " + s.falloff + " " + F(s.falloffRange) + "  opacity " + F(s.opacity) + (s.invert ? "  inverted" : "") +
               (s.limitChange ? "  limit -" + F(s.maxLower) + "/+" + F(s.maxRaise) + " soft " + F(s.limitSoftness) + (s.limitFromGround ? " from ground" : "") : "") +
               (s.clearTrees != TreeClearing.Off ? "  clears trees " + s.clearTrees.ToString().ToLowerInvariant() + " +" + F(s.clearMargin) + " fade " + F(s.clearFalloff) : "") +
               (s.makeRoom ? "  makes room (>" + F(s.roomThreshold) + " m)" : "") +
               (s.keepSpacing ? "  keeps spacing " + F(s.spacing) + " m, fade " + F(s.spacingFade) + " m" : "") +
               "  [" + StampSource(s) + "]";
    }

    [CliCommand(G, "move_stamp",
        "Move a stamp (or a texture group) to another place in the stack. Stamps are applied in order, so a later stamp goes over an earlier one. " +
        "Texture stamps and groups are placed among the items of their group (or of the stack, outside any group); --group moves them into another one.")]
    public static string MoveStamp(
        [CliArg("stamp", "A height stamp, texture stamp, texture group, scatter, detail scatter or path: its id or unique name. A bare index means a height stamp", Required = true)] string stamp = "",
        [CliArg("to", "New index: for a height stamp among height stamps; for a texture stamp or group among the items where it goes. 0 is applied first, -1 last")] int to = -1,
        [CliArg("group", "Texture stamps and groups only: the group to move into (id, index among groups or unique name), or 'none' for the stack itself")] string group = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (!ResolveAny(stack, stamp, out TerrainStamp s, out string error)) return error;
        if (s is TextureStamp || s is TextureGroup)
        {
            Transform parent = TerrainStackSetup.LogicalParent(s) ?? TerrainStackSetup.TextureRoot(stack);
            if (group != "")
            {
                if (IsNone(group)) parent = TerrainStackOrganizer.EnsureFolder(stack, TerrainStackFolder.Kind.Texture);
                else
                {
                    if (!Resolve(TerrainStackSetup.TextureGroups(stack), group, "texture group", out TextureGroup into, out error)) return error;
                    if (into.transform == s.transform || into.transform.IsChildOf(s.transform)) return "error: a group cannot go inside itself";
                    parent = into.transform;
                }
            }
            List<string> unlinked = TerrainStackSetup.MoveTextureItem(stack, s, parent, to);
            TerrainStackCompositor.Rebuild(stack);
            if (TerrainStackSetup.LogicalParent(s) != parent) return "error: could not move " + s.name + " into " + parent.name + "; see the Unity console";
            string where = (unlinked.Count > 0 ? "unlinked " + string.Join(", ", unlinked) + " from its preset to move a stamp out of it\n" : "") +
                           (TerrainStackSetup.IsTextureRoot(parent) ? "in the stack" : "in group " + parent.name);
            return where + ":\n" + string.Join("\n", TerrainStackSetup.TextureItems(parent).Select((x, i) => i + "  " + x.id + "  " + x.name + (x is TextureGroup ? "  group" : "")));
        }
        if (group != "") return "error: only texture stamps and groups go into groups";
        if (s is TreeScatter)
        {
            List<TerrainStamp> order = TerrainStackSetup.Scatters(stack).Cast<TerrainStamp>().ToList();
            order.Remove(s);
            order.Insert(to < 0 ? order.Count : Mathf.Min(to, order.Count), s);
            TerrainStackSetup.ApplyOrder(stack, order);
            TerrainStackCompositor.Rebuild(stack);
            TerrainStackScatterer.Run(stack);
            return string.Join("\n", TerrainStackSetup.Scatters(stack).Select((x, i) => i + "  " + x.id + "  " + x.name));
        }
        bool texture = false;
        List<TerrainStamp> stamps = Kind(stack, texture);
        stamps.Remove(s);
        int index = to < 0 ? stamps.Count : Mathf.Min(to, stamps.Count);
        stamps.Insert(index, s);
        TerrainStackSetup.ApplyOrder(stack, stamps);
        TerrainStackCompositor.Rebuild(stack);
        return string.Join("\n", Kind(stack, texture).Select((x, i) => i + "  " + x.id + "  " + x.name));
    }

    [CliCommand(G, "remove_stamp", "Delete a stamp, or a texture group with everything in it. The terrain is rebuilt without it.")]
    public static string RemoveStamp([CliArg("stamp", "A height stamp, texture stamp or texture group: its id or unique name. A bare index means a height stamp", Required = true)] string stamp = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (!ResolveAny(stack, stamp, out TerrainStamp s, out string error)) return error;
        string removed = s.id + "  " + s.name;
        Undo.DestroyObjectImmediate(s.gameObject);
        TerrainStackCompositor.Rebuild(stack);
        TerrainStackScatterer.Run(stack);
        return "removed " + removed;
    }

    // ------------------------------------------------------------------ texture stamps

    [CliCommand(G, "add_texture",
        "Add a texture stamp at the bottom of the texture stack (applied last, so over the others). With no area it covers the whole terrain; " +
        "narrow it with height, slope and noise. Returns its id and name.")]
    public static string AddTexture(
        [CliArg("layer", "Terrain layer name (see terrain layers)", Required = true)] string layer = "",
        [CliArg("name", "Name for the stamp; default is the layer's")] string name = "",
        [CliArg("weight", "0..1: how strongly it covers what is under it")] string weight = "",
        [CliArg("area", "everywhere | box | radial")] string area = "",
        [CliArg("position", "World x,z of the centre, for box and radial")] string position = "",
        [CliArg("size", "Footprint in metres, for box and radial: one number, or x,z")] string size = "",
        [CliArg("rotation", "Degrees round the vertical")] string rotation = "",
        [CliArg("falloff_range", "0 hard edge .. 1 fades to the centre")] string falloffRange = "",
        [CliArg("height", "from,to[,fade]: only between these world heights in metres")] string height = "",
        [CliArg("slope", "from,to[,fade]: only on slopes between these degrees (0 level, 90 cliff)")] string slope = "",
        [CliArg("noise", "patch,amount: break it up into patches about 'patch' metres across; amount 0..1")] string noise = "",
        [CliArg("group", "Put it at the bottom of this texture group (id, index among groups, or unique name)")] string group = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (!FindLayer(layer, out TerrainLayer found)) return "error: no terrain layer named '" + layer + "'; run terrain layers";
        TextureGroup into = null;
        if (group != "" && !Resolve(TerrainStackSetup.TextureGroups(stack), group, "texture group", out into, out string groupError)) return groupError;
        TextureStamp stamp = TerrainStackSetup.AddTextureStamp(stack, found, TerrainStackSetup.DefaultStampPosition(stack), 200f, TextureStamp.Area.Everywhere, into);
        string result = SetTexture(stamp.id, name, "", weight, area, position, size, rotation, falloffRange, height, slope, noise);
        if (result.StartsWith("error")) { Object.DestroyImmediate(stamp.gameObject); TerrainStackCompositor.Rebuild(stack); }
        return result;
    }

    [CliCommand(G, "set_texture", "Change an existing texture stamp. Leave an argument out to keep its value. Returns the stamp's new state.")]
    public static string SetTexture(
        [CliArg("stamp", "The texture stamp's id (from terrain describe), its index among texture stamps, or its name if only one has it", Required = true)] string stamp = "",
        [CliArg("name", "New name")] string name = "",
        [CliArg("layer", "Terrain layer name (see terrain layers)")] string layer = "",
        [CliArg("weight", "0..1: how strongly it covers what is under it")] string weight = "",
        [CliArg("area", "everywhere | box | radial")] string area = "",
        [CliArg("position", "World x,z of the centre, for box and radial")] string position = "",
        [CliArg("size", "Footprint in metres, for box and radial: one number, or x,z")] string size = "",
        [CliArg("rotation", "Degrees round the vertical")] string rotation = "",
        [CliArg("falloff_range", "0 hard edge .. 1 fades to the centre")] string falloffRange = "",
        [CliArg("height", "from,to[,fade] in world metres, or 'off'")] string height = "",
        [CliArg("slope", "from,to[,fade] in degrees (0 level, 90 cliff), or 'off'")] string slope = "",
        [CliArg("noise", "patch,amount (patch size in metres, amount 0..1), or 'off'")] string noise = "",
        [CliArg("enabled", "true | false: switch the stamp on or off without deleting it")] string enabled = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (!Resolve(TerrainStackSetup.TextureStamps(stack), stamp, "texture stamp", out TextureStamp s, out string error)) return error;

        // Check everything before changing anything, so a bad argument leaves the stamp as it was.
        TerrainLayer found = s.layer;
        if (layer != "" && !FindLayer(layer, out found)) return "error: no terrain layer named '" + layer + "'; run terrain layers";
        TextureStamp.Area shape = s.area;
        if (area != "" && !System.Enum.TryParse(area, true, out shape)) return "error: unknown area '" + area + "'; use everywhere, box or radial";
        if (!ParseFilter(height, 2, 3, out float[] h)) return "error: height wants from,to or from,to,fade or off";
        if (!ParseFilter(slope, 2, 3, out float[] sl)) return "error: slope wants from,to or from,to,fade or off";
        if (!ParseFilter(noise, 2, 2, out float[] n)) return "error: noise wants patch,amount or off";

        Transform t = s.transform;
        Undo.RecordObjects(new Object[] { s, t, s.gameObject }, "Set Texture Stamp");
        if (name != "") s.name = name;
        s.layer = found;
        s.area = shape;
        if (weight != "") s.weight = Mathf.Clamp01(float.Parse(weight, Inv));
        if (position != "") t.position = ParsePosition(position, t.position.y);
        if (size != "")
        {
            float[] v = size.Split(',').Select(p => float.Parse(p, Inv)).ToArray();
            t.localScale = new Vector3(v[0], t.localScale.y, v.Length > 1 ? v[1] : v[0]);
        }
        if (rotation != "") t.rotation = Quaternion.Euler(0f, float.Parse(rotation, Inv), 0f);
        if (falloffRange != "") s.falloffRange = Mathf.Clamp01(float.Parse(falloffRange, Inv));
        if (height != "")
        {
            s.heightFilter = h != null;
            if (h != null) { s.heightRange = new Vector2(h[0], h[1]); if (h.Length > 2) s.heightSmoothing = Mathf.Max(h[2], 0f); }
        }
        if (slope != "")
        {
            s.slopeFilter = sl != null;
            if (sl != null) { s.slopeRange = new Vector2(sl[0], sl[1]); if (sl.Length > 2) s.slopeSmoothing = Mathf.Max(sl[2], 0f); }
        }
        if (noise != "")
        {
            s.noise = n != null;
            if (n != null) { s.noiseScale = Mathf.Max(n[0], 0.1f); s.noiseAmount = Mathf.Clamp01(n[1]); }
        }
        if (enabled != "") s.gameObject.SetActive(bool.Parse(enabled));
        EditorUtility.SetDirty(s);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(s.gameObject.scene);
        TerrainStackCompositor.Rebuild(stack);
        return Line(s);
    }

    /// <summary>A texture stamp on one line.</summary>
    private static string Line(TextureStamp s)
    {
        Vector3 p = s.transform.position, scale = s.transform.lossyScale;
        TextureGroup areaGroup = s.AreaGroup;
        string where = areaGroup != null
            ? "area from group " + areaGroup.id
            : s.area == TextureStamp.Area.Everywhere
            ? "everywhere"
            : s.area.ToString().ToLowerInvariant() + " at " + F(p.x) + "," + F(p.z) + "  size " + F(Mathf.Abs(scale.x)) + "x" + F(Mathf.Abs(scale.z)) +
              "  rotation " + F(s.transform.eulerAngles.y) + "  falloff " + F(s.falloffRange);
        return s.id + "  " + s.name + (s.isActiveAndEnabled ? "" : " (off)") + "  [" + (s.layer != null ? s.layer.name : "no layer") + "]  weight " + F(s.weight) + "  " + where +
               (s.heightFilter ? "  height " + F(s.heightRange.x) + ".." + F(s.heightRange.y) + " fade " + F(s.heightSmoothing) : "") +
               (s.slopeFilter ? "  slope " + F(s.slopeRange.x) + ".." + F(s.slopeRange.y) + " fade " + F(s.slopeSmoothing) : "") +
               (s.noise ? "  noise patch " + F(s.noiseScale) + " amount " + F(s.noiseAmount) : "");
    }

    /// <summary>"" or "off" give null (and succeed); otherwise between min and max comma-separated numbers.</summary>
    private static bool ParseFilter(string value, int min, int max, out float[] numbers)
    {
        numbers = null;
        if (value == "" || value.Equals("off", System.StringComparison.OrdinalIgnoreCase) || IsNone(value)) return true;
        string[] parts = value.Split(',');
        if (parts.Length < min || parts.Length > max) return false;
        var parsed = new float[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, Inv, out parsed[i])) return false;
        numbers = parsed;
        return true;
    }

    private static bool FindLayer(string name, out TerrainLayer layer)
    {
        List<TerrainLayer> library = TerrainStackSetup.LayerLibrary();
        const System.StringComparison ignoreCase = System.StringComparison.OrdinalIgnoreCase;
        layer = library.FirstOrDefault(l => string.Equals(l.name, name, ignoreCase))
                ?? library.FirstOrDefault(l => string.Equals(l.name, "TL_" + name, ignoreCase))
                ?? library.FirstOrDefault(l => l.name.StartsWith(name, ignoreCase))
                ?? library.FirstOrDefault(l => l.name.IndexOf(name, ignoreCase) >= 0);
        return layer != null;
    }

    private static List<TerrainStamp> Kind(TerrainStack stack, bool texture) =>
        texture ? TerrainStackSetup.TextureStamps(stack).Cast<TerrainStamp>().ToList() : TerrainStackSetup.EnsureIds(stack).Cast<TerrainStamp>().ToList();

    /// <summary>Find a stamp of either kind: by id, by index (height stamps only), or by a name only one stamp has.</summary>
    private static bool ResolveAny(TerrainStack stack, string reference, out TerrainStamp stamp, out string error)
    {
        List<TerrainStamp> all = Kind(stack, false).Concat(Kind(stack, true)).Concat(TerrainStackSetup.TextureGroups(stack)).Concat(TerrainStackSetup.Scatters(stack))
            .Concat(TerrainStackSetup.Paths(stack)).Concat(TerrainStackSetup.DetailScatters(stack)).ToList();
        error = null;
        stamp = all.FirstOrDefault(s => s.id == reference);
        if (stamp != null) return true;
        if (int.TryParse(reference, NumberStyles.Integer, Inv, out _))
        {
            bool ok = Resolve(stack, reference, out HeightStamp height, out error);
            stamp = height;
            return ok;
        }
        List<TerrainStamp> named = all.Where(s => string.Equals(s.name, reference, System.StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count == 1) { stamp = named[0]; return true; }
        error = named.Count == 0
            ? "error: no stamp with id or name '" + reference + "'; run terrain describe"
            : "error: " + named.Count + " stamps are named '" + reference + "'; use an id: " + string.Join(", ", named.Select(s => s.id));
        return false;
    }

    // ------------------------------------------------------------------ texture groups and presets

    [CliCommand(G, "add_group",
        "Add a texture group at the bottom of the texture stack: a set of texture stamps that work as one, like a MicroVerse texturing preset. " +
        "Put stamps in it with add_texture --group or move_stamp --group. While it sets the area (the default), its area replaces theirs. Returns its id and name.")]
    public static string AddGroup(
        [CliArg("name", "Name for the group; also the preset's name when saved")] string name = "Texture Group",
        [CliArg("weight", "0..1: scales every stamp in the group")] string weight = "",
        [CliArg("sets_area", "true | false: the group's area replaces the stamps' own")] string setsArea = "",
        [CliArg("area", "everywhere | box | radial")] string area = "",
        [CliArg("position", "World x,z of the centre, for box and radial")] string position = "",
        [CliArg("size", "Footprint in metres, for box and radial: one number, or x,z")] string size = "",
        [CliArg("rotation", "Degrees round the vertical")] string rotation = "",
        [CliArg("falloff_range", "0 hard edge .. 1 fades to the centre")] string falloffRange = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        TextureGroup group = TerrainStackSetup.AddTextureGroup(stack, name, TerrainStackSetup.DefaultStampPosition(stack));
        string result = SetGroup(group.id, "", weight, setsArea, area, position, size, rotation, falloffRange);
        if (result.StartsWith("error")) { Object.DestroyImmediate(group.gameObject); TerrainStackCompositor.Rebuild(stack); }
        return result;
    }

    [CliCommand(G, "set_group", "Change an existing texture group. Leave an argument out to keep its value. Returns the group and its stamps.")]
    public static string SetGroup(
        [CliArg("group", "The group's id (from terrain describe), its index among groups, or its name if only one group has it", Required = true)] string group = "",
        [CliArg("name", "New name")] string name = "",
        [CliArg("weight", "0..1: scales every stamp in the group")] string weight = "",
        [CliArg("sets_area", "true | false: the group's area replaces the stamps' own")] string setsArea = "",
        [CliArg("area", "everywhere | box | radial")] string area = "",
        [CliArg("position", "World x,z of the centre, for box and radial")] string position = "",
        [CliArg("size", "Footprint in metres, for box and radial: one number, or x,z")] string size = "",
        [CliArg("rotation", "Degrees round the vertical")] string rotation = "",
        [CliArg("falloff_range", "0 hard edge .. 1 fades to the centre")] string falloffRange = "",
        [CliArg("enabled", "true | false: switch the whole group on or off without deleting it")] string enabled = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (!Resolve(TerrainStackSetup.TextureGroups(stack), group, "texture group", out TextureGroup g, out string error)) return error;
        TextureStamp.Area shape = g.area;
        if (area != "" && !System.Enum.TryParse(area, true, out shape)) return "error: unknown area '" + area + "'; use everywhere, box or radial";

        Transform t = g.transform;
        Undo.RecordObjects(new Object[] { g, t, g.gameObject }, "Set Texture Group");
        if (name != "") g.name = name;
        g.area = shape;
        if (weight != "") g.weight = Mathf.Clamp01(float.Parse(weight, Inv));
        if (setsArea != "") g.overrideArea = bool.Parse(setsArea);
        if (position != "") t.position = ParsePosition(position, t.position.y);
        if (size != "")
        {
            float[] v = size.Split(',').Select(p => float.Parse(p, Inv)).ToArray();
            t.localScale = new Vector3(v[0], t.localScale.y, v.Length > 1 ? v[1] : v[0]);
        }
        if (rotation != "") t.rotation = Quaternion.Euler(0f, float.Parse(rotation, Inv), 0f);
        if (falloffRange != "") g.falloffRange = Mathf.Clamp01(float.Parse(falloffRange, Inv));
        if (enabled != "") g.gameObject.SetActive(bool.Parse(enabled));
        EditorUtility.SetDirty(g);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(g.gameObject.scene);
        TerrainStackCompositor.Rebuild(stack);
        return GroupLines(g);
    }

    [CliCommand(G, "presets", "List the texture presets (saved groups) that can be added with add_preset, with the layers each brings.")]
    public static string Presets()
    {
        List<GameObject> presets = TerrainStackSetup.TexturePresets();
        if (presets.Count == 0) return "no presets in " + TerrainStackSetup.PresetFolder + "; make a group and run terrain save_preset";
        return string.Join("\n", presets.Select(p =>
        {
            var g = p.GetComponent<TextureGroup>();
            return p.name + "  [" + string.Join(", ", TerrainStackSetup.LayersIn(p).Select(l => l.name)) + "]  " +
                   (g.overrideArea ? g.area.ToString().ToLowerInvariant() : "own areas") + "  " + AssetDatabase.GetAssetPath(p);
        }));
    }

    [CliCommand(G, "add_preset",
        "Add a texture preset (see terrain presets) at the bottom of the texture stack. It stays linked to the preset. Returns the new group and its stamps.")]
    public static string AddPreset(
        [CliArg("preset", "Preset name", Required = true)] string preset = "",
        [CliArg("position", "World x,z of the centre, for a preset with a box or radial area")] string position = "",
        [CliArg("name", "Name for the new group; default is the preset's")] string name = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        List<GameObject> presets = TerrainStackSetup.TexturePresets();
        const System.StringComparison ignoreCase = System.StringComparison.OrdinalIgnoreCase;
        GameObject found = presets.FirstOrDefault(p => string.Equals(p.name, preset, ignoreCase)) ?? presets.FirstOrDefault(p => p.name.IndexOf(preset, ignoreCase) >= 0);
        if (found == null) return "error: no preset named '" + preset + "'; run terrain presets";
        Vector3 at = position != "" ? ParsePosition(position, stack.groundLevel) : TerrainStackSetup.DefaultStampPosition(stack);
        TextureGroup group = TerrainStackSetup.AddPreset(stack, found, at);
        if (name != "") group.name = name;
        TerrainStackCompositor.Rebuild(stack);
        return GroupLines(group);
    }

    [CliCommand(G, "save_preset",
        "Save a texture group as a preset in " + TerrainStackSetup.PresetFolder + ", so it can be added to other terrains. " +
        "A group that came from a preset of the same name updates that preset. Returns the preset's path.")]
    public static string SavePreset(
        [CliArg("group", "The group's id, index among groups, or unique name", Required = true)] string group = "",
        [CliArg("name", "Preset name; default is the group's")] string name = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (!Resolve(TerrainStackSetup.TextureGroups(stack), group, "texture group", out TextureGroup g, out string error)) return error;
        return "saved " + TerrainStackSetup.SavePreset(g, name == "" ? null : name);
    }

    /// <summary>A group on one line, then each stamp in it, indented.</summary>
    private static string GroupLines(TextureGroup g)
    {
        Vector3 p = g.transform.position, scale = g.transform.lossyScale;
        string where = !g.overrideArea
            ? "stamps use their own areas"
            : g.area == TextureStamp.Area.Everywhere
                ? "everywhere"
                : g.area.ToString().ToLowerInvariant() + " at " + F(p.x) + "," + F(p.z) + "  size " + F(Mathf.Abs(scale.x)) + "x" + F(Mathf.Abs(scale.z)) +
                  "  rotation " + F(g.transform.eulerAngles.y) + "  falloff " + F(g.falloffRange);
        var sb = new StringBuilder();
        sb.Append(g.id).Append("  ").Append(g.name).Append(g.isActiveAndEnabled ? "" : " (off)").Append("  group  weight ").Append(F(g.weight)).Append("  ").Append(where);
        if (PrefabUtility.IsOutermostPrefabInstanceRoot(g.gameObject)) sb.Append("  preset ").Append(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(g.gameObject));
        foreach (TerrainStamp item in TerrainStackSetup.TextureItems(g.transform))
            sb.Append("\n    ").Append(item is TextureStamp s ? Line(s) : item.id + "  " + item.name + "  group");
        return sb.ToString();
    }

    // ------------------------------------------------------------------ tree scatters

    [CliCommand(G, "scatter_library", "List the prefabs that can be scattered (an LODGroup or MeshRenderer at the root), with their size.")]
    public static string ScatterLibrary() => string.Join("\n", TerrainStackSetup.ScatterLibrary().Select(p =>
    {
        Bounds b = default;
        bool first = true;
        foreach (Renderer r in p.GetComponentsInChildren<Renderer>()) { if (first) { b = r.bounds; first = false; } else b.Encapsulate(r.bounds); }
        return p.name + "  " + F(b.size.x) + "x" + F(b.size.y) + "x" + F(b.size.z) + " m" + (TreeBillboards.HasBillboard(p) ? "  [billboard]" : "") + "  " + AssetDatabase.GetAssetPath(p);
    }));

    [CliCommand(G, "add_scatter",
        "Add a scatter: prefabs spread over the terrain as terrain trees, after all height and texture stamps. With no area it covers the whole terrain; " +
        "narrow it with height, slope, noise, ground layers and the water. Returns its id, name and how many trees it placed.")]
    public static string AddScatter(
        [CliArg("prefabs", "Prefab names from terrain scatter_library, comma separated; name:weight to pick one more often", Required = true)] string prefabs = "",
        [CliArg("name", "Name for the scatter; default is the first prefab's")] string name = "",
        [CliArg("density", "0..5: how full, where every filter lets trees through. 1 packs them as close as the spacing allows, above 1 closer still (default 0.5)")] string density = "",
        [CliArg("spacing", "Metres between trees, about a crown's width (default 5); with density 1 it sets how dense the forest gets")] string spacing = "",
        [CliArg("seed", "Arrangement seed")] string seed = "",
        [CliArg("scale", "min,max size for every prefab, 1 being the prefab's own")] string scale = "",
        [CliArg("area", "everywhere | box | radial")] string area = "",
        [CliArg("position", "World x,z of the centre, for box and radial")] string position = "",
        [CliArg("size", "Footprint in metres, for box and radial: one number, or x,z")] string size = "",
        [CliArg("rotation", "Degrees round the vertical")] string rotation = "",
        [CliArg("falloff_range", "0 hard edge .. 1 thins out to the centre")] string falloffRange = "",
        [CliArg("height", "from,to[,fade] world metres, or off")] string height = "",
        [CliArg("slope", "from,to[,fade] degrees, or off (default 0,30)")] string slope = "",
        [CliArg("noise", "patch,amount, or off")] string noise = "",
        [CliArg("ground", "only:Layer,Layer | not:Layer,Layer | off: where on the painted ground")] string ground = "",
        [CliArg("avoid_water", "true | false: none below the water level (default true)")] string avoidWater = "",
        [CliArg("shape", "A drawn area instead of box/radial: area:x,z;x,z;... (outline, trees inside) or line:x,z;x,z;... (a band along it), world metres")] string shape = "",
        [CliArg("width", "For a line shape: band width in metres (default 12)")] string width = "",
        [CliArg("edge_fade", "For a shape: metres over which trees thin out at its edge (default 4)")] string edgeFade = "",
        [CliArg("tension", "For a shape: 0 round curve .. 1 straight lines between the points (default 0.25)")] string tension = "",
        [CliArg("clear_trees", "off | earlier | later | all: take trees away inside its area. earlier = the trees of scatters before it, later = keep scatters after it out, all = both")] string clearTrees = "",
        [CliArg("clear_earlier", "true | false: old name for clear_trees earlier | off")] string clearEarlier = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (!ParseItems(prefabs, out List<TreeScatter.Item> items, out string error)) return error;
        TreeBillboards.BakeMissing(items.Select(i => i.prefab));
        TreeScatter scatter = TerrainStackSetup.AddScatter(stack, items.Select(i => i.prefab).ToList(), TerrainStackSetup.DefaultStampPosition(stack), 200f,
            TextureStamp.Area.Everywhere, name == "" ? null : name);
        scatter.items = items;
        string result = SetScatter(scatter.id, "", "", density, spacing, seed, scale, area, position, size, rotation, falloffRange, height, slope, noise, ground, avoidWater, "",
            shape, width, edgeFade, tension, clearTrees, clearEarlier);
        if (result.StartsWith("error")) { Object.DestroyImmediate(scatter.gameObject); TerrainStackCompositor.Rebuild(stack); }
        return result;
    }

    [CliCommand(G, "set_scatter", "Change an existing scatter. Leave an argument out to keep its value. Returns its new state and how many trees it placed.")]
    public static string SetScatter(
        [CliArg("scatter", "The scatter's id (from terrain describe), its index among scatters, or its name if only one has it", Required = true)] string scatter = "",
        [CliArg("name", "New name")] string name = "",
        [CliArg("prefabs", "Replace its prefabs: names comma separated, name:weight for weights")] string prefabs = "",
        [CliArg("density", "0..5: how full; 1 packs trees as close as the spacing allows, 2 twice that")] string density = "",
        [CliArg("spacing", "Metres kept between its trees")] string spacing = "",
        [CliArg("seed", "Arrangement seed, or 'new' for a random one")] string seed = "",
        [CliArg("scale", "min,max size for every prefab")] string scale = "",
        [CliArg("area", "everywhere | box | radial")] string area = "",
        [CliArg("position", "World x,z of the centre, for box and radial")] string position = "",
        [CliArg("size", "Footprint in metres: one number, or x,z")] string size = "",
        [CliArg("rotation", "Degrees round the vertical")] string rotation = "",
        [CliArg("falloff_range", "0 hard edge .. 1 thins out to the centre")] string falloffRange = "",
        [CliArg("height", "from,to[,fade] world metres, or off")] string height = "",
        [CliArg("slope", "from,to[,fade] degrees, or off")] string slope = "",
        [CliArg("noise", "patch,amount, or off")] string noise = "",
        [CliArg("ground", "only:Layer,Layer | not:Layer,Layer | off")] string ground = "",
        [CliArg("avoid_water", "true | false")] string avoidWater = "",
        [CliArg("enabled", "true | false: switch it on or off without deleting it")] string enabled = "",
        [CliArg("shape", "area:x,z;x,z;... (outline) | line:x,z;x,z;... (band along it) | on | off (keep the points, use area instead)")] string shape = "",
        [CliArg("width", "Line shape: band width in metres")] string width = "",
        [CliArg("edge_fade", "Shape: metres over which trees thin out at its edge")] string edgeFade = "",
        [CliArg("tension", "Shape: 0 round .. 1 straight lines")] string tension = "",
        [CliArg("clear_trees", "off | earlier | later | all: take trees away inside its area. earlier = the trees of scatters before it, later = keep scatters after it out, all = both")] string clearTrees = "",
        [CliArg("clear_earlier", "true | false: old name for clear_trees earlier | off")] string clearEarlier = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (!Resolve(TerrainStackSetup.Scatters(stack), scatter, "scatter", out TreeScatter s, out string error)) return error;

        // Check everything before changing anything, so a bad argument leaves the scatter as it was.
        List<TreeScatter.Item> items = null;
        if (prefabs != "" && !ParseItems(prefabs, out items, out error)) return error;
        TextureStamp.Area areaKind = s.area;
        if (area != "" && !System.Enum.TryParse(area, true, out areaKind)) return "error: unknown area '" + area + "'; use everywhere, box or radial";
        if (s.MigrateClearing()) EditorUtility.SetDirty(s);
        TreeClearing clearing = s.clearTrees;
        if (clearEarlier != "") clearing = bool.Parse(clearEarlier) ? TreeClearing.Earlier : TreeClearing.Off;
        if (clearTrees != "" && !TryClearing(clearTrees, out clearing)) return "error: clear_trees wants off, earlier, later or all";
        List<Vector3> shapePoints = null;
        bool shapeClosed = true;
        if (shape != "" && !IsOff(shape) && !shape.Equals("on", System.StringComparison.OrdinalIgnoreCase))
        {
            int colon = shape.IndexOf(':');
            string kind = colon > 0 ? shape.Substring(0, colon).Trim().ToLowerInvariant() : "";
            if (kind != "area" && kind != "line") return "error: shape wants area:x,z;x,z;... or line:x,z;x,z;... or on or off";
            shapeClosed = kind == "area";
            shapePoints = new List<Vector3>();
            foreach (string pair in shape.Substring(colon + 1).Split(new[] { ';' }, System.StringSplitOptions.RemoveEmptyEntries))
            {
                string[] xz = pair.Split(',');
                if (xz.Length != 2 || !float.TryParse(xz[0], NumberStyles.Float, Inv, out float x) || !float.TryParse(xz[1], NumberStyles.Float, Inv, out float z))
                    return "error: shape point '" + pair + "' is not x,z";
                shapePoints.Add(new Vector3(x, 0f, z));
            }
            if (shapePoints.Count < (shapeClosed ? 3 : 2)) return "error: an area shape needs at least 3 points, a line 2";
        }
        if (shape.Equals("on", System.StringComparison.OrdinalIgnoreCase) && (s.spline == null || !s.spline.IsValid)) return "error: this scatter has no drawn shape to switch on; give one with shape area:... or line:...";
        if (!ParseFilter(height, 2, 3, out float[] h)) return "error: height wants from,to or from,to,fade or off";
        if (!ParseFilter(slope, 2, 3, out float[] sl)) return "error: slope wants from,to or from,to,fade or off";
        if (!ParseFilter(noise, 2, 2, out float[] n)) return "error: noise wants patch,amount or off";
        if (!ParseFilter(scale, 2, 2, out float[] sc)) return "error: scale wants min,max";
        TreeScatter.TextureMode mode = s.textureFilter;
        var layers = new List<TerrainLayer>(s.layers);
        if (ground != "")
        {
            if (ground.Equals("off", System.StringComparison.OrdinalIgnoreCase)) mode = TreeScatter.TextureMode.Off;
            else
            {
                int colon = ground.IndexOf(':');
                string kind = colon > 0 ? ground.Substring(0, colon).Trim().ToLowerInvariant() : "";
                if (kind != "only" && kind != "not") return "error: ground wants only:Layer,Layer or not:Layer,Layer or off";
                mode = kind == "only" ? TreeScatter.TextureMode.OnlyOn : TreeScatter.TextureMode.NotOn;
                layers.Clear();
                foreach (string layerName in ground.Substring(colon + 1).Split(','))
                {
                    if (!FindLayer(layerName.Trim(), out TerrainLayer layer)) return "error: no terrain layer named '" + layerName.Trim() + "'; run terrain layers";
                    layers.Add(layer);
                }
            }
        }

        Transform t = s.transform;
        Undo.RecordObjects(new Object[] { s, t, s.gameObject }, "Set Scatter");
        if (name != "") s.name = name;
        if (items != null) { TreeBillboards.BakeMissing(items.Select(i => i.prefab)); s.items = items; }
        if (sc != null) foreach (TreeScatter.Item item in s.items) item.scale = new Vector2(sc[0], sc[1]);
        if (density != "")
        {
            float d = float.Parse(density, Inv);
            if (d > TreeScatter.MaxDensity) return "error: density is 0.." + F(TreeScatter.MaxDensity) + " (1 = as full as the spacing allows; 5 m spacing at 1 is about " + F(Mathf.Round(TerrainStackScatterer.PerHectare(1f, 5f))) + "/ha)";
            s.density = Mathf.Max(0f, d);
        }
        if (spacing != "") s.spacing = Mathf.Max(0f, float.Parse(spacing, Inv));
        if (seed != "") s.seed = seed.Equals("new", System.StringComparison.OrdinalIgnoreCase) ? Random.Range(1, 100000) : int.Parse(seed, Inv);
        s.area = areaKind;
        if (area != "" && shape == "" && s.spline != null) { Undo.RecordObject(s.spline, "Set Scatter"); s.spline.enabled = false; } // choosing an area leaves the drawn shape
        if (shapePoints != null) TerrainStackSetup.SetShape(s, shapePoints, shapeClosed);
        else if (IsOff(shape) && s.spline != null) { Undo.RecordObject(s.spline, "Set Scatter"); s.spline.enabled = false; }
        else if (shape.Equals("on", System.StringComparison.OrdinalIgnoreCase)) { Undo.RecordObject(s.spline, "Set Scatter"); s.spline.enabled = true; }
        if (s.spline != null && (width != "" || edgeFade != "" || tension != ""))
        {
            Undo.RecordObject(s.spline, "Set Scatter");
            if (width != "") s.spline.width = Mathf.Max(0.5f, float.Parse(width, Inv));
            if (edgeFade != "") s.spline.edgeFade = Mathf.Max(0f, float.Parse(edgeFade, Inv));
            if (tension != "") s.spline.tension = Mathf.Clamp01(float.Parse(tension, Inv));
            EditorUtility.SetDirty(s.spline);
        }
        s.clearTrees = clearing;
        if (position != "") t.position = ParsePosition(position, t.position.y);
        if (size != "")
        {
            float[] v = size.Split(',').Select(p => float.Parse(p, Inv)).ToArray();
            t.localScale = new Vector3(v[0], t.localScale.y, v.Length > 1 ? v[1] : v[0]);
        }
        if (rotation != "") t.rotation = Quaternion.Euler(0f, float.Parse(rotation, Inv), 0f);
        if (falloffRange != "") s.falloffRange = Mathf.Clamp01(float.Parse(falloffRange, Inv));
        if (height != "")
        {
            s.heightFilter = h != null;
            if (h != null) { s.heightRange = new Vector2(h[0], h[1]); if (h.Length > 2) s.heightSmoothing = Mathf.Max(h[2], 0f); }
        }
        if (slope != "")
        {
            s.slopeFilter = sl != null;
            if (sl != null) { s.slopeRange = new Vector2(sl[0], sl[1]); if (sl.Length > 2) s.slopeSmoothing = Mathf.Max(sl[2], 0f); }
        }
        if (noise != "")
        {
            s.noise = n != null;
            if (n != null) { s.noiseScale = Mathf.Max(n[0], 0.1f); s.noiseAmount = Mathf.Clamp01(n[1]); }
        }
        s.textureFilter = mode;
        s.layers = layers;
        if (avoidWater != "") s.avoidWater = bool.Parse(avoidWater);
        if (enabled != "") s.gameObject.SetActive(bool.Parse(enabled));
        EditorUtility.SetDirty(s);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(s.gameObject.scene);
        TerrainStackCompositor.Rebuild(stack);
        TerrainStackScatterer.Run(stack);
        return ScatterLine(s);
    }


    // ------------------------------------------------------------------ detail scatters (grass and small plants)

    [CliCommand(G, "detail_library", "List the prefabs that can be terrain details (labelled TS_Detail, a mesh and renderer at the root), with their size and triangles.")]
    public static string DetailLibrary() => string.Join("\n", TerrainStackSetup.DetailLibrary().Select(p =>
    {
        Mesh m = p.GetComponent<MeshFilter>().sharedMesh;
        int tris = 0;
        for (int i = 0; i < m.subMeshCount; i++) tris += (int)m.GetIndexCount(i) / 3;
        Material mat = p.GetComponent<MeshRenderer>().sharedMaterial;
        return p.name + "  " + F(m.bounds.size.x) + "x" + F(m.bounds.size.y) + "x" + F(m.bounds.size.z) + " m  " + tris + " tris  " +
               (mat != null ? mat.name + (mat.enableInstancing ? "" : " (NOT instanced)") : "no material") + "  " + AssetDatabase.GetAssetPath(p);
    }));

    [CliCommand(G, "add_detail",
        "Add a detail scatter: one grass or plant prefab (terrain detail_library) written into the terrain's detail layers after the trees, " +
        "like MicroVerse's Details Stamp. With no area it covers the whole terrain; narrow it with height, slope, noise, ground layers and the " +
        "water. It stays off pads that clear trees, paths and bridges. Returns its settings, about how many instances it makes, and how many " +
        "a player sees at once where it is full.")]
    public static string AddDetail(
        [CliArg("prefab", "Prefab name from terrain detail_library", Required = true)] string prefab = "",
        [CliArg("name", "Name for the scatter; default is the prefab's")] string name = "",
        [CliArg("amount", "0..1: coverage where every filter lets it through (default 1)")] string amount = "",
        [CliArg("density", "0.01..5: Unity's detail density, relative to the mesh size and about squared (default: sized to the mesh so about 40k triangles stand within the detail distance where it is full)")] string density = "",
        [CliArg("scale", "min,max size for width and height, 1 being the mesh's own (default 1.5,2.5)")] string scale = "",
        [CliArg("width_scale", "min,max width only")] string widthScale = "",
        [CliArg("height_scale", "min,max height only")] string heightScale = "",
        [CliArg("noise_spread", "How patchy the sizes are over the ground (default 0.3)")] string noiseSpread = "",
        [CliArg("align", "0..1: lean with the slope (default 0.6)")] string align = "",
        [CliArg("seed", "Noise seed")] string seed = "",
        [CliArg("area", "everywhere | box | radial")] string area = "",
        [CliArg("position", "World x,z of the centre, for box and radial")] string position = "",
        [CliArg("size", "Footprint in metres, for box and radial: one number, or x,z")] string size = "",
        [CliArg("rotation", "Degrees round the vertical")] string rotation = "",
        [CliArg("falloff_range", "0 hard edge .. 1 thins out to the centre")] string falloffRange = "",
        [CliArg("height", "from,to[,fade] world metres, or off")] string height = "",
        [CliArg("slope", "from,to[,fade] degrees, or off (default 0,35)")] string slope = "",
        [CliArg("noise", "patch,amount, or off")] string noise = "",
        [CliArg("ground", "only:Layer,Layer | not:Layer,Layer | off: where on the painted ground")] string ground = "",
        [CliArg("avoid_water", "true | false: none below the water level (default true)")] string avoidWater = "",
        [CliArg("shape", "A drawn area instead of box/radial: area:x,z;x,z;... (outline) or line:x,z;x,z;... (a band along it)")] string shape = "",
        [CliArg("width", "For a line shape: band width in metres (default 12)")] string width = "",
        [CliArg("edge_fade", "For a shape: metres over which it thins out at its edge (default 4)")] string edgeFade = "",
        [CliArg("tension", "For a shape: 0 round curve .. 1 straight lines (default 0.25)")] string tension = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (!FindDetailPrefab(prefab, out GameObject found, out string error)) return error;
        DetailScatter scatter = TerrainStackSetup.AddDetailScatter(stack, found, TerrainStackSetup.DefaultStampPosition(stack), 100f,
            TextureStamp.Area.Everywhere, name == "" ? null : name);
        string result = SetDetail(scatter.id, "", "", amount, density, scale, widthScale, heightScale, noiseSpread, align, seed, area, position, size,
            rotation, falloffRange, height, slope, noise, ground, avoidWater, "", shape, width, edgeFade, tension);
        if (result.StartsWith("error")) { Object.DestroyImmediate(scatter.gameObject); TerrainStackScatterer.Run(stack); }
        return result;
    }

    [CliCommand(G, "set_detail", "Change an existing detail scatter. Leave an argument out to keep its value. Returns its new state and instance counts.")]
    public static string SetDetail(
        [CliArg("detail", "The detail scatter's id (from terrain describe), its index among details, or its name if only one has it", Required = true)] string detail = "",
        [CliArg("name", "New name")] string name = "",
        [CliArg("prefab", "Another prefab from terrain detail_library")] string prefab = "",
        [CliArg("amount", "0..1 coverage where every filter lets it through")] string amount = "",
        [CliArg("density", "0.01..5 Unity detail density")] string density = "",
        [CliArg("scale", "min,max size for width and height")] string scale = "",
        [CliArg("width_scale", "min,max width only")] string widthScale = "",
        [CliArg("height_scale", "min,max height only")] string heightScale = "",
        [CliArg("noise_spread", "How patchy the sizes are")] string noiseSpread = "",
        [CliArg("align", "0..1 lean with the slope")] string align = "",
        [CliArg("seed", "Noise seed, or 'new'")] string seed = "",
        [CliArg("area", "everywhere | box | radial")] string area = "",
        [CliArg("position", "World x,z of the centre, for box and radial")] string position = "",
        [CliArg("size", "Footprint in metres: one number, or x,z")] string size = "",
        [CliArg("rotation", "Degrees round the vertical")] string rotation = "",
        [CliArg("falloff_range", "0 hard edge .. 1 thins out to the centre")] string falloffRange = "",
        [CliArg("height", "from,to[,fade] world metres, or off")] string height = "",
        [CliArg("slope", "from,to[,fade] degrees, or off")] string slope = "",
        [CliArg("noise", "patch,amount, or off")] string noise = "",
        [CliArg("ground", "only:Layer,Layer | not:Layer,Layer | off")] string ground = "",
        [CliArg("avoid_water", "true | false")] string avoidWater = "",
        [CliArg("enabled", "true | false: switch it on or off without deleting it")] string enabled = "",
        [CliArg("shape", "area:x,z;... | line:x,z;... | on | off")] string shape = "",
        [CliArg("width", "Line shape: band width in metres")] string width = "",
        [CliArg("edge_fade", "Shape: metres over which it thins out at its edge")] string edgeFade = "",
        [CliArg("tension", "Shape: 0 round .. 1 straight lines")] string tension = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (!Resolve(TerrainStackSetup.DetailScatters(stack), detail, "detail scatter", out DetailScatter s, out string error)) return error;

        // Check everything before changing anything.
        GameObject newPrefab = null;
        if (prefab != "" && !FindDetailPrefab(prefab, out newPrefab, out error)) return error;
        TextureStamp.Area areaKind = s.area;
        if (area != "" && !System.Enum.TryParse(area, true, out areaKind)) return "error: unknown area '" + area + "'; use everywhere, box or radial";
        if (!ParseShape(shape, out List<Vector3> shapePoints, out bool shapeClosed, out error)) return error;
        if (shape.Equals("on", System.StringComparison.OrdinalIgnoreCase) && (s.spline == null || !s.spline.IsValid)) return "error: this scatter has no drawn shape to switch on";
        if (!ParseFilter(height, 2, 3, out float[] h)) return "error: height wants from,to or from,to,fade or off";
        if (!ParseFilter(slope, 2, 3, out float[] sl)) return "error: slope wants from,to or from,to,fade or off";
        if (!ParseFilter(noise, 2, 2, out float[] n)) return "error: noise wants patch,amount or off";
        if (!ParseFilter(scale, 2, 2, out float[] sc)) return "error: scale wants min,max";
        if (!ParseFilter(widthScale, 2, 2, out float[] ws)) return "error: width_scale wants min,max";
        if (!ParseFilter(heightScale, 2, 2, out float[] hs)) return "error: height_scale wants min,max";
        if (!ParseGround(ground, s.textureFilter, s.layers, out TreeScatter.TextureMode mode, out List<TerrainLayer> layers, out error)) return error;

        Transform t = s.transform;
        Undo.RecordObjects(new Object[] { s, t, s.gameObject }, "Set Detail Scatter");
        if (name != "") s.name = name;
        if (newPrefab != null) s.prefab = newPrefab;
        if (amount != "") s.amount = Mathf.Clamp01(float.Parse(amount, Inv));
        if (density != "") s.density = Mathf.Clamp(float.Parse(density, Inv), 0.01f, 5f);
        if (sc != null) { s.width = new Vector2(sc[0], sc[1]); s.height = new Vector2(sc[0], sc[1]); }
        if (ws != null) s.width = new Vector2(ws[0], ws[1]);
        if (hs != null) s.height = new Vector2(hs[0], hs[1]);
        if (noiseSpread != "") s.noiseSpread = Mathf.Max(0f, float.Parse(noiseSpread, Inv));
        if (align != "") s.alignToGround = Mathf.Clamp01(float.Parse(align, Inv));
        if (seed != "") s.seed = seed.Equals("new", System.StringComparison.OrdinalIgnoreCase) ? Random.Range(1, 100000) : int.Parse(seed, Inv);
        s.area = areaKind;
        if (area != "" && shape == "" && s.spline != null) { Undo.RecordObject(s.spline, "Set Detail Scatter"); s.spline.enabled = false; }
        if (shapePoints != null) TerrainStackSetup.SetShape(s, shapePoints, shapeClosed);
        else if (IsOff(shape) && s.spline != null) { Undo.RecordObject(s.spline, "Set Detail Scatter"); s.spline.enabled = false; }
        else if (shape.Equals("on", System.StringComparison.OrdinalIgnoreCase)) { Undo.RecordObject(s.spline, "Set Detail Scatter"); s.spline.enabled = true; }
        if (s.spline != null && (width != "" || edgeFade != "" || tension != ""))
        {
            Undo.RecordObject(s.spline, "Set Detail Scatter");
            if (width != "") s.spline.width = Mathf.Max(0.5f, float.Parse(width, Inv));
            if (edgeFade != "") s.spline.edgeFade = Mathf.Max(0f, float.Parse(edgeFade, Inv));
            if (tension != "") s.spline.tension = Mathf.Clamp01(float.Parse(tension, Inv));
            EditorUtility.SetDirty(s.spline);
        }
        if (position != "") t.position = ParsePosition(position, t.position.y);
        if (size != "")
        {
            float[] v = size.Split(',').Select(p => float.Parse(p, Inv)).ToArray();
            t.localScale = new Vector3(v[0], t.localScale.y, v.Length > 1 ? v[1] : v[0]);
        }
        if (rotation != "") t.rotation = Quaternion.Euler(0f, float.Parse(rotation, Inv), 0f);
        if (falloffRange != "") s.falloffRange = Mathf.Clamp01(float.Parse(falloffRange, Inv));
        if (height != "") { s.heightFilter = h != null; if (h != null) { s.heightRange = new Vector2(h[0], h[1]); if (h.Length > 2) s.heightSmoothing = Mathf.Max(h[2], 0f); } }
        if (slope != "") { s.slopeFilter = sl != null; if (sl != null) { s.slopeRange = new Vector2(sl[0], sl[1]); if (sl.Length > 2) s.slopeSmoothing = Mathf.Max(sl[2], 0f); } }
        if (noise != "") { s.noise = n != null; if (n != null) { s.noiseScale = Mathf.Max(n[0], 0.1f); s.noiseAmount = Mathf.Clamp01(n[1]); } }
        s.textureFilter = mode;
        s.layers = layers;
        if (avoidWater != "") s.avoidWater = bool.Parse(avoidWater);
        if (enabled != "") s.gameObject.SetActive(bool.Parse(enabled));
        EditorUtility.SetDirty(s);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(s.gameObject.scene);
        TerrainStackScatterer.Run(stack);
        return DetailJson(s, TerrainStackSetup.DetailScatters(stack).IndexOf(s));
    }

    private static bool FindDetailPrefab(string name, out GameObject prefab, out string error)
    {
        List<GameObject> library = TerrainStackSetup.DetailLibrary();
        prefab = library.FirstOrDefault(p => string.Equals(p.name, name.Trim(), System.StringComparison.OrdinalIgnoreCase));
        error = prefab == null ? "error: no detail prefab named '" + name + "'; run terrain detail_library" : null;
        return prefab != null;
    }

    private static bool ParseShape(string shape, out List<Vector3> points, out bool closed, out string error)
    {
        points = null; closed = true; error = null;
        if (shape == "" || IsOff(shape) || shape.Equals("on", System.StringComparison.OrdinalIgnoreCase)) return true;
        int colon = shape.IndexOf(':');
        string kind = colon > 0 ? shape.Substring(0, colon).Trim().ToLowerInvariant() : "";
        if (kind != "area" && kind != "line") { error = "error: shape wants area:x,z;x,z;... or line:x,z;x,z;... or on or off"; return false; }
        closed = kind == "area";
        points = new List<Vector3>();
        foreach (string pair in shape.Substring(colon + 1).Split(new[] { ';' }, System.StringSplitOptions.RemoveEmptyEntries))
        {
            string[] xz = pair.Split(',');
            if (xz.Length != 2 || !float.TryParse(xz[0], NumberStyles.Float, Inv, out float x) || !float.TryParse(xz[1], NumberStyles.Float, Inv, out float z))
            { error = "error: shape point '" + pair + "' is not x,z"; return false; }
            points.Add(new Vector3(x, 0f, z));
        }
        if (points.Count < (closed ? 3 : 2)) { error = "error: an area shape needs at least 3 points, a line 2"; return false; }
        return true;
    }

    private static bool ParseGround(string ground, TreeScatter.TextureMode current, List<TerrainLayer> currentLayers, out TreeScatter.TextureMode mode,
        out List<TerrainLayer> layers, out string error)
    {
        mode = current; layers = new List<TerrainLayer>(currentLayers); error = null;
        if (ground == "") return true;
        if (IsOff(ground)) { mode = TreeScatter.TextureMode.Off; return true; }
        int colon = ground.IndexOf(':');
        string kind = colon > 0 ? ground.Substring(0, colon).Trim().ToLowerInvariant() : "";
        if (kind != "only" && kind != "not") { error = "error: ground wants only:Layer,Layer or not:Layer,Layer or off"; return false; }
        mode = kind == "only" ? TreeScatter.TextureMode.OnlyOn : TreeScatter.TextureMode.NotOn;
        layers.Clear();
        foreach (string layerName in ground.Substring(colon + 1).Split(','))
        {
            if (!FindLayer(layerName.Trim(), out TerrainLayer layer)) { error = "error: no terrain layer named '" + layerName.Trim() + "'; run terrain layers"; return false; }
            layers.Add(layer);
        }
        return true;
    }

    private static string DetailJson(DetailScatter d, int index)
    {
        TerrainStack stack = TerrainStack.Owner(d);
        Vector3 scale = d.transform.lossyScale;
        var sb = new StringBuilder();
        sb.Append("{\"index\":").Append(index);
        sb.Append(",\"id\":").Append(Q(d.id));
        sb.Append(",\"name\":").Append(Q(d.name));
        sb.Append(",\"enabled\":").Append(d.isActiveAndEnabled ? "true" : "false");
        sb.Append(",\"prefab\":").Append(d.prefab != null ? Q(d.prefab.name) : "null");
        sb.Append(",\"amount\":").Append(F(d.amount));
        sb.Append(",\"density\":").Append(F(d.density));
        sb.Append(",\"widthScale\":[").Append(F(d.width.x)).Append(',').Append(F(d.width.y)).Append(']');
        sb.Append(",\"heightScale\":[").Append(F(d.height.x)).Append(',').Append(F(d.height.y)).Append(']');
        sb.Append(",\"noiseSpread\":").Append(F(d.noiseSpread));
        sb.Append(",\"align\":").Append(F(d.alignToGround));
        sb.Append(",\"seed\":").Append(d.seed);
        sb.Append(",\"placed\":").Append(d.placed);
        sb.Append(",\"coveredM2\":").Append(F(Mathf.Round(d.coveredArea)));
        sb.Append(",\"perM2\":").Append(F(TerrainStackDetails.PerSquareMetre(d)));
        if (stack != null) sb.Append(",\"inViewWhereFull\":").Append(F(Mathf.Round(TerrainStackDetails.InViewAtFull(d, stack))));
        sb.Append(",\"area\":").Append(Q(d.UsesSpline ? "shape" : d.area.ToString().ToLowerInvariant()));
        if (d.spline != null)
        {
            TerrainSpline sp = d.spline;
            sb.Append(",\"shape\":{\"on\":").Append(d.UsesSpline ? "true" : "false");
            sb.Append(",\"kind\":").Append(Q(sp.closed ? "area" : "line"));
            sb.Append(",\"points\":[").Append(string.Join(",", Enumerable.Range(0, sp.points.Count).Select(k => "[" + F(sp.WorldPoint(k).x) + "," + F(sp.WorldPoint(k).z) + "]"))).Append(']');
            if (!sp.closed) sb.Append(",\"width\":").Append(F(sp.width));
            sb.Append(",\"edgeFade\":").Append(F(sp.edgeFade)).Append(",\"tension\":").Append(F(sp.tension)).Append('}');
        }
        if (d.area != TextureStamp.Area.Everywhere && !d.UsesSpline)
        {
            sb.Append(",\"position\":[").Append(F(d.transform.position.x)).Append(',').Append(F(d.transform.position.z)).Append(']');
            sb.Append(",\"size\":[").Append(F(Mathf.Abs(scale.x))).Append(',').Append(F(Mathf.Abs(scale.z))).Append(']');
            sb.Append(",\"rotation\":").Append(F(d.transform.eulerAngles.y));
            sb.Append(",\"falloffRange\":").Append(F(d.falloffRange));
        }
        sb.Append(",\"height\":").Append(d.heightFilter ? "{\"from\":" + F(d.heightRange.x) + ",\"to\":" + F(d.heightRange.y) + ",\"fade\":" + F(d.heightSmoothing) + "}" : "null");
        sb.Append(",\"slope\":").Append(d.slopeFilter ? "{\"from\":" + F(d.slopeRange.x) + ",\"to\":" + F(d.slopeRange.y) + ",\"fade\":" + F(d.slopeSmoothing) + "}" : "null");
        sb.Append(",\"noise\":").Append(d.noise ? "{\"patch\":" + F(d.noiseScale) + ",\"amount\":" + F(d.noiseAmount) + "}" : "null");
        sb.Append(",\"ground\":").Append(d.textureFilter == TreeScatter.TextureMode.Off ? "null"
            : "{\"" + (d.textureFilter == TreeScatter.TextureMode.OnlyOn ? "only" : "not") + "\":[" + string.Join(",", d.layers.Where(l => l != null).Select(l => Q(l.name))) + "],\"threshold\":" + F(d.layerThreshold) + "}");
        sb.Append(",\"avoidWater\":").Append(d.avoidWater ? "true" : "false");
        if (TerrainStack.IsOutside(d)) sb.Append(",\"outsideStack\":").Append(Q(HierarchyPath(d.transform)));
        sb.Append('}');
        return sb.ToString();
    }

    // ------------------------------------------------------------------ paths

    [CliCommand(G, "add_path",
        "Add a path along a line, like MicroVerse's Spline Path: it flattens the ground to the line's height, paints a layer along it " +
        "and keeps scatters' trees off it. Points take the terrain's current height unless given as x,z,y. Returns its id and settings.")]
    public static string AddPath(
        [CliArg("points", "x,z;x,z;... world metres (x,z,y to set the line's height there); at least two", Required = true)] string points = "",
        [CliArg("name", "Name for the path (default Path)")] string name = "",
        [CliArg("width", "Path width in metres (default 3)")] string width = "",
        [CliArg("tension", "0 round curve .. 1 straight lines between the points (default 0.25)")] string tension = "",
        [CliArg("height", "offset,falloff: metres above (+) or below (-) the line, and bank width (default -0.15,4); or off")] string height = "",
        [CliArg("layer", "Terrain layer painted along it (see terrain layers), or none. Default: a dirt/path/trail/mud layer if the project has one")] string layer = "",
        [CliArg("texture_falloff", "Metres over which the paint fades past the path's edge (default 1)")] string textureFalloff = "",
        [CliArg("embankment", "Layer,width: a layer on strips either side, each this many metres wide; or none")] string embankment = "",
        [CliArg("noise", "0..1: breaks up the painted edge (default 0.4)")] string noise = "",
        [CliArg("clear_trees", "margin,falloff: keep trees this many metres past the edge, coming back over falloff (default 2,3); or off")] string clearTrees = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (!ParsePathPoints(stack, points, out List<Vector3> pts, out string error)) return error;
        PathStamp path = TerrainStackSetup.AddPath(stack, pts, 3f, 0.25f, name == "" ? null : name);
        string result = SetPath(path.id, "", "", width, tension, height, layer, textureFalloff, embankment, noise, clearTrees, "");
        if (result.StartsWith("error")) { Object.DestroyImmediate(path.gameObject); TerrainStackCompositor.Rebuild(stack); TerrainStackScatterer.Run(stack); }
        return result;
    }

    [CliCommand(G, "set_path", "Change an existing path. Leave an argument out to keep its value. Returns its new state.")]
    public static string SetPath(
        [CliArg("path", "The path's id (from terrain describe), its index among paths, or its name if only one has it", Required = true)] string path = "",
        [CliArg("name", "New name")] string name = "",
        [CliArg("points", "Replace its line: x,z;x,z;... (x,z,y to set the height)")] string points = "",
        [CliArg("width", "Path width in metres")] string width = "",
        [CliArg("tension", "0 round .. 1 straight lines")] string tension = "",
        [CliArg("height", "offset,falloff in metres, or off")] string height = "",
        [CliArg("layer", "Terrain layer painted along it, or none")] string layer = "",
        [CliArg("texture_falloff", "Metres over which the paint fades past the edge")] string textureFalloff = "",
        [CliArg("embankment", "Layer,width, or none")] string embankment = "",
        [CliArg("noise", "0..1 edge break-up")] string noise = "",
        [CliArg("clear_trees", "margin,falloff in metres, or off")] string clearTrees = "",
        [CliArg("enabled", "true | false: switch it on or off without deleting it")] string enabled = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (!Resolve(TerrainStackSetup.Paths(stack), path, "path", out PathStamp p, out string error)) return error;

        // Check everything before changing anything.
        List<Vector3> pts = null;
        if (points != "" && !ParsePathPoints(stack, points, out pts, out error)) return error;
        if (!ParseFilter(height, 2, 2, out float[] h)) return "error: height wants offset,falloff or off";
        if (!ParseFilter(clearTrees, 2, 2, out float[] clear)) return "error: clear_trees wants margin,falloff or off";
        TerrainLayer paint = p.layer;
        if (layer != "") { paint = null; if (!IsOff(layer) && !FindLayer(layer, out paint)) return "error: no terrain layer named '" + layer + "'; run terrain layers"; }
        TerrainLayer bank = p.embankmentLayer;
        float bankWidth = p.embankmentWidth;
        if (embankment != "")
        {
            bank = null;
            if (!IsOff(embankment))
            {
                string[] parts = embankment.Split(',');
                if (!FindLayer(parts[0].Trim(), out bank)) return "error: no terrain layer named '" + parts[0].Trim() + "'; run terrain layers";
                if (parts.Length > 1) bankWidth = Mathf.Max(0f, float.Parse(parts[1], Inv));
            }
        }

        TerrainSpline line = p.Spline;
        Undo.RecordObjects(new Object[] { p, line, p.gameObject, p.transform }, "Set Path");
        if (name != "") p.name = name;
        if (pts != null)
        {
            Vector3 centre = Vector3.zero;
            foreach (Vector3 v in pts) centre += v;
            centre /= pts.Count;
            p.transform.position = centre;
            line.points = pts.Select(v => v - centre).ToList();
        }
        if (width != "") p.width = Mathf.Max(0.5f, float.Parse(width, Inv));
        if (tension != "") line.tension = Mathf.Clamp01(float.Parse(tension, Inv));
        if (height != "") { p.shapeHeight = h != null; if (h != null) { p.heightOffset = h[0]; p.heightFalloff = Mathf.Max(0f, h[1]); } }
        p.layer = paint;
        if (textureFalloff != "") p.textureFalloff = Mathf.Max(0f, float.Parse(textureFalloff, Inv));
        p.embankmentLayer = bank;
        p.embankmentWidth = bankWidth;
        if (noise != "") p.noise = Mathf.Clamp01(float.Parse(noise, Inv));
        if (clearTrees != "") { p.clearTrees = clear != null; if (clear != null) { p.clearMargin = Mathf.Max(0f, clear[0]); p.clearFalloff = Mathf.Max(0f, clear[1]); } }
        if (enabled != "") p.gameObject.SetActive(bool.Parse(enabled));
        line.closed = false;
        line.width = p.width;
        EditorUtility.SetDirty(p);
        EditorUtility.SetDirty(line);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(p.gameObject.scene);
        TerrainStackCompositor.Rebuild(stack);
        TerrainStackScatterer.Run(stack);
        return PathLine(p);
    }

    [CliCommand(G, "drop_path", "Set a path's points to the height of the ground under them, as if it had just been drawn there " +
        "(the ground without this path's own flattening). Use after moving points or reshaping the ground under it. Returns its new state.")]
    public static string DropPath(
        [CliArg("path", "The path's id (from terrain describe), its index among paths, or its name if only one has it", Required = true)] string path = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (!Resolve(TerrainStackSetup.Paths(stack), path, "path", out PathStamp p, out string error)) return error;
        int dropped = TerrainStackSetup.DropPathOntoTerrain(stack, p);
        TerrainStackCompositor.Rebuild(stack);
        TerrainStackScatterer.Run(stack);
        int off = p.Spline.points.Count - dropped;
        return PathLine(p) + (off > 0 ? "\n" + off + " point(s) are off the terrain and kept their height" : "");
    }

    /// <summary>"x,z;x,z" or "x,z,y;..." into world points; a point without a height takes the terrain's height there now.</summary>
    private static bool ParsePathPoints(TerrainStack stack, string value, out List<Vector3> points, out string error)
    {
        points = new List<Vector3>();
        error = null;
        foreach (string pair in value.Split(new[] { ';' }, System.StringSplitOptions.RemoveEmptyEntries))
        {
            string[] v = pair.Split(',');
            if (v.Length < 2 || v.Length > 3) { error = "error: path point '" + pair + "' is not x,z or x,z,y"; return false; }
            float x = float.Parse(v[0], Inv), z = float.Parse(v[1], Inv);
            float y = v.Length == 3 ? float.Parse(v[2], Inv) : GroundAt(stack, x, z);
            points.Add(new Vector3(x, y, z));
        }
        if (points.Count < 2) { error = "error: a path needs at least two points"; return false; }
        return true;
    }

    private static float GroundAt(TerrainStack stack, float x, float z)
    {
        foreach (Terrain t in stack.terrains)
        {
            if (t == null || t.terrainData == null) continue;
            Vector3 o = t.transform.position, size = t.terrainData.size;
            if (x >= o.x && x <= o.x + size.x && z >= o.z && z <= o.z + size.z) return t.SampleHeight(new Vector3(x, 0f, z)) + o.y;
        }
        return stack.groundLevel;
    }

    private static string PathLine(PathStamp p)
    {
        TerrainSpline line = p.Spline;
        float length = 0f;
        List<Vector3> curve = line.Curve(2f);
        for (int i = 1; i < curve.Count; i++) length += Vector3.Distance(curve[i - 1], curve[i]);
        return p.id + "  " + p.name + (p.isActiveAndEnabled ? "" : " (off)") + "  " + line.points.Count + " points, " + F(Mathf.Round(length)) + " m long, " + F(p.width) + " m wide" +
               (p.shapeHeight ? "  height offset " + F(p.heightOffset) + " banks " + F(p.heightFalloff) : "  height off") +
               "  paint " + (p.layer != null ? p.layer.name : "none") + " fade " + F(p.textureFalloff) +
               (p.embankmentLayer != null ? "  embankment " + p.embankmentLayer.name + " " + F(p.embankmentWidth) : "") +
               "  noise " + F(p.noise) + (p.clearTrees ? "  clears trees +" + F(p.clearMargin) + " fade " + F(p.clearFalloff) : "  keeps trees");
    }

    [CliCommand(G, "bake_billboards",
        "Bake a billboard from each prefab's own model and add it as the prefab's last LOD (two crossed cards, ASTC 6x6 on Quest). " +
        "Prefabs " + "3" + " m and taller get one by themselves when scattered; this bakes on demand, or again.")]
    public static string BakeBillboards(
        [CliArg("prefabs", "Prefab names, comma separated; 'all' for the whole scatter library; 'scattered' for every prefab in a scatter", Required = true)] string prefabs = "",
        [CliArg("force", "Bake again even where a billboard exists")] bool force = true,
        [CliArg("style", "crossed (two fixed cards, default) | facing (one card turning to the camera); remembered for later bakes")] string style = "",
        [CliArg("depth_shade", "0..1: how much darker the back of the tree is than its front, crossed cards only (default 0 = none); remembered")] string depthShade = "")
    {
        if (depthShade != "") TreeBillboards.DepthShade = float.Parse(depthShade, Inv);
        if (style != "")
        {
            if (!System.Enum.TryParse(style, true, out TreeBillboards.Style chosen)) return "error: style is crossed or facing";
            TreeBillboards.CurrentStyle = chosen;
        }
        List<GameObject> targets;
        if (prefabs.Equals("all", System.StringComparison.OrdinalIgnoreCase)) targets = TerrainStackSetup.ScatterLibrary();
        else if (prefabs.Equals("scattered", System.StringComparison.OrdinalIgnoreCase))
        {
            TerrainStack stack = TerrainStackSetup.FindStack();
            if (stack == null) return NoStack;
            targets = TerrainStackSetup.Scatters(stack).SelectMany(s => s.items).Select(i => i.prefab).Where(p => p != null).Distinct().ToList();
        }
        else
        {
            if (!ParseItems(prefabs, out List<TreeScatter.Item> items, out string error)) return error;
            targets = items.Select(i => i.prefab).ToList();
        }
        var log = new List<string>();
        foreach (GameObject prefab in targets)
            if (force || !TreeBillboards.HasBillboard(prefab)) log.Add(TreeBillboards.Bake(prefab));
        TerrainStack current = TerrainStackSetup.FindStack();
        if (current != null) { TerrainStackCompositor.Rebuild(current); TerrainStackScatterer.Run(current); }
        return log.Count == 0 ? "nothing to bake" : string.Join("\n", log);
    }

    [CliCommand(G, "lod_fade",
        "How gradually trees dissolve between detail levels and into their billboard. Without --width, reports each prefab's fade bands in metres.")]
    public static string LodFade(
        [CliArg("prefabs", "Prefab names, comma separated; 'all' for the whole scatter library; 'scattered' (default) for every prefab in a scatter")] string prefabs = "scattered",
        [CliArg("width", "0..1: share of each level's distance range it fades over, on its near side (default 0.5); 0 = a short timed fade at the switch point instead. Remembered for later bakes")] string width = "")
    {
        List<GameObject> targets;
        if (prefabs.Equals("all", System.StringComparison.OrdinalIgnoreCase)) targets = TerrainStackSetup.ScatterLibrary();
        else if (prefabs.Equals("scattered", System.StringComparison.OrdinalIgnoreCase))
        {
            TerrainStack stack = TerrainStackSetup.FindStack();
            if (stack == null) return NoStack;
            targets = TerrainStackSetup.Scatters(stack).SelectMany(s => s.items).Select(i => i.prefab).Where(p => p != null).Distinct().ToList();
        }
        else
        {
            if (!ParseItems(prefabs, out List<TreeScatter.Item> items, out string error)) return error;
            targets = items.Select(i => i.prefab).ToList();
        }
        if (width != "") TreeBillboards.FadeWidth = float.Parse(width, Inv);
        var log = new List<string>();
        foreach (GameObject prefab in targets.Where(p => p != null && p.GetComponent<LODGroup>() != null))
        {
            if (width != "")
            {
                string path = AssetDatabase.GetAssetPath(prefab);
                GameObject root = PrefabUtility.LoadPrefabContents(path);
                try
                {
                    TreeBillboards.UseCrossFade(root.GetComponent<LODGroup>(), TreeBillboards.FadeWidth);
                    PrefabUtility.SaveAsPrefabAsset(root, path);
                }
                finally { PrefabUtility.UnloadPrefabContents(root); }
            }
            GameObject saved = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GetAssetPath(prefab));
            log.Add(saved.name + ": " + TreeBillboards.FadeBands(saved.GetComponent<LODGroup>()));
        }
        if (width != "")
            foreach (Terrain t in Object.FindObjectsByType<Terrain>(FindObjectsSortMode.None)) { t.terrainData.RefreshPrototypes(); t.Flush(); }
        return log.Count == 0 ? "no prefabs with detail levels" : "fade width " + TreeBillboards.FadeWidth.ToString("0.##", Inv) +
               " (distances at LOD bias 1, 90 degree view)\n" + string.Join("\n", log);
    }

    /// <summary>"Spruce_A, Spruce_B:2" -> items, with the prefabs found in the scatter library.</summary>
    private static bool ParseItems(string value, out List<TreeScatter.Item> items, out string error)
    {
        items = new List<TreeScatter.Item>();
        error = null;
        List<GameObject> library = TerrainStackSetup.ScatterLibrary();
        const System.StringComparison ignoreCase = System.StringComparison.OrdinalIgnoreCase;
        foreach (string part in value.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0))
        {
            string prefabName = part;
            float weight = 1f;
            int colon = part.LastIndexOf(':');
            if (colon > 0 && float.TryParse(part.Substring(colon + 1), NumberStyles.Float, Inv, out float w)) { prefabName = part.Substring(0, colon).Trim(); weight = Mathf.Max(0f, w); }
            GameObject prefab = library.FirstOrDefault(p => string.Equals(p.name, prefabName, ignoreCase))
                                ?? library.FirstOrDefault(p => string.Equals(TerrainStackSetup.PrefabName(p), prefabName, ignoreCase))
                                ?? library.FirstOrDefault(p => p.name.IndexOf(prefabName, ignoreCase) >= 0);
            if (prefab == null) { error = "error: no scatterable prefab named '" + prefabName + "'; run terrain scatter_library"; return false; }
            items.Add(new TreeScatter.Item { prefab = prefab, weight = weight });
        }
        if (items.Count == 0) { error = "error: give at least one prefab"; return false; }
        return true;
    }

    /// <summary>A scatter on one line.</summary>
    private static string ScatterLine(TreeScatter s)
    {
        Vector3 p = s.transform.position, scale = s.transform.lossyScale;
            int placed = s.placed;
        string where = s.UsesSpline
            ? (s.spline.closed ? "drawn area" : "drawn line " + F(s.spline.width) + " m wide") + " of " + s.spline.points.Count + " points round " + F(p.x) + "," + F(p.z) + "  fade " + F(s.spline.edgeFade) + " m"
            : s.area == TextureStamp.Area.Everywhere
            ? "everywhere"
            : s.area.ToString().ToLowerInvariant() + " at " + F(p.x) + "," + F(p.z) + "  size " + F(Mathf.Abs(scale.x)) + "x" + F(Mathf.Abs(scale.z)) + "  falloff " + F(s.falloffRange);
        return s.id + "  " + s.name + (s.isActiveAndEnabled ? "" : " (off)") + "  " + placed + " trees  [" +
               string.Join(", ", s.items.Select(i => (i.prefab != null ? i.prefab.name : "none") + (Mathf.Approximately(i.weight, 1f) ? "" : ":" + F(i.weight)) + " x" + F(i.scale.x) + "-" + F(i.scale.y))) + "]" +
               "  density " + F(s.density) + " (~" + F(Mathf.Round(TerrainStackScatterer.PerHectare(s.density, s.spacing))) + "/ha)  spacing " + F(s.spacing) + "  seed " + s.seed + "  " + where +
               (s.heightFilter ? "  height " + F(s.heightRange.x) + ".." + F(s.heightRange.y) + " fade " + F(s.heightSmoothing) : "") +
               (s.slopeFilter ? "  slope " + F(s.slopeRange.x) + ".." + F(s.slopeRange.y) + " fade " + F(s.slopeSmoothing) : "") +
               (s.noise ? "  noise patch " + F(s.noiseScale) + " amount " + F(s.noiseAmount) : "") +
               (s.textureFilter != TreeScatter.TextureMode.Off ? "  ground " + (s.textureFilter == TreeScatter.TextureMode.OnlyOn ? "only:" : "not:") + string.Join(",", s.layers.Where(l => l != null).Select(l => l.name)) : "") +
               (s.avoidWater ? "" : "  in water too") + (s.clearTrees != TreeClearing.Off ? "  clears " + s.clearTrees.ToString().ToLowerInvariant() : "");
    }

    [CliCommand(G, "organize",
        "File everything under the stack into its folders now (\"Height Stamps\", \"Texture Stamps\"), keeping the order stamps are applied in. " +
        "This also happens by itself after every Hierarchy change.")]
    public static string Organize()
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        int moved = TerrainStackOrganizer.Organize(stack);
        TerrainStackCompositor.Rebuild(stack);
        var sb = new StringBuilder("moved " + moved + " object(s)");
        foreach (Transform child in stack.transform)
            sb.Append('\n').Append(child.name).Append(child.TryGetComponent(out TerrainStackFolder f) ? "  (" + f.kind.ToString().ToLowerInvariant() + " folder, " + child.childCount + " inside)" : "");
        return sb.ToString();
    }

    [CliCommand(G, "water",
        "Give the terrain water at a level: a plane over the whole terrain with the Water Lake (Mobile) material, whose shallow-to-deep shading " +
        "comes from a depth map baked from the terrain. Run again to move the water. The depth map re-bakes by itself when the terrain changes.")]
    public static string Water(
        [CliArg("level", "World height of the water surface in metres", Required = true)] float level = 0f,
        [CliArg("remove", "Delete the water instead")] bool remove = false)
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (remove)
        {
            if (stack.water == null) return "no water";
            Undo.RecordObject(stack, "Remove Water");
            Undo.DestroyObjectImmediate(stack.water.gameObject);
            stack.water = null;
            EditorUtility.SetDirty(stack);
            return "water removed";
        }
        Renderer water = TerrainStackWater.CreateOrMove(stack, level);
        TerrainStackCompositor.Rebuild(stack);
        Vector3 s = water.bounds.size;
        return water.name + " at level " + F(level) + ", " + F(s.x) + " x " + F(s.z) + " m, material " + AssetDatabase.GetAssetPath(water.sharedMaterial) +
               "\ndepth map " + TerrainStackWater.Bake(stack);
    }

    [CliCommand(G, "rebuild", "Rebuild the terrain from the stack now.")]
    public static string Rebuild()
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return "no Terrain Stack in the scene";
        TerrainStackCompositor.Rebuild(stack);
        return "rebuilt from " + TerrainStackCompositor.LastStampCount + " stamp(s) in " + TerrainStackCompositor.LastMilliseconds.ToString("0.0", Inv) + " ms";
    }

    // ------------------------------------------------------------------ sculpting

    [CliCommand(G, "add_sculpt",
        "Add an empty sculpt layer at the end of the height stamps, covering the whole terrain, and make it the one brush strokes go into. " +
        "Sculpting with Unity's terrain brushes then lands in it (a layer is also made by itself on the first stroke). Returns its id and name.")]
    public static string AddSculpt([CliArg("name", "Name for the layer")] string name = "Sculpt")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        SculptStamp layer = TerrainStackSculpt.AddLayer(stack, name);
        TerrainStackSculpt.SetTarget(stack, layer);
        return layer.id + "  " + layer.name + "  " + layer.sculpt.width + " x " + layer.sculpt.height + " texels, " +
               F(layer.transform.lossyScale.x) + " x " + F(layer.transform.lossyScale.z) + " m";
    }

    [CliCommand(G, "sculpt",
        "Sculpt like a round brush: raise (amount > 0) or lower (amount < 0) the ground around a point, easing out to the radius, " +
        "then keep it in the sculpt target layer (made if there is none). Use add_sculpt / sculpt_target to choose the layer.")]
    public static string Sculpt(
        [CliArg("at", "World x,z of the brush centre", Required = true)] string at = "",
        [CliArg("radius", "Brush radius in metres")] float radius = 20f,
        [CliArg("amount", "Metres to raise at the centre; negative lowers")] float amount = -5f)
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        Vector3 c = ParsePosition(at, 0f);
        var touched = new List<Terrain>();
        foreach (Terrain terrain in stack.terrains)
        {
            if (terrain == null || terrain.terrainData == null) continue;
            TerrainData data = terrain.terrainData;
            Vector3 o = terrain.transform.position, s = data.size;
            int res = data.heightmapResolution;
            float spacing = s.x / (res - 1);
            int x0 = Mathf.Max(0, Mathf.FloorToInt((c.x - radius - o.x) / spacing)), x1 = Mathf.Min(res - 1, Mathf.CeilToInt((c.x + radius - o.x) / spacing));
            int z0 = Mathf.Max(0, Mathf.FloorToInt((c.z - radius - o.z) / spacing)), z1 = Mathf.Min(res - 1, Mathf.CeilToInt((c.z + radius - o.z) / spacing));
            if (x1 < x0 || z1 < z0) continue;
            float[,] h = data.GetHeights(x0, z0, x1 - x0 + 1, z1 - z0 + 1);
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    float d = Vector2.Distance(new Vector2(o.x + x * spacing, o.z + z * spacing), new Vector2(c.x, c.z)) / Mathf.Max(radius, 0.01f);
                    if (d >= 1f) continue;
                    float k = 1f - d;
                    k = k * k * (3f - 2f * k);
                    h[z - z0, x - x0] = Mathf.Clamp01(h[z - z0, x - x0] + amount * k / s.y);
                }
            data.SetHeights(x0, z0, h);
            touched.Add(terrain);
        }
        if (touched.Count == 0) return "error: " + at + " is not over the stack's terrain";
        return TerrainStackSculpt.Capture(stack, touched, true);
    }

    [CliCommand(G, "sculpt_capture",
        "Keep whatever the terrain differs from the stack by (hand sculpting not captured yet) in the sculpt target layer, as a stroke would. " +
        "Use it to adopt sculpting done before sculpt layers existed.")]
    public static string SculptCapture()
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        TerrainStackCompositor.FlushPendingSync();
        return TerrainStackSculpt.Capture(stack, stack.terrains.Where(t => t != null && t.terrainData != null).ToList(), true);
    }

    [CliCommand(G, "sculpt_target", "Make a sculpt layer the one brush strokes go into ('none': the last sculpt layer).")]
    public static string SculptTarget([CliArg("stamp", "The sculpt layer's id, index or name, or 'none'", Required = true)] string stamp = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (IsOff(stamp)) { TerrainStackSculpt.SetTarget(stack, null); return "strokes go into the last sculpt layer"; }
        if (!Resolve(stack, stamp, out HeightStamp s, out string error)) return error;
        if (!(s is SculptStamp layer)) return "error: '" + s.name + "' is not a sculpt layer";
        TerrainStackSculpt.SetTarget(stack, layer);
        return "strokes go into '" + layer.name + "' (" + layer.id + ")";
    }

    [CliCommand(G, "sculpt_clear", "Remove all the sculpting in a sculpt layer (the layer stays). Cannot be undone.")]
    public static string SculptClear([CliArg("stamp", "The sculpt layer's id, index or name", Required = true)] string stamp = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (!Resolve(stack, stamp, out HeightStamp s, out string error)) return error;
        if (!(s is SculptStamp layer)) return "error: '" + s.name + "' is not a sculpt layer";
        TerrainStackSculpt.Clear(layer);
        TerrainStackCompositor.Rebuild(stack);
        return "cleared '" + layer.name + "'";
    }

    // ------------------------------------------------------------------ noise stamps

    [CliCommand(G, "add_noise",
        "Add a noise stamp at the end of the height stamps: a height stamp whose heightmap is a procedural noise (MicroVerse's kinds: " +
        "simple, fbm, worley, worm, wormfbm, texture). Its black (noise 0) sits at the position's y, white (1) height metres above; the noise " +
        "is clamped to 0..1. Mounds in a marsh: --type worley --mode max, y just under the bed, amplitude up and balance down. Returns its id and name.")]
    public static string AddNoise(
        [CliArg("type", "simple | fbm | worley | worm | wormfbm | texture")] string type = "fbm",
        [CliArg("position", "World x,z of the centre (black at ground level), or x,y,z to set the height of black")] string position = "",
        [CliArg("size", "Footprint in metres: one number, or x,z")] string size = "300",
        [CliArg("height", "Metres from black to white")] float height = 5f,
        [CliArg("rotation", "Degrees round the vertical")] float rotation = 0f,
        [CliArg("mode", "override | add | subtract | max | min | multiply")] string mode = "add",
        [CliArg("falloff", "none | box | radial")] string falloff = "radial",
        [CliArg("falloff_range", "0 hard edge .. 1 fades to the centre")] float falloffRange = 0.3f,
        [CliArg("noise_size", "Metres per feature (a Worley cell, a blob, one texture tile): MicroVerse's frequency, the other way up")] string noiseSize = "",
        [CliArg("amplitude", "Contrast round the middle; above 1 pushes values past 0 and 1, negative inverts")] string amplitude = "",
        [CliArg("balance", "Shift towards white (+) or black (-)")] string balance = "",
        [CliArg("space", "world (the stamp moves through fixed noise) | stamp (the noise moves with the stamp)")] string space = "",
        [CliArg("offset", "Move the noise: x,z metres")] string offset = "",
        [CliArg("seed", "Another seed gives another noise with the same look")] string seed = "",
        [CliArg("octaves", "fbm / wormfbm: layers of detail, 1..8")] string octaves = "",
        [CliArg("lacunarity", "fbm / wormfbm: how much finer each layer is (2)")] string lacunarity = "",
        [CliArg("gain", "fbm / wormfbm: how much weaker each layer is (0.5)")] string gain = "",
        [CliArg("jitter", "worley: 0 a regular grid of bumps .. 1 fully random")] string jitter = "",
        [CliArg("texture", "texture: a greyscale texture's name (library heightmap or any Texture2D in the project)")] string texture = "",
        [CliArg("name", "Name for the stamp")] string name = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (!System.Enum.TryParse(mode, true, out HeightStamp.BlendMode blend)) return "error: unknown mode '" + mode + "'";
        if (!System.Enum.TryParse(falloff, true, out HeightStamp.FalloffShape shape)) return "error: unknown falloff '" + falloff + "'";
        var noise = new NoiseSettings();
        string error = ApplyNoiseArgs(noise, type, space, noiseSize, amplitude, balance, offset, seed, octaves, lacunarity, gain, jitter, texture);
        if (error != null) return error;
        Vector3 at = TerrainStackSetup.DefaultStampPosition(stack);
        at.y = stack.groundLevel;
        if (position != "") at = ParsePosition(position, stack.groundLevel);
        float[] v = size.Split(',').Select(p => float.Parse(p, Inv)).ToArray();

        NoiseStamp stamp = TerrainStackSetup.AddNoiseStamp(stack, noise, at, new Vector2(v[0], v.Length > 1 ? v[1] : v[0]), height, blend);
        stamp.transform.rotation = Quaternion.Euler(0f, rotation, 0f);
        stamp.falloff = shape;
        stamp.falloffRange = Mathf.Clamp01(falloffRange);
        if (name != "") stamp.name = name;
        TerrainStackCompositor.Rebuild(stack);
        return stamp.id + "  " + stamp.name + "  [noise " + stamp.noise + "]";
    }

    [CliCommand(G, "set_noise",
        "Change a noise stamp's noise. Leave an argument out to keep its value. Placement, height, mode, falloff, opacity and so on: terrain set_stamp.")]
    public static string SetNoise(
        [CliArg("stamp", "The noise stamp's id, index or name", Required = true)] string stamp = "",
        [CliArg("type", "simple | fbm | worley | worm | wormfbm | texture")] string type = "",
        [CliArg("noise_size", "Metres per feature")] string noiseSize = "",
        [CliArg("amplitude", "Contrast round the middle; negative inverts")] string amplitude = "",
        [CliArg("balance", "Shift towards white (+) or black (-)")] string balance = "",
        [CliArg("space", "world | stamp")] string space = "",
        [CliArg("offset", "Move the noise: x,z metres")] string offset = "",
        [CliArg("seed", "Another seed gives another noise with the same look")] string seed = "",
        [CliArg("octaves", "fbm / wormfbm: layers of detail, 1..8")] string octaves = "",
        [CliArg("lacunarity", "fbm / wormfbm: how much finer each layer is")] string lacunarity = "",
        [CliArg("gain", "fbm / wormfbm: how much weaker each layer is")] string gain = "",
        [CliArg("jitter", "worley: 0 grid .. 1 random")] string jitter = "",
        [CliArg("texture", "texture: a greyscale texture's name, or 'none'")] string texture = "",
        [CliArg("shape_terrain", "false: leave the terrain alone and only show the noise overlay; true: apply it")] string shapeTerrain = "",
        [CliArg("scale_with_stamp", "stamp space: true stretches the noise when the stamp is scaled (size measured at its footprint now); false keeps features in metres")] string scaleWithStamp = "")
    {
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return NoStack;
        if (!Resolve(stack, stamp, out HeightStamp s, out string error)) return error;
        if (!(s is NoiseStamp ns)) return "error: '" + s.name + "' is not a noise stamp";
        bool shape = ns.shapeTerrain;
        if (shapeTerrain != "" && !bool.TryParse(shapeTerrain, out shape)) return "error: --shape_terrain is true or false";
        bool scaleWith = ns.noise.scaleWithStamp;
        if (scaleWithStamp != "" && !bool.TryParse(scaleWithStamp, out scaleWith)) return "error: --scale_with_stamp is true or false";
        // Work on a copy so a bad argument leaves the stamp as it was.
        var copy = JsonUtility.FromJson<NoiseSettings>(JsonUtility.ToJson(ns.noise));
        copy.texture = ns.noise.texture;
        error = ApplyNoiseArgs(copy, type, space, noiseSize, amplitude, balance, offset, seed, octaves, lacunarity, gain, jitter, texture);
        if (error != null) return error;
        Undo.RecordObject(ns, "Set Noise");
        if (scaleWith && (!copy.scaleWithStamp || copy.scaleReference.x <= 0.001f)) copy.scaleReference = ns.Size;
        copy.scaleWithStamp = scaleWith;
        ns.noise = copy;
        ns.shapeTerrain = shape;
        EditorUtility.SetDirty(ns);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(ns.gameObject.scene);
        TerrainStackCompositor.Rebuild(stack);
        return ns.id + "  " + ns.name + "  [noise " + ns.noise + "]" + (ns.shapeTerrain ? "" : "  (not shaping the terrain)");
    }

    /// <summary>Set the noise fields that were given; null, or the error for the first bad one (then nothing is set).</summary>
    private static string ApplyNoiseArgs(NoiseSettings n, string type, string space, string size, string amplitude, string balance, string offset,
        string seed, string octaves, string lacunarity, string gain, string jitter, string texture)
    {
        NoiseSettings.Type t = n.type;
        if (type != "" && (!System.Enum.TryParse(type, true, out t) || int.TryParse(type, out _))) return "error: type wants simple, fbm, worley, worm, wormfbm or texture";
        NoiseSettings.Space sp = n.space;
        if (space != "" && (!System.Enum.TryParse(space, true, out sp) || int.TryParse(space, out _))) return "error: space wants world or stamp";
        Texture2D tex = n.texture;
        if (texture != "")
        {
            if (IsNone(texture)) tex = null;
            else if (!FindHeightmap(texture, out tex) && !FindTexture(texture, out tex)) return "error: no texture named '" + texture + "'";
        }
        if (t == NoiseSettings.Type.Texture && tex == null) return "error: a texture noise needs --texture";
        n.type = t;
        n.space = sp;
        n.texture = tex;
        if (size != "") n.size = Mathf.Max(0.1f, float.Parse(size, Inv));
        if (amplitude != "") n.amplitude = float.Parse(amplitude, Inv);
        if (balance != "") n.balance = float.Parse(balance, Inv);
        if (offset != "") { float[] o = offset.Split(',').Select(p => float.Parse(p, Inv)).ToArray(); n.offset = new Vector2(o[0], o.Length > 1 ? o[1] : 0f); }
        if (seed != "") n.seed = int.Parse(seed, Inv);
        if (octaves != "") n.octaves = Mathf.Clamp(int.Parse(octaves, Inv), 1, 8);
        if (lacunarity != "") n.lacunarity = Mathf.Clamp(float.Parse(lacunarity, Inv), 1.2f, 4f);
        if (gain != "") n.gain = Mathf.Clamp(float.Parse(gain, Inv), 0.1f, 0.9f);
        if (jitter != "") n.jitter = Mathf.Clamp01(float.Parse(jitter, Inv));
        return null;
    }

    private static bool FindTexture(string name, out Texture2D texture)
    {
        texture = AssetDatabase.FindAssets(name + " t:Texture2D")
            .Select(g => AssetDatabase.LoadAssetAtPath<Texture2D>(AssetDatabase.GUIDToAssetPath(g)))
            .FirstOrDefault(t => t != null && string.Equals(t.name, name, System.StringComparison.OrdinalIgnoreCase));
        return texture != null;
    }

    private static string NoiseJson(NoiseSettings n) =>
        "{\"type\":" + Q(n.type.ToString().ToLowerInvariant()) + ",\"space\":" + Q(n.space.ToString().ToLowerInvariant()) +
        ",\"size\":" + F(n.size) + ",\"amplitude\":" + F(n.amplitude) + ",\"balance\":" + F(n.balance) +
        ",\"offset\":[" + F(n.offset.x) + "," + F(n.offset.y) + "],\"seed\":" + n.seed +
        ",\"octaves\":" + n.octaves + ",\"lacunarity\":" + F(n.lacunarity) + ",\"gain\":" + F(n.gain) + ",\"jitter\":" + F(n.jitter) +
        ",\"texture\":" + (n.texture != null ? Q(n.texture.name) : "null") +
        (n.space == NoiseSettings.Space.Stamp ? ",\"scaleWithStamp\":" + (n.ScalesWithStamp ? "true" : "false") +
            (n.ScalesWithStamp ? ",\"scaleReference\":[" + F(n.scaleReference.x) + "," + F(n.scaleReference.y) + "]" : "") : "") + "}";

    /// <summary>What a stamp's shape comes from, for one-line listings: its heightmap, its noise, or flat.</summary>
    private static string StampSource(HeightStamp s) =>
        s is NoiseStamp ns ? "noise " + ns.noise : s.heightmap != null ? s.heightmap.name : "flat";

    // ------------------------------------------------------------------ helpers

    private static bool Resolve(TerrainStack stack, string reference, out HeightStamp stamp, out string error) =>
        Resolve(TerrainStackSetup.EnsureIds(stack), reference, "stamp", out stamp, out error);

    /// <summary>Find a stamp by id, then by index, then by name; a name must match exactly one stamp.</summary>
    private static bool Resolve<T>(List<T> stamps, string reference, string kind, out T stamp, out string error) where T : TerrainStamp
    {
        error = null;
        stamp = stamps.FirstOrDefault(s => s.id == reference);
        if (stamp != null) return true;
        if (int.TryParse(reference, NumberStyles.Integer, Inv, out int index))
        {
            if (index >= 0 && index < stamps.Count) { stamp = stamps[index]; return true; }
            error = "error: no " + kind + " at index " + index + "; the stack has " + stamps.Count;
            return false;
        }
        List<T> named = stamps.Where(s => string.Equals(s.name, reference, System.StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count == 1) { stamp = named[0]; return true; }
        error = named.Count == 0
            ? "error: no " + kind + " with id, index or name '" + reference + "'; run terrain describe"
            : "error: " + named.Count + " " + kind + "s are named '" + reference + "'; use an id: " + string.Join(", ", named.Select(s => s.id));
        return false;
    }

    private static bool FindHeightmap(string name, out Texture2D texture)
    {
        List<Texture2D> library = TerrainStackSetup.Library();
        // Exact name first, then the name without its "_Heightmap" suffix, then a prefix, then anywhere in the name:
        // "Mountain01" must find Mountain01_Heightmap, not Flat_Mountain01_Heightmap.
        const System.StringComparison ignoreCase = System.StringComparison.OrdinalIgnoreCase;
        texture = library.FirstOrDefault(t => string.Equals(t.name, name, ignoreCase))
                  ?? library.FirstOrDefault(t => string.Equals(t.name, name + "_Heightmap", ignoreCase))
                  ?? library.FirstOrDefault(t => t.name.StartsWith(name, ignoreCase))
                  ?? library.FirstOrDefault(t => t.name.IndexOf(name, ignoreCase) >= 0);
        return texture != null;
    }

    private static bool IsOff(string value) => value.Equals("off", System.StringComparison.OrdinalIgnoreCase) || value.Equals("none", System.StringComparison.OrdinalIgnoreCase);

    private static bool IsNone(string value) => value.Equals("none", System.StringComparison.OrdinalIgnoreCase) || value.Equals("flat", System.StringComparison.OrdinalIgnoreCase);

    private static Vector3 ParsePosition(string value, float defaultY)
    {
        float[] p = value.Split(',').Select(s => float.Parse(s, Inv)).ToArray();
        return p.Length >= 3 ? new Vector3(p[0], p[1], p[2]) : new Vector3(p[0], defaultY, p[1]);
    }

    private static string F(float value) => value.ToString("0.###", Inv);

    private static string V(Vector3 v) => "[" + F(v.x) + "," + F(v.y) + "," + F(v.z) + "]";

    private static string Q(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
