using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Grass, flowers and other small plants as Unity terrain details, under a <see cref="TerrainStack"/>. Like MicroVerse's
/// Details Stamp: one detail mesh per scatter (Unity's detail system draws one mesh per prototype, with no LODs), its
/// prototype settings (size range, size noise, density), and the same area and filters as a <see cref="TreeScatter"/>:
/// box / radial / everywhere or a drawn shape, height, slope, noise, the terrain layers painted there, and the water.
///
/// Unity does not place details one by one. It keeps a coverage map per prototype at the terrain's detail resolution
/// (one texel per metre on the 1024 m terrain), and the terrain scatters instances in each texel by that value and the
/// prototype's density (the terrain is in Coverage scatter mode, where a low value spreads them apart rather than
/// leaving one per texel). The stack writes those maps: each texel is the scatter's <see cref="amount"/> times its
/// area and filters there.
///
/// Details go on after the trees. They stay off what the trees stay off that is laid out for something else: height
/// stamps with tree clearing (pads under buildings), paths, and the lines other tools keep clear (bridges); a tree
/// scatter's own clearing only takes trees. Two scatters with the same mesh and settings share one prototype (their
/// coverage adds up), so Unity draws them together.
///
/// The details are written into the terrain, so they ship with the world without any script; the scatter itself is
/// EditorOnly like the rest of the stack.
/// </summary>
[ExecuteAlways]
[AddComponentMenu("Terrain Stack/Detail Scatter")]
public class DetailScatter : TerrainStamp
{
    [Tooltip("A prefab with a MeshFilter and MeshRenderer at its root and one material (grass clump, flower). Its material needs GPU instancing.")]
    public GameObject prefab;

    [Range(0f, 1f)]
    [Tooltip("How much of the ground it covers where every filter lets it through: the value written into the terrain's coverage map.")]
    public float amount = 1f;

    [Range(0.01f, 5f)]
    [Tooltip("The prototype's density (Unity's Detail Density in Coverage mode): how many instances a fully covered patch gets, relative to the mesh's size.")]
    public float density = 1f;

    [Tooltip("Random width between these, 1 being the mesh's own size.")]
    [MinMaxRange(0.1f, 6f)]
    public Vector2 width = new Vector2(1.5f, 2.5f);

    [Tooltip("Random height between these, 1 being the mesh's own height.")]
    [MinMaxRange(0.1f, 6f)]
    public Vector2 height = new Vector2(1.5f, 2.5f);

    [Min(0f)]
    [Tooltip("How patchy the sizes are over the ground (Unity's Noise Spread): small = sizes change quickly, large = broad areas of tall or short.")]
    public float noiseSpread = 0.3f;

    [Range(0f, 1f)]
    [Tooltip("How much each instance leans with the slope (0 upright, 1 square to the ground).")]
    public float alignToGround = 0.6f;

    [Tooltip("Change it for a different patch noise with the same settings.")]
    public int seed = 1;

    [Tooltip("Everywhere: the whole terrain. Box or Radial: only inside the scatter's footprint.")]
    public TextureStamp.Area area = TextureStamp.Area.Everywhere;

    [Range(0f, 1f)]
    [Tooltip("How far in from the edge it thins out. 0 is a hard edge.")]
    public float falloffRange = 0.35f;

    [Tooltip("A drawn outline or line on the ground. While it is switched on it is the area, instead of Everywhere, Box or Radial.")]
    public TerrainSpline spline;

    [Tooltip("Only between two world heights.")]
    public bool heightFilter;

    [Tooltip("World heights in metres it grows between.")]
    [MinMaxRange]
    public Vector2 heightRange = new Vector2(0f, 100f);

    [Min(0f)]
    [Tooltip("Metres over which it thins out below the range and above it.")]
    public float heightSmoothing = 2f;

    [Tooltip("Only on ground of a certain steepness.")]
    public bool slopeFilter = true;

    [Tooltip("Slope in degrees it grows on: 0 is level, 90 a cliff.")]
    [MinMaxRange(0f, 90f)]
    public Vector2 slopeRange = new Vector2(0f, 35f);

    [Min(0f)]
    [Tooltip("Degrees over which it thins out beyond the range.")]
    public float slopeSmoothing = 8f;

    [Tooltip("Break it up into patches with noise.")]
    public bool noise;

    [Min(0.1f)]
    [Tooltip("Size of the patches in metres.")]
    public float noiseScale = 25f;

    [Range(0f, 1f)]
    [Tooltip("How much of it the noise removes. 0 leaves it whole.")]
    public float noiseAmount = 0.6f;

    [Tooltip("Off: any ground. Only on: just where these layers are painted. Not on: anywhere but there.")]
    public TreeScatter.TextureMode textureFilter = TreeScatter.TextureMode.Off;

    [Tooltip("The terrain layers the texture filter looks at.")]
    public List<TerrainLayer> layers = new List<TerrainLayer>();

    [Range(0.05f, 1f)]
    [Tooltip("How much of the ground the listed layers must cover to count, 0..1. Less than full cover thins it out.")]
    public float layerThreshold = 0.5f;

    [Tooltip("None below the stack's water level.")]
    public bool avoidWater = true;

    /// <summary>About how many instances the terrain draws for this scatter (whole terrain), from the last pass.</summary>
    [HideInInspector] public int placed;

    /// <summary>How much ground it covered in the last pass, in square metres of full coverage.</summary>
    [HideInInspector] public float coveredArea;

    /// <summary>Instances per square metre where it covers the ground fully, measured from the terrain in the last pass.</summary>
    [HideInInspector] public float perSquareMetre;

    /// <summary>Footprint to world: X/Z in -0.5..0.5.</summary>
    public Matrix4x4 Footprint => TextureStamp.FootprintOf(transform);

    /// <summary>The drawn shape is the area: there is one, it is switched on and has enough points.</summary>
    public bool UsesSpline => spline != null && spline.isActiveAndEnabled && spline.IsValid;

    private void OnDrawGizmos()
    {
        if (enabled && area != TextureStamp.Area.Everywhere && !UsesSpline)
            AreaOutline.DrawGizmo(transform, area == TextureStamp.Area.Radial, falloffRange, new Color(0.75f, 0.9f, 0.3f, 0.35f));
    }

    private void OnDrawGizmosSelected()
    {
        if (enabled && area != TextureStamp.Area.Everywhere && !UsesSpline)
            AreaOutline.DrawGizmo(transform, area == TextureStamp.Area.Radial, falloffRange, new Color(0.75f, 0.9f, 0.3f, 1f));
    }
}
