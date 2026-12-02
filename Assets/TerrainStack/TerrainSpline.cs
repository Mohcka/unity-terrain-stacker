using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A drawn shape on the ground that a <see cref="TreeScatter"/> can use as its area, like MicroVerse's Spline Area
/// falloff. Closed, it is an outline: trees go inside it, thinning out over <see cref="edgeFade"/> metres in from the
/// edge. Open, it is a line: trees go in a band <see cref="width"/> metres wide along it (MicroVerse's "Width Boost" on
/// an open spline area), the way you would plant a hedge or an avenue.
///
/// The curve runs smoothly through the points (a cardinal spline; <see cref="tension"/> 1 is straight lines). Points are
/// kept relative to this object's position, so moving the object moves the shape; its rotation and scale are ignored,
/// so a scatter's box size does not stretch it. Only X/Z matter: the shape is laid flat on the terrain.
///
/// Draw one with the Line or Area tool in the Terrain Stack window's Objects tab, or <c>terrain add_scatter --shape</c>.
/// Lives under the stack, so it is EditorOnly like every stamp.
/// </summary>
[ExecuteAlways]
[DisallowMultipleComponent]
[AddComponentMenu("Terrain Stack/Terrain Spline")]
public class TerrainSpline : MonoBehaviour
{
    [Tooltip("The points the curve passes through, relative to this object's position. Only X and Z count.")]
    public List<Vector3> points = new List<Vector3>();

    [Tooltip("On: an outline, trees go inside it. Off: a line, trees go in a band along it.")]
    public bool closed = true;

    [Range(0f, 1f)]
    [Tooltip("How tightly the curve is pulled between the points: 0 is round, 1 straight lines.")]
    public float tension = 0.25f;

    [Min(0.5f)]
    [Tooltip("For a line: how wide the band of trees along it is, in metres.")]
    public float width = 12f;

    [Min(0f)]
    [Tooltip("Metres over which the trees thin out towards the edge. 0 is a hard edge.")]
    public float edgeFade = 4f;

    /// <summary>Enough points to make a shape: two for a line, three for an outline.</summary>
    public bool IsValid => points != null && points.Count >= (closed ? 3 : 2);

    /// <summary>A point of the shape in world space (X/Z; Y as drawn).</summary>
    public Vector3 WorldPoint(int i) => transform.position + points[i];

    /// <summary>A world position as a point of the shape.</summary>
    public Vector3 LocalPoint(Vector3 world) => world - transform.position;

    // Some components only get an enabled checkbox with one of these; the scatter switches the shape on and off with it.
    private void OnEnable() { }

    /// <summary>Changes whenever anything that moves the trees does.</summary>
    public int Fingerprint()
    {
        var hash = new HashCode();
        hash.Add(transform.position.x);
        hash.Add(transform.position.z);
        hash.Add(closed);
        hash.Add(tension);
        hash.Add(width);
        hash.Add(edgeFade);
        foreach (Vector3 p in points) { hash.Add(p.x); hash.Add(p.z); }
        return hash.ToHashCode();
    }

    /// <summary>The smooth curve through the points, in world space, about every <paramref name="step"/> metres.</summary>
    public List<Vector3> Curve(float step = 2f)
    {
        var result = new List<Vector3>();
        int n = points.Count;
        if (n == 0) return result;
        if (n == 1) { result.Add(WorldPoint(0)); return result; }
        int spans = closed ? n : n - 1;
        float k = 1f - tension;
        for (int i = 0; i < spans; i++)
        {
            Vector3 p0 = At(i - 1), p1 = At(i), p2 = At(i + 1), p3 = At(i + 2);
            Vector3 m1 = (p2 - p0) * (0.5f * k), m2 = (p3 - p1) * (0.5f * k);
            float length = Vector2.Distance(new Vector2(p1.x, p1.z), new Vector2(p2.x, p2.z));
            int steps = Mathf.Clamp(Mathf.CeilToInt(length / Mathf.Max(step, 0.1f)), 1, 64);
            for (int s = 0; s < steps; s++)
            {
                float t = s / (float)steps, t2 = t * t, t3 = t2 * t;
                result.Add((2f * t3 - 3f * t2 + 1f) * p1 + (t3 - 2f * t2 + t) * m1 + (-2f * t3 + 3f * t2) * p2 + (t3 - t2) * m2);
            }
        }
        if (!closed) result.Add(WorldPoint(n - 1));
        return result;
    }

    /// <summary>Point i of the shape in world space; past the ends of a line, the end point; round the loop for an outline.</summary>
    private Vector3 At(int i)
    {
        int n = points.Count;
        i = closed ? ((i % n) + n) % n : Mathf.Clamp(i, 0, n - 1);
        return WorldPoint(i);
    }

    /// <summary>The shape, ready to ask "how much is this spot inside?" many times. Null when it has too few points.</summary>
    public Area GetArea() => IsValid ? new Area(Curve(), closed, closed ? 0f : width * 0.5f, edgeFade) : null;

    /// <summary>The flattened shape: weight 1 well inside, fading to 0 at the edge.</summary>
    public sealed class Area
    {
        private readonly Vector2[] m_Points;
        private readonly bool m_Closed;
        private readonly float m_Half, m_Fade;

        /// <summary>World X/Z bounds of everything with any weight: x, y = min X/Z; width, height = size.</summary>
        public readonly Rect Bounds;

        public Area(List<Vector3> curve, bool closed, float halfWidth, float fade)
        {
            m_Points = new Vector2[curve.Count];
            for (int i = 0; i < curve.Count; i++) m_Points[i] = new Vector2(curve[i].x, curve[i].z);
            m_Closed = closed;
            m_Half = halfWidth;
            m_Fade = closed ? Mathf.Max(fade, 0.0001f) : Mathf.Clamp(fade, 0.0001f, Mathf.Max(halfWidth, 0.0001f));
            Vector2 lo = new Vector2(float.MaxValue, float.MaxValue), hi = new Vector2(float.MinValue, float.MinValue);
            foreach (Vector2 p in m_Points) { lo = Vector2.Min(lo, p); hi = Vector2.Max(hi, p); }
            lo -= Vector2.one * halfWidth;
            hi += Vector2.one * halfWidth;
            Bounds = Rect.MinMaxRect(lo.x, lo.y, hi.x, hi.y);
        }

        /// <summary>0..1: how far a world X/Z spot is inside the shape, smoothed like the box and radial falloff.</summary>
        public float Mask(Vector2 p)
        {
            if (p.x < Bounds.xMin || p.x > Bounds.xMax || p.y < Bounds.yMin || p.y > Bounds.yMax) return 0f;
            float d = Mathf.Sqrt(Distance2(p));
            float m;
            if (m_Closed)
            {
                if (!Inside(p)) return 0f;
                m = Mathf.Clamp01(d / m_Fade);
            }
            else m = Mathf.Clamp01((m_Half - d) / m_Fade);
            return m * m * (3f - 2f * m);
        }

        /// <summary>Metres from a world X/Z spot to the line (or outline).</summary>
        public float Distance(Vector2 p) => Mathf.Sqrt(Distance2(p));

        private float Distance2(Vector2 p)
        {
            float best = float.MaxValue;
            int n = m_Points.Length, segments = m_Closed ? n : n - 1;
            for (int i = 0; i < segments; i++)
            {
                Vector2 a = m_Points[i], b = m_Points[(i + 1) % n], ab = b - a;
                float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-8f));
                float d = (a + ab * t - p).sqrMagnitude;
                if (d < best) best = d;
            }
            return best;
        }

        private bool Inside(Vector2 p)
        {
            bool inside = false;
            for (int i = 0, j = m_Points.Length - 1; i < m_Points.Length; j = i++)
            {
                Vector2 a = m_Points[i], b = m_Points[j];
                if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
            }
            return inside;
        }
    }

    // ---- gizmos: the curve laid on the terrain, and for a line the edges of its band

    private List<Vector3> m_Gizmo;
    private int m_GizmoKey;

    private void OnDrawGizmos() => Draw(new Color(0.45f, 0.9f, 0.45f, 0.45f));

    private void OnDrawGizmosSelected() => Draw(new Color(0.45f, 0.9f, 0.45f, 1f));

    private void Draw(Color colour)
    {
        if (!isActiveAndEnabled || points.Count < 2) return;
        int key = Fingerprint();
        if (m_Gizmo == null || key != m_GizmoKey)
        {
            m_GizmoKey = key;
            m_Gizmo = Curve(2f);
            if (closed && m_Gizmo.Count > 0) m_Gizmo.Add(m_Gizmo[0]);
            for (int i = 0; i < m_Gizmo.Count; i++) m_Gizmo[i] = OnGround(m_Gizmo[i]);
        }
        Gizmos.color = colour;
        for (int i = 1; i < m_Gizmo.Count; i++) Gizmos.DrawLine(m_Gizmo[i - 1], m_Gizmo[i]);
        if (closed) return;
        // The band's two edges.
        Gizmos.color = new Color(colour.r, colour.g, colour.b, colour.a * 0.5f);
        float half = width * 0.5f;
        for (int side = -1; side <= 1; side += 2)
            for (int i = 1; i < m_Gizmo.Count; i++)
            {
                Vector3 a = m_Gizmo[i - 1], b = m_Gizmo[i], dir = b - a;
                dir.y = 0f;
                if (dir.sqrMagnitude < 1e-6f) continue;
                Vector3 offset = Vector3.Cross(Vector3.up, dir.normalized) * (half * side);
                Gizmos.DrawLine(OnGround(a + offset), OnGround(b + offset));
            }
    }

    /// <summary>A point dropped onto whichever terrain is under it, just above the ground.</summary>
    public static Vector3 OnGround(Vector3 p)
    {
        foreach (Terrain t in Terrain.activeTerrains)
        {
            if (t == null || t.terrainData == null) continue;
            Vector3 o = t.transform.position, s = t.terrainData.size;
            if (p.x < o.x || p.x > o.x + s.x || p.z < o.z || p.z > o.z + s.z) continue;
            return new Vector3(p.x, t.SampleHeight(p) + o.y + 0.3f, p.z);
        }
        return p;
    }
}
