using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A trail along a drawn line, like MicroVerse's Spline Path: it flattens the ground to the line's height, paints a
/// terrain layer along it (with an embankment layer at its sides if wanted), and keeps scatters' trees off it. The
/// line is the <see cref="TerrainSpline"/> on the same object; this component's widths are its own.
///
/// Paths are applied after everything else of their kind: their height after all height stamps, their paint after all
/// texture stamps, and their clearing after all scatters, so a path always lies on top of what is there. Several
/// paths go in hierarchy order. Draw one from the Terrain Stack window's Paths tab, or
/// <c>terrain add_path</c>. EditorOnly like every stamp: only the terrain it shaped ships.
/// </summary>
[ExecuteAlways]
[DisallowMultipleComponent]
[RequireComponent(typeof(TerrainSpline))]
[AddComponentMenu("Terrain Stack/Path Stamp")]
public class PathStamp : TerrainStamp
{
    [Min(0.5f)]
    [Tooltip("Width of the path in metres: flattened, painted and cleared fully across it.")]
    public float width = 3f;

    [Header("Height")]
    [Tooltip("Flatten the ground to the line's own height along the path.")]
    public bool shapeHeight = true;

    [Tooltip("Metres above (+) or below (-) the line the path's surface sits. A little below sinks it into a worn trail.")]
    public float heightOffset = -0.15f;

    [Min(0f)]
    [Tooltip("Metres beyond the path's edge over which the ground blends back to what it was: the banks.")]
    public float heightFalloff = 4f;

    [Header("Texture")]
    [Tooltip("The terrain layer painted along the path. Empty: no paint.")]
    public TerrainLayer layer;

    [Min(0f)]
    [Tooltip("Metres beyond the path's edge over which the paint fades out.")]
    public float textureFalloff = 1f;

    [Tooltip("A second layer on the strips either side of the path, like MicroVerse's embankment texture. Empty: none.")]
    public TerrainLayer embankmentLayer;

    [Min(0f)]
    [Tooltip("Width of each embankment strip, in metres.")]
    public float embankmentWidth = 2f;

    [Range(0f, 1f)]
    [Tooltip("Breaks up the painted edges with noise. 0 is a clean edge.")]
    public float noise = 0.4f;

    [Header("Trees")]
    [Tooltip("Keep the scatters' trees off the path.")]
    public bool clearTrees = true;

    [Min(0f)]
    [Tooltip("Metres beyond the path's edge kept clear of trees as well, so crowns do not overhang it.")]
    public float clearMargin = 2f;

    [Min(0f)]
    [Tooltip("Metres beyond the cleared strip over which trees come back.")]
    public float clearFalloff = 3f;

    /// <summary>The line the path follows.</summary>
    public TerrainSpline Spline => GetComponent<TerrainSpline>();

    /// <summary>Enough of a line to be a path.</summary>
    public bool IsValid { get { TerrainSpline s = Spline; return s != null && s.points.Count >= 2; } }

    /// <summary>
    /// The line as the compositor uses it: world X, Z and height every few metres. At most <paramref name="maxPoints"/>
    /// points, so a long path is sampled more coarsely.
    /// </summary>
    public List<Vector3> Samples(int maxPoints)
    {
        TerrainSpline s = Spline;
        if (s == null || s.points.Count < 2) return new List<Vector3>();
        bool closed = s.closed;
        s.closed = false; // a path is always an open line
        List<Vector3> fine = s.Curve(1f);
        float length = 0f;
        for (int i = 1; i < fine.Count; i++) length += Vector3.Distance(fine[i - 1], fine[i]);
        List<Vector3> result = s.Curve(Mathf.Max(1.5f, length / Mathf.Max(maxPoints - 2, 1)));
        s.closed = closed;
        while (result.Count > maxPoints) result.RemoveAt(result.Count / 2); // never happens at the chosen step; a guard
        return result;
    }

    /// <summary>Changes whenever anything that changes the terrain or the trees does.</summary>
    public int Fingerprint()
    {
        var hash = new System.HashCode();
        TerrainSpline s = Spline;
        if (s != null)
        {
            hash.Add(s.Fingerprint());
            hash.Add(transform.position.y);
            foreach (Vector3 p in s.points) hash.Add(p.y);
        }
        hash.Add(width); hash.Add(shapeHeight); hash.Add(heightOffset); hash.Add(heightFalloff);
        hash.Add(layer != null ? layer.GetInstanceID() : 0); hash.Add(textureFalloff);
        hash.Add(embankmentLayer != null ? embankmentLayer.GetInstanceID() : 0); hash.Add(embankmentWidth); hash.Add(noise);
        hash.Add(clearTrees); hash.Add(clearMargin); hash.Add(clearFalloff);
        return hash.ToHashCode();
    }

    private void Reset() => OnValidate();

    // The line is always open, and its gizmo shows the path's own edges.
    private void OnValidate()
    {
        TerrainSpline s = Spline;
        if (s == null) return;
        s.closed = false;
        s.width = width;
    }
}
