using UnityEngine;

/// <summary>
/// Shows a Vector2 as a from-to range: a slider with a handle at each end, with the exact numbers beside it. x is the
/// low end, y the high end. The slider runs between fixed limits, or (<see cref="terrainHeight"/>) from the bottom to
/// the top of the terrains the stamp's stack drives, in world metres.
/// Drawn by MinMaxRangeDrawer in the Editor.
/// </summary>
public class MinMaxRangeAttribute : PropertyAttribute
{
    public readonly float min, max;
    public readonly bool terrainHeight;

    /// <summary>A range between fixed limits, e.g. slope in degrees from 0 to 90.</summary>
    public MinMaxRangeAttribute(float min, float max)
    {
        this.min = min;
        this.max = max;
    }

    /// <summary>A range of world heights: the slider spans the stack's terrains, bottom to top.</summary>
    public MinMaxRangeAttribute()
    {
        terrainHeight = true;
    }
}
