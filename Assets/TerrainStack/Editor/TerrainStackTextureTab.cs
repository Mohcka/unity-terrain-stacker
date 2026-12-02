using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// The Texture tab of the Terrain Stack window. From the top: texture presets (saved groups of stamps) and the
/// project's terrain layers to click or drag onto the terrain; the texture stack in the order it is applied, with
/// groups as folders; and the selected stamp's or group's settings. Like the Height tab it is a view of the scene: the
/// stamps and groups are GameObjects under the TerrainStack.
/// Layout in TerrainStackWindow.uxml (the "textureTab" element).
/// </summary>
public class TerrainStackTextureTab
{
    public const string DragKey = "TerrainStack.Layer";
    public const string PresetDragKey = "TerrainStack.Preset";
    private const int RowHeight = 40;

    /// <summary>More layers than this and the built-in terrain shader draws the terrain a second time.</summary>
    private const int LayersPerPass = 4;

    public static TerrainLayer DragLayer;
    public static GameObject DragPreset;

    private readonly Func<TerrainStack> m_GetStack;
    private readonly Action m_RefreshWindow;
    private readonly List<TerrainStamp> m_Scratch = new List<TerrainStamp>();
    private readonly List<TerrainLayer> m_Layers = new List<TerrainLayer>();
    private readonly List<Button> m_AreaButtons = new List<Button>();
    private readonly HashSet<int> m_Collapsed = new HashSet<int>(); // groups the user closed; every other group shows open
    private TerrainStamp m_Selected;
    private int m_ListSignature, m_ItemCount;
    private bool m_Syncing;
    private string m_Filter = "";

    private readonly Label m_LayerCount, m_PresetCount, m_Empty, m_Warning, m_Title, m_CardNote, m_Target;
    private readonly VisualElement m_Grid, m_PresetGrid, m_Card, m_Fields;
    private readonly ObjectField m_BaseField;
    private readonly TreeView m_Tree;
    private readonly LibraryTileSizer m_TileSizer;
    private VisualElement m_RangeRow, m_SizeRow, m_AreaRows, m_HeightRows, m_SlopeRows, m_NoiseRows;
    private Label m_GroupArea;
    private FloatField m_SizeField;

    public TerrainStackTextureTab(VisualElement root, Func<TerrainStack> getStack, Action refreshWindow)
    {
        m_GetStack = getStack;
        m_RefreshWindow = refreshWindow;

        m_PresetCount = root.Q<Label>("presetCount");
        m_PresetGrid = root.Q("presetGrid");
        root.Q<Button>("newGroupButton").clicked += NewGroup;

        m_LayerCount = root.Q<Label>("layerCount");
        m_Grid = root.Q("layerGrid");
        m_Target = root.Q<Label>("layerTarget");
        m_TileSizer = new LibraryTileSizer(m_Grid.GetFirstAncestorOfType<ScrollView>(), m_Grid, "TerrainStack.LayerTileSize", 190f, 250f);
        m_Target.parent.Insert(m_Target.parent.IndexOf(m_Target), m_TileSizer.Foot(m_Target));
        var search = root.Q<TextField>("layerSearch");
        search.textEdition.placeholder = "Search presets and layers";
        search.RegisterValueChangedCallback(e => { m_Filter = e.newValue ?? ""; BuildLibrary(); });

        m_BaseField = root.Q<ObjectField>("baseLayerField");
        m_BaseField.objectType = typeof(TerrainLayer);
        m_BaseField.allowSceneObjects = false;
        m_BaseField.RegisterValueChangedCallback(e =>
        {
            TerrainStack stack = m_GetStack();
            if (stack == null) return;
            Undo.RecordObject(stack, "Base Layer");
            stack.baseLayer = e.newValue as TerrainLayer;
            EditorUtility.SetDirty(stack);
        });

        m_Empty = root.Q<Label>("textureEmpty");
        m_Warning = root.Q<Label>("layerWarning");
        m_Tree = root.Q<TreeView>("textureTree");
        m_Tree.fixedItemHeight = RowHeight;
        m_Tree.selectionType = SelectionType.Single;
        m_Tree.reorderable = true;
        m_Tree.makeItem = () => TerrainStackWindow.MakeStampRow(m_RefreshWindow);
        m_Tree.bindItem = BindRow;
        m_Tree.selectionChanged += picked =>
        {
            if (m_Syncing) return;
            if (picked.FirstOrDefault() is TerrainStamp item && item != null) Selection.activeGameObject = item.gameObject;
        };
        m_Tree.itemIndexChanged += (_, __) => ApplyTree();
        m_Tree.itemExpandedChanged += e =>
        {
            if (m_Syncing) return;
            if (e.isExpanded) m_Collapsed.Remove(e.id);
            else m_Collapsed.Add(e.id);
        };

        m_Card = root.Q("textureCard");
        m_Title = root.Q<Label>("textureTitle");
        m_CardNote = root.Q<Label>("textureNote");
        m_Fields = root.Q("textureFields");

        BuildLibrary();
    }

    /// <summary>Bring the tab in step with the scene. Returns the line for the window's status bar.</summary>
    public string Refresh(TerrainStack stack)
    {
        if (!TerrainStackWindow.HasFocus(m_BaseField)) m_BaseField.SetValueWithoutNotify(stack.baseLayer);

        // ---- the tree, rebuilt only when something a row shows has changed
        stack.GetComponentsInChildren(true, m_Scratch);
        m_Scratch.RemoveAll(s => !(s is TextureStamp) && !(s is TextureGroup));
        var hash = new HashCode();
        foreach (TerrainStamp item in m_Scratch)
        {
            hash.Add(item.GetInstanceID());
            hash.Add(item.name);
            hash.Add(item.isActiveAndEnabled);
            Transform parent = TerrainStackSetup.LogicalParent(item);
            hash.Add(parent != null ? parent.GetInstanceID() : 0);
            if (item is TextureStamp s)
            {
                hash.Add((int)s.area);
                hash.Add(s.heightFilter);
                hash.Add(s.slopeFilter);
                hash.Add(s.noise);
                hash.Add(s.layer != null ? s.layer.GetInstanceID() : 0);
            }
            else if (item is TextureGroup g)
            {
                hash.Add(g.overrideArea);
                hash.Add((int)g.area);
            }
        }
        int signature = hash.ToHashCode();
        if (signature != m_ListSignature)
        {
            m_ListSignature = signature;
            m_ItemCount = m_Scratch.Count;
            m_Tree.SetRootItems(TreeItems(TerrainStackSetup.TextureRoot(stack)));
            m_Tree.Rebuild();
            // Groups show open, except the ones the user closed.
            m_Syncing = true;
            foreach (TerrainStamp item in m_Scratch)
                if (item is TextureGroup && !m_Collapsed.Contains(item.GetInstanceID())) m_Tree.ExpandItem(item.GetInstanceID());
            m_Syncing = false;
            TerrainStackWindow.Show(m_Empty, m_ItemCount == 0);
            TerrainStackWindow.Show(m_Tree, m_ItemCount > 0);
        }
        m_Tree.style.height = VisibleRows(m_Tree.GetRootIds()) * RowHeight + 2;

        // ---- selection: a texture stamp or a group in this stack
        GameObject active = Selection.activeGameObject;
        TerrainStamp selected = null;
        if (active != null && active.TryGetComponent(out TextureStamp pickedStamp)) selected = pickedStamp;
        else if (active != null && active.TryGetComponent(out TextureGroup pickedGroup)) selected = pickedGroup;
        if (selected != null && selected.GetComponentInParent<TerrainStack>(true) != stack) selected = null;
        // ReferenceEquals: a deleted stamp or group compares equal to null, but its card still has to go.
        if (!ReferenceEquals(selected, m_Selected) || (selected != null && m_Fields.childCount == 0))
        {
            m_Selected = selected;
            BuildCard();
        }
        m_Syncing = true;
        int id = m_Selected != null ? m_Selected.GetInstanceID() : 0;
        if (!m_Tree.selectedIds.SequenceEqual(m_Selected != null ? new[] { id } : Array.Empty<int>()))
        {
            if (m_Selected != null)
            {
                for (Transform t = m_Selected.transform.parent; t != null && t != stack.transform; t = t.parent)
                    if (t.TryGetComponent(out TextureGroup owner) && m_Collapsed.Remove(owner.GetInstanceID())) m_Tree.ExpandItem(owner.GetInstanceID());
                m_Tree.SetSelectionByIdWithoutNotify(new[] { id });
            }
            else m_Tree.ClearSelection();
        }
        m_Syncing = false;
        RefreshStampCard();

        // ---- where a clicked layer goes
        TextureGroup target = TargetGroup(stack);
        m_Target.text = target != null
            ? "Click a layer to add it to '" + target.name + "', or drag one onto the terrain for a patch."
            : "Click a layer to lay it over the whole terrain, or drag one onto the terrain for a patch. Select a group to add layers to it.";

        // ---- layer count: every four layers is another pass over the terrain, which matters on Quest
        TerrainStackCompositor.GetLayers(stack, m_Layers);
        bool many = m_Layers.Count > LayersPerPass;
        TerrainStackWindow.Show(m_Warning, many);
        if (many)
            m_Warning.text = m_Layers.Count + " layers in use. Unity's terrain shader draws the terrain once per four layers, so keep to four for Quest.";

        int live = m_Scratch.Count(s => s is TextureStamp && s.isActiveAndEnabled);
        return live + (live == 1 ? " texture stamp" : " texture stamps") + " · " + m_Layers.Count + (m_Layers.Count == 1 ? " layer" : " layers") +
               " · " + TerrainStackCompositor.LastMilliseconds.ToString("0.0") + " ms";
    }

    /// <summary>The group a clicked layer is added to: the selected group, or the group of the selected stamp.</summary>
    private TextureGroup TargetGroup(TerrainStack stack)
    {
        TextureGroup group = TerrainStackSetup.GroupOf(Selection.activeGameObject);
        return group != null && group.GetComponentInParent<TerrainStack>(true) == stack ? group : null;
    }

    // ------------------------------------------------------------------ library

    public void BuildLibrary()
    {
        // ---- presets: saved groups, several layers at once
        m_PresetGrid.Clear();
        List<GameObject> presets = TerrainStackSetup.TexturePresets();
        m_PresetCount.text = presets.Count + " saved";
        foreach (GameObject preset in presets)
        {
            if (m_Filter.Length > 0 && preset.name.IndexOf(m_Filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
            m_PresetGrid.Add(MakePresetTile(preset));
        }
        if (presets.Count == 0)
        {
            var none = new Label("No presets yet. Make a group, fill it with layers, then save it as a preset.");
            none.AddToClassList("ts-hint");
            m_PresetGrid.Add(none);
        }

        // ---- single layers
        m_Grid.Clear();
        List<TerrainLayer> library = TerrainStackSetup.LayerLibrary();
        m_LayerCount.text = library.Count + " in project";
        foreach (TerrainLayer layer in library)
        {
            string label = TerrainStackSetup.LayerName(layer);
            if (m_Filter.Length > 0 && label.IndexOf(m_Filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
            m_Grid.Add(MakeTile(layer, label));
        }
        if (library.Count == 0)
        {
            var none = new Label("No terrain layers in the project. Make one with Assets > Create > Terrain Layer and give it a texture.");
            none.AddToClassList("ts-hint");
            m_Grid.Add(none);
        }
        m_TileSizer?.Layout();
    }

    private VisualElement MakeTile(TerrainLayer layer, string label)
    {
        var tile = new VisualElement { tooltip = label + "\n" + AssetDatabase.GetAssetPath(layer) + "\ntiles every " + layer.tileSize.x.ToString("0.#") + " m" };
        tile.AddToClassList("ts-tile");
        var image = new Image { image = layer.diffuseTexture, scaleMode = ScaleMode.ScaleAndCrop };
        image.AddToClassList("ts-tile__image");
        var name = new Label(label);
        name.AddToClassList("ts-tile__name");
        tile.Add(image);
        tile.Add(name);

        MakeDraggable(tile, label, () =>
        {
            DragLayer = layer;
            DragAndDrop.PrepareStartDrag();
            DragAndDrop.objectReferences = new UnityEngine.Object[] { layer }; // so the Inspector of a group takes it too
            DragAndDrop.SetGenericData(DragKey, label);
            DragAndDrop.StartDrag(label);
        }, () =>
        {
            TerrainStack stack = m_GetStack();
            if (stack == null) return;
            TextureGroup group = TargetGroup(stack);
            if (group != null)
            {
                TextureStamp stamp = TextureGroupView.AddLayer(group, layer);
                Selection.activeGameObject = stamp.gameObject;
                m_RefreshWindow();
            }
            else AddStamp(layer, TerrainStackSetup.DefaultStampPosition(stack), TextureStamp.Area.Everywhere);
        });
        return tile;
    }

    /// <summary>A preset's tile: a strip of its layers' textures, its name and how many layers it brings.</summary>
    private VisualElement MakePresetTile(GameObject preset)
    {
        List<TerrainLayer> layers = TerrainStackSetup.LayersIn(preset);
        var tile = new VisualElement
        {
            tooltip = preset.name + "\n" + AssetDatabase.GetAssetPath(preset) + "\n" + string.Join(", ", layers.Select(TerrainStackSetup.LayerName)),
        };
        tile.AddToClassList("ts-tile");
        tile.AddToClassList("ts-tile--preset");
        var strip = new VisualElement();
        strip.AddToClassList("ts-tile__image");
        strip.AddToClassList("ts-tile__strip");
        foreach (TerrainLayer layer in layers.Take(4))
        {
            var part = new Image { image = layer.diffuseTexture, scaleMode = ScaleMode.ScaleAndCrop };
            part.AddToClassList("ts-tile__strip-part");
            strip.Add(part);
        }
        var count = new Label("×" + layers.Count);
        count.AddToClassList("ts-tile__badge");
        strip.Add(count);
        var name = new Label(preset.name);
        name.AddToClassList("ts-tile__name");
        tile.Add(strip);
        tile.Add(name);

        MakeDraggable(tile, preset.name, () =>
        {
            DragPreset = preset;
            DragAndDrop.PrepareStartDrag();
            DragAndDrop.SetGenericData(PresetDragKey, preset.name);
            DragAndDrop.StartDrag(preset.name);
        }, () =>
        {
            TerrainStack stack = m_GetStack();
            if (stack != null) AddPreset(preset, TerrainStackSetup.DefaultStampPosition(stack));
        });
        return tile;
    }

    /// <summary>A press that moves becomes a drag onto the Scene view; one that doesn't is a click.</summary>
    private static void MakeDraggable(VisualElement tile, string label, Action startDrag, Action click)
    {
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
            startDrag();
        });
        tile.RegisterCallback<PointerLeaveEvent>(_ => pressed = false);
        tile.RegisterCallback<PointerUpEvent>(e =>
        {
            if (!pressed || e.button != 0) return;
            pressed = false;
            click();
        });
    }

    /// <summary>Add a stamp for a layer: over everything (a click) or as a round patch at a point (a drop on the terrain).</summary>
    public void AddStamp(TerrainLayer layer, Vector3 position, TextureStamp.Area area)
    {
        TerrainStack stack = m_GetStack();
        if (stack == null || layer == null) return;
        TextureStamp stamp = TerrainStackSetup.AddTextureStamp(stack, layer, position, PatchSize(stack), area);
        Selection.activeGameObject = stamp.gameObject;
        m_RefreshWindow();
    }

    /// <summary>Put a preset into the stack, at a point (a drop on the terrain) or where the Scene view is looking (a click).</summary>
    public void AddPreset(GameObject preset, Vector3 position)
    {
        TerrainStack stack = m_GetStack();
        if (stack == null || preset == null) return;
        TextureGroup group = TerrainStackSetup.AddPreset(stack, preset, position);
        Selection.activeGameObject = group.gameObject;
        m_RefreshWindow();
    }

    /// <summary>Across, in metres, of a patch dropped on the terrain (texture stamp or scatter).</summary>
    internal static float PatchSize(TerrainStack stack)
    {
        Terrain terrain = stack.terrains.FirstOrDefault(t => t != null && t.terrainData != null);
        return terrain != null ? Mathf.Round(terrain.terrainData.size.x * 0.2f) : 200f;
    }

    /// <summary>
    /// A new group at the bottom of the stack. With texture stamps selected, they go into it, and it takes their place.
    /// </summary>
    private void NewGroup()
    {
        TerrainStack stack = m_GetStack();
        if (stack == null) return;
        List<TextureStamp> picked = Selection.gameObjects
            .Select(g => g.GetComponent<TextureStamp>())
            .Where(s => s != null && s.GetComponentInParent<TerrainStack>(true) == stack)
            .ToList();
        // Keep them in the order they are applied, not the order they were clicked.
        var order = new List<TextureStamp>();
        stack.GetComponentsInChildren(true, order);
        picked = order.Where(picked.Contains).ToList();
        TextureGroup group = TerrainStackSetup.GroupStamps(stack, picked, "Texture Group");
        Selection.activeGameObject = group.gameObject;
        m_ListSignature = 0;
        m_RefreshWindow();
    }

    // ------------------------------------------------------------------ texture stack (a tree: groups are folders)

    /// <summary>The tree under a group or the stack. Stamps under plain objects show at the level of the group they are in.</summary>
    private static List<TreeViewItemData<TerrainStamp>> TreeItems(Transform parent)
    {
        var items = new List<TreeViewItemData<TerrainStamp>>();
        foreach (TerrainStamp item in TerrainStackSetup.TextureItems(parent))
        {
            List<TreeViewItemData<TerrainStamp>> children = item is TextureGroup ? TreeItems(item.transform) : null;
            items.Add(new TreeViewItemData<TerrainStamp>(item.GetInstanceID(), item, children));
        }
        return items;
    }

    private int VisibleRows(IEnumerable<int> ids)
    {
        int rows = 0;
        foreach (int id in ids)
        {
            rows++;
            if (m_Tree.viewController is BaseTreeViewController controller && controller.HasChildren(id) && m_Tree.IsExpanded(id))
                rows += VisibleRows(controller.GetChildrenIds(id));
        }
        return rows;
    }

    /// <summary>After a drag in the tree: make the Hierarchy match it. A stamp dropped onto a stamp goes after it.</summary>
    private void ApplyTree()
    {
        TerrainStack stack = m_GetStack();
        if (stack == null || !(m_Tree.viewController is BaseTreeViewController controller)) return;
        var layout = new List<(TerrainStamp, Transform)>();
        Collect(controller, controller.GetRootItemIds(), TerrainStackSetup.TextureRoot(stack), layout);
        List<string> unlinked = TerrainStackSetup.ApplyTextureTree(stack, layout);
        foreach (string name in unlinked) Debug.Log("Terrain Stack: unlinked '" + name + "' from its preset, to move a stamp out of it.");
        m_ListSignature = 0;
        m_RefreshWindow();
    }

    private void Collect(BaseTreeViewController controller, IEnumerable<int> ids, Transform parent, List<(TerrainStamp, Transform)> layout)
    {
        foreach (int id in ids)
        {
            var item = m_Tree.GetItemDataForId<TerrainStamp>(id);
            if (item == null) continue;
            layout.Add((item, parent));
            if (!controller.HasChildren(id)) continue;
            // Only a group can hold others; anything dropped onto a stamp is put after it, in the same place.
            Collect(controller, controller.GetChildrenIds(id), item is TextureGroup ? item.transform : parent, layout);
        }
    }

    private void BindRow(VisualElement row, int index)
    {
        TerrainStamp item = m_Tree.GetItemDataForIndex<TerrainStamp>(index);
        row.userData = item;
        if (item == null) return;
        row.EnableInClassList("ts-row--off", !item.isActiveAndEnabled);
        row.Q<Label>("name").text = item.name;
        var chip = row.Q<Label>("chip");
        var thumb = row.Q<Image>("thumb");
        row.EnableInClassList("ts-row--group", item is TextureGroup);
        chip.EnableInClassList("ts-chip--texture", item is TextureStamp);
        chip.EnableInClassList("ts-chip--group", item is TextureGroup);
        if (item is TextureStamp stamp)
        {
            thumb.image = stamp.layer != null ? stamp.layer.diffuseTexture : null;
            chip.text = Summary(stamp, stamp.AreaGroup == null);
        }
        else if (item is TextureGroup group)
        {
            List<TerrainLayer> layers = TerrainStackSetup.LayersIn(group.gameObject);
            thumb.image = layers.FirstOrDefault()?.diffuseTexture;
            string area = group.overrideArea ? group.area.ToString() : "own areas";
            chip.text = area + " · " + layers.Count + (layers.Count == 1 ? " layer" : " layers");
        }
    }

    /// <summary>What narrows a stamp, shortest first: its area (when it sets its own), then one word per filter that is on.</summary>
    public static string Summary(TextureStamp stamp, bool ownArea)
    {
        string text = ownArea && stamp.area != TextureStamp.Area.Everywhere ? stamp.area.ToString() : "";
        if (stamp.heightFilter) text += (text.Length > 0 ? " · " : "") + "height";
        if (stamp.slopeFilter) text += (text.Length > 0 ? " · " : "") + "slope";
        if (stamp.noise) text += (text.Length > 0 ? " · " : "") + "noise";
        return text.Length > 0 ? text : ownArea ? "Everywhere" : "All";
    }

    // ------------------------------------------------------------------ selected stamp or group

    private void BuildCard()
    {
        m_Fields.Unbind();
        m_Fields.Clear();
        m_AreaButtons.Clear();
        m_SizeField = null;
        m_RangeRow = m_SizeRow = m_AreaRows = m_HeightRows = m_SlopeRows = m_NoiseRows = null;
        m_GroupArea = null;
        TerrainStackWindow.Show(m_Card, m_Selected != null);
        if (m_Selected == null) return;

        if (m_Selected is TextureGroup group)
        {
            m_Title.text = group.name;
            m_CardNote.text = "selected group";
            m_Fields.Add(new TextureGroupView(group, m_RefreshWindow));
            return;
        }

        var selected = (TextureStamp)m_Selected;
        m_CardNote.text = "selected stamp";
        var so = new SerializedObject(selected);
        m_Fields.Add(new PropertyField(so.FindProperty("layer"), "Layer"));
        m_Fields.Add(new PropertyField(so.FindProperty("weight"), "Weight"));

        // In a group that sets the area, the stamp's own area is not used: say so, with a way to the group.
        m_GroupArea = new Label();
        m_GroupArea.AddToClassList("ts-hint");
        m_GroupArea.AddToClassList("ts-link");
        m_GroupArea.RegisterCallback<ClickEvent>(_ =>
        {
            TextureGroup owner = (m_Selected as TextureStamp)?.AreaGroup;
            if (owner != null) Selection.activeGameObject = owner.gameObject;
        });
        m_Fields.Add(m_GroupArea);

        m_AreaRows = new VisualElement();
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
                if (!(m_Selected is TextureStamp stamp)) return;
                Undo.RecordObject(stamp, "Texture Stamp Area");
                stamp.area = captured;
                EditorUtility.SetDirty(stamp);
                RefreshStampCard();
            };
            m_AreaButtons.Add(button);
            segments.Add(button);
        }
        areaRow.Add(segments);
        m_AreaRows.Add(areaRow);

        m_RangeRow = new PropertyField(so.FindProperty("falloffRange"), "Range");
        m_AreaRows.Add(m_RangeRow);

        m_SizeRow = TerrainStackWindow.FieldRow("Size");
        var pair = new VisualElement();
        pair.AddToClassList("ts-pair");
        m_SizeField = new FloatField { tooltip = "Footprint in metres (the stamp's X and Z scale)." };
        m_SizeField.RegisterValueChangedCallback(e =>
        {
            if (!(m_Selected is TextureStamp stamp)) return;
            Transform t = stamp.transform;
            Undo.RecordObject(t, "Resize Texture Stamp");
            float size = Mathf.Max(e.newValue, 0.01f);
            t.localScale = new Vector3(size, t.localScale.y, size);
        });
        pair.Add(m_SizeField);
        m_SizeRow.Add(pair);
        m_AreaRows.Add(m_SizeRow);
        m_Fields.Add(m_AreaRows);

        m_Fields.Add(new PropertyField(so.FindProperty("heightFilter"), "By height"));
        m_HeightRows = Sub(new PropertyField(so.FindProperty("heightRange"), "Metres"), new PropertyField(so.FindProperty("heightSmoothing"), "Fade (m)"));
        m_Fields.Add(m_HeightRows);

        m_Fields.Add(new PropertyField(so.FindProperty("slopeFilter"), "By slope"));
        m_SlopeRows = Sub(new PropertyField(so.FindProperty("slopeRange"), "Degrees"), new PropertyField(so.FindProperty("slopeSmoothing"), "Fade (°)"));
        m_Fields.Add(m_SlopeRows);

        m_Fields.Add(new PropertyField(so.FindProperty("noise"), "Break up"));
        m_NoiseRows = Sub(new PropertyField(so.FindProperty("noiseScale"), "Patch (m)"), new PropertyField(so.FindProperty("noiseAmount"), "Amount"));
        m_Fields.Add(m_NoiseRows);

        m_Fields.Bind(so);
    }

    private static VisualElement Sub(params VisualElement[] rows)
    {
        var sub = new VisualElement();
        sub.AddToClassList("ts-sub");
        foreach (VisualElement row in rows) sub.Add(row);
        return sub;
    }

    private void RefreshStampCard()
    {
        if (m_Selected == null) return;
        if (m_Selected is TextureGroup group)
        {
            m_Title.text = group.name;
            return;
        }
        if (!(m_Selected is TextureStamp stamp) || m_SizeField == null) return;
        m_Title.text = stamp.name;
        TextureGroup owner = stamp.AreaGroup;
        TerrainStackWindow.Show(m_GroupArea, owner != null);
        TerrainStackWindow.Show(m_AreaRows, owner == null);
        if (owner != null) m_GroupArea.text = "Area set by the group '" + owner.name + "' (" + owner.area + "). Click to select it.";
        for (int i = 0; i < m_AreaButtons.Count; i++)
            m_AreaButtons[i].EnableInClassList("ts-seg__button--on", i == (int)stamp.area);
        bool placed = stamp.area != TextureStamp.Area.Everywhere;
        TerrainStackWindow.Show(m_RangeRow, placed);
        TerrainStackWindow.Show(m_SizeRow, placed);
        TerrainStackWindow.Show(m_HeightRows, stamp.heightFilter);
        TerrainStackWindow.Show(m_SlopeRows, stamp.slopeFilter);
        TerrainStackWindow.Show(m_NoiseRows, stamp.noise);
        if (!TerrainStackWindow.HasFocus(m_SizeField)) m_SizeField.SetValueWithoutNotify(stamp.transform.localScale.x);
    }
}
