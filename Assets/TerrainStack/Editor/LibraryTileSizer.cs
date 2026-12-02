using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// A thumbnail size slider for one of the Terrain Stack window's library grids, like the one in Unity's Project window.
/// The slider sets roughly how wide a tile is; the grid fits as many columns as that allows and the tiles share the row,
/// so there is no gap on the right. Tile images are square (heightmaps, textures and prefab previews all are). The size
/// is remembered in EditorPrefs under the given key, and every open grid with the same key follows a change made on any
/// of them (the Paths tab has several texture pickers sharing one size).
/// Call <see cref="Layout"/> after rebuilding the grid's tiles; it also runs when the grid is resized.
/// </summary>
public class LibraryTileSizer
{
    private const float TilePadding = 8f;        // .ts-tile { padding: 4px } in TerrainStackWindow.uss
    private const float ScrollerAllowance = 14f; // room for the vertical scrollbar, shown or not
    private const float NameHeight = 30f;        // a tile's name under its image

    private static event Action<string, float> Changed;

    private readonly ScrollView m_Scroll;
    private readonly VisualElement m_Grid;
    private readonly string m_Pref;
    private readonly float m_MinScrollHeight;

    /// <summary>The slider, for the caller to place (usually at the right of the hint under the grid).</summary>
    public Slider Slider { get; }

    public LibraryTileSizer(ScrollView scroll, VisualElement grid, string pref, float defaultSize, float minScrollHeight,
                            float low = 40f, float high = 500f)
    {
        m_Scroll = scroll;
        m_Grid = grid;
        m_Pref = pref;
        m_MinScrollHeight = minScrollHeight;

        Slider = new Slider(low, high) { tooltip = "Thumbnail size" };
        Slider.AddToClassList("ts-tile-size");
        Slider.SetValueWithoutNotify(Mathf.Clamp(EditorPrefs.GetFloat(pref, defaultSize), low, high));
        Slider.RegisterValueChangedCallback(e =>
        {
            EditorPrefs.SetFloat(m_Pref, e.newValue);
            Changed?.Invoke(m_Pref, e.newValue);
            Layout();
        });

        // Follow the other sliders with this key only while on screen, so closed windows don't linger in the event.
        grid.RegisterCallback<AttachToPanelEvent>(_ => { Changed -= OnChanged; Changed += OnChanged; });
        grid.RegisterCallback<DetachFromPanelEvent>(_ => Changed -= OnChanged);
        if (grid.panel != null) Changed += OnChanged;
        grid.RegisterCallback<GeometryChangedEvent>(_ => Layout());
    }

    /// <summary>A row with the hint on the left and the slider on the right, for under the grid.</summary>
    public VisualElement Foot(VisualElement hint)
    {
        var foot = new VisualElement();
        foot.AddToClassList("ts-library-foot");
        if (hint != null) foot.Add(hint);
        foot.Add(Slider);
        return foot;
    }

    private void OnChanged(string pref, float value)
    {
        if (pref != m_Pref || Mathf.Approximately(Slider.value, value)) return;
        Slider.SetValueWithoutNotify(value);
        Layout();
    }

    public void Layout()
    {
        if (m_Scroll == null || m_Grid == null) return;
        // Columns come from the scroll view's width less a fixed scrollbar allowance, not from the grid's own width:
        // the grid narrows when the scrollbar appears, and counting from it could flip the columns back and forth.
        IResolvedStyle s = m_Scroll.resolvedStyle;
        float width = s.width - s.paddingLeft - s.paddingRight - s.borderLeftWidth - s.borderRightWidth - ScrollerAllowance;
        if (float.IsNaN(width) || width <= 0f) return;
        int columns = Mathf.Max(1, Mathf.RoundToInt(width / Slider.value));
        float tileWidth = width / columns;
        StyleLength tileStyle = Length.Percent(100f / columns);
        StyleLength imageHeight = Mathf.Max(8f, Mathf.Floor(tileWidth - TilePadding));
        foreach (VisualElement tile in m_Grid.Children())
        {
            if (!tile.ClassListContains("ts-tile")) continue; // e.g. an "empty library" hint
            if (tile.style.width != tileStyle) tile.style.width = tileStyle;
            VisualElement image = tile.Q(className: "ts-tile__image");
            if (image != null && image.style.height != imageHeight) image.style.height = imageHeight;
        }
        // Tall enough for at least one whole row, however big the tiles get.
        StyleLength maxHeight = Mathf.Max(m_MinScrollHeight, tileWidth + NameHeight);
        if (m_Scroll.style.maxHeight != maxHeight) m_Scroll.style.maxHeight = maxHeight;
    }
}
