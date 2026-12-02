using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// The settings of a <see cref="TextureGroup"/> and the stamps in it, as one panel: the group's weight and area at
/// the top, then its layers in the order they are applied, to reorder, switch off, delete or add to (drop terrain
/// layers on the panel, or pick one), and a button to save the group as a preset. Used by the group's Inspector and by
/// the Texture tab of the Terrain Stack window. It looks at the scene a few times a second, so edits made elsewhere
/// (Hierarchy, Undo, the command line) show up here.
/// </summary>
public class TextureGroupView : VisualElement
{
    private const int RowHeight = 40;
    private const int LayersPerPass = 4;

    private readonly TextureGroup m_Group;
    private readonly Action m_Changed;
    private readonly List<TerrainStamp> m_Items = new List<TerrainStamp>();
    private readonly List<Button> m_AreaButtons = new List<Button>();
    private readonly ListView m_List;
    private readonly VisualElement m_AreaRows;
    private readonly FloatField m_SizeField;
    private readonly VisualElement m_SizeRow, m_RangeRow;
    private readonly Label m_Count, m_Empty, m_Warning, m_OwnArea;
    private readonly Button m_Save;
    private int m_Signature;

    public TextureGroupView(TextureGroup group, Action changed = null)
    {
        m_Group = group;
        m_Changed = changed;
        AddToClassList("ts-group");
        var so = new SerializedObject(group);

        Add(new PropertyField(so.FindProperty("weight"), "Weight") { tooltip = "Scales the weight of every stamp in the group." });
        Add(new PropertyField(so.FindProperty("overrideArea"), "Sets the area"));

        m_AreaRows = new VisualElement();
        m_AreaRows.AddToClassList("ts-sub");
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
                Undo.RecordObject(m_Group, "Texture Group Area");
                m_Group.area = captured;
                EditorUtility.SetDirty(m_Group);
                Refresh();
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
        m_SizeField = new FloatField { tooltip = "Footprint in metres (the group's X and Z scale). Move or turn the group to move every stamp in it." };
        m_SizeField.RegisterValueChangedCallback(e =>
        {
            Transform t = m_Group.transform;
            Undo.RecordObject(t, "Resize Texture Group");
            float size = Mathf.Max(e.newValue, 0.01f);
            t.localScale = new Vector3(size, t.localScale.y, size);
        });
        pair.Add(m_SizeField);
        m_SizeRow.Add(pair);
        m_AreaRows.Add(m_SizeRow);
        Add(m_AreaRows);
        m_OwnArea = new Label("Each stamp in the group uses its own area.");
        m_OwnArea.AddToClassList("ts-hint");
        Add(m_OwnArea);

        // ---- the stamps in the group
        var head = new VisualElement();
        head.AddToClassList("ts-card__head");
        head.AddToClassList("ts-group__head");
        var title = new Label("Layers");
        title.AddToClassList("ts-card__title");
        m_Count = new Label();
        m_Count.AddToClassList("ts-card__note");
        head.Add(title);
        head.Add(m_Count);
        Add(head);

        m_Empty = new Label("No layers yet. Drop terrain layers here, pick one below, or click one in the Terrain Stack window while this group is selected.");
        m_Empty.AddToClassList("ts-hint");
        Add(m_Empty);

        m_List = new ListView
        {
            fixedItemHeight = RowHeight,
            selectionType = SelectionType.Single,
            reorderable = true,
            reorderMode = ListViewReorderMode.Animated,
            itemsSource = m_Items,
            makeItem = () => TerrainStackWindow.MakeStampRow(Changed),
            bindItem = BindRow,
        };
        m_List.AddToClassList("ts-list");
        m_List.selectionChanged += picked =>
        {
            if (picked.FirstOrDefault() is TerrainStamp item && item != null) Selection.activeGameObject = item.gameObject;
        };
        m_List.itemIndexChanged += (_, __) =>
        {
            Undo.RegisterFullObjectHierarchyUndo(m_Group.gameObject, "Reorder Texture Group");
            for (int i = 0; i < m_Items.Count; i++)
                if (m_Items[i] != null && m_Items[i].transform.parent == m_Group.transform) m_Items[i].transform.SetSiblingIndex(i);
            MarkDirty();
            m_Signature = 0;
            Changed();
        };
        Add(m_List);

        var addField = new ObjectField("Add layer") { objectType = typeof(TerrainLayer), allowSceneObjects = false, tooltip = "Add a stamp for this layer at the bottom of the group." };
        addField.RegisterValueChangedCallback(e =>
        {
            if (e.newValue is TerrainLayer layer) AddLayer(layer);
            addField.SetValueWithoutNotify(null);
        });
        Add(addField);

        m_Warning = new Label();
        m_Warning.AddToClassList("ts-hint");
        m_Warning.AddToClassList("ts-warning");
        Add(m_Warning);

        m_Save = new Button(SavePreset);
        m_Save.AddToClassList("ts-primary");
        Add(m_Save);

        // Terrain layers dragged from the Project window or from the Terrain Stack window's library.
        RegisterCallback<DragUpdatedEvent>(_ =>
        {
            if (DraggedLayers().Count > 0) DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
        });
        RegisterCallback<DragPerformEvent>(_ =>
        {
            List<TerrainLayer> layers = DraggedLayers();
            if (layers.Count == 0) return;
            DragAndDrop.AcceptDrag();
            foreach (TerrainLayer layer in layers) AddLayer(layer);
            TerrainStackTextureTab.DragLayer = null;
        });

        this.Bind(so);
        Refresh();
        schedule.Execute(Refresh).Every(200);
    }

    private void Changed()
    {
        Refresh();
        m_Changed?.Invoke();
    }

    private static List<TerrainLayer> DraggedLayers()
    {
        var layers = DragAndDrop.objectReferences.OfType<TerrainLayer>().ToList();
        if (DragAndDrop.GetGenericData(TerrainStackTextureTab.DragKey) != null && TerrainStackTextureTab.DragLayer != null) layers.Add(TerrainStackTextureTab.DragLayer);
        return layers;
    }

    /// <summary>Add a stamp for a layer at the bottom of the group. Works on a preset opened in Prefab Mode too, where there is no stack.</summary>
    private void AddLayer(TerrainLayer layer)
    {
        AddLayer(m_Group, layer);
        m_Signature = 0;
        Changed();
    }

    public static TextureStamp AddLayer(TextureGroup group, TerrainLayer layer)
    {
        var stack = group.GetComponentInParent<TerrainStack>(true);
        TextureStamp stamp;
        if (stack != null) stamp = TerrainStackSetup.AddTextureStamp(stack, layer, group.transform.position, 200f, TextureStamp.Area.Everywhere, group);
        else
        {
            var go = new GameObject(TerrainStackSetup.LayerName(layer));
            Undo.RegisterCreatedObjectUndo(go, "Add Texture Stamp");
            Undo.SetTransformParent(go.transform, group.transform, "Add Texture Stamp");
            go.transform.localPosition = Vector3.zero;
            go.transform.localScale = Vector3.one;
            stamp = go.AddComponent<TextureStamp>();
            stamp.layer = layer;
            EditorUtility.SetDirty(stamp);
        }
        MarkDirty(group);
        return stamp;
    }

    private void MarkDirty() => MarkDirty(m_Group);

    private static void MarkDirty(TextureGroup group)
    {
        if (group.gameObject.scene.IsValid()) EditorSceneManager.MarkSceneDirty(group.gameObject.scene);
    }

    private void SavePreset()
    {
        string path = TerrainStackSetup.SavePreset(m_Group);
        EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<GameObject>(path));
        Changed();
    }

    private void BindRow(VisualElement row, int index)
    {
        TerrainStamp item = index < m_Items.Count ? m_Items[index] : null;
        row.userData = item;
        if (item == null) return;
        row.EnableInClassList("ts-row--off", !item.isActiveAndEnabled);
        row.Q<Label>("name").text = item.name;
        var chip = row.Q<Label>("chip");
        chip.AddToClassList("ts-chip--texture");
        if (item is TextureStamp stamp)
        {
            row.Q<Image>("thumb").image = stamp.layer != null ? stamp.layer.diffuseTexture : null;
            // Inside a group that sets the area, only the stamp's filters narrow it.
            chip.text = TerrainStackTextureTab.Summary(stamp, stamp.AreaGroup == null);
        }
        else if (item is TextureGroup inner)
        {
            row.Q<Image>("thumb").image = TerrainStackSetup.LayersIn(inner.gameObject).FirstOrDefault()?.diffuseTexture;
            chip.text = "Group";
        }
    }

    private void Refresh()
    {
        if (m_Group == null) return;

        // ---- the list, rebuilt only when something a row shows has changed
        List<TerrainStamp> items = TerrainStackSetup.TextureItems(m_Group.transform);
        var hash = new HashCode();
        foreach (TerrainStamp item in items)
        {
            hash.Add(item.GetInstanceID());
            hash.Add(item.name);
            hash.Add(item.isActiveAndEnabled);
            if (item is TextureStamp s)
            {
                hash.Add(s.layer != null ? s.layer.GetInstanceID() : 0);
                hash.Add((int)s.area);
                hash.Add(s.heightFilter);
                hash.Add(s.slopeFilter);
                hash.Add(s.noise);
            }
        }
        hash.Add(m_Group.overrideArea);
        int signature = hash.ToHashCode();
        if (signature != m_Signature)
        {
            m_Signature = signature;
            m_Items.Clear();
            m_Items.AddRange(items);
            m_List.style.height = m_Items.Count * RowHeight + 2;
            m_List.Rebuild();
            TerrainStackWindow.Show(m_List, m_Items.Count > 0);
            TerrainStackWindow.Show(m_Empty, m_Items.Count == 0);
        }

        // ---- area
        bool sets = m_Group.overrideArea;
        TerrainStackWindow.Show(m_AreaRows, sets);
        TerrainStackWindow.Show(m_OwnArea, !sets);
        for (int i = 0; i < m_AreaButtons.Count; i++)
            m_AreaButtons[i].EnableInClassList("ts-seg__button--on", i == (int)m_Group.area);
        bool placed = m_Group.area != TextureStamp.Area.Everywhere;
        TerrainStackWindow.Show(m_RangeRow, placed);
        TerrainStackWindow.Show(m_SizeRow, placed);
        if (!TerrainStackWindow.HasFocus(m_SizeField)) m_SizeField.SetValueWithoutNotify(m_Group.transform.localScale.x);

        // ---- layers: every four is another pass over the terrain, which matters on Quest
        int layers = TerrainStackSetup.LayersIn(m_Group.gameObject).Count;
        m_Count.text = layers + (layers == 1 ? " layer" : " layers");
        TerrainStackWindow.Show(m_Warning, layers > LayersPerPass);
        m_Warning.text = layers + " layers in one group. Unity's terrain shader draws the terrain once per four layers, so keep to four for Quest.";

        // ---- preset: only for a group in a scene, not one being edited as a preset
        bool inScene = m_Group.gameObject.scene.IsValid() && !EditorUtility.IsPersistent(m_Group) && PrefabStageUtility.GetPrefabStage(m_Group.gameObject) == null;
        TerrainStackWindow.Show(m_Save, inScene);
        bool linked = PrefabUtility.IsOutermostPrefabInstanceRoot(m_Group.gameObject) &&
                      System.IO.Path.GetFileNameWithoutExtension(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(m_Group.gameObject)) == m_Group.name;
        m_Save.text = linked ? "Update preset '" + m_Group.name + "'" : "Save as preset '" + m_Group.name + "'";
        m_Save.tooltip = linked
            ? "Write this group's changes back to its preset, so every terrain that uses the preset gets them."
            : "Save this group as a preset in " + TerrainStackSetup.PresetFolder + ", to drop onto other terrains. Rename the group to change the preset's name.";
    }
}
