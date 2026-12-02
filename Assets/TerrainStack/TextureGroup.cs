using UnityEngine;

/// <summary>
/// A set of texture stamps that work as one, like a MicroVerse texturing preset ("Alpine": rock, grass, dirt, snow).
/// The stamps are this object's children and are applied in hierarchy order, each with its own layer and filters.
/// With <see cref="overrideArea"/> on, the group decides where they all go (the role of MicroVerse's Falloff Override
/// component): its area and falloff replace the stamps' own, and moving, scaling or turning the group moves the whole
/// set. The group's weight scales every stamp under it, to fade the whole set in or out.
///
/// Save a group as a preset (a prefab) from the Terrain Stack window to drop it onto other terrains.
/// </summary>
[ExecuteAlways]
[DisallowMultipleComponent]
[AddComponentMenu("Terrain Stack/Texture Group")]
public class TextureGroup : TerrainStamp
{
    [Tooltip("The group sets the area for every stamp under it, instead of each stamp using its own.")]
    public bool overrideArea = true;

    [Tooltip("Everywhere: the whole terrain. Box or Radial: only inside the group's footprint.")]
    public TextureStamp.Area area = TextureStamp.Area.Everywhere;

    [Range(0f, 1f)]
    [Tooltip("How far in from the edge of the footprint the fade reaches. 0 is a hard edge.")]
    public float falloffRange = 0.35f;

    [Range(0f, 1f)]
    [Tooltip("Scales the weight of every stamp in the group.")]
    public float weight = 1f;

    /// <summary>Footprint to world: X/Z in -0.5..0.5. Position X/Z is the centre, scale X/Z the size, rotation Y the turn.</summary>
    public Matrix4x4 Footprint => TextureStamp.FootprintOf(transform);

    private void OnDrawGizmos()
    {
        if (enabled && overrideArea && area != TextureStamp.Area.Everywhere)
            AreaOutline.DrawGizmo(transform, area == TextureStamp.Area.Radial, falloffRange, new Color(0.45f, 0.85f, 1f, 0.35f));
    }

    private void OnDrawGizmosSelected()
    {
        if (enabled && overrideArea && area != TextureStamp.Area.Everywhere)
            AreaOutline.DrawGizmo(transform, area == TextureStamp.Area.Radial, falloffRange, new Color(0.45f, 0.85f, 1f, 1f));
    }
}
