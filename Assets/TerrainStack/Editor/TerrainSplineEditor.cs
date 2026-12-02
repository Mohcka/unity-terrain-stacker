using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// A drawn shape's points in the Scene view: drag a point along the terrain, click a small square between two points to
/// add one there, Ctrl-click a point to remove it. The inspector is the default one plus how to do that.
/// </summary>
[CustomEditor(typeof(TerrainSpline))]
public class TerrainSplineEditor : Editor
{
    private static readonly Color Point = new Color(0.45f, 0.9f, 0.45f, 1f);
    private static readonly Color Insert = new Color(0.45f, 0.9f, 0.45f, 0.5f);

    public override VisualElement CreateInspectorGUI()
    {
        var root = new VisualElement();
        InspectorElement.FillDefaultInspector(root, serializedObject, this);
        root.Add(new HelpBox("In the Scene view: drag a point along the terrain, click a small square to add a point there, Ctrl-click a point to remove it. " +
                             "Moving this object moves the whole shape. Redraw it with the Line or Area tool in the Terrain Stack window's Objects tab.", HelpBoxMessageType.None));
        root.Add(new Button(TerrainStackWindow.Open) { text = "Open Terrain Stack" });
        return root;
    }

    private void OnSceneGUI()
    {
        var spline = (TerrainSpline)target;
        if (!spline.isActiveAndEnabled || spline.points.Count == 0) return;
        TerrainStack stack = TerrainStack.Owner(spline);
        Event e = Event.current;
        bool removing = e.control || e.command;
        int n = spline.points.Count;

        // Squares half way along each span: click one to put a point there.
        if (!removing)
        {
            int spans = spline.closed ? n : n - 1;
            Handles.color = Insert;
            for (int i = 0; i < spans; i++)
            {
                Vector3 mid = TerrainSpline.OnGround((spline.WorldPoint(i) + spline.WorldPoint((i + 1) % n)) * 0.5f);
                float size = HandleUtility.GetHandleSize(mid) * 0.05f;
                if (!Handles.Button(mid, Quaternion.LookRotation(Vector3.up), size, size * 1.5f, Handles.RectangleHandleCap)) continue;
                Undo.RecordObject(spline, "Add Shape Point");
                spline.points.Insert(i + 1, spline.LocalPoint(mid));
                EditorUtility.SetDirty(spline);
                return;
            }
        }

        Handles.color = Point;
        for (int i = 0; i < n; i++)
        {
            Vector3 world = TerrainSpline.OnGround(spline.WorldPoint(i));
            float size = HandleUtility.GetHandleSize(world) * 0.09f;
            if (removing)
            {
                if (n <= (spline.closed ? 3 : 2) || !Handles.Button(world, Quaternion.identity, size, size, Handles.SphereHandleCap)) continue;
                Undo.RecordObject(spline, "Remove Shape Point");
                spline.points.RemoveAt(i);
                EditorUtility.SetDirty(spline);
                return;
            }
            EditorGUI.BeginChangeCheck();
            Vector3 moved = Handles.FreeMoveHandle(world, size, Vector3.zero, Handles.SphereHandleCap);
            if (!EditorGUI.EndChangeCheck()) continue;
            // Follow the mouse over the ground rather than the camera's plane.
            if (stack != null && TerrainStackSetup.TerrainPoint(stack, e.mousePosition, out Vector3 hit)) moved = hit;
            Undo.RecordObject(spline, "Move Shape Point");
            spline.points[i] = spline.LocalPoint(moved);
            EditorUtility.SetDirty(spline);
        }
    }
}
