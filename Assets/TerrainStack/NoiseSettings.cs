using System;
using UnityEngine;

/// <summary>
/// A procedural noise, with the same types and controls as MicroVerse's noise (its "Understanding Noise" section):
/// Simple, FBM, Worley, Worm, WormFBM or a Texture, in World or Stamp space, with frequency (here as a feature size in
/// metres), amplitude, offset and balance. Evaluated on the GPU by TerrainStackNoise.cginc; the value is around 0..1
/// (0.5 in the middle) and, as in MicroVerse, can go past either end once amplitude and balance push it.
///
/// The algorithms: Simple is gradient (Perlin) noise; FBM is fractional Brownian motion, octaves of gradient noise at
/// rising frequency and falling strength; Worley is cellular noise (Worley 1996), 1 minus the distance to the nearest
/// of one random point per cell, so each point is a round bump; Worm is ridged noise, 1 - |gradient noise| sharpened,
/// thin wandering lines; WormFBM is ridged multifractal (Musgrave), octaves of that, each weighted by the one before.
/// MicroVerse does not publish its formulas, so these match its kinds and controls, not its exact pixels.
/// </summary>
[Serializable]
public class NoiseSettings
{
    public enum Type
    {
        [Tooltip("Gradient (Perlin) noise: soft, even blobs.")] Simple,
        [Tooltip("Fractional Brownian motion: octaves of gradient noise, natural rolling ground with detail.")] FBM,
        [Tooltip("Cellular noise: a round bump round each of a scatter of points. Mounds, hummocks, cells.")] Worley,
        [Tooltip("Ridged noise: thin wandering lines, like channels or ridges.")] Worm,
        [Tooltip("Ridged multifractal: branching, rougher lines.")] WormFBM,
        [Tooltip("Your own greyscale texture, tiled once per Size.")] Texture,
    }

    public enum Space
    {
        [Tooltip("The noise is fixed to the world: moving the stamp slides it through the same noise.")] World,
        [Tooltip("The noise moves and turns with the stamp.")] Stamp,
    }

    [Tooltip("Which noise.")]
    public Type type = Type.FBM;

    [Tooltip("World: fixed to the world, the stamp moves through it. Stamp: moves and turns with the stamp.")]
    public Space space = Space.World;

    [Tooltip("Stamp space: scaling the stamp stretches the noise with it, like a heightmap, instead of showing more of it. " +
             "Size is then in metres at the footprint the stamp had when this was turned on (Scale reference).")]
    public bool scaleWithStamp;

    [Tooltip("The footprint (X, Z metres) at which Size is measured when Scale with stamp is on. Set when it is turned on.")]
    public Vector2 scaleReference;

    [Min(0.1f)]
    [Tooltip("Size of one feature in metres (MicroVerse's frequency, the other way up): a Worley cell, a blob, one texture tile.")]
    public float size = 30f;

    [Tooltip("Contrast round the middle (0.5). Above 1 pushes values past 0 and 1; negative inverts.")]
    public float amplitude = 1f;

    [Tooltip("Shifts every value up (towards white) or down (towards black).")]
    public float balance = 0f;

    [Tooltip("Moves the noise, in metres (X, Z).")]
    public Vector2 offset;

    [Tooltip("A different seed gives a different noise with the same look.")]
    public int seed;

    [Range(1, 8)]
    [Tooltip("FBM and WormFBM: how many layers of detail.")]
    public int octaves = 4;

    [Range(1.2f, 4f)]
    [Tooltip("FBM and WormFBM: how much finer each layer is than the one before (2 = twice as fine).")]
    public float lacunarity = 2f;

    [Range(0.1f, 0.9f)]
    [Tooltip("FBM and WormFBM: how much weaker each layer is than the one before.")]
    public float gain = 0.5f;

    [Range(0f, 1f)]
    [Tooltip("Worley: how far the points wander from a regular grid. 0 is a grid of identical bumps.")]
    public float jitter = 1f;

    [Tooltip("Texture: greyscale, white high. Tiles once per Size.")]
    public Texture2D texture;

    /// <summary>Everything that changes the noise, for the stack's change detection.</summary>
    public void AddTo(ref HashCode hash)
    {
        hash.Add((int)type); hash.Add((int)space); hash.Add(size); hash.Add(amplitude); hash.Add(balance);
        hash.Add(offset); hash.Add(seed); hash.Add(octaves); hash.Add(lacunarity); hash.Add(gain); hash.Add(jitter);
        hash.Add(texture != null ? texture.GetInstanceID() : 0);
        hash.Add(scaleWithStamp); hash.Add(scaleReference);
    }

    /// <summary>A short summary, "worley 25 m amp 3 bal -0.6 seed 2".</summary>
    public override string ToString()
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string s = type.ToString().ToLowerInvariant() + " " + size.ToString("0.###", inv) + " m";
        if (amplitude != 1f) s += " amp " + amplitude.ToString("0.###", inv);
        if (balance != 0f) s += " bal " + balance.ToString("0.###", inv);
        if (type == Type.FBM || type == Type.WormFBM) s += " oct " + octaves;
        if (type == Type.Worley && jitter != 1f) s += " jitter " + jitter.ToString("0.###", inv);
        if (seed != 0) s += " seed " + seed;
        if (space == Space.Stamp) s += ScalesWithStamp ? " stamp space, scales with it" : " stamp space";
        return s;
    }

    /// <summary>
    /// World X/Z to noise coordinates (one unit per feature), for the shader: <paramref name="footprint"/> is the
    /// stamp's footprint to world (X/Z -0.5..0.5 across it), used in Stamp space.
    /// </summary>
    public Matrix4x4 WorldToNoise(Matrix4x4 footprint)
    {
        float inv = 1f / Mathf.Max(size, 0.1f);
        // The seed moves the noise far from where seed 0 is, so it reads as a different noise (same look).
        var shift = new Vector3(Frac(seed * 0.6180339f) * 997f, 0f, Frac(seed * 0.4142136f) * 991f);
        Matrix4x4 toMetres = Matrix4x4.Translate(new Vector3(offset.x, 0f, offset.y));
        if (space == Space.Stamp)
        {
            // Footprint units (-0.5..0.5) to metres: at the stamp's own size the features keep their size in metres;
            // at the reference size they stretch as the stamp is scaled.
            Vector3 s = footprint.lossyScale;
            Vector2 m = ScalesWithStamp ? scaleReference : new Vector2(s.x, s.z);
            toMetres = toMetres * Matrix4x4.Scale(new Vector3(m.x, 1f, m.y)) * footprint.inverse;
        }
        return Matrix4x4.Translate(shift) * Matrix4x4.Scale(new Vector3(inv, 1f, inv)) * toMetres;
    }

    /// <summary>Stamp space, scaling with the stamp, with a reference footprint to measure Size at.</summary>
    public bool ScalesWithStamp => space == Space.Stamp && scaleWithStamp && scaleReference.x > 0.001f && scaleReference.y > 0.001f;

    private static float Frac(float v) => v - Mathf.Floor(v);
}
