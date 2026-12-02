using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// A <see cref="MinMaxRangeAttribute"/> Vector2 as one row: label, a two-handled slider, then the low and high
/// numbers. Dragging the bar between the handles moves the whole range. Typed numbers are kept in order (and, for
/// fixed limits, inside them).
///
/// For a height range the slider spans the terrains of the stamp's stack, bottom to top in world metres, so "from the
/// lowest point up to -1" is the low handle dragged all the way down. A typed number beyond the terrain is kept, and
/// the slider widens to show it.
/// </summary>
[CustomPropertyDrawer(typeof(MinMaxRangeAttribute))]
public class MinMaxRangeDrawer : PropertyDrawer
{
    public override VisualElement CreatePropertyGUI(SerializedProperty property)
    {
        var attr = (MinMaxRangeAttribute)attribute;
        Vector2 limits = Limits(attr, property.serializedObject.targetObject);

        // The slider carries the label, so Unity lines it up with the fields around it; the numbers sit on the right,
        // as on Unity's own range sliders.
        var row = new VisualElement { tooltip = property.tooltip };
        row.AddToClassList("ts-minmax");
        row.style.flexDirection = FlexDirection.Row;
        row.style.alignItems = Align.Center;

        var slider = new MinMaxSlider(preferredLabel ?? property.displayName, limits.x, limits.y, limits.x, limits.y) { bindingPath = property.propertyPath };
        slider.AddToClassList(BaseField<Vector2>.alignedFieldUssClassName);
        slider.AddToClassList("ts-minmax__slider");
        slider.style.flexGrow = 1;
        slider.style.flexShrink = 1;
        slider.style.marginRight = 4;
        if (attr.terrainHeight) slider.tooltip = "World height in metres. The slider runs from the bottom of the terrain to its top.";

        var low = new FloatField { bindingPath = property.propertyPath + ".x", tooltip = "Low end" };
        var high = new FloatField { bindingPath = property.propertyPath + ".y", tooltip = "High end" };
        foreach (FloatField field in new[] { low, high })
        {
            field.AddToClassList("ts-minmax__number");
            field.style.width = 42;
            field.style.flexShrink = 0;
            field.style.marginLeft = 2;
            field.style.marginRight = 0;
        }

        SerializedObject so = property.serializedObject;
        string path = property.propertyPath;
        low.RegisterValueChangedCallback(e => Clamp(so, path, attr, limits, true));
        high.RegisterValueChangedCallback(e => Clamp(so, path, attr, limits, false));

        // A height range follows the terrain (moved, resized) and widens to show a value set beyond it.
        if (attr.terrainHeight)
        {
            slider.RegisterCallback<AttachToPanelEvent>(_ => Widen(slider, attr, so, path));
            slider.schedule.Execute(() => Widen(slider, attr, so, path)).Every(500);
        }

        row.Add(slider);
        row.Add(low);
        row.Add(high);
        return row;
    }

    /// <summary>Fixed limits, or the bottom and top of the stack's terrains in world metres.</summary>
    private static Vector2 Limits(MinMaxRangeAttribute attr, Object target)
    {
        if (!attr.terrainHeight) return new Vector2(attr.min, attr.max);
        float min = float.MaxValue, max = float.MinValue;
        TerrainStack stack = target is Component c ? TerrainStack.Owner(c) : null;
        if (stack != null)
            foreach (Terrain terrain in stack.terrains)
            {
                if (terrain == null || terrain.terrainData == null) continue;
                float bottom = terrain.transform.position.y;
                min = Mathf.Min(min, bottom);
                max = Mathf.Max(max, bottom + terrain.terrainData.size.y);
            }
        return min < max ? new Vector2(min, max) : new Vector2(-100f, 500f); // a preset outside a stack: a sensible span
    }

    private static void Widen(MinMaxSlider slider, MinMaxRangeAttribute attr, SerializedObject so, string path)
    {
        if (so.targetObject == null) return;
        Vector2 limits = Limits(attr, so.targetObject);
        SerializedProperty p = so.FindProperty(path);
        if (p == null) return;
        Vector2 v = p.vector2Value;
        float lo = Mathf.Min(limits.x, v.x, v.y), hi = Mathf.Max(limits.y, v.x, v.y);
        if (!Mathf.Approximately(slider.lowLimit, lo) || !Mathf.Approximately(slider.highLimit, hi))
        {
            // Set the limit that grows first, so low never passes high on the way.
            if (lo < slider.lowLimit) { slider.lowLimit = lo; slider.highLimit = hi; }
            else { slider.highLimit = hi; slider.lowLimit = lo; }
            slider.SetValueWithoutNotify(v);
        }
    }

    private static void Clamp(SerializedObject so, string path, MinMaxRangeAttribute attr, Vector2 limits, bool lowChanged)
    {
        so.Update();
        SerializedProperty p = so.FindProperty(path);
        Vector2 v = p.vector2Value;
        Vector2 c = attr.terrainHeight ? v : new Vector2(Mathf.Clamp(v.x, limits.x, limits.y), Mathf.Clamp(v.y, limits.x, limits.y));
        if (c.x > c.y)
        {
            if (lowChanged) c.y = c.x;
            else c.x = c.y;
        }
        if (c == v) return;
        p.vector2Value = c;
        so.ApplyModifiedProperties();
    }
}
