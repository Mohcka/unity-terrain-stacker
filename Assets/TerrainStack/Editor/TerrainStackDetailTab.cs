using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// The grass part of the Terrain Stack window's Objects tab, under the tree scatters: detail prefabs to click (a new
/// detail scatter over the whole terrain), the detail scatters in the order they run with what they cost, and the
/// selected one's settings. Built in code and added to the end of the "objectsTab" element.
/// </summary>
public class TerrainStackDetailTab
{
    private const int RowHeight = 40;

    /// <summary>Above this many instances in view where a scatter is full, warn: a lot for Quest.</summary>
    private const int QuestInViewWarning = 8000;

    private readonly Func<TerrainStack> m_GetStack;
    private readonly Action m_RefreshWindow;
    private readonly List<DetailScatter> m_Scatters = new List<DetailScatter>();
    private readonly List<DetailScatter> m_Scratch = new List<DetailScatter>();
    private DetailScatter m_Selected;
    private int m_ListSignature;
    private bool m_Syncing;

    private readonly VisualElement m_Grid, m_Card, m_Fields;
    private readonly Label m_Count, m_Empty, m_Warning, m_Title, m_Stats;
    private readonly ListView m_List;
    private readonly FloatField m_DistanceField;

    public TerrainStackDetailTab(VisualElement objectsTab, Func<TerrainStack> getStack, Action refreshWindow)
    {
        m_GetStack = getStack;
        m_RefreshWindow = refreshWindow;

        // ---- library
        var library = Card("Grass and small plants", out m_Count);
        var scroll = new ScrollView();
        scroll.AddToClassList("ts-library");
        m_Grid = new VisualElement();
        m_Grid.AddToClassList("ts-grid");
        scroll.Add(m_Grid);
        library.Add(scroll);
        var hint = new Label("Click one for a detail scatter over the whole terrain, then narrow it below (ground, slope, patches). " +
                             "Prefabs labelled " + TerrainStackSetup.DetailLabel + " show here (spooky grass_kit makes them).");
        hint.AddToClassList("ts-hint");
        library.Add(hint);
        objectsTab.Add(library);

        // ---- list
        var list = Card("Details", out Label note);
        note.text = "written into the terrain after the trees";
        m_DistanceField = new FloatField("Detail distance")
        {
            tooltip = "How far away grass is drawn, in metres. The instances drawn grow with its square: keep it short for Quest (30-60). The grass dissolves over the last 30%.",
        };
        m_DistanceField.RegisterValueChangedCallback(e =>
        {
            TerrainStack stack = m_GetStack();
            if (stack == null) return;
            Undo.RecordObject(stack, "Detail Distance");
            stack.detailDistance = Mathf.Max(5f, e.newValue);
            EditorUtility.SetDirty(stack);
        });
        list.Add(m_DistanceField);
        m_Empty = new Label("No detail scatters yet. Pick a grass above.");
        m_Empty.AddToClassList("ts-hint");
        list.Add(m_Empty);
        m_List = new ListView { fixedItemHeight = RowHeight, selectionType = SelectionType.Single, reorderable = true, reorderMode = ListViewReorderMode.Animated };
        m_List.AddToClassList("ts-list");
        m_List.itemsSource = m_Scatters;
        m_List.makeItem = () => TerrainStackWindow.MakeStampRow(m_RefreshWindow);
        m_List.bindItem = BindRow;
        m_List.selectionChanged += picked =>
        {
            if (m_Syncing) return;
            if (picked.FirstOrDefault() is DetailScatter s && s != null) Selection.activeGameObject = s.gameObject;
        };
        m_List.itemIndexChanged += (_, __) =>
        {
            // Order only matters for which coverage adds first (it is capped at full); keep the Hierarchy in step anyway.
            for (int i = 0; i < m_Scatters.Count; i++)
                if (m_Scatters[i] != null) Undo.SetSiblingIndex(m_Scatters[i].transform, i, "Reorder Details");
            m_ListSignature = 0;
            m_RefreshWindow();
        };
        list.Add(m_List);
        m_Warning = new Label();
        m_Warning.AddToClassList("ts-hint");
        m_Warning.AddToClassList("ts-warning");
        list.Add(m_Warning);
        objectsTab.Add(list);

        // ---- selected
        m_Card = Card("", out Label selectedNote);
        selectedNote.text = "selected detail scatter";
        m_Title = m_Card.Q<Label>(className: "ts-card__title");
        m_Stats = new Label();
        m_Stats.AddToClassList("ts-hint");
        m_Card.Add(m_Stats);
        m_Fields = new VisualElement();
        m_Card.Add(m_Fields);
        objectsTab.Add(m_Card);
        TerrainStackWindow.Show(m_Card, false);

        BuildLibrary();
    }

    private static VisualElement Card(string title, out Label note)
    {
        var card = new VisualElement();
        card.AddToClassList("ts-card");
        var head = new VisualElement();
        head.AddToClassList("ts-card__head");
        var t = new Label(title);
        t.AddToClassList("ts-card__title");
        note = new Label();
        note.AddToClassList("ts-card__note");
        head.Add(t);
        head.Add(note);
        card.Add(head);
        return card;
    }

    public void BuildLibrary()
    {
        m_Grid.Clear();
        List<GameObject> library = TerrainStackSetup.DetailLibrary();
        m_Count.text = library.Count + " in project";
        foreach (GameObject prefab in library)
        {
            string label = TerrainStackSetup.PrefabName(prefab);
            if (label.StartsWith("GR ")) label = label.Substring(3);
            var tile = new VisualElement { tooltip = label + "\n" + AssetDatabase.GetAssetPath(prefab) };
            tile.AddToClassList("ts-tile");
            var image = new Image { scaleMode = ScaleMode.ScaleToFit };
            image.AddToClassList("ts-tile__image");
            ShowPreview(image, prefab);
            var name = new Label(label);
            name.AddToClassList("ts-tile__name");
            tile.Add(image);
            tile.Add(name);
            tile.RegisterCallback<ClickEvent>(_ => Add(prefab));
            m_Grid.Add(tile);
        }
        if (library.Count == 0)
        {
            var none = new Label("No detail prefabs found. Run spooky grass_kit, or label a prefab with a mesh and renderer at its root " + TerrainStackSetup.DetailLabel + ".");
            none.AddToClassList("ts-hint");
            m_Grid.Add(none);
        }
    }

    private static void ShowPreview(Image image, GameObject prefab)
    {
        image.userData = prefab;
        Texture2D preview = AssetPreview.GetAssetPreview(prefab);
        image.image = preview != null ? preview : AssetPreview.GetMiniThumbnail(prefab);
        if (preview != null) return;
        image.schedule.Execute(() =>
        {
            if (!ReferenceEquals(image.userData, prefab)) return;
            Texture2D ready = AssetPreview.GetAssetPreview(prefab);
            if (ready != null) image.image = ready;
        }).Every(500).Until(() => !ReferenceEquals(image.userData, prefab) || AssetPreview.GetAssetPreview(prefab) != null);
    }

    private void Add(GameObject prefab)
    {
        TerrainStack stack = m_GetStack();
        if (stack == null || prefab == null) return;
        DetailScatter scatter = TerrainStackSetup.AddDetailScatter(stack, prefab, TerrainStackSetup.DefaultStampPosition(stack), TerrainStackTextureTab.PatchSize(stack));
        Selection.activeGameObject = scatter.gameObject;
        m_RefreshWindow();
    }

    /// <summary>Bring the section in step with the scene. Returns a short line for the status bar.</summary>
    public string Refresh(TerrainStack stack)
    {
        if (!TerrainStackWindow.HasFocus(m_DistanceField)) m_DistanceField.SetValueWithoutNotify(stack.detailDistance);

        stack.GetAll(true, m_Scratch);
        var hash = new HashCode();
        foreach (DetailScatter s in m_Scratch)
        {
            hash.Add(s.GetInstanceID()); hash.Add(s.name); hash.Add(s.isActiveAndEnabled); hash.Add((int)s.area); hash.Add(s.UsesSpline);
            hash.Add(s.prefab != null ? s.prefab.GetInstanceID() : 0); hash.Add(s.placed);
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

        GameObject active = Selection.activeGameObject;
        DetailScatter selected = active != null ? active.GetComponent<DetailScatter>() : null;
        if (selected != null && TerrainStack.Owner(selected) != stack) selected = null;
        if (!ReferenceEquals(selected, m_Selected))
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

        // ---- cost: what a player sees at once, standing where every scatter is full
        float inView = m_Scatters.Where(s => s != null && s.isActiveAndEnabled).Sum(s => TerrainStackDetails.InViewAtFull(s, stack));
        float tris = m_Scatters.Where(s => s != null && s.isActiveAndEnabled).Sum(s => TerrainStackDetails.InViewAtFull(s, stack) * Triangles(s.prefab));
        TerrainStackWindow.Show(m_Warning, inView > QuestInViewWarning);
        m_Warning.text = "Up to " + Mathf.RoundToInt(inView) + " grass instances (" + Mathf.RoundToInt(tris / 1000f) + "k triangles) around a player where every scatter is full. " +
                         "A lot for Quest: lower the density or the detail distance.";
        if (m_Selected != null)
        {
            m_Title.text = m_Selected.name;
            float full = TerrainStackDetails.InViewAtFull(m_Selected, stack);
            m_Stats.text = "About " + m_Selected.placed.ToString("N0") + " instances on the terrain, over " + Mathf.RoundToInt(m_Selected.coveredArea).ToString("N0") + " m² of full cover. " +
                           TerrainStackDetails.PerSquareMetre(m_Selected).ToString("0.##") + " per m² where full: " + Mathf.RoundToInt(full) + " within " +
                           stack.detailDistance.ToString("0") + " m of a player (" + Mathf.RoundToInt(full * Triangles(m_Selected.prefab) / 1000f) + "k triangles).";
        }
        int live = m_Scatters.Count(s => s != null && s.isActiveAndEnabled);
        return live + (live == 1 ? " detail" : " details") + " · " + TerrainStackDetails.LastMilliseconds.ToString("0") + " ms";
    }

    private static int Triangles(GameObject prefab)
    {
        if (prefab == null || !prefab.TryGetComponent(out MeshFilter f) || f.sharedMesh == null) return 0;
        int n = 0;
        for (int i = 0; i < f.sharedMesh.subMeshCount; i++) n += (int)f.sharedMesh.GetIndexCount(i) / 3;
        return n;
    }

    private void BindRow(VisualElement row, int index)
    {
        DetailScatter s = index < m_Scatters.Count ? m_Scatters[index] : null;
        row.userData = s;
        if (s == null) return;
        row.EnableInClassList("ts-row--off", !s.isActiveAndEnabled);
        ShowPreview(row.Q<Image>("thumb"), s.prefab);
        row.Q<Label>("name").text = s.name;
        var chip = row.Q<Label>("chip");
        chip.AddToClassList("ts-chip--scatter");
        string area = s.UsesSpline ? (s.spline.closed ? "Drawn area · " : "Drawn line · ") : s.area == TextureStamp.Area.Everywhere ? "" : s.area + " · ";
        chip.text = area + (s.prefab != null ? s.prefab.name.Replace("GR_", "") : "no prefab") + " · " + s.placed.ToString("N0");
    }

    /// <summary>The selected scatter's settings: every field, as the Inspector shows them (UI Toolkit property fields).</summary>
    private void BuildCard()
    {
        m_Fields.Unbind();
        m_Fields.Clear();
        TerrainStackWindow.Show(m_Card, m_Selected != null);
        if (m_Selected == null) return;
        var so = new SerializedObject(m_Selected);
        SerializedProperty p = so.GetIterator();
        for (bool enter = true; p.NextVisible(enter); enter = false)
        {
            if (p.propertyPath == "m_Script") continue;
            m_Fields.Add(new PropertyField(p.Copy()));
        }
        m_Fields.Bind(so);
    }
}
