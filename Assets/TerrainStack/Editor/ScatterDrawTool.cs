using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Drawing scatters straight onto the terrain in the Scene view, like the spline painting modes at the top of
/// MicroVerse's Content Browser. The Objects tab picks the mode:
///   Place - the usual click / drag of library tiles.
///   Path  - drag along the ground: a new path (<see cref="PathStamp"/>) that flattens, paints and clears a trail.
///   Line  - drag along the ground: a new scatter of the picked trees in a band along the stroke (a hedge, an avenue).
///   Area  - drag round an area: a new scatter of the picked trees filling the outline (a copse, a biome).
/// The stroke is thinned to the points that matter (Simplify, MicroVerse's "Epsilon") and smoothed between them
/// (Tension); the result is a <see cref="TerrainSpline"/> on the new scatter, whose points can be dragged afterwards.
///
/// Holding Shift when letting go turns on "clears earlier" for the new scatter, so it replaces the forest under it
/// instead of mixing in (MicroVerse adds a clear stamp the same way). With no trees picked, a stroke redraws the shape
/// of the selected scatter. Esc stops a stroke, or goes back to Place.
/// </summary>
[InitializeOnLoad]
public static class ScatterDrawTool
{
    public enum Mode { Place, Path, Line, Area }

    private const string Prefs = "TerrainStack.Draw.";
    private static readonly int s_Hash = "TerrainStackScatterDraw".GetHashCode();
    private static readonly List<Vector3> s_Stroke = new List<Vector3>();
    private static Mode s_Mode;
    private static Vector3? s_Cursor;
    private static Tool s_PreviousTool = Tool.Move;
    private static bool s_Stroking;

    /// <summary>A stroke is being drawn (the mouse is down in the Scene view): slow terrain work waits for it.</summary>
    public static bool Stroking => s_Stroking;

    /// <summary>The trees a stroke scatters. Picked from the Objects tab's library while drawing.</summary>
    public static readonly List<GameObject> Brush = new List<GameObject>();

    /// <summary>Raised when the mode or the picked trees change, or a stroke made or reshaped a scatter.</summary>
    public static event Action Changed;

    static ScatterDrawTool()
    {
        SceneView.duringSceneGui += OnSceneGui;
    }

    public static Mode Current
    {
        get => s_Mode;
        set
        {
            if (s_Mode == value) return;
            Mode was = s_Mode;
            s_Mode = value;
            s_Stroke.Clear();
            s_Stroking = false;
            // No move gizmo in the way while drawing; the tool the user had comes back afterwards.
            if (was == Mode.Place) { s_PreviousTool = Tools.current; Tools.current = Tool.None; }
            else if (value == Mode.Place && Tools.current == Tool.None) Tools.current = s_PreviousTool == Tool.None ? Tool.Move : s_PreviousTool;
            SceneView.RepaintAll();
            Changed?.Invoke();
        }
    }

    /// <summary>Metres a point may sit off the line before it is kept (MicroVerse's "Epsilon"). More is fewer points.</summary>
    public static float Simplify
    {
        get => EditorPrefs.GetFloat(Prefs + "Simplify", 2f);
        set => EditorPrefs.SetFloat(Prefs + "Simplify", Mathf.Max(0f, value));
    }

    /// <summary>0 round, 1 straight lines between the points.</summary>
    public static float Tension
    {
        get => EditorPrefs.GetFloat(Prefs + "Tension", 0.25f);
        set => EditorPrefs.SetFloat(Prefs + "Tension", Mathf.Clamp01(value));
    }

    /// <summary>The layer painted along a new path. Until one is picked: the project's dirt-like layer, if any.</summary>
    public static TerrainLayer PathLayer
    {
        get => LoadLayer("PathLayer", TerrainStackSetup.DefaultPathLayer);
        set => SaveLayer("PathLayer", value);
    }

    /// <summary>The layer on a new path's edges (its embankment strips), or none.</summary>
    public static TerrainLayer PathEmbankment
    {
        get => LoadLayer("PathEmbankment", () => null);
        set => SaveLayer("PathEmbankment", value);
    }

    // A layer is kept by GUID; "none" is a deliberate empty choice, a missing key means "not picked yet".
    private static TerrainLayer LoadLayer(string key, Func<TerrainLayer> fallback)
    {
        string guid = EditorPrefs.GetString(Prefs + key, "");
        if (guid == "none") return null;
        if (guid == "") return fallback();
        var layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(AssetDatabase.GUIDToAssetPath(guid));
        return layer != null ? layer : fallback();
    }

    private static void SaveLayer(string key, TerrainLayer layer)
    {
        string guid = layer != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(layer, out string g, out long _) ? g : "none";
        EditorPrefs.SetString(Prefs + key, guid);
    }

    /// <summary>Width of a new path, in metres.</summary>
    public static float PathWidth
    {
        get => EditorPrefs.GetFloat(Prefs + "PathWidth", 3f);
        set => EditorPrefs.SetFloat(Prefs + "PathWidth", Mathf.Max(0.5f, value));
    }

    /// <summary>Width of a line's band, in metres.</summary>
    public static float Width
    {
        get => EditorPrefs.GetFloat(Prefs + "Width", 12f);
        set => EditorPrefs.SetFloat(Prefs + "Width", Mathf.Max(0.5f, value));
    }

    public static void TogglePick(GameObject prefab)
    {
        if (prefab == null) return;
        if (!Brush.Remove(prefab)) Brush.Add(prefab);
        Changed?.Invoke();
    }

    private static void OnSceneGui(SceneView view)
    {
        if (s_Mode == Mode.Place) return;
        TerrainStack stack = TerrainStackSetup.FindStack();
        if (stack == null) return;
        Event e = Event.current;
        int id = GUIUtility.GetControlID(s_Hash, FocusType.Passive);

        switch (e.GetTypeForControl(id))
        {
            case EventType.Layout:
                HandleUtility.AddDefaultControl(id); // clicks draw instead of selecting
                break;

            case EventType.MouseMove:
                s_Cursor = TerrainStackSetup.TerrainPoint(stack, e.mousePosition, out Vector3 hover) ? hover : (Vector3?)null;
                view.Repaint();
                break;

            case EventType.MouseDown:
                if (e.button != 0 || e.alt) break;
                s_Stroke.Clear();
                if (TerrainStackSetup.TerrainPoint(stack, e.mousePosition, out Vector3 start)) s_Stroke.Add(start);
                GUIUtility.hotControl = id;
                s_Stroking = true;
                e.Use();
                break;

            case EventType.MouseDrag:
                if (GUIUtility.hotControl != id) break;
                if (TerrainStackSetup.TerrainPoint(stack, e.mousePosition, out Vector3 p))
                {
                    s_Cursor = p;
                    // A point every so often on screen, so a stroke drawn zoomed out is not thousands of points.
                    float step = Mathf.Max(0.5f, HandleUtility.GetHandleSize(p) * 0.08f);
                    if (s_Stroke.Count == 0 || Flat(s_Stroke[s_Stroke.Count - 1] - p) >= step) s_Stroke.Add(p);
                }
                e.Use();
                break;

            case EventType.MouseUp:
                if (GUIUtility.hotControl != id || e.button != 0) break;
                GUIUtility.hotControl = 0;
                s_Stroking = false;
                Finish(stack, view, e.shift);
                s_Stroke.Clear();
                e.Use();
                break;

            case EventType.KeyDown:
                if (e.keyCode != KeyCode.Escape) break;
                if (GUIUtility.hotControl == id) { GUIUtility.hotControl = 0; s_Stroke.Clear(); s_Stroking = false; }
                else Current = Mode.Place;
                e.Use();
                break;

            case EventType.Repaint:
                Paint();
                break;
        }
    }

    private static float Flat(Vector3 v) => new Vector2(v.x, v.z).magnitude;

    private static void Paint()
    {
        var colour = new Color(0.45f, 0.9f, 0.45f, 1f);
        if (s_Stroke.Count > 1)
        {
            Handles.color = colour;
            Vector3[] line = s_Stroke.Select(p => p + Vector3.up * 0.3f).ToArray();
            Handles.DrawAAPolyLine(4f, line);
            if (s_Mode == Mode.Area) Handles.DrawDottedLine(line[line.Length - 1], line[0], 4f);
        }
        if (s_Cursor is Vector3 c)
        {
            Handles.color = colour;
            float radius = s_Mode == Mode.Line ? Width * 0.5f : s_Mode == Mode.Path ? PathWidth * 0.5f : HandleUtility.GetHandleSize(c) * 0.15f;
            Handles.DrawWireDisc(c + Vector3.up * 0.3f, Vector3.up, radius);
        }
    }

    private static void Finish(TerrainStack stack, SceneView view, bool clear)
    {
        bool closed = s_Mode == Mode.Area;
        List<Vector3> points = TerrainStackSetup.Simplify(s_Stroke, Simplify);
        if (s_Mode == Mode.Path)
        {
            if (points.Count < 2 || points.Zip(points.Skip(1), (a, b) => Flat(b - a)).Sum() < 2f)
            {
                view.ShowNotification(new GUIContent("Drag along the terrain"), 1.5);
                return;
            }
            PathStamp path = TerrainStackSetup.AddPath(stack, points, PathWidth, Tension);
            path.layer = PathLayer;
            path.embankmentLayer = PathEmbankment;
            Selection.activeGameObject = path.gameObject;
            Changed?.Invoke();
            return;
        }
        // An outline drawn back to where it started does not need its last point twice.
        if (closed && points.Count > 3 && Flat(points[points.Count - 1] - points[0]) < Mathf.Max(Simplify, 1f) * 2f) points.RemoveAt(points.Count - 1);
        if (points.Count < (closed ? 3 : 2) || points.Zip(points.Skip(1), (a, b) => Flat(b - a)).Sum() < 2f)
        {
            view.ShowNotification(new GUIContent(closed ? "Drag round an area on the terrain" : "Drag along the terrain"), 1.5);
            return;
        }

        List<GameObject> brush = Brush.Where(TerrainStackScatterer.IsTreePrefab).ToList();
        TreeScatter selected = Selection.activeGameObject != null ? Selection.activeGameObject.GetComponent<TreeScatter>() : null;
        if (brush.Count == 0 && selected == null)
        {
            view.ShowNotification(new GUIContent("Pick trees in the Terrain Stack window first"), 2);
            return;
        }

        TreeScatter scatter = selected;
        if (brush.Count > 0)
        {
            List<string> baked = TreeBillboards.BakeMissing(brush);
            foreach (string line in baked) Debug.Log("Terrain Stack: " + line);
            string name = TerrainStackSetup.PrefabName(brush[0]) + (closed ? " Area" : " Line");
            scatter = TerrainStackSetup.AddScatter(stack, brush, points[0], 1f, TextureStamp.Area.Everywhere, name);
            scatter.transform.localScale = Vector3.one;
            if (!closed) { scatter.density = 0.8f; scatter.slopeFilter = false; } // a planted row: fuller, and on banks too
        }
        Undo.RecordObject(scatter, "Draw Scatter");
        if (brush.Count > 0) scatter.clearTrees = clear ? TreeClearing.Earlier : TreeClearing.Off;
        TerrainStackSetup.SetShape(scatter, points, closed, closed ? -1f : Width, Tension);
        Selection.activeGameObject = scatter.gameObject;
        Changed?.Invoke();
    }
}
