using UnityEngine;

/// <summary>
/// One heightmap placed on the terrain, as a child of a <see cref="TerrainStack"/>. The transform is the placement:
/// position X/Z is the centre, position Y the height the stamp's black sits at, scale X/Z the footprint in metres,
/// scale Y the height in metres from black to white, and rotation Y turns it. Move, rotate and scale it with the
/// normal tools; the terrain follows.
///
/// No heightmap means a flat pad, handy for flattening ground for buildings: its top is at position Y, so a pad at
/// Y 0 is flush with ground at 0 and whatever stands on Y sits on it. Scale Y is then how deep the box reaches below
/// the top (it only matters in Add / Subtract, as the amount).
/// </summary>
[ExecuteAlways]
[AddComponentMenu("Terrain Stack/Height Stamp")]
public class HeightStamp : TerrainStamp
{
    public enum BlendMode
    {
        [Tooltip("Replace the ground with the stamp.")] Override,
        [Tooltip("Raise the ground by the stamp.")] Add,
        [Tooltip("Lower the ground by the stamp.")] Subtract,
        [Tooltip("Keep whichever is higher: the stamp only shows where it rises above the ground.")] Max,
        [Tooltip("Keep whichever is lower: the stamp only cuts where it dips below the ground.")] Min,
        [Tooltip("Scale the ground's height above ground level by the stamp: white keeps it, black flattens it.")] Multiply,
    }

    public enum FalloffShape { None, Box, Radial }

    [Tooltip("Greyscale heightmap, black low and white high. 16-bit, linear (sRGB off) textures give smooth slopes; 8-bit ones terrace.")]
    public Texture2D heightmap;

    [Tooltip("How the stamp combines with everything above it in the stack.")]
    public BlendMode mode = BlendMode.Max;

    [Range(0f, 1f)]
    [Tooltip("How much of the stamp is applied.")]
    public float opacity = 1f;

    [Tooltip("Swap black and white: a mountain becomes a pit.")]
    public bool invert;

    [Tooltip("How the stamp fades out towards its edge.")]
    public FalloffShape falloff = FalloffShape.Radial;

    [Range(0f, 1f)]
    [Tooltip("How far in from the edge the fade reaches. 0 is a hard edge, 1 fades all the way to the centre.")]
    public float falloffRange = 0.35f;

    [Tooltip("Cap how far this stamp moves the ground from what the stamps above it made. Past the cap the change goes flat, " +
             "following the ground under it: on a slope a capped dig is a dent of even depth along the slope.")]
    public bool limitChange;

    [Min(0f)]
    [Tooltip("The most it may lower the ground, in metres. Set it high to leave lowering free.")]
    public float maxLower = 1f;

    [Min(0f)]
    [Tooltip("The most it may raise the ground, in metres. Set it high to leave raising free.")]
    public float maxRaise = 1f;

    [Min(0f)]
    [Tooltip("Metres over which the change eases into the cap, so the flat part has no hard crease. 0 is a hard cap. Never more than the cap itself.")]
    public float limitSoftness = 0.25f;

    [Tooltip("Measure the cap from the stack's ground level instead of from what the stamps above made: the stamp can't take the " +
             "ground below ground level minus Lower, or above ground level plus Raise. Overlapping digs (or raises) then don't add up: " +
             "together they reach the cap, not twice it. A dig into ground above ground level (a hill) is not capped. Not for sculpt layers.")]
    public bool limitFromGround;

    [Header("Spacing")]
    [Tooltip("Mark what this stamp makes (wherever it changes the ground by more than Room threshold) so later stamps with " +
             "Keep spacing stay away from it. Like MicroVerse's tree distance fields, built in stack order: only stamps above " +
             "the one keeping its distance count.")]
    public bool makeRoom;

    [Min(0f)]
    [Tooltip("Make room: metres the ground must be raised or lowered by this stamp to count as taken. Small, so the edge of a mound counts.")]
    public float roomThreshold = 0.3f;

    [Tooltip("Stay away from what the stamps above with Make room made: this stamp fades out within Spacing metres of it, " +
             "coming back over Spacing fade. Order matters: move it below the stamps it avoids.")]
    public bool keepSpacing;

    [Min(0f)]
    [Tooltip("Keep spacing: metres of clear ground left round what the earlier stamps made.")]
    public float spacing = 6f;

    [Min(0f)]
    [Tooltip("Keep spacing: metres beyond the gap over which this stamp comes back to full strength.")]
    public float spacingFade = 6f;

    [Header("Trees")]
    [Tooltip("Take the scatters' trees off the footprint: a pad under a town or a house keeps the forest out. " +
             "Earlier: removes the trees of scatters before it. Later: keeps scatters after it from planting. All: both.")]
    public TreeClearing clearTrees = TreeClearing.Off;

    [Tooltip("Metres past the footprint's edge cleared as well. Negative: stops that far inside it.")]
    public float clearMargin = 0f;

    [Min(0f)]
    [Tooltip("Metres beyond the cleared part over which trees come back, so the forest edge is not a hard line.")]
    public float clearFalloff = 4f;

    /// <summary>
    /// 0..1: how fully a world X/Z spot is cleared of trees. 1 over the footprint (a box, or an ellipse for a radial
    /// falloff) grown by <see cref="clearMargin"/>, easing to 0 over <see cref="clearFalloff"/> beyond it.
    /// </summary>
    public float ClearMask(Vector2 p)
    {
        Vector3 c = transform.position;
        Vector3 l = Quaternion.Euler(0f, -transform.eulerAngles.y, 0f) * new Vector3(p.x - c.x, 0f, p.y - c.z);
        Vector2 h = Size * 0.5f;
        float outside;
        if (falloff == FalloffShape.Radial)
        {
            float r = new Vector2(l.x / Mathf.Max(h.x, 0.001f), l.z / Mathf.Max(h.y, 0.001f)).magnitude;
            outside = (r - 1f) * Mathf.Min(h.x, h.y);
        }
        else outside = Mathf.Max(Mathf.Abs(l.x) - h.x, Mathf.Abs(l.z) - h.y);
        float m = 1f - Mathf.Clamp01((outside - clearMargin) / Mathf.Max(clearFalloff, 0.0001f));
        return m * m * (3f - 2f * m);
    }

    /// <summary>World X/Z rectangle outside which <see cref="ClearMask"/> is 0.</summary>
    public Rect ClearBounds
    {
        get
        {
            Vector3 c = transform.position;
            float reach = Size.magnitude * 0.5f + Mathf.Max(clearMargin, 0f) + clearFalloff;
            return new Rect(c.x - reach, c.z - reach, reach * 2f, reach * 2f);
        }
    }

    /// <summary>Footprint in metres (transform scale X/Z).</summary>
    public Vector2 Size => new Vector2(Mathf.Abs(transform.lossyScale.x), Mathf.Abs(transform.lossyScale.z));

    /// <summary>Metres from black to white (transform scale Y).</summary>
    public float Height => transform.lossyScale.y;

    /// <summary>World height of the stamp's black: position Y, or for a flat pad (all white) Y minus the height, so its top is at Y.</summary>
    public virtual float Base => heightmap == null ? transform.position.y - Height : transform.position.y;

    /// <summary>Stamp space to world: X/Z in -0.5..0.5 across the footprint, Y in 0..1 from black to white.</summary>
    public Matrix4x4 Placement
    {
        get
        {
            Vector3 s = transform.lossyScale;
            Vector3 p = transform.position;
            return Matrix4x4.TRS(new Vector3(p.x, Base, p.z), Quaternion.Euler(0f, transform.eulerAngles.y, 0f),
                new Vector3(Mathf.Max(Mathf.Abs(s.x), 0.001f), s.y, Mathf.Max(Mathf.Abs(s.z), 0.001f)));
        }
    }

    private static Color ModeColor(BlendMode m)
    {
        switch (m)
        {
            case BlendMode.Add: return new Color(0.45f, 0.85f, 0.45f);
            case BlendMode.Subtract: return new Color(0.95f, 0.45f, 0.4f);
            case BlendMode.Min: return new Color(0.95f, 0.65f, 0.3f);
            case BlendMode.Override: return new Color(0.85f, 0.85f, 0.85f);
            case BlendMode.Multiply: return new Color(0.75f, 0.55f, 0.95f);
            default: return new Color(0.4f, 0.75f, 1f);
        }
    }

    private void OnDrawGizmos()
    {
        if (!enabled) return;
        Color c = ModeColor(mode);
        c.a = 0.35f;
        DrawBounds(c);
    }

    private void OnDrawGizmosSelected()
    {
        if (!enabled) return;
        DrawBounds(ModeColor(mode));
    }

    private void DrawBounds(Color c)
    {
        Gizmos.matrix = Placement;
        Gizmos.color = c;
        Gizmos.DrawWireCube(new Vector3(0f, 0.5f, 0f), Vector3.one);
        Gizmos.matrix = Matrix4x4.identity;
    }
}
