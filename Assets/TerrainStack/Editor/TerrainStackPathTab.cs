using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// The Paths tab of the Terrain Stack window: draw trails onto the terrain (like MicroVerse's Spline Path) and choose
/// what they look like. The top card is for new paths: the Draw button, then the texture painted along the trail and
/// on its edges, shown as swatches, and the width. Below are the paths in the order they are applied, and the selected
/// path's own textures and settings. Built in code; layout classes in TerrainStackWindow.uss.
/// </summary>
public class TerrainStackPathTab
{
    private readonly Func<TerrainStack> m_GetStack;
    private readonly Action m_RefreshWindow;
    private readonly List<PathStamp> m_Paths = new List<PathStamp>();
    private readonly List<TerrainLayer> m_InUse = new List<TerrainLayer>();

    private readonly Button m_DrawButton;
    private readonly Label m_DrawHint;
    private readonly LayerPicker m_NewTrail, m_NewEdges;
    private readonly VisualElement m_Rows, m_Card, m_Fields;
    private readonly Label m_Empty, m_Title;
    private LayerPicker m_Trail, m_Edges;
    private PathStamp m_Selected;
    private int m_Signature;

    public TerrainStackPathTab(VisualElement root, Func<TerrainStack> getStack, Action refreshWindow)
    {
        m_GetStack = getStack;
        m_RefreshWindow = refreshWindow;

        // ---- new path
        VisualElement newCard = Card("New path", "drawn in the Scene view");
        m_DrawButton = new Button(ToggleDrawing) { tooltip = "Then drag along the terrain in the Scene view. Esc stops." };
        m_DrawButton.AddToClassList("ts-primary");
        newCard.Add(m_DrawButton);
        m_DrawHint = new Label();
        m_DrawHint.AddToClassList("ts-hint");
        newCard.Add(m_DrawHint);

        m_NewTrail = new LayerPicker("Trail texture", "No paint",
            "The terrain layer painted along a new path. 'No paint' only flattens the ground and clears trees.",
            () => ScatterDrawTool.PathLayer, l => { ScatterDrawTool.PathLayer = l; m_RefreshWindow(); });
        newCard.Add(m_NewTrail);
        m_NewEdges = new LayerPicker("Edge texture", "None",
            "A second layer on strips either side of the trail (MicroVerse's embankment texture), e.g. grass or gravel verges.",
            () => ScatterDrawTool.PathEmbankment, l => { ScatterDrawTool.PathEmbankment = l; m_RefreshWindow(); });
        newCard.Add(m_NewEdges);

        newCard.Add(DrawField("Width (m)", "How wide a new path is.", () => ScatterDrawTool.PathWidth, v => ScatterDrawTool.PathWidth = v));
        newCard.Add(DrawField("Simplify (m)", "How far a drawn point may sit off the line before it is kept. More gives fewer, easier-to-edit points.",
            () => ScatterDrawTool.Simplify, v => ScatterDrawTool.Simplify = v));
        newCard.Add(DrawField("Tension", "How tightly the line is pulled between points: 0 round, 1 straight.",
            () => ScatterDrawTool.Tension, v => ScatterDrawTool.Tension = v));
        root.Add(newCard);

        // ---- the list
        VisualElement listCard = Card("Paths", "go over everything: heights, paint and trees");
        m_Empty = new Label("No paths yet. Press Draw a path, then drag along the terrain.");
        m_Empty.AddToClassList("ts-hint");
        listCard.Add(m_Empty);
        m_Rows = new VisualElement();
        listCard.Add(m_Rows);
        root.Add(listCard);

        // ---- selected path
        m_Card = Card("", "selected path");
        m_Title = m_Card.Q<Label>(className: "ts-card__title");
        var drop = new Button(DropSelected)
        {
            text = "Drop onto terrain",
            tooltip = "Set every point to the height of the ground under it, as if the path had just been drawn there " +
                      "(the ground without this path's own flattening). Use after moving points or reshaping the ground. Undo works.",
        };
        drop.AddToClassList("ts-head-button");
        m_Card.Q(className: "ts-card__head").Add(drop);
        m_Fields = new VisualElement();
        m_Card.Add(m_Fields);
        root.Add(m_Card);
        TerrainStackWindow.Show(m_Card, false);

        ScatterDrawTool.Changed += OnDrawChanged;
        BuildLibrary();
    }

    /// <summary>Rebuild the swatches (the project's terrain layers changed).</summary>
    public void BuildLibrary()
    {
        m_NewTrail.Build();
        m_NewEdges.Build();
        m_Trail?.Build();
        m_Edges?.Build();
    }

    /// <summary>Bring the tab in step with the scene. Returns the line for the window's status bar.</summary>
    public string Refresh(TerrainStack stack)
    {
        bool drawing = ScatterDrawTool.Current == ScatterDrawTool.Mode.Path;
        m_DrawButton.text = drawing ? "Drawing… drag along the terrain (Esc to stop)" : "Draw a path";
        m_DrawButton.EnableInClassList("ts-primary--active", drawing);
        TerrainStackCompositor.GetLayers(stack, m_InUse);
        m_DrawHint.text = drawing
            ? "Hold the left mouse button and drag along the terrain in the Scene view. Each stroke is one path."
            : "A path flattens the ground along it, paints the trail texture and keeps trees off it.";
        m_NewTrail.Refresh(m_InUse);
        m_NewEdges.Refresh(m_InUse);

        // ---- the list, rebuilt only when something a row shows has changed
        stack.GetAll(true, m_Paths);
        var hash = new HashCode();
        foreach (PathStamp p in m_Paths)
        {
            hash.Add(p.GetInstanceID()); hash.Add(p.name); hash.Add(p.isActiveAndEnabled); hash.Add(p.width);
            hash.Add(p.layer != null ? p.layer.GetInstanceID() : 0);
            hash.Add(p.embankmentLayer != null ? p.embankmentLayer.GetInstanceID() : 0);
        }
        int signature = hash.ToHashCode();
        if (signature != m_Signature)
        {
            m_Signature = signature;
            m_Rows.Clear();
            foreach (PathStamp p in m_Paths) m_Rows.Add(MakeRow(p));
            TerrainStackWindow.Show(m_Empty, m_Paths.Count == 0);
        }

        // ---- selection
        GameObject active = Selection.activeGameObject;
        PathStamp selected = active != null ? active.GetComponent<PathStamp>() : null;
        if (selected != null && TerrainStack.Owner(selected) != stack) selected = null;
        foreach (VisualElement row in m_Rows.Children()) row.EnableInClassList("ts-row--selected", ReferenceEquals(row.userData, selected));
        if (!ReferenceEquals(selected, m_Selected))
        {
            m_Selected = selected;
            BuildCard();
        }
        TerrainStackWindow.Show(m_Card, m_Selected != null);
        if (m_Selected != null)
        {
            m_Title.text = m_Selected.name;
            m_Trail.Refresh(m_InUse);
            m_Edges.Refresh(m_InUse);
        }

        int live = m_Paths.Count(p => p != null && p.isActiveAndEnabled);
        return live + (live == 1 ? " path" : " paths") + " · " + m_InUse.Count + (m_InUse.Count == 1 ? " layer" : " layers") + " on the terrain";
    }

    private void ToggleDrawing()
    {
        bool drawing = ScatterDrawTool.Current == ScatterDrawTool.Mode.Path;
        ScatterDrawTool.Current = drawing ? ScatterDrawTool.Mode.Place : ScatterDrawTool.Mode.Path;
        if (!drawing) SceneView.lastActiveSceneView?.Focus(); // the next thing to do happens there
        m_RefreshWindow();
    }

    private void OnDrawChanged()
    {
        if (m_DrawButton.panel == null) { ScatterDrawTool.Changed -= OnDrawChanged; return; } // the window was closed
        m_RefreshWindow();
    }

    private VisualElement MakeRow(PathStamp p)
    {
        VisualElement row = TerrainStackWindow.MakeStampRow(m_RefreshWindow);
        row.AddToClassList("ts-row--path");
        row.userData = p;
        row.EnableInClassList("ts-row--off", !p.isActiveAndEnabled);
        var thumb = row.Q<Image>("thumb");
        thumb.image = p.layer != null ? p.layer.diffuseTexture : null;
        row.Q<Label>("name").text = p.name;
        row.Q<Label>("chip").text = p.width.ToString("0.#") + " m · " + (p.layer != null ? TerrainStackSetup.LayerName(p.layer) : "no paint") +
                                    (p.embankmentLayer != null ? " + " + TerrainStackSetup.LayerName(p.embankmentLayer) + " edges" : "");
        row.RegisterCallback<PointerDownEvent>(e =>
        {
            if (e.target is Button || p == null) return;
            Selection.activeGameObject = p.gameObject;
        });
        return row;
    }

    private void BuildCard()
    {
        m_Fields.Clear();
        m_Trail = m_Edges = null;
        if (m_Selected == null) return;
        PathStamp path = m_Selected;

        m_Trail = new LayerPicker("Trail texture", "No paint", "The terrain layer painted along this path.",
            () => path != null ? path.layer : null, l => Set(path, "Path Texture", () => path.layer = l));
        m_Edges = new LayerPicker("Edge texture", "None", "A second layer on strips either side of the trail.",
            () => path != null ? path.embankmentLayer : null, l => Set(path, "Path Edge Texture", () => path.embankmentLayer = l));
        m_Trail.Build();
        m_Edges.Build();
        m_Fields.Add(m_Trail);
        m_Fields.Add(m_Edges);

        // The rest of the path's settings; the two layers are picked above, the points edited in the Scene view.
        var inspector = new InspectorElement(path);
        inspector.schedule.Execute(() =>
        {
            foreach (string hidden in new[] { "m_Script", "layer", "embankmentLayer" })
            {
                VisualElement field = inspector.Q("PropertyField:" + hidden);
                if (field != null) field.style.display = DisplayStyle.None;
            }
        });
        m_Fields.Add(inspector);
        var spline = new SerializedObject(path.Spline);
        var tension = new PropertyField(spline.FindProperty("tension"), "Line tension");
        tension.Bind(spline);
        m_Fields.Add(tension);
    }

    private void DropSelected()
    {
        TerrainStack stack = m_GetStack();
        if (stack == null || m_Selected == null) return;
        TerrainStackSetup.DropPathOntoTerrain(stack, m_Selected);
        TerrainStackCompositor.Rebuild(stack);
        TerrainStackScatterer.Run(stack);
        SceneView.RepaintAll();
        m_RefreshWindow();
    }

    private void Set(PathStamp path, string undo, Action change)
    {
        if (path == null) return;
        Undo.RecordObject(path, undo);
        change();
        EditorUtility.SetDirty(path);
        m_RefreshWindow();
    }

    private static VisualElement Card(string title, string note)
    {
        var card = new VisualElement();
        card.AddToClassList("ts-card");
        var head = new VisualElement();
        head.AddToClassList("ts-card__head");
        var t = new Label(title);
        t.AddToClassList("ts-card__title");
        var n = new Label(note);
        n.AddToClassList("ts-card__note");
        head.Add(t);
        head.Add(n);
        card.Add(head);
        return card;
    }

    private static FloatField DrawField(string label, string tooltip, Func<float> get, Action<float> set)
    {
        var field = new FloatField(label) { tooltip = tooltip };
        field.SetValueWithoutNotify(get());
        field.RegisterValueChangedCallback(e => { set(e.newValue); field.SetValueWithoutNotify(get()); });
        return field;
    }

    /// <summary>
    /// A terrain layer picked from swatches: "Title: Name" on top, a "none" swatch, then every terrain layer in the
    /// project. Layers already on the terrain carry a mark; picking a fifth one warns about the Quest limit.
    /// </summary>
    private class LayerPicker : VisualElement
    {
        private readonly string m_TitleText, m_NoneText;
        private readonly Func<TerrainLayer> m_Get;
        private readonly Action<TerrainLayer> m_Set;
        private readonly Label m_Heading, m_Warning;
        private readonly VisualElement m_Grid;
        private readonly LibraryTileSizer m_TileSizer;
        private readonly Dictionary<TerrainLayer, VisualElement> m_Tiles = new Dictionary<TerrainLayer, VisualElement>();
        private VisualElement m_NoneTile;

        public LayerPicker(string title, string noneText, string tooltip, Func<TerrainLayer> get, Action<TerrainLayer> set)
        {
            m_TitleText = title;
            m_NoneText = noneText;
            m_Get = get;
            m_Set = set;
            AddToClassList("ts-picker");
            this.tooltip = tooltip;
            m_Heading = new Label();
            m_Heading.AddToClassList("ts-picker__heading");
            var scroll = new ScrollView();
            scroll.AddToClassList("ts-library");
            scroll.AddToClassList("ts-library--small");
            m_Grid = new VisualElement();
            m_Grid.AddToClassList("ts-grid");
            scroll.Add(m_Grid);
            // One thumbnail size for every picker on the tab; the slider sits at the right of each heading.
            m_TileSizer = new LibraryTileSizer(scroll, m_Grid, "TerrainStack.PathLayerTileSize", 90f, 160f);
            VisualElement head = m_TileSizer.Foot(m_Heading);
            head.AddToClassList("ts-picker__head");
            Add(head);
            Add(scroll);
            m_Warning = new Label();
            m_Warning.AddToClassList("ts-hint");
            m_Warning.AddToClassList("ts-warning");
            Add(m_Warning);
            TerrainStackWindow.Show(m_Warning, false);
        }

        public void Build()
        {
            m_Grid.Clear();
            m_Tiles.Clear();
            m_NoneTile = Tile(null, m_NoneText);
            m_Grid.Add(m_NoneTile);
            foreach (TerrainLayer layer in TerrainStackSetup.LayerLibrary())
            {
                VisualElement tile = Tile(layer, TerrainStackSetup.LayerName(layer));
                m_Tiles[layer] = tile;
                m_Grid.Add(tile);
            }
            m_TileSizer.Layout();
        }

        public void Refresh(List<TerrainLayer> inUse)
        {
            TerrainLayer current = m_Get();
            m_Heading.text = m_TitleText + ":  " + (current != null ? TerrainStackSetup.LayerName(current) : m_NoneText);
            m_NoneTile?.EnableInClassList("ts-tile--picked", current == null);
            foreach (var pair in m_Tiles)
            {
                pair.Value.EnableInClassList("ts-tile--picked", pair.Key == current);
                pair.Value.Q(className: "ts-tile__badge")?.RemoveFromHierarchy();
                if (inUse.Contains(pair.Key))
                {
                    var badge = new Label("on terrain") { tooltip = "Already one of the terrain's layers: using it costs nothing extra." };
                    badge.AddToClassList("ts-tile__badge");
                    pair.Value.Q(className: "ts-tile__image").Add(badge);
                }
            }
            bool extra = current != null && !inUse.Contains(current) && inUse.Count >= 4;
            TerrainStackWindow.Show(m_Warning, extra);
            if (extra)
                m_Warning.text = TerrainStackSetup.LayerName(current) + " is not on the terrain yet: it would be layer " + (inUse.Count + 1) +
                                 ". Over four layers the terrain is drawn twice, which costs on Quest. Pick one marked 'on terrain' to stay at four.";
        }

        private VisualElement Tile(TerrainLayer layer, string label)
        {
            var tile = new VisualElement { tooltip = layer != null ? label + "\n" + AssetDatabase.GetAssetPath(layer) : label };
            tile.AddToClassList("ts-tile");
            tile.AddToClassList("ts-tile--small");
            var image = new Image { image = layer != null ? layer.diffuseTexture : null, scaleMode = ScaleMode.ScaleAndCrop };
            image.AddToClassList("ts-tile__image");
            if (layer == null)
            {
                image.AddToClassList("ts-tile__image--none");
                image.Add(new Label("—"));
            }
            var name = new Label(label);
            name.AddToClassList("ts-tile__name");
            tile.Add(image);
            tile.Add(name);
            tile.RegisterCallback<ClickEvent>(_ => m_Set(layer));
            return tile;
        }
    }
}
