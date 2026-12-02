using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// The actions behind the Terrain Stack window and the <c>unity command terrain ...</c> commands: make a terrain and
/// its stack, add stamps, find the heightmaps to offer.
/// </summary>
public static class TerrainStackSetup
{
    public const string Root = "Assets/TerrainStack";
    public const string SandboxScenePath = "Assets/Scenes/TerrainStack.unity";

    /// <summary>Folders whose textures are offered as stamps.</summary>
    public static readonly string[] LibraryFolders =
    {
        "Assets/TerrainSampleAssets/Textures/Heightmaps",
        Root + "/Stamps",
    };

    /// <summary>The stack in the loaded scenes, if there is one.</summary>
    public static TerrainStack FindStack()
    {
        foreach (TerrainStack stack in TerrainStack.Active)
            if (stack != null) return stack;
        return Object.FindFirstObjectByType<TerrainStack>(FindObjectsInactive.Include);
    }

    /// <summary>
    /// Create a flat terrain and a stack that drives it. The terrain is sunk by <paramref name="depth"/> so that the
    /// bare ground sits at world height 0 with that much room to carve below it.
    /// </summary>
    public static TerrainStack CreateTerrainAndStack(float size = 1024f, float height = 600f, float depth = 100f, int resolution = 1025)
    {
        Scene scene = SceneManager.GetActiveScene();
        string folder = string.IsNullOrEmpty(scene.path) ? Root + "/Terrains" : Path.GetDirectoryName(scene.path).Replace('\\', '/');
        Directory.CreateDirectory(folder);
        string sceneName = string.IsNullOrEmpty(scene.name) ? "Untitled" : scene.name;
        string dataPath = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + sceneName + "_Terrain.asset");

        var data = new TerrainData { heightmapResolution = resolution };
        data.size = new Vector3(size, height, size); // after the resolution: changing that rescales the size
        AssetDatabase.CreateAsset(data, dataPath);

        GameObject terrainObject = Terrain.CreateTerrainGameObject(data);
        terrainObject.name = "Terrain";
        terrainObject.transform.position = new Vector3(-size * 0.5f, -depth, -size * 0.5f);
        var terrain = terrainObject.GetComponent<Terrain>();
        terrain.drawInstanced = true;
        Undo.RegisterCreatedObjectUndo(terrainObject, "Create Terrain Stack");

        TerrainStack stack = FindStack();
        if (stack == null)
        {
            var stackObject = new GameObject("Terrain Stack");
            stack = stackObject.AddComponent<TerrainStack>();
            stackObject.tag = "EditorOnly";
            Undo.RegisterCreatedObjectUndo(stackObject, "Create Terrain Stack");
        }
        else Undo.RecordObject(stack, "Create Terrain Stack");
        stack.terrains.RemoveAll(t => t == null);
        stack.terrains.Add(terrain);
        stack.groundLevel = 0f;
        EditorUtility.SetDirty(stack);

        TerrainStackCompositor.Rebuild(stack);
        EditorSceneManager.MarkSceneDirty(stack.gameObject.scene);
        return stack;
    }

    /// <summary>Add a stamp at the bottom of the stack's height folder (applied last), centred on a world position.</summary>
    public static HeightStamp AddStamp(TerrainStack stack, Texture2D heightmap, Vector3 position, float size = 300f, float height = 120f,
        HeightStamp.BlendMode mode = HeightStamp.BlendMode.Max)
    {
        var go = new GameObject(heightmap != null ? NiceName(heightmap.name) : "Plateau");
        Undo.RegisterCreatedObjectUndo(go, "Add Height Stamp");
        go.transform.SetParent(TerrainStackOrganizer.EnsureFolder(stack, TerrainStackFolder.Kind.Height), false);
        go.transform.position = position;
        go.transform.localScale = new Vector3(size, height, size);
        var stamp = go.AddComponent<HeightStamp>();
        stamp.heightmap = heightmap;
        stamp.mode = mode;
        EnsureIds(stack);
        EditorSceneManager.MarkSceneDirty(go.scene);
        return stamp;
    }

    /// <summary>Add a noise stamp at the bottom of the stack's height folder (applied last), its black at position Y.</summary>
    public static NoiseStamp AddNoiseStamp(TerrainStack stack, NoiseSettings noise, Vector3 position, Vector2 size, float height,
        HeightStamp.BlendMode mode = HeightStamp.BlendMode.Add)
    {
        var go = new GameObject(ObjectNames.NicifyVariableName(noise.type.ToString()) + " Noise");
        Undo.RegisterCreatedObjectUndo(go, "Add Noise Stamp");
        go.transform.SetParent(TerrainStackOrganizer.EnsureFolder(stack, TerrainStackFolder.Kind.Height), false);
        go.transform.position = position;
        go.transform.localScale = new Vector3(size.x, height, size.y);
        var stamp = go.AddComponent<NoiseStamp>();
        stamp.noise = noise;
        stamp.mode = mode;
        EnsureIds(stack);
        EditorSceneManager.MarkSceneDirty(go.scene);
        return stamp;
    }

    /// <summary>
    /// Every stamp in the stack, switched-off ones included, in the order they are applied; each with a unique id.
    /// Stamps made in the Hierarchy or by duplicating have no id (or a copied one) until this runs.
    /// </summary>
    public static List<HeightStamp> EnsureIds(TerrainStack stack)
    {
        AssignIds(stack);
        var stamps = new List<HeightStamp>();
        stack.GetAll(true, stamps);
        return stamps;
    }

    /// <summary>Every texture stamp in the stack, switched-off ones included, in the order they are applied; each with a unique id.</summary>
    public static List<TextureStamp> TextureStamps(TerrainStack stack)
    {
        AssignIds(stack);
        var stamps = new List<TextureStamp>();
        stack.GetAll(true, stamps);
        return stamps;
    }

    private static void AssignIds(TerrainStack stack)
    {
        var stamps = new List<TerrainStamp>();
        stack.GetAll(true, stamps);
        var seen = new HashSet<string>();
        foreach (TerrainStamp stamp in stamps)
        {
            if (!string.IsNullOrEmpty(stamp.id) && seen.Add(stamp.id)) continue;
            do stamp.id = System.Guid.NewGuid().ToString("N").Substring(0, 6);
            while (!seen.Add(stamp.id));
            EditorUtility.SetDirty(stamp);
        }
    }

    /// <summary>
    /// Add a texture stamp at the bottom of the stack (applied last, so over the others), or at the bottom of a group
    /// when one is given.
    /// </summary>
    public static TextureStamp AddTextureStamp(TerrainStack stack, TerrainLayer layer, Vector3 position, float size = 200f,
        TextureStamp.Area area = TextureStamp.Area.Everywhere, TextureGroup group = null)
    {
        var go = new GameObject(layer != null ? LayerName(layer) : "Texture");
        Undo.RegisterCreatedObjectUndo(go, "Add Texture Stamp");
        go.transform.SetParent(group != null ? group.transform : TerrainStackOrganizer.EnsureFolder(stack, TerrainStackFolder.Kind.Texture), false);
        go.transform.position = position;
        go.transform.localScale = new Vector3(size, 1f, size);
        var stamp = go.AddComponent<TextureStamp>();
        stamp.layer = layer;
        stamp.area = area;
        AssignIds(stack);
        EditorSceneManager.MarkSceneDirty(go.scene);
        return stamp;
    }

    // ------------------------------------------------------------------ tree scatters

    /// <summary>Folders whose prefabs are offered for scattering (those Unity's terrain can use as trees).</summary>
    public static readonly string[] ScatterLibraryFolders = { "Assets/SpookyFalls/Prefabs", Root + "/Scatter" };

    /// <summary>Every prefab in the scatter folders that Unity's terrain can use as a tree, by name.</summary>
    public static List<GameObject> ScatterLibrary()
    {
        string[] folders = ScatterLibraryFolders.Where(AssetDatabase.IsValidFolder).ToArray();
        var result = new List<GameObject>();
        if (folders.Length == 0) return result;
        foreach (string guid in AssetDatabase.FindAssets("t:Prefab", folders))
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
            if (TerrainStackScatterer.IsTreePrefab(prefab)) result.Add(prefab);
        }
        result.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        return result;
    }

    /// <summary>"SF_Spruce_A" -> "Spruce A".</summary>
    public static string PrefabName(GameObject prefab)
    {
        string n = prefab.name;
        foreach (string prefix in new[] { "SF_", "SM_", "PF_" })
            if (n.StartsWith(prefix)) { n = n.Substring(prefix.Length); break; }
        return n.Replace('_', ' ');
    }

    /// <summary>Add a scatter at the bottom of the stack's scatter folder (runs last), with these prefabs at equal weight.</summary>
    public static TreeScatter AddScatter(TerrainStack stack, IList<GameObject> prefabs, Vector3 position, float size = 200f,
        TextureStamp.Area area = TextureStamp.Area.Everywhere, string name = null)
    {
        if (string.IsNullOrEmpty(name)) name = (prefabs.Count > 0 && prefabs[0] != null ? PrefabName(prefabs[0]) : "Tree") + " Scatter";
        var go = new GameObject(name);
        Undo.RegisterCreatedObjectUndo(go, "Add Scatter");
        go.transform.SetParent(TerrainStackOrganizer.EnsureFolder(stack, TerrainStackFolder.Kind.Scatter), false);
        go.transform.position = position;
        go.transform.localScale = new Vector3(size, 1f, size);
        var scatter = go.AddComponent<TreeScatter>();
        scatter.area = area;
        scatter.seed = Random.Range(1, 100000);
        foreach (GameObject prefab in prefabs)
            if (prefab != null) scatter.items.Add(new TreeScatter.Item { prefab = prefab });
        AssignIds(stack);
        EditorSceneManager.MarkSceneDirty(go.scene);
        return scatter;
    }

    /// <summary>
    /// Give a scatter a drawn area: an outline (closed) or a line through these world points. The scatter's object moves
    /// to the middle of the points, which are kept relative to it, so moving the scatter moves the shape. Undoable.
    /// </summary>
    public static TerrainSpline SetShape(TreeScatter scatter, IList<Vector3> worldPoints, bool closed, float width = -1f, float tension = -1f, float edgeFade = -1f)
    {
        TerrainSpline spline = scatter.spline != null ? scatter.spline : scatter.GetComponent<TerrainSpline>();
        if (spline == null) spline = Undo.AddComponent<TerrainSpline>(scatter.gameObject);
        Transform t = scatter.transform;
        Undo.RecordObjects(new Object[] { scatter, spline, t }, "Draw Scatter Shape");
        Vector3 centre = Vector3.zero;
        foreach (Vector3 p in worldPoints) centre += p;
        centre /= Mathf.Max(worldPoints.Count, 1);
        t.position = new Vector3(centre.x, t.position.y, centre.z);
        spline.points = worldPoints.Select(p => new Vector3(p.x - t.position.x, p.y - t.position.y, p.z - t.position.z)).ToList();
        spline.closed = closed;
        if (width > 0f) spline.width = width;
        if (tension >= 0f) spline.tension = Mathf.Clamp01(tension);
        if (edgeFade >= 0f) spline.edgeFade = edgeFade;
        spline.enabled = true;
        scatter.spline = spline;
        EditorUtility.SetDirty(spline);
        EditorUtility.SetDirty(scatter);
        EditorSceneManager.MarkSceneDirty(scatter.gameObject.scene);
        return spline;
    }

    // ------------------------------------------------------------------ detail scatters (grass)

    /// <summary>Asset label on prefabs made to be terrain details (grass, small plants).</summary>
    public const string DetailLabel = "TS_Detail";

    /// <summary>Every prefab labelled TS_Detail that Unity's detail system can draw (a mesh and renderer at its root), by name.</summary>
    public static List<GameObject> DetailLibrary()
    {
        var result = new List<GameObject>();
        foreach (string guid in AssetDatabase.FindAssets("l:" + DetailLabel + " t:Prefab"))
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
            if (TerrainStackDetails.IsDetailPrefab(prefab)) result.Add(prefab);
        }
        result.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        return result;
    }

    /// <summary>Every detail scatter in the stack, switched-off ones included, in the order they run; each with a unique id.</summary>
    public static List<DetailScatter> DetailScatters(TerrainStack stack)
    {
        AssignIds(stack);
        var scatters = new List<DetailScatter>();
        stack.GetAll(true, scatters);
        return scatters;
    }

    /// <summary>Add a detail scatter at the bottom of the stack's Details folder (runs last), drawing this prefab.</summary>
    public static DetailScatter AddDetailScatter(TerrainStack stack, GameObject prefab, Vector3 position, float size = 100f,
        TextureStamp.Area area = TextureStamp.Area.Everywhere, string name = null)
    {
        if (string.IsNullOrEmpty(name)) name = (prefab != null ? PrefabName(prefab) : "Grass") + " Details";
        var go = new GameObject(name);
        Undo.RegisterCreatedObjectUndo(go, "Add Detail Scatter");
        go.transform.SetParent(TerrainStackOrganizer.EnsureFolder(stack, TerrainStackFolder.Kind.Detail), false);
        go.transform.position = position;
        go.transform.localScale = new Vector3(size, 1f, size);
        var scatter = go.AddComponent<DetailScatter>();
        scatter.prefab = prefab;
        scatter.area = area;
        scatter.seed = Random.Range(1, 100000);
        // Unity's density depends on the mesh's size: start where it stays affordable on Quest, not at 1.
        scatter.density = TerrainStackDetails.StartingDensity(prefab, scatter.width, stack.detailDistance);
        AssignIds(stack);
        EditorSceneManager.MarkSceneDirty(go.scene);
        return scatter;
    }

    /// <summary>Give a detail scatter a drawn area (outline or line), as <see cref="SetShape(TreeScatter, IList{Vector3}, bool, float, float, float)"/>.</summary>
    public static TerrainSpline SetShape(DetailScatter scatter, IList<Vector3> worldPoints, bool closed, float width = -1f, float tension = -1f, float edgeFade = -1f)
    {
        TerrainSpline spline = scatter.spline != null ? scatter.spline : scatter.GetComponent<TerrainSpline>();
        if (spline == null) spline = Undo.AddComponent<TerrainSpline>(scatter.gameObject);
        Transform t = scatter.transform;
        Undo.RecordObjects(new Object[] { scatter, spline, t }, "Draw Detail Shape");
        Vector3 centre = Vector3.zero;
        foreach (Vector3 p in worldPoints) centre += p;
        centre /= Mathf.Max(worldPoints.Count, 1);
        t.position = new Vector3(centre.x, t.position.y, centre.z);
        spline.points = worldPoints.Select(p => new Vector3(p.x - t.position.x, p.y - t.position.y, p.z - t.position.z)).ToList();
        spline.closed = closed;
        if (width > 0f) spline.width = width;
        if (tension >= 0f) spline.tension = Mathf.Clamp01(tension);
        if (edgeFade >= 0f) spline.edgeFade = edgeFade;
        spline.enabled = true;
        scatter.spline = spline;
        EditorUtility.SetDirty(spline);
        EditorUtility.SetDirty(scatter);
        EditorSceneManager.MarkSceneDirty(scatter.gameObject.scene);
        return spline;
    }

    /// <summary>
    /// A new path along these world points (their heights are the path's), at the bottom of the stack's Paths folder.
    /// It paints the project's dirt layer if there is one (a layer named like Dirt, Path, Trail or Mud), or nothing.
    /// </summary>
    public static PathStamp AddPath(TerrainStack stack, IList<Vector3> worldPoints, float width = 3f, float tension = 0.25f, string name = null)
    {
        var go = new GameObject(string.IsNullOrEmpty(name) ? "Path" : name);
        Undo.RegisterCreatedObjectUndo(go, "Add Path");
        go.transform.SetParent(TerrainStackOrganizer.EnsureFolder(stack, TerrainStackFolder.Kind.Path), false);
        Vector3 centre = Vector3.zero;
        foreach (Vector3 p in worldPoints) centre += p;
        centre /= Mathf.Max(worldPoints.Count, 1);
        go.transform.position = centre;
        var path = go.AddComponent<PathStamp>(); // brings its TerrainSpline
        TerrainSpline spline = path.Spline;
        spline.closed = false;
        spline.tension = Mathf.Clamp01(tension);
        spline.points = worldPoints.Select(p => p - centre).ToList();
        path.width = Mathf.Max(0.5f, width);
        spline.width = path.width; // the gizmo shows the path's edges
        path.layer = DefaultPathLayer();
        AssignIds(stack);
        EditorSceneManager.MarkSceneDirty(go.scene);
        return path;
    }

    /// <summary>
    /// Set each of a path's points to the height of the ground under it, as if the path had just been drawn there:
    /// the ground the stack makes without this path's own flattening (every other stamp and path still counts), so the
    /// path doesn't just read back its own trail. Only the points move; the line curves between them as usual.
    /// Records Undo; the caller rebuilds. Returns how many points were on a terrain (the rest keep their height).
    /// </summary>
    public static int DropPathOntoTerrain(TerrainStack stack, PathStamp path)
    {
        TerrainSpline spline = path != null ? path.Spline : null;
        if (stack == null || spline == null || spline.points.Count == 0) return 0;

        // The ground without this path: switch its shaping off just while the heights are made (nothing is written to
        // the terrain), then read them back once per terrain.
        var ground = new Dictionary<Terrain, float[]>();
        bool shaped = path.shapeHeight;
        path.shapeHeight = false;
        try
        {
            foreach (Terrain terrain in stack.terrains)
            {
                if (terrain == null || terrain.terrainData == null) continue;
                RenderTexture rt = TerrainStackCompositor.Heights(stack, terrain);
                if (rt == null) continue;
                int res = rt.width;
                RenderTexture active = RenderTexture.active;
                RenderTexture.active = rt;
                var read = new Texture2D(res, res, TextureFormat.RFloat, false, true);
                read.ReadPixels(new Rect(0, 0, res, res), 0, 0, false);
                read.Apply(false);
                RenderTexture.active = active;
                RenderTexture.ReleaseTemporary(rt);
                ground[terrain] = read.GetPixelData<float>(0).ToArray();
                Object.DestroyImmediate(read);
            }
        }
        finally { path.shapeHeight = shaped; }

        Undo.RecordObject(spline, "Drop Path onto Terrain");
        int dropped = 0;
        for (int i = 0; i < spline.points.Count; i++)
        {
            Vector3 world = spline.WorldPoint(i);
            foreach (var pair in ground)
            {
                Terrain t = pair.Key;
                Vector3 o = t.transform.position, size = t.terrainData.size;
                if (world.x < o.x || world.x > o.x + size.x || world.z < o.z || world.z > o.z + size.z) continue;
                int res = Mathf.RoundToInt(Mathf.Sqrt(pair.Value.Length));
                float h = Bilinear(pair.Value, res, (world.x - o.x) / size.x * (res - 1), (world.z - o.z) / size.z * (res - 1));
                world.y = o.y + h * size.y;
                spline.points[i] = spline.LocalPoint(world);
                dropped++;
                break;
            }
        }
        EditorUtility.SetDirty(spline);
        EditorSceneManager.MarkSceneDirty(path.gameObject.scene);
        return dropped;
    }

    // A heightmap sample between pixels (x right, y up, in pixels).
    private static float Bilinear(float[] heights, int res, float x, float y)
    {
        int x0 = Mathf.Clamp(Mathf.FloorToInt(x), 0, res - 1), y0 = Mathf.Clamp(Mathf.FloorToInt(y), 0, res - 1);
        int x1 = Mathf.Min(x0 + 1, res - 1), y1 = Mathf.Min(y0 + 1, res - 1);
        float fx = Mathf.Clamp01(x - x0), fy = Mathf.Clamp01(y - y0);
        float bottom = Mathf.Lerp(heights[y0 * res + x0], heights[y0 * res + x1], fx);
        float top = Mathf.Lerp(heights[y1 * res + x0], heights[y1 * res + x1], fx);
        return Mathf.Lerp(bottom, top, fy);
    }

    /// <summary>The project's dirt-like layer (named like Dirt, Path, Trail or Mud) for a path, or null.</summary>
    public static TerrainLayer DefaultPathLayer() =>
        LayerLibrary().FirstOrDefault(l => new[] { "dirt", "path", "trail", "mud" }.Any(k => l.name.ToLowerInvariant().Contains(k)));

    /// <summary>Every path in the stack, switched-off ones included, in the order they are applied; each with a unique id.</summary>
    public static List<PathStamp> Paths(TerrainStack stack)
    {
        AssignIds(stack);
        var paths = new List<PathStamp>();
        stack.GetAll(true, paths);
        return paths;
    }

    /// <summary>
    /// Thin a drawn stroke to the points that matter (Ramer-Douglas-Peucker on X/Z): a point stays only if leaving it out
    /// would move the line more than <paramref name="epsilon"/> metres. MicroVerse's "Epsilon".
    /// </summary>
    public static List<Vector3> Simplify(IList<Vector3> stroke, float epsilon)
    {
        var result = new List<Vector3>();
        if (stroke.Count < 3 || epsilon <= 0f) { result.AddRange(stroke); return result; }
        var keep = new bool[stroke.Count];
        keep[0] = keep[stroke.Count - 1] = true;
        var spans = new Stack<(int a, int b)>();
        spans.Push((0, stroke.Count - 1));
        while (spans.Count > 0)
        {
            (int a, int b) = spans.Pop();
            Vector2 pa = new Vector2(stroke[a].x, stroke[a].z), pb = new Vector2(stroke[b].x, stroke[b].z), ab = pb - pa;
            float best = 0f;
            int at = -1;
            for (int i = a + 1; i < b; i++)
            {
                Vector2 p = new Vector2(stroke[i].x, stroke[i].z);
                float u = Mathf.Clamp01(Vector2.Dot(p - pa, ab) / Mathf.Max(ab.sqrMagnitude, 1e-8f));
                float d = (pa + ab * u - p).magnitude;
                if (d > best) { best = d; at = i; }
            }
            if (at < 0 || best <= epsilon) continue;
            keep[at] = true;
            spans.Push((a, at));
            spans.Push((at, b));
        }
        for (int i = 0; i < stroke.Count; i++) if (keep[i]) result.Add(stroke[i]);
        return result;
    }

    /// <summary>Where the mouse is on the terrain, with the ground's real height. False when it is off every terrain.</summary>
    public static bool TerrainPoint(TerrainStack stack, Vector2 guiPoint, out Vector3 point)
    {
        Ray ray = HandleUtility.GUIPointToWorldRay(guiPoint);
        foreach (Terrain terrain in stack.terrains)
        {
            if (terrain == null || !terrain.TryGetComponent(out TerrainCollider collider)) continue;
            if (collider.Raycast(ray, out RaycastHit info, 100000f)) { point = info.point; return true; }
        }
        point = default;
        return false;
    }

    /// <summary>Every scatter in the stack, switched-off ones included, in the order they run; each with a unique id.</summary>
    public static List<TreeScatter> Scatters(TerrainStack stack)
    {
        AssignIds(stack);
        var scatters = new List<TreeScatter>();
        stack.GetAll(true, scatters);
        return scatters;
    }

    // ------------------------------------------------------------------ texture groups and presets

    /// <summary>Where texture presets (prefabs with a <see cref="TextureGroup"/> at the root) are saved and looked for.</summary>
    public const string PresetFolder = Root + "/TexturePresets";

    /// <summary>Add an empty texture group at the bottom of the stack. Its area starts as Everywhere.</summary>
    public static TextureGroup AddTextureGroup(TerrainStack stack, string name, Vector3 position, float size = 200f,
        TextureStamp.Area area = TextureStamp.Area.Everywhere)
    {
        var go = new GameObject(string.IsNullOrEmpty(name) ? "Texture Group" : name);
        Undo.RegisterCreatedObjectUndo(go, "Add Texture Group");
        go.transform.SetParent(TerrainStackOrganizer.EnsureFolder(stack, TerrainStackFolder.Kind.Texture), false);
        go.transform.position = position;
        go.transform.localScale = new Vector3(size, 1f, size);
        var group = go.AddComponent<TextureGroup>();
        group.area = area;
        AssignIds(stack);
        EditorSceneManager.MarkSceneDirty(go.scene);
        return group;
    }

    /// <summary>
    /// Put texture stamps into a new group, which takes the place of the first of them. Stamps that set their own area
    /// keep it: the group starts with its area override off when any of them is not Everywhere.
    /// </summary>
    public static TextureGroup GroupStamps(TerrainStack stack, IList<TextureStamp> stamps, string name)
    {
        TextureGroup group = AddTextureGroup(stack, name, DefaultStampPosition(stack));
        if (stamps.Count == 0) return group;
        Transform first = stamps[0].transform;
        int index = first.GetSiblingIndex();
        Undo.SetTransformParent(group.transform, first.parent, "Group Texture Stamps");
        group.transform.SetSiblingIndex(index);
        group.overrideArea = stamps.All(s => s.area == TextureStamp.Area.Everywhere);
        foreach (TextureStamp stamp in stamps) Undo.SetTransformParent(stamp.transform, group.transform, "Group Texture Stamps");
        EditorSceneManager.MarkSceneDirty(group.gameObject.scene);
        return group;
    }

    /// <summary>The group a selected object belongs to: the group itself, or the nearest group above a stamp.</summary>
    public static TextureGroup GroupOf(GameObject selected)
    {
        if (selected == null) return null;
        for (Transform t = selected.transform; t != null; t = t.parent)
        {
            if (t.GetComponent<TerrainStack>() != null) return null;
            var group = t.GetComponent<TextureGroup>();
            if (group != null) return group;
        }
        return null;
    }

    /// <summary>
    /// The group, folder or stack a texture stamp or group sits in, skipping plain objects in between. Stamps outside
    /// any group sit in the stack's texture folder (or straight in the stack until the organizer files them).
    /// </summary>
    public static Transform LogicalParent(TerrainStamp item)
    {
        for (Transform t = item.transform.parent; t != null; t = t.parent)
            if (t.GetComponent<TextureGroup>() != null || t.GetComponent<TerrainStackFolder>() != null || t.GetComponent<TerrainStack>() != null) return t;
        return null;
    }

    /// <summary>Where texture stamps and groups outside any group live: the stack's texture folder, or the stack itself before it has one.</summary>
    public static Transform TextureRoot(TerrainStack stack) =>
        TerrainStackOrganizer.FindFolder(stack, TerrainStackFolder.Kind.Texture) ?? stack.transform;

    /// <summary>True for the top level of the texture stack: its folder, or the stack itself.</summary>
    public static bool IsTextureRoot(Transform t) =>
        t != null && (t.GetComponent<TerrainStack>() != null || (t.TryGetComponent(out TerrainStackFolder f) && f.kind == TerrainStackFolder.Kind.Texture));

    /// <summary>Every texture group in the stack, switched-off ones included, in hierarchy order; each with a unique id.</summary>
    public static List<TextureGroup> TextureGroups(TerrainStack stack)
    {
        AssignIds(stack);
        var groups = new List<TextureGroup>();
        stack.GetComponentsInChildren(true, groups);
        return groups;
    }

    /// <summary>The texture stamps and groups directly in a group (or the stack), in order.</summary>
    public static List<TerrainStamp> TextureItems(Transform parent)
    {
        var items = new List<TerrainStamp>();
        var all = new List<TerrainStamp>();
        parent.GetComponentsInChildren(true, all);
        foreach (TerrainStamp item in all)
            if ((item is TextureStamp || item is TextureGroup) && item.transform != parent && LogicalParent(item) == parent) items.Add(item);
        return items;
    }

    /// <summary>
    /// Arrange texture stamps and groups as given: each one goes into its parent (a group or the stack), in this
    /// order. Items not listed are left where they are.
    /// </summary>
    public static List<string> ApplyTextureTree(TerrainStack stack, IList<(TerrainStamp item, Transform parent)> layout)
    {
        var unlinked = new List<string>();
        // Unity cannot take an object out of a prefab instance, so a group placed from a preset is unlinked from it
        // first when one of its stamps moves elsewhere. Moving stamps into it, or reordering inside it, keeps the link.
        foreach (var (item, parent) in layout)
        {
            if (item == null || parent == null || LogicalParent(item) == parent) continue;
            GameObject go = item.gameObject;
            if (!PrefabUtility.IsPartOfPrefabInstance(go) || PrefabUtility.IsOutermostPrefabInstanceRoot(go) || PrefabUtility.IsAddedGameObjectOverride(go)) continue;
            GameObject root = PrefabUtility.GetOutermostPrefabInstanceRoot(go);
            unlinked.Add(root.name);
            PrefabUtility.UnpackPrefabInstance(root, PrefabUnpackMode.OutermostRoot, InteractionMode.UserAction);
        }
        Undo.RegisterFullObjectHierarchyUndo(stack.gameObject, "Reorder Texture Stamps");
        foreach (var (item, parent) in layout)
            if (item != null && parent != null && LogicalParent(item) != parent) item.transform.SetParent(parent, true);
        var next = new Dictionary<Transform, int>();
        foreach (var (item, parent) in layout)
        {
            if (item == null || item.transform.parent != parent) continue;
            next.TryGetValue(parent, out int index);
            item.transform.SetSiblingIndex(index);
            next[parent] = index + 1;
        }
        EditorSceneManager.MarkSceneDirty(stack.gameObject.scene);
        return unlinked;
    }

    /// <summary>Move a texture stamp or group into a parent (a group or the stack) at an index among the items there; -1 is last.</summary>
    public static List<string> MoveTextureItem(TerrainStack stack, TerrainStamp item, Transform parent, int index)
    {
        List<TerrainStamp> items = TextureItems(parent);
        items.Remove(item);
        items.Insert(index < 0 ? items.Count : Mathf.Min(index, items.Count), item);
        return ApplyTextureTree(stack, items.Select(i => (i, parent)).ToList());
    }

    /// <summary>Every texture preset in the preset folder, by name.</summary>
    public static List<GameObject> TexturePresets()
    {
        var result = new List<GameObject>();
        if (!AssetDatabase.IsValidFolder(PresetFolder)) return result;
        foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { PresetFolder }))
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
            if (prefab != null && prefab.GetComponent<TextureGroup>() != null) result.Add(prefab);
        }
        result.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        return result;
    }

    /// <summary>The layers a preset (or a group in the scene) uses, in the order its stamps are applied, each once.</summary>
    public static List<TerrainLayer> LayersIn(GameObject group)
    {
        var stamps = new List<TextureStamp>();
        group.GetComponentsInChildren(true, stamps);
        return stamps.Where(s => s.layer != null).Select(s => s.layer).Distinct().ToList();
    }

    /// <summary>
    /// Put a preset into the stack, at the bottom (applied last). It stays linked to the preset, so changes saved to
    /// the preset reach every terrain that uses it. A preset with a Box or Radial area is centred on the position.
    /// </summary>
    public static TextureGroup AddPreset(TerrainStack stack, GameObject preset, Vector3 position)
    {
        var go = (GameObject)PrefabUtility.InstantiatePrefab(preset, stack.gameObject.scene);
        Undo.RegisterCreatedObjectUndo(go, "Add Texture Preset");
        go.transform.SetParent(TerrainStackOrganizer.EnsureFolder(stack, TerrainStackFolder.Kind.Texture), false);
        go.transform.position = position;
        AssignIds(stack);
        EditorSceneManager.MarkSceneDirty(go.scene);
        return go.GetComponent<TextureGroup>();
    }

    /// <summary>
    /// Save a group as a preset in the preset folder and link the group to it. A group that already came from a
    /// preset of the same name updates that preset instead. Returns the preset's path.
    /// </summary>
    public static string SavePreset(TextureGroup group, string name = null)
    {
        if (string.IsNullOrEmpty(name)) name = group.name;
        GameObject root = group.gameObject;
        if (PrefabUtility.IsOutermostPrefabInstanceRoot(root))
        {
            string source = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root);
            if (Path.GetFileNameWithoutExtension(source) == name && source.StartsWith(PresetFolder))
            {
                PrefabUtility.ApplyPrefabInstance(root, InteractionMode.UserAction);
                return source;
            }
        }
        Directory.CreateDirectory(PresetFolder);
        string path = PresetFolder + "/" + string.Join("_", name.Split(Path.GetInvalidFileNameChars())) + ".prefab";
        if (File.Exists(path)) path = AssetDatabase.GenerateUniqueAssetPath(path);
        PrefabUtility.SaveAsPrefabAssetAndConnect(root, path, InteractionMode.UserAction);
        return path;
    }

    /// <summary>Every terrain layer in the project, by name.</summary>
    public static List<TerrainLayer> LayerLibrary()
    {
        var result = new List<TerrainLayer>();
        foreach (string guid in AssetDatabase.FindAssets("t:TerrainLayer", new[] { "Assets" }))
        {
            var layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(AssetDatabase.GUIDToAssetPath(guid));
            if (layer != null) result.Add(layer);
        }
        result.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        return result;
    }

    /// <summary>"TL_ForestFloor" -> "Forest Floor".</summary>
    public static string LayerName(TerrainLayer layer)
    {
        string n = layer.name.StartsWith("TL_") ? layer.name.Substring(3) : layer.name;
        n = n.Replace('_', ' ');
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < n.Length; i++)
        {
            if (i > 0 && char.IsUpper(n[i]) && char.IsLower(n[i - 1])) sb.Append(' ');
            sb.Append(n[i]);
        }
        return sb.ToString();
    }

    /// <summary>Where a pointer in the Scene view lands on the stack's terrain (or, off it, on the ground plane), at ground level.</summary>
    public static Vector3 ScenePoint(TerrainStack stack, Vector2 guiPoint)
    {
        Ray ray = HandleUtility.GUIPointToWorldRay(guiPoint);
        Vector3 at = DefaultStampPosition(stack);
        foreach (Terrain terrain in stack.terrains)
        {
            if (terrain == null || !terrain.TryGetComponent(out TerrainCollider collider)) continue;
            if (collider.Raycast(ray, out RaycastHit info, 100000f)) return new Vector3(info.point.x, stack.groundLevel, info.point.z);
        }
        if (new Plane(Vector3.up, new Vector3(0f, stack.groundLevel, 0f)).Raycast(ray, out float distance)) at = ray.GetPoint(distance);
        return new Vector3(at.x, stack.groundLevel, at.z);
    }

    /// <summary>Put height stamps (or scatters) in this order in the Hierarchy, as direct children of their folder.</summary>
    public static void ApplyOrder(TerrainStack stack, IReadOnlyList<TerrainStamp> order)
    {
        bool scatters = order.Count > 0 && order[0] is TreeScatter;
        Transform folder = TerrainStackOrganizer.EnsureFolder(stack, scatters ? TerrainStackFolder.Kind.Scatter : TerrainStackFolder.Kind.Height);
        Undo.RegisterFullObjectHierarchyUndo(stack.gameObject, "Reorder Height Stamps");
        for (int i = 0; i < order.Count; i++)
        {
            if (order[i] == null) continue;
            Transform t = order[i].transform;
            if (t.parent != folder) t.SetParent(folder, true);
            t.SetSiblingIndex(i);
        }
        EditorSceneManager.MarkSceneDirty(stack.gameObject.scene);
    }

    /// <summary>Where a new stamp should go: what the Scene view is looking at, at ground level; else the middle of the terrain.</summary>
    public static Vector3 DefaultStampPosition(TerrainStack stack)
    {
        SceneView view = SceneView.lastActiveSceneView;
        Terrain terrain = stack.terrains.FirstOrDefault(t => t != null && t.terrainData != null);
        if (view != null)
        {
            Vector3 p = view.pivot;
            if (terrain == null) return new Vector3(p.x, stack.groundLevel, p.z);
            Bounds b = new Bounds(terrain.transform.position + terrain.terrainData.size * 0.5f, terrain.terrainData.size);
            if (p.x > b.min.x && p.x < b.max.x && p.z > b.min.z && p.z < b.max.z) return new Vector3(p.x, stack.groundLevel, p.z);
        }
        if (terrain == null) return new Vector3(0f, stack.groundLevel, 0f);
        Vector3 centre = terrain.transform.position + terrain.terrainData.size * 0.5f;
        return new Vector3(centre.x, stack.groundLevel, centre.z);
    }

    /// <summary>Every heightmap in the library folders, by name.</summary>
    public static List<Texture2D> Library()
    {
        string[] folders = LibraryFolders.Where(AssetDatabase.IsValidFolder).ToArray();
        var result = new List<Texture2D>();
        if (folders.Length == 0) return result;
        foreach (string guid in AssetDatabase.FindAssets("t:Texture2D", folders))
        {
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(AssetDatabase.GUIDToAssetPath(guid));
            if (tex != null && !tex.name.StartsWith("Default_")) result.Add(tex);
        }
        result.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        return result;
    }

    /// <summary>"Mountain01_Heightmap" -> "Mountain 01".</summary>
    public static string NiceName(string textureName)
    {
        string n = textureName.Replace("_Heightmap", "").Replace('_', ' ');
        int digits = n.Length;
        while (digits > 0 && char.IsDigit(n[digits - 1])) digits--;
        return digits > 0 && digits < n.Length && n[digits - 1] != ' ' ? n.Substring(0, digits) + " " + n.Substring(digits) : n;
    }

    /// <summary>Open the empty sandbox scene, creating it the first time.</summary>
    public static string OpenSandboxScene()
    {
        if (SceneManager.GetActiveScene().path == SandboxScenePath) return "already open";
        if (File.Exists(SandboxScenePath))
        {
            EditorSceneManager.OpenScene(SandboxScenePath, OpenSceneMode.Single);
            return "opened " + SandboxScenePath;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(SandboxScenePath));
        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        EditorSceneManager.SaveScene(scene, SandboxScenePath);
        return "created " + SandboxScenePath;
    }
}
