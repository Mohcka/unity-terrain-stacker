using UnityEngine;

/// <summary>
/// One terrain layer laid over the terrain, as a child of a <see cref="TerrainStack"/>. Texture stamps are applied
/// after all the height stamps, top of the hierarchy first, each one going over the ones before it. Where a stamp
/// shows is its weight, narrowed by its area and by filters that read the finished heights: only between two
/// heights, only on certain slopes, broken up by noise.
///
/// With the area set to Everywhere the transform does not matter. Otherwise position X/Z is the centre, scale X/Z the
/// footprint in metres and rotation Y the turn, the same as a height stamp.
///
/// Inside a <see cref="TextureGroup"/> that sets the area, the group's area, falloff and transform are used instead
/// of the stamp's own; the stamp keeps its layer, weight and filters.
/// </summary>
[ExecuteAlways]
[AddComponentMenu("Terrain Stack/Texture Stamp")]
public class TextureStamp : TerrainStamp
{
    public enum Area { Everywhere, Box, Radial }

    [Tooltip("The terrain layer this stamp paints. The stack adds the layers its stamps use to the terrain by itself.")]
    public TerrainLayer layer;

    [Range(0f, 1f)]
    [Tooltip("How strongly the layer covers what is under it.")]
    public float weight = 1f;

    [Tooltip("Everywhere: the whole terrain. Box or Radial: only inside the stamp's footprint.")]
    public Area area = Area.Everywhere;

    [Range(0f, 1f)]
    [Tooltip("How far in from the edge of the footprint the fade reaches. 0 is a hard edge.")]
    public float falloffRange = 0.35f;

    [Tooltip("Only show between two world heights.")]
    public bool heightFilter;

    [Tooltip("World heights in metres the layer shows between at full strength. To cover everything below a height, drag the low end to the bottom.")]
    [MinMaxRange]
    public Vector2 heightRange = new Vector2(0f, 100f);

    [Min(0f)]
    [Tooltip("Metres over which the layer fades in below the range and out above it.")]
    public float heightSmoothing = 10f;

    [Tooltip("Only show on ground of a certain steepness.")]
    public bool slopeFilter;

    [Tooltip("Slope in degrees the layer shows between at full strength: 0 is level, 90 a cliff.")]
    [MinMaxRange(0f, 90f)]
    public Vector2 slopeRange = new Vector2(30f, 90f);

    [Min(0f)]
    [Tooltip("Degrees over which the layer fades in below the range and out above it.")]
    public float slopeSmoothing = 8f;

    [Tooltip("Break the layer up into patches with noise.")]
    public bool noise;

    [Min(0.1f)]
    [Tooltip("Size of the patches in metres.")]
    public float noiseScale = 40f;

    [Range(0f, 1f)]
    [Tooltip("How much of the layer the noise removes. 0 leaves it whole.")]
    public float noiseAmount = 0.6f;

    /// <summary>The nearest enabled group above this stamp that sets the area, or null when the stamp uses its own.</summary>
    public TextureGroup AreaGroup
    {
        get
        {
            for (Transform t = transform.parent; t != null; t = t.parent)
            {
                if (t.GetComponent<TerrainStack>() != null) return null;
                var group = t.GetComponent<TextureGroup>();
                if (group != null && group.enabled && group.overrideArea) return group;
            }
            return null;
        }
    }

    /// <summary>The area the stamp is applied in: its group's when a group sets it, else its own.</summary>
    public Area EffectiveArea { get { TextureGroup g = AreaGroup; return g != null ? g.area : area; } }

    /// <summary>The falloff of the area the stamp is applied in.</summary>
    public float EffectiveFalloff { get { TextureGroup g = AreaGroup; return g != null ? g.falloffRange : falloffRange; } }

    /// <summary>The footprint the area is measured in: the group's when a group sets the area, else the stamp's.</summary>
    public Matrix4x4 EffectiveFootprint { get { TextureGroup g = AreaGroup; return g != null ? g.Footprint : Footprint; } }

    /// <summary>The stamp's weight times the weight of every enabled group it is in.</summary>
    public float EffectiveWeight
    {
        get
        {
            float w = weight;
            for (Transform t = transform.parent; t != null; t = t.parent)
            {
                if (t.GetComponent<TerrainStack>() != null) break;
                var group = t.GetComponent<TextureGroup>();
                if (group != null && group.enabled) w *= group.weight;
            }
            return w;
        }
    }

    /// <summary>Footprint to world: X/Z in -0.5..0.5.</summary>
    public Matrix4x4 Footprint => FootprintOf(transform);

    /// <summary>A transform's footprint: its X/Z position, Y turn and X/Z scale, flattened onto the ground.</summary>
    public static Matrix4x4 FootprintOf(Transform transform)
    {
        Vector3 p = transform.position, s = transform.lossyScale;
        return Matrix4x4.TRS(new Vector3(p.x, 0f, p.z), Quaternion.Euler(0f, transform.eulerAngles.y, 0f),
            new Vector3(Mathf.Max(Mathf.Abs(s.x), 0.001f), 1f, Mathf.Max(Mathf.Abs(s.z), 0.001f)));
    }

    private void OnDrawGizmos()
    {
        if (enabled && area != Area.Everywhere && AreaGroup == null) AreaOutline.DrawGizmo(transform, area == Area.Radial, falloffRange, new Color(0.95f, 0.8f, 0.3f, 0.35f));
    }

    private void OnDrawGizmosSelected()
    {
        if (enabled && area != Area.Everywhere && AreaGroup == null) AreaOutline.DrawGizmo(transform, area == Area.Radial, falloffRange, new Color(0.95f, 0.8f, 0.3f, 1f));
    }
}
