using UnityEditor;
using UnityEngine;

/// <summary>
/// Whether the user is in the middle of a mouse gesture in the Editor: drawing a stroke with the Terrain Stack's
/// draw tools, or dragging a handle (moving a stamp, a spline point). The slow follow-up work after a rebuild (the CPU
/// height sync, re-placing trees, baking the water depth) waits until the gesture ends, so the Scene view does not
/// freeze mid-stroke and then jump to wherever the mouse got to. A gesture longer than <see cref="MaxWait"/> seconds
/// stops holding the work back, in case a handle never lets go of the mouse.
/// </summary>
public static class TerrainStackIdle
{
    private const double MaxWait = 20.0;
    private static double s_BusySince = -1.0;

    public static bool Busy
    {
        get
        {
            bool busy = ScatterDrawTool.Stroking || GUIUtility.hotControl != 0;
            if (!busy) { s_BusySince = -1.0; return false; }
            double now = EditorApplication.timeSinceStartup;
            if (s_BusySince < 0.0) s_BusySince = now;
            return now - s_BusySince < MaxWait;
        }
    }
}
