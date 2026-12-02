using UnityEngine;

/// <summary>
/// A sculpt layer: hand sculpting kept as a stamp, so it stays non-destructive like the rest of the stack. Sculpt the
/// terrain with Unity's own terrain brushes; when a stroke settles, the change it made is added into the stack's
/// sculpt target (or the last sculpt layer, or a new one over the whole terrain) and the terrain is rebuilt from the
/// stack as usual (TerrainStackSculpt in the Editor does this).
///
/// The layer stores how far the ground was raised or lowered, in metres, in a float texture of its own. It is placed
/// like any height stamp: position X/Z is the centre, scale X/Z the footprint, rotation Y the turn, so moving or
/// scaling it moves or stretches the sculpting. Scale Y is the strength (1 = as sculpted, 2 = twice as high, -1 turns
/// hills into pits). It is always added to the ground under it, at its place in the stack. Opacity and falloff work
/// as on other stamps.
/// </summary>
[ExecuteAlways]
[AddComponentMenu("Terrain Stack/Sculpt Layer")]
public class SculptStamp : HeightStamp
{
    [Tooltip("The sculpting: height change in metres per texel (single channel float). Made and written by the Terrain Stack.")]
    public Texture2D sculpt;

    /// <summary>Bumped every time the sculpting changes, so the stack sees it and rebuilds.</summary>
    [HideInInspector] public int revision;

    /// <summary>Multiplier on the sculpted heights (transform scale Y).</summary>
    public float Strength => transform.lossyScale.y;

    /// <summary>Footprint to world: X/Z in -0.5..0.5 across the layer, no height.</summary>
    public Matrix4x4 Footprint
    {
        get
        {
            Vector3 s = transform.lossyScale, p = transform.position;
            return Matrix4x4.TRS(new Vector3(p.x, 0f, p.z), Quaternion.Euler(0f, transform.eulerAngles.y, 0f),
                new Vector3(Mathf.Max(Mathf.Abs(s.x), 0.001f), 1f, Mathf.Max(Mathf.Abs(s.z), 0.001f)));
        }
    }

    private void Reset()
    {
        mode = BlendMode.Add;
        falloff = FalloffShape.None;
        falloffRange = 0.1f;
    }

    private void OnDrawGizmosSelected()
    {
        if (!enabled) return;
        Gizmos.matrix = Footprint;
        Gizmos.color = new Color(1f, 0.75f, 0.35f);
        Gizmos.DrawWireCube(new Vector3(0f, transform.position.y, 0f), new Vector3(1f, 0f, 1f));
        Gizmos.matrix = Matrix4x4.identity;
    }
}
