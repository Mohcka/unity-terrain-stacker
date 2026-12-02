using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The root of a non-destructive terrain: every <see cref="HeightStamp"/> under this object is composited, top of the
/// hierarchy first (then any that belong to it from elsewhere in the scene, see <see cref="GetAll{T}"/>), into the heightmap of the listed terrains. Nothing is ever painted into the terrain by hand; the
/// heightmap is rebuilt from the stamps whenever one of them changes, so any stamp can be moved, resized, reordered,
/// switched off or deleted at any time.
///
/// This component only holds data. The compositing lives in the Editor (TerrainStackCompositor). The object is tagged
/// EditorOnly, so the stack and its stamps never ship in a build; only the terrain they shaped does. Keep the Terrain
/// itself outside this object for the same reason.
/// </summary>
[ExecuteAlways]
[DisallowMultipleComponent]
[AddComponentMenu("Terrain Stack/Terrain Stack")]
public class TerrainStack : MonoBehaviour
{
    /// <summary>Every enabled stack in the loaded scenes.</summary>
    public static readonly List<TerrainStack> Active = new List<TerrainStack>();

    [Tooltip("Terrains this stack writes to. Stamps are placed in world space, so one stamp can span several tiles.")]
    public List<Terrain> terrains = new List<Terrain>();

    [Tooltip("World height of the bare ground before any stamp is applied. Put it above the bottom of the terrain to leave room for carving down.")]
    public float groundLevel = 0f;

    [Tooltip("The terrain layer on the bare ground, under every texture stamp. Empty: the first texture stamp's layer.")]
    public TerrainLayer baseLayer;

    [Min(10f)]
    [Tooltip("How far away trees are drawn at all, in metres. The biggest single saving for Quest: past this, no tree costs anything. Fog hides the edge.")]
    public float treeDistance = 400f;

    [Min(5f)]
    [Tooltip("How far away grass and other details are drawn, in metres. Keep it short for Quest: the instances drawn grow with its square. The grass dissolves over the last 30%.")]
    public float detailDistance = 50f;

    [Min(32)]
    [Tooltip("Detail map texels across each terrain (a multiple of 32). The terrain's size divided by this is how fine the grass's edges and filters are; 1024 on a 1024 m terrain is a metre. Changing it rewrites every detail layer.")]
    public int detailResolution = 1024;

    [Tooltip("A water surface (outside the stack, so it ships). Its Y is the water level; the stack bakes how deep the water is over the terrain into its material, so the water shades shallow to deep without a depth texture.")]
    public Renderer water;

    [Tooltip("Rebuild the heightmap as soon as a stamp changes. Off: rebuild from the Terrain Stack window.")]
    public bool autoUpdate = true;

    [Tooltip("The sculpt layer that brush strokes on the terrain go into. Empty: the last sculpt layer in the stack, or a new one over the whole terrain.")]
    public SculptStamp sculptTarget;

    private void Reset()
    {
        gameObject.tag = "EditorOnly";
    }

    private void OnEnable()
    {
        if (!Active.Contains(this)) Active.Add(this);
    }

    private void OnDisable()
    {
        Active.Remove(this);
    }

    /// <summary>
    /// Every stamp of a kind that belongs to this stack, in the order they are applied: first the ones under the stack
    /// (hierarchy order), then the ones elsewhere in the scene that belong to it (see <see cref="Owner"/>), in
    /// hierarchy order too. Outside stamps let a pad live with what it is for, like a town, and move with it.
    /// </summary>
    public void GetAll<T>(bool includeInactive, List<T> into) where T : TerrainStamp
    {
        GetComponentsInChildren(includeInactive, into);
        int start = into.Count;
        if (includeInactive)
        {
            foreach (T stamp in FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (IsOutside(stamp) && Owner(stamp) == this) into.Add(stamp);
        }
        else
        {
            foreach (TerrainStamp stamp in TerrainStamp.Enabled)
                if (stamp is T t && stamp != null && stamp.isActiveAndEnabled && IsOutside(stamp) && Owner(stamp) == this) into.Add(t);
        }
        if (into.Count - start > 1) into.Sort(start, into.Count - start, Comparer<T>.Create((a, b) => CompareHierarchy(a.transform, b.transform)));
    }

    /// <summary>Whether a stamp sits outside every stack's hierarchy.</summary>
    public static bool IsOutside(TerrainStamp stamp) => stamp.GetComponentInParent<TerrainStack>(true) == null;

    /// <summary>
    /// The stack a stamp belongs to: the one it sits under; for a stamp outside every stack, the enabled stack in its
    /// scene whose terrain it stands on, else the first enabled stack in its scene. Null when there is none.
    /// </summary>
    public static TerrainStack Owner(Component stamp)
    {
        if (stamp == null) return null;
        TerrainStack parent = stamp.GetComponentInParent<TerrainStack>(true);
        if (parent != null) return parent;
        Vector3 p = stamp.transform.position;
        TerrainStack first = null;
        foreach (TerrainStack stack in Active)
        {
            if (stack == null || stack.gameObject.scene != stamp.gameObject.scene) continue;
            if (first == null) first = stack;
            foreach (Terrain terrain in stack.terrains)
            {
                if (terrain == null || terrain.terrainData == null) continue;
                Vector3 o = terrain.transform.position, s = terrain.terrainData.size;
                if (p.x >= o.x && p.x <= o.x + s.x && p.z >= o.z && p.z <= o.z + s.z) return stack;
            }
        }
        return first;
    }

    private static readonly List<int> s_PathA = new List<int>(), s_PathB = new List<int>();

    /// <summary>Hierarchy order across the whole scene: root order, then sibling order down the tree.</summary>
    public static int CompareHierarchy(Transform a, Transform b)
    {
        if (a == b) return 0;
        HierarchyPath(a, s_PathA);
        HierarchyPath(b, s_PathB);
        for (int i = 0; i < s_PathA.Count && i < s_PathB.Count; i++)
            if (s_PathA[i] != s_PathB[i]) return s_PathA[i].CompareTo(s_PathB[i]);
        return s_PathA.Count.CompareTo(s_PathB.Count); // a parent goes before its children
    }

    private static void HierarchyPath(Transform t, List<int> into)
    {
        into.Clear();
        for (; t != null; t = t.parent) into.Add(t.GetSiblingIndex());
        into.Reverse();
    }

    /// <summary>The stamps that take part in the composite, in the order they are applied (hierarchy order).</summary>
    public void GetStamps(List<HeightStamp> into)
    {
        GetAll(false, into);
        // A noise stamp with Shape terrain off is only being looked at (its overlay), not applied.
        into.RemoveAll(s => !s.enabled || (s is NoiseStamp n && !n.shapeTerrain));
    }

    /// <summary>
    /// Set once the stack has placed trees: from then on the terrain's trees are the scatters' to rebuild, and are
    /// cleared when the last scatter goes. Until then, trees painted on the terrain by hand are left alone.
    /// </summary>
    [HideInInspector] public bool ownsTrees;

    /// <summary>The tree scatters that take part, in the order they run. They go on after all height and texture stamps.</summary>
    public void GetScatters(List<TreeScatter> into)
    {
        GetAll(false, into);
        into.RemoveAll(s => !s.enabled);
    }

    /// <summary>
    /// Set once the stack has placed details: from then on the terrain's detail layers are the detail scatters' to rebuild,
    /// and are cleared when the last one goes. Until then, details painted on the terrain by hand are left alone.
    /// </summary>
    [HideInInspector] public bool ownsDetails;

    /// <summary>The detail scatters (grass, small plants) that take part, in the order they run. They go on after the trees.</summary>
    public void GetDetailScatters(List<DetailScatter> into)
    {
        GetAll(false, into);
        into.RemoveAll(s => !s.enabled);
    }

    /// <summary>The paths that take part, in hierarchy order. Each goes on after all height stamps, all texture stamps and all scatters.</summary>
    public void GetPaths(List<PathStamp> into)
    {
        GetAll(false, into);
        into.RemoveAll(p => !p.enabled || !p.IsValid);
    }

    /// <summary>The texture stamps that take part, in the order they are applied. They go on after all the height stamps.</summary>
    public void GetTextureStamps(List<TextureStamp> into)
    {
        GetAll(false, into);
        into.RemoveAll(s => !s.enabled || s.layer == null);
    }
}
