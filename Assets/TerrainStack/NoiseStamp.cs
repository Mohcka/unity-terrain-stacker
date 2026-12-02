using UnityEngine;

/// <summary>
/// A height stamp whose heightmap is a procedural noise (<see cref="NoiseSettings"/>) instead of a texture, like
/// MicroVerse's noise on heights. Everything else is a height stamp's: position Y is where the noise's black (0) sits,
/// scale Y the metres from black to white, scale X/Z the footprint, and the blend mode, falloff, opacity, invert,
/// limit and tree clearing all work the same. The noise is clamped to 0..1 here, so the stamp never reaches past its box.
///
/// Mounds in a marsh: Worley, mode Max, Y a little under the marsh bed and height enough to rise out of the water;
/// push amplitude up and balance down so only the middle of each cell rises, as separate hummocks.
/// </summary>
[ExecuteAlways]
[AddComponentMenu("Terrain Stack/Noise Stamp")]
public class NoiseStamp : HeightStamp
{
    [Tooltip("The noise used as this stamp's heightmap.")]
    public NoiseSettings noise = new NoiseSettings();

    [Tooltip("Off: the stamp leaves the terrain alone (it is left out of the build, trees included), so its noise overlay " +
             "shows over the ground as it is without it. Handy for placing and tuning it before it shapes anything.")]
    public bool shapeTerrain = true;

    /// <summary>Whether it goes into the build: on, and shaping the terrain.</summary>
    public bool Shapes => enabled && shapeTerrain;

    /// <summary>Black sits at position Y (a noise stamp is never a flat pad).</summary>
    public override float Base => transform.position.y;

    /// <summary>Footprint to world: X/Z in -0.5..0.5 across the stamp, no height.</summary>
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
        falloff = FalloffShape.Radial;
        falloffRange = 0.3f;
    }
}
