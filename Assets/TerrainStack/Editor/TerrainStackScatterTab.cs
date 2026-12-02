using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// The Objects tab of the Terrain Stack window: tree and prop prefabs to click or drag onto the terrain, the scatters
/// in the order they run, and the selected scatter's prefabs, density, area and filters. Like the other tabs it is a
/// view of the scene: scatters are GameObjects in the stack's Scatters folder.
/// Layout in TerrainStackWindow.uxml (the "objectsTab" element).
/// </summary>
public class TerrainStackScatterTab
{
    public const string DragKey = "TerrainStack.Scatter";
    private const int RowHeight = 40;

    /// <summary>Above this many trees on one terrain, warn: it is a lot for Quest.</summary>
    private const int QuestTreeWarning = 3000;

    public static GameObject DragPrefab;

    private readonly Func<TerrainStack> m_GetStack;
    private readonly Action m_RefreshWindow;
    private readonly List<TreeScatter> m_Scatters = new List<TreeScatter>();
    private readonly List<TreeScatter> m_Scratch = new List<TreeScatter>();
    private readonly List<Button> m_AreaButtons = new List<Button>();
    private TreeScatter m_Selected;
    private int m_ListSignature;
    private bool m_Syncing;
    private string m_Filter = "";

    private readonly Label m_Count, m_Target, m_Empty, m_Warning, m_Title, m_Note;
    private readonly VisualElement m_Grid, m_Card, m_Fields;
    private readonly LibraryTileSizer m_TileSizer;
    private readonly ListView m_List;
    private VisualElement m_RangeRow, m_SizeRow, m_HeightRows, m_SlopeRows, m_NoiseRows, m_TextureRows;
    private FloatField m_SizeField;
    private Label m_Placed, m_PerHectare;
    private readonly FloatField m_DistanceField;

    // ---- drawing (ScatterDrawTool)
    private readonly Dictionary<GameObject, VisualElement> m_Tiles = new Dictionary<GameObject, VisualElement>();
    private readonly List<Button> m_ModeButtons = new List<Button>();
    private readonly List<ScatterDrawTool.Mode> m_ButtonModes = new List<ScatterDrawTool.Mode>();
    private VisualElement m_DrawSettings, m_WidthRow, m_ShapeRows, m_LineRows;
    private Button m_DrawnButton;

    public TerrainStackScatterTab(VisualElement root, Func<TerrainStack> getStack, Action refreshWindow)
    {
        m_GetStack = getStack;
        m_RefreshWindow = refreshWindow;

        m_Count = root.Q<Label>("scatterLibraryCount");
        m_Grid = root.Q("scatterGrid");
        root.Q("scatterLibraryCard").Insert(1, BuildDrawBar());
        ScatterDrawTool.Changed += OnDrawChanged;
        m_Target = root.Q<Label>("scatterTarget");
        m_TileSizer = new LibraryTileSizer(m_Grid.GetFirstAncestorOfType<ScrollView>(), m_Grid, "TerrainStack.ScatterTileSize", 190f, 250f);
        m_Target.parent.Insert(m_Target.parent.IndexOf(m_Target), m_TileSizer.Foot(m_Target));
        var search = root.Q<TextField>("scatterSearch");
        search.textEdition.placeholder = "Search trees and props";
        search.RegisterValueChangedCallback(e => { m_Filter = e.newValue ?? ""; BuildLibrary(); });

        m_Empty = root.Q<Label>("scatterEmpty");
        m_Warning = root.Q<Label>("scatterWarning");
        m_List = root.Q<ListView>("scatterList");
        m_List.fixedItemHeight = RowHeight;
        m_List.selectionType = SelectionType.Single;
        m_List.reorderable = true;
        m_List.reorderMode = ListViewReorderMode.Animated;
        m_List.itemsSource = m_Scatters;
        m_List.makeItem = () => TerrainStackWindow.MakeStampRow(m_RefreshWindow);
        m_List.bindItem = BindRow;
        m_List.selectionChanged += picked =>
        {
            if (m_Syncing) return;
            if (picked.FirstOrDefault() is TreeScatter s && s != null) Selection.activeGameObject = s.gameObject;
        };
        m_List.itemIndexChanged += (_, __) =>
        {
            TerrainStack stack = m_GetStack();
            if (stack == null) return;
            TerrainStackSetup.ApplyOrder(stack, m_Scatters);
            m_ListSignature = 0;
            m_RefreshWindow();
        };

        // How far trees are drawn: on the stack, for every scatter at once.
        m_DistanceField = new FloatField("Tree distance")
        {
            tooltip = "How far away trees are drawn at all. Past this no tree costs anything; the biggest saving for Quest. Fog hides the edge.",
        };
        m_DistanceField.RegisterValueChangedCallback(e =>
        {
            TerrainStack stack = m_GetStack();
            if (stack == null) return;
            Undo.RecordObject(stack, "Tree Distance");
            stack.treeDistance = Mathf.Max(10f, e.newValue);
            EditorUtility.SetDirty(stack);
            foreach (Terrain t in stack.terrains)
                if (t != null) TerrainStackScatterer.ApplyTreeDistance(stack, t);
        });
        root.Q("scatterStackCard").Insert(1, m_DistanceField);

        m_Card = root.Q("scatterCard");
        m_Title = root.Q<Label>("scatterTitle");
        m_Note = root.Q<Label>("scatterNote");
        m_Fields = root.Q("scatterFields");
        TerrainStackWindow.Show(m_Card, false); // until a scatter is selected

        BuildLibrary();
    }

    /// <summary>Bring the tab in step with the scene. Returns the line for the window's status bar.</summary>
    public string Refresh(TerrainStack stack)
    {
        if (!TerrainStackWindow.HasFocus(m_DistanceField)) m_DistanceField.SetValueWithoutNotify(stack.treeDistance);

        // ---- the list, rebuilt only when something a row shows has changed
        stack.GetAll(true, m_Scratch);
        var hash = new HashCode();
        foreach (TreeScatter s in m_Scratch)
        {
            hash.Add(s.GetInstanceID());
            hash.Add(s.name);
            hash.Add(s.isActiveAndEnabled);
            hash.Add((int)s.area);
            hash.Add(s.UsesSpline);
            hash.Add(s.UsesSpline && s.spline.closed);
            hash.Add((int)s.clearTrees);
            hash.Add(s.items.Count);
            hash.Add(s.items.Count > 0 && s.items[0].prefab != null ? s.items[0].prefab.GetInstanceID() : 0);
            int placed = s.placed;
            hash.Add(placed);
        }
        int signature = hash.ToHashCode();
        if (signature != m_ListSignature || m_Scatters.Count != m_Scratch.Count)
        {
            m_ListSignature = signature;
            m_Scatters.Clear();
            m_Scatters.AddRange(m_Scratch);
            m_List.style.height = m_Scatters.Count * RowHeight + 2;
            m_List.Rebuild();
            TerrainStackWindow.Show(m_Empty, m_Scatters.Count == 0);
            TerrainStackWindow.Show(m_List, m_Scatters.Count > 0);
        }

        // ---- selection
        GameObject active = Selection.activeGameObject;
        TreeScatter selected = active != null ? active.GetComponent<TreeScatter>() : null;
        if (selected != null && TerrainStack.Owner(selected) != stack) selected = null;
        if (!ReferenceEquals(selected, m_Selected) || (selected != null && m_Fields.childCount == 0))
        {
            m_Selected = selected;
            BuildCard();
        }
        m_Syncing = true;
        int index = m_Selected != null ? m_Scatters.IndexOf(m_Selected) : -1;
        if (m_List.selectedIndex != index)
        {
            if (index >= 0) m_List.SetSelectionWithoutNotify(new[] { index });
            else m_List.ClearSelection();
        }
        m_Syncing = false;
        RefreshCard();

        RefreshDrawBar();
        m_Target.text = ScatterDrawTool.Current == ScatterDrawTool.Mode.Path
            ? "A path is being drawn (Paths tab). Click a tree to go back to placing trees."
            : ScatterDrawTool.Current != ScatterDrawTool.Mode.Place
            ? (ScatterDrawTool.Brush.Count > 0
                ? "Drag " + (ScatterDrawTool.Current == ScatterDrawTool.Mode.Line ? "along" : "round an area on") + " the terrain in the Scene view for a new scatter of the " +
                  ScatterDrawTool.Brush.Count + " picked. Hold Shift as you let go to clear the scatters above it there. Esc: back to Place."
                : "Click trees to pick them for the stroke" + (m_Selected != null ? ", or drag in the Scene view to redraw the shape of '" + m_Selected.name + "'." : ".") + " Esc: back to Place.")
            : m_Selected != null
                ? "Click to add to '" + m_Selected.name + "', or drag onto the terrain for a new patch."
                : "Click for a scatter over the whole terrain, or drag onto the terrain for a patch. Select a scatter to add more kinds to it.";

        // ---- totals: trees cost draw calls on Quest
        int total = stack.terrains.Where(t => t != null && t.terrainData != null).Sum(t => t.terrainData.treeInstanceCount);
        TerrainStackWindow.Show(m_Warning, total > QuestTreeWarning);
        m_Warning.text = total + " trees on the terrain. That is a lot for Quest: lower the density, or keep scatters to where players can see them.";
        int live = m_Scatters.Count(s => s != null && s.isActiveAndEnabled);
        return live + (live == 1 ? " scatter" : " scatters") + " · " + total + " trees · " + TerrainStackScatterer.LastMilliseconds.ToString("0") + " ms";
    }

    // ------------------------------------------------------------------ library

    public void BuildLibrary()
    {
        m_Grid.Clear();
        m_Tiles.Clear();
        List<GameObject> library = TerrainStackSetup.ScatterLibrary();
        m_Count.text = library.Count + " in project";
        foreach (GameObject prefab in library)
        {
            string label = TerrainStackSetup.PrefabName(prefab);
            if (m_Filter.Length > 0 && label.IndexOf(m_Filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
            VisualElement tile = MakeTile(prefab, label);
            m_Tiles[prefab] = tile;
            m_Grid.Add(tile);
        }
        RefreshPicks();
        if (library.Count == 0)
        {
            var none = new Label("No tree prefabs found. Put prefabs with an LODGroup or MeshRenderer at the root in " +
                                 string.Join(" or ", TerrainStackSetup.ScatterLibraryFolders) + ".");
            none.AddToClassList("ts-hint");
            m_Grid.Add(none);
        }
        m_TileSizer?.Layout();
    }

    private VisualElement MakeTile(GameObject prefab, string label)
    {
        var tile = new VisualElement { tooltip = label + "\n" + AssetDatabase.GetAssetPath(prefab) };
        tile.AddToClassList("ts-tile");
        var image = new Image { scaleMode = ScaleMode.ScaleToFit };
        ShowPreview(image, prefab);
        image.AddToClassList("ts-tile__image");
        var name = new Label(label);
        name.AddToClassList("ts-tile__name");
        tile.Add(image);
        tile.Add(name);
        if (TreeBillboards.HasBillboard(prefab))
        {
            // The sign that a billboard was baked from this prefab and added as its last LOD.
            var badge = new Label("BB") { tooltip = "Billboard baked: far away this prefab draws as two crossed cards (8 triangles)." };
            badge.AddToClassList("ts-tile__badge");
            badge.AddToClassList("ts-tile__badge--billboard");
            image.Add(badge);
            tile.tooltip += "\nBillboard baked (" + TreeBillboards.Folder + ")";
        }

        // A press that moves becomes a drag onto the Scene view; one that doesn't is a click.
        bool pressed = false;
        Vector3 pressedAt = Vector3.zero;
        tile.RegisterCallback<PointerDownEvent>(e =>
        {
            if (e.button != 0) return;
            pressed = true;
            pressedAt = e.position;
        });
        tile.RegisterCallback<PointerMoveEvent>(e =>
        {
            if (!pressed || (e.position - pressedAt).sqrMagnitude < 36f) return;
            pressed = false;
            DragPrefab = prefab;
            DragAndDrop.PrepareStartDrag();
            DragAndDrop.SetGenericData(DragKey, label);
            DragAndDrop.StartDrag(label);
        });
        tile.RegisterCallback<PointerLeaveEvent>(_ => pressed = false);
        tile.RegisterCallback<PointerUpEvent>(e =>
        {
            if (!pressed || e.button != 0) return;
            pressed = false;
            if (ScatterDrawTool.Current == ScatterDrawTool.Mode.Path) ScatterDrawTool.Current = ScatterDrawTool.Mode.Place;
            if (ScatterDrawTool.Current != ScatterDrawTool.Mode.Place) ScatterDrawTool.TogglePick(prefab);
            else Click(prefab);
        });
        return tile;
    }

    /// <summary>
    /// Put a prefab's rendered preview in an image. Unity renders previews in the background, so until it is ready the
    /// image shows the prefab icon and asks again every half second, on its own; it stops once the preview is in.
    /// (Waiting for Unity to say all previews are done did not work: it can report previews loading indefinitely.)
    /// </summary>
    private static void ShowPreview(Image image, GameObject prefab)
    {
        image.userData = prefab;
        if (prefab == null) { image.image = null; return; }
        Texture2D preview = AssetPreview.GetAssetPreview(prefab);
        image.image = preview != null ? preview : AssetPreview.GetMiniThumbnail(prefab);
        if (preview != null) return;
        image.schedule.Execute(() =>
        {
            if (!ReferenceEquals(image.userData, prefab)) return; // the row was reused for another scatter
            Texture2D ready = AssetPreview.GetAssetPreview(prefab);
            if (ready != null) image.image = ready;
        }).Every(500).Until(() => !ReferenceEquals(image.userData, prefab) || AssetPreview.GetAssetPreview(prefab) != null);
    }

    /// <summary>A click: another kind in the selected scatter, or a new scatter over the whole terrain.</summary>
    private void Click(GameObject prefab)
    {
        TerrainStack stack = m_GetStack();
        if (stack == null) return;
        BakeIfTree(prefab);
        if (m_Selected != null)
        {
            if (m_Selected.items.Any(i => i.prefab == prefab)) return;
            Undo.RecordObject(m_Selected, "Add To Scatter");
            m_Selected.items.Add(new TreeScatter.Item { prefab = prefab });
            EditorUtility.SetDirty(m_Selected);
            BuildCard();
            m_RefreshWindow();
            return;
        }
        AddScatter(prefab, TerrainStackSetup.DefaultStampPosition(stack), TextureStamp.Area.Everywhere);
    }

    /// <summary>A tree-sized prefab without a billboard gets one baked before it is scattered.</summary>
    private void BakeIfTree(GameObject prefab)
    {
        List<string> baked = TreeBillboards.BakeMissing(new[] { prefab });
        if (baked.Count == 0) return;
        foreach (string line in baked) Debug.Log("Terrain Stack: " + line);
        BuildLibrary();
    }

    /// <summary>A new scatter of one prefab: over everything (a click) or a round patch at a point (a drop on the terrain).</summary>
    public void AddScatter(GameObject prefab, Vector3 position, TextureStamp.Area area)
    {
        TerrainStack stack = m_GetStack();
        if (stack == null || prefab == null) return;
        BakeIfTree(prefab);
        TreeScatter scatter = TerrainStackSetup.AddScatter(stack, new[] { prefab }, position, TerrainStackTextureTab.PatchSize(stack), area);
        Selection.activeGameObject = scatter.gameObject;
        m_RefreshWindow();
    }

    // ------------------------------------------------------------------ drawing

    /// <summary>Place / Line / Area (paths have their own tab), and the stroke's settings: MicroVerse's Content Browser spline painting modes.</summary>
    private VisualElement BuildDrawBar()
    {
        var bar = new VisualElement();
        bar.AddToClassList("ts-draw");
        var segments = new VisualElement();
        segments.AddToClassList("ts-seg");
        var modes = new[]
        {
            (ScatterDrawTool.Mode.Place, "Place", "Click a tree for a scatter over the whole terrain, or drag it onto the terrain for a round patch."),
            (ScatterDrawTool.Mode.Line, "Line", "Pick trees, then drag along the terrain in the Scene view: they grow in a band along the line (a hedge, an avenue)."),
            (ScatterDrawTool.Mode.Area, "Area", "Pick trees, then drag round an area in the Scene view: they fill the outline (a copse, a biome)."),
        };
        foreach ((ScatterDrawTool.Mode mode, string text, string tip) in modes)
        {
            var button = new Button(() => ScatterDrawTool.Current = mode) { text = text, tooltip = tip };
            button.AddToClassList("ts-seg__button");
            m_ModeButtons.Add(button);
            m_ButtonModes.Add(mode);
            segments.Add(button);
        }
        bar.Add(segments);

        m_DrawSettings = new VisualElement();
        m_DrawSettings.AddToClassList("ts-draw__settings");
        m_DrawSettings.Add(DrawField("Simplify", "Metres a drawn point may sit off the line before it is kept (MicroVerse's Epsilon). More gives fewer, easier-to-edit points.",
            () => ScatterDrawTool.Simplify, v => ScatterDrawTool.Simplify = v));
        m_DrawSettings.Add(DrawField("Tension", "How tightly the curve is pulled between points: 0 round, 1 straight lines.",
            () => ScatterDrawTool.Tension, v => ScatterDrawTool.Tension = v));
        m_WidthRow = DrawField("Width", "How wide the band of trees along a line is, in metres.", () => ScatterDrawTool.Width, v => ScatterDrawTool.Width = v);
        m_DrawSettings.Add(m_WidthRow);
        bar.Add(m_DrawSettings);
        return bar;
    }

    private static FloatField DrawField(string label, string tooltip, Func<float> get, Action<float> set)
    {
        var field = new FloatField(label) { tooltip = tooltip };
        field.AddToClassList("ts-draw__field");
        field.SetValueWithoutNotify(get());
        field.RegisterValueChangedCallback(e => { set(e.newValue); field.SetValueWithoutNotify(get()); });
        return field;
    }

    private void RefreshDrawBar()
    {
        ScatterDrawTool.Mode mode = ScatterDrawTool.Current;
        for (int i = 0; i < m_ModeButtons.Count; i++) m_ModeButtons[i].EnableInClassList("ts-seg__button--on", m_ButtonModes[i] == mode);
        TerrainStackWindow.Show(m_DrawSettings, mode == ScatterDrawTool.Mode.Line || mode == ScatterDrawTool.Mode.Area);
        TerrainStackWindow.Show(m_WidthRow, mode == ScatterDrawTool.Mode.Line);
    }

    private void RefreshPicks()
    {
        bool drawing = ScatterDrawTool.Current != ScatterDrawTool.Mode.Place;
        foreach (var pair in m_Tiles) pair.Value.EnableInClassList("ts-tile--picked", drawing && ScatterDrawTool.Brush.Contains(pair.Key));
    }

    private void OnDrawChanged()
    {
        if (m_Grid.panel == null) { ScatterDrawTool.Changed -= OnDrawChanged; return; } // the window was closed
        RefreshPicks();
        m_RefreshWindow();
    }

    // ------------------------------------------------------------------ list

    private void BindRow(VisualElement row, int index)
    {
        TreeScatter s = index < m_Scatters.Count ? m_Scatters[index] : null;
        row.userData = s;
        if (s == null) return;
        row.EnableInClassList("ts-row--off", !s.isActiveAndEnabled);
        GameObject first = s.items.Select(i => i.prefab).FirstOrDefault(p => p != null);
        ShowPreview(row.Q<Image>("thumb"), first);
        row.Q<Label>("name").text = s.name;
        var chip = row.Q<Label>("chip");
        chip.AddToClassList("ts-chip--scatter");
            int placed = s.placed;
        string kinds = s.items.Count(i => i.prefab != null) + (s.items.Count == 1 ? " kind" : " kinds");
        string area = s.UsesSpline ? (s.spline.closed ? "Drawn area · " : "Drawn line · ") : s.area == TextureStamp.Area.Everywhere ? "" : s.area + " · ";
        chip.text = (s.clearTrees != TreeClearing.Off ? "Clears " + s.clearTrees.ToString().ToLowerInvariant() + " · " : "") + area + kinds + " · " + placed + " trees";
    }

    // ------------------------------------------------------------------ selected scatter

    private void BuildCard()
    {
        m_Fields.Unbind();
        m_Fields.Clear();
        m_AreaButtons.Clear();
        m_SizeField = null;
        m_RangeRow = m_SizeRow = m_HeightRows = m_SlopeRows = m_NoiseRows = m_TextureRows = null;
        m_ShapeRows = m_LineRows = null;
        m_DrawnButton = null;
        m_Placed = m_PerHectare = null;
        TerrainStackWindow.Show(m_Card, m_Selected != null);
        if (m_Selected == null) return;

        var so = new SerializedObject(m_Selected);
        m_Placed = new Label();
        m_Placed.AddToClassList("ts-hint");
        m_Fields.Add(m_Placed);

        SerializedProperty itemsProperty = so.FindProperty("items");
        itemsProperty.isExpanded = true; // the kinds are the point of a scatter: show them
        var items = new PropertyField(itemsProperty, "Kinds");
        m_Fields.Add(items);

        var bake = new Button(() =>
        {
            if (m_Selected == null) return;
            foreach (GameObject prefab in m_Selected.items.Select(i => i.prefab).Where(p => p != null).Distinct())
                Debug.Log("Terrain Stack: " + TreeBillboards.Bake(prefab));
            BuildLibrary();
            TerrainStack stack = m_GetStack();
            if (stack != null) { TerrainStackCompositor.Rebuild(stack); TerrainStackScatterer.Run(stack); }
        })
        {
            text = "Bake billboards",
            tooltip = "Bake (again) a billboard from each kind's own model and add it as its last LOD: two crossed cards for far away. " +
                      "Trees " + TreeBillboards.AutoBakeHeight + " m and taller get one by themselves when scattered.",
        };
        bake.AddToClassList("ts-seg__button");
        m_Fields.Add(bake);

        m_Fields.Add(new PropertyField(so.FindProperty("spacing"), "Spacing (m)"));
        m_Fields.Add(new PropertyField(so.FindProperty("density"), "Density"));
        m_PerHectare = new Label();
        m_PerHectare.AddToClassList("ts-hint");
        m_PerHectare.AddToClassList("ts-sub");
        m_Fields.Add(m_PerHectare);
        VisualElement seedRow = TerrainStackWindow.FieldRow("Seed");
        var seedPair = new VisualElement();
        seedPair.AddToClassList("ts-pair");
        seedPair.Add(new IntegerField { bindingPath = "seed" });
        var reseed = new Button(() =>
        {
            if (m_Selected == null) return;
            Undo.RecordObject(m_Selected, "Reseed Scatter");
            m_Selected.seed = UnityEngine.Random.Range(1, 100000);
            EditorUtility.SetDirty(m_Selected);
        }) { text = "New", tooltip = "A different arrangement with the same settings." };
        reseed.AddToClassList("ts-seg__button");
        seedPair.Add(reseed);
        seedRow.Add(seedPair);
        m_Fields.Add(seedRow);

        VisualElement areaRow = TerrainStackWindow.FieldRow("Area");
        var segments = new VisualElement();
        segments.AddToClassList("ts-seg");
        foreach (TextureStamp.Area area in Enum.GetValues(typeof(TextureStamp.Area)))
        {
            TextureStamp.Area captured = area;
            var button = new Button { text = area.ToString() };
            button.AddToClassList("ts-seg__button");
            button.clicked += () =>
            {
                if (m_Selected == null) return;
                Undo.RecordObject(m_Selected, "Scatter Area");
                m_Selected.area = captured;
                EditorUtility.SetDirty(m_Selected);
                if (m_Selected.spline != null && m_Selected.spline.enabled)
                {
                    Undo.RecordObject(m_Selected.spline, "Scatter Area"); // kept, only switched off
                    m_Selected.spline.enabled = false;
                }
                RefreshCard();
            };
            m_AreaButtons.Add(button);
            segments.Add(button);
        }
        m_DrawnButton = new Button
        {
            text = "Drawn",
            tooltip = "The shape drawn with the Line or Area tool. Redraw it: pick Line or Area above and drag in the Scene view with no trees picked.",
        };
        m_DrawnButton.AddToClassList("ts-seg__button");
        m_DrawnButton.clicked += () =>
        {
            if (m_Selected == null || m_Selected.spline == null) return;
            Undo.RecordObject(m_Selected.spline, "Scatter Area");
            m_Selected.spline.enabled = true;
            RefreshCard();
        };
        segments.Add(m_DrawnButton);
        areaRow.Add(segments);
        m_Fields.Add(areaRow);

        // The drawn shape's own settings, bound to its component after the scatter's fields are bound.
        if (m_Selected.spline != null)
        {
            var spline = new SerializedObject(m_Selected.spline);
            m_LineRows = new PropertyField(spline.FindProperty("width"), "Width (m)");
            m_ShapeRows = Sub(
                new PropertyField(spline.FindProperty("closed"), "Outline"),
                m_LineRows,
                new PropertyField(spline.FindProperty("edgeFade"), "Fade (m)"),
                new PropertyField(spline.FindProperty("tension"), "Tension"));
            m_ShapeRows.userData = spline;
            m_Fields.Add(m_ShapeRows);
        }
        m_Fields.Add(new PropertyField(so.FindProperty("clearTrees"), "Clears trees"));

        m_RangeRow = new PropertyField(so.FindProperty("falloffRange"), "Range");
        m_Fields.Add(m_RangeRow);
        m_SizeRow = TerrainStackWindow.FieldRow("Size");
        var pair = new VisualElement();
        pair.AddToClassList("ts-pair");
        m_SizeField = new FloatField { tooltip = "Footprint in metres (the scatter's X and Z scale)." };
        m_SizeField.RegisterValueChangedCallback(e =>
        {
            if (m_Selected == null) return;
            Transform t = m_Selected.transform;
            Undo.RecordObject(t, "Resize Scatter");
            float size = Mathf.Max(e.newValue, 0.01f);
            t.localScale = new Vector3(size, t.localScale.y, size);
        });
        pair.Add(m_SizeField);
        m_SizeRow.Add(pair);
        m_Fields.Add(m_SizeRow);

        m_Fields.Add(new PropertyField(so.FindProperty("heightFilter"), "By height"));
        m_HeightRows = Sub(new PropertyField(so.FindProperty("heightRange"), "Metres"), new PropertyField(so.FindProperty("heightSmoothing"), "Fade (m)"));
        m_Fields.Add(m_HeightRows);

        m_Fields.Add(new PropertyField(so.FindProperty("slopeFilter"), "By slope"));
        m_SlopeRows = Sub(new PropertyField(so.FindProperty("slopeRange"), "Degrees"), new PropertyField(so.FindProperty("slopeSmoothing"), "Fade (°)"));
        m_Fields.Add(m_SlopeRows);

        m_Fields.Add(new PropertyField(so.FindProperty("noise"), "Break up"));
        m_NoiseRows = Sub(new PropertyField(so.FindProperty("noiseScale"), "Patch (m)"), new PropertyField(so.FindProperty("noiseAmount"), "Amount"));
        m_Fields.Add(m_NoiseRows);

        m_Fields.Add(new PropertyField(so.FindProperty("textureFilter"), "By ground"));
        m_TextureRows = Sub(new PropertyField(so.FindProperty("layers"), "Layers"), new PropertyField(so.FindProperty("layerThreshold"), "Cover"));
        m_Fields.Add(m_TextureRows);

        m_Fields.Add(new PropertyField(so.FindProperty("avoidWater"), "Out of water"));
        m_Fields.Bind(so);
        if (m_ShapeRows?.userData is SerializedObject shapeObject) m_ShapeRows.Bind(shapeObject);
    }

    private static VisualElement Sub(params VisualElement[] rows)
    {
        var sub = new VisualElement();
        sub.AddToClassList("ts-sub");
        foreach (VisualElement row in rows) sub.Add(row);
        return sub;
    }

    private void RefreshCard()
    {
        if (m_Selected == null || m_SizeField == null) return;
        m_Title.text = m_Selected.name;
            int placed = m_Selected.placed;
        m_Placed.text = placed + " trees placed.";
        float perHa = TerrainStackScatterer.PerHectare(m_Selected.density, m_Selected.spacing);
        m_PerHectare.text = "About " + Mathf.RoundToInt(perHa) + " trees per hectare (100 x 100 m) where the filters let them all through. " +
                            "1 is as close as " + m_Selected.spacing.ToString("0.#") + " m spacing allows (" + Mathf.RoundToInt(TerrainStackScatterer.PerHectare(1f, m_Selected.spacing)) +
                            "); above 1 trees stand closer than that."; 
        bool drawn = m_Selected.UsesSpline;
        for (int i = 0; i < m_AreaButtons.Count; i++)
            m_AreaButtons[i].EnableInClassList("ts-seg__button--on", !drawn && i == (int)m_Selected.area);
        TerrainStackWindow.Show(m_DrawnButton, m_Selected.spline != null);
        m_DrawnButton.EnableInClassList("ts-seg__button--on", drawn);
        if (m_ShapeRows != null)
        {
            TerrainStackWindow.Show(m_ShapeRows, drawn);
            TerrainStackWindow.Show(m_LineRows, !m_Selected.spline.closed);
        }
        bool area = !drawn && m_Selected.area != TextureStamp.Area.Everywhere;
        TerrainStackWindow.Show(m_RangeRow, area);
        TerrainStackWindow.Show(m_SizeRow, area);
        TerrainStackWindow.Show(m_HeightRows, m_Selected.heightFilter);
        TerrainStackWindow.Show(m_SlopeRows, m_Selected.slopeFilter);
        TerrainStackWindow.Show(m_NoiseRows, m_Selected.noise);
        TerrainStackWindow.Show(m_TextureRows, m_Selected.textureFilter != TreeScatter.TextureMode.Off);
        if (!TerrainStackWindow.HasFocus(m_SizeField)) m_SizeField.SetValueWithoutNotify(m_Selected.transform.localScale.x);
    }
}
