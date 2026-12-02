using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// The Terrain Stack window (Tools > Terrain Stack), in UI Toolkit. The Height tab (this file): a library of heightmaps
/// to click or drag onto the terrain, the stack of stamps in the order they are applied, and the selected stamp's
/// settings. The window is a view of the scene: stamps are GameObjects under the TerrainStack, so anything done here
/// can also be done in the Hierarchy and Inspector, and the two stay in step. The Texture tab is TerrainStackTextureTab.
/// Layout in TerrainStackWindow.uxml, styles in TerrainStackWindow.uss.
/// </summary>
public class TerrainStackWindow : EditorWindow
{
    private const string Folder = "Assets/TerrainStack/Editor/";
    private const string DragKey = "TerrainStack.Heightmap";
    private const int RowHeight = 40;
    private static readonly string[] Resolutions = { "513", "1025", "2049", "4097" };

    private static Texture2D s_DragTexture;

    private TerrainStack m_Stack;
    private HeightStamp m_Selected;
    private readonly List<HeightStamp> m_Stamps = new List<HeightStamp>();
    private readonly List<HeightStamp> m_Scratch = new List<HeightStamp>();
    private int m_ListSignature;
    private bool m_Syncing;
    private string m_Filter = "";

    private Label m_TerrainLabel, m_LibraryCount, m_StackEmpty, m_StampTitle, m_Status;
    private FloatField m_GroundField, m_SizeField, m_HeightField;
    private VisualElement m_TerrainLine, m_SetupCard, m_LibraryCard, m_StackCard, m_StampCard, m_LibraryGrid, m_StampFields, m_RangeRow;
    private ListView m_List;
    private LibraryTileSizer m_TileSizer;
    private Toggle m_AutoToggle;
    private readonly List<Button> m_FalloffButtons = new List<Button>();

    [SerializeField] private int m_Tab; // 0 height, 1 texture, 2 objects, 3 paths
    private VisualElement m_HeightTab, m_TextureTabRoot, m_ObjectsTabRoot, m_PathsTabRoot;
    private Button m_TabHeight, m_TabTexture, m_TabObjects, m_TabPaths;
    private TerrainStackScatterTab m_Scatter;
    private TerrainStackDetailTab m_Details;
    private TerrainStackPathTab m_Path;
    private TerrainStackTextureTab m_Texture;

    [MenuItem("Tools/Terrain Stack")]
    public static void Open()
    {
        var w = GetWindow<TerrainStackWindow>("Terrain Stack");
        w.minSize = new Vector2(340f, 480f);
    }

    private void OnEnable()
    {
        Selection.selectionChanged += OnSelectionChanged;
        SceneView.duringSceneGui += OnSceneGui;
        TerrainStackCompositor.Rebuilt += OnRebuilt;
        EditorApplication.projectChanged += BuildLibrary;
    }

    private void OnDisable()
    {
        Selection.selectionChanged -= OnSelectionChanged;
        SceneView.duringSceneGui -= OnSceneGui;
        TerrainStackCompositor.Rebuilt -= OnRebuilt;
        EditorApplication.projectChanged -= BuildLibrary;
    }

    public void CreateGUI()
    {
        var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(Folder + "TerrainStackWindow.uxml");
        tree.CloneTree(rootVisualElement);
        VisualElement root = rootVisualElement;

        m_TabHeight = root.Q<Button>("tabHeight");
        m_TabTexture = root.Q<Button>("tabTexture");
        m_TabHeight.clicked += () => SetTab(0);
        m_TabTexture.clicked += () => SetTab(1);
        m_TabObjects = root.Q<Button>("tabObjects");
        m_TabObjects.tooltip = "Trees and props scattered over the terrain, and grass";
        m_TabObjects.clicked += () => SetTab(2);
        m_HeightTab = root.Q("heightTab");
        m_TextureTabRoot = root.Q("textureTab");
        m_Texture = new TerrainStackTextureTab(m_TextureTabRoot, () => m_Stack, Refresh);
        m_ObjectsTabRoot = root.Q("objectsTab");
        m_Scatter = new TerrainStackScatterTab(m_ObjectsTabRoot, () => m_Stack, Refresh);
        m_Details = new TerrainStackDetailTab(m_ObjectsTabRoot, () => m_Stack, Refresh);
        m_TabPaths = root.Q<Button>("tabPaths");
        m_TabPaths.clicked += () => SetTab(3);
        m_PathsTabRoot = root.Q("pathsTab");
        m_Path = new TerrainStackPathTab(m_PathsTabRoot, () => m_Stack, Refresh);

        m_TerrainLine = root.Q("terrainLine");
        m_TerrainLabel = root.Q<Label>("terrainLabel");
        m_GroundField = root.Q<FloatField>("groundField");
        m_GroundField.RegisterValueChangedCallback(e =>
        {
            if (m_Stack == null) return;
            Undo.RecordObject(m_Stack, "Ground Level");
            m_Stack.groundLevel = e.newValue;
            EditorUtility.SetDirty(m_Stack);
        });

        // ---- setup
        m_SetupCard = root.Q("setupCard");
        var size = root.Q<FloatField>("setupSize");
        var height = root.Q<FloatField>("setupHeight");
        var depth = root.Q<FloatField>("setupDepth");
        var resolution = root.Q<DropdownField>("setupResolution");
        resolution.choices = Resolutions.ToList();
        resolution.index = 1;
        var sun = root.Q<Toggle>("setupSun");
        root.Q<Button>("createButton").clicked += () =>
            CreateTerrain(Mathf.Max(size.value, 16f), Mathf.Max(height.value, 1f), Mathf.Clamp(depth.value, 0f, height.value), int.Parse(resolution.value), sun.value);

        // ---- library
        m_LibraryCard = root.Q("libraryCard");
        m_LibraryCount = root.Q<Label>("libraryCount");
        m_LibraryGrid = root.Q("libraryGrid");
        var search = root.Q<TextField>("librarySearch");
        search.textEdition.placeholder = "Search heightmaps";
        search.RegisterValueChangedCallback(e => { m_Filter = e.newValue ?? ""; BuildLibrary(); });
        // Thumbnail size slider at the right of the hint; 190 keeps three columns at the window's usual width.
        m_TileSizer = new LibraryTileSizer(root.Q<ScrollView>("libraryScroll"), m_LibraryGrid, "TerrainStack.HeightmapTileSize", 190f, 250f);
        var libraryHint = root.Q<Label>("libraryHint");
        libraryHint.parent.Insert(libraryHint.parent.IndexOf(libraryHint), m_TileSizer.Foot(libraryHint));

        // ---- stack
        m_StackCard = root.Q("stackCard");
        m_StackEmpty = root.Q<Label>("stackEmpty");
        m_List = root.Q<ListView>("stackList");
        m_List.fixedItemHeight = RowHeight;
        m_List.selectionType = SelectionType.Single;
        m_List.reorderable = true;
        m_List.reorderMode = ListViewReorderMode.Animated;
        m_List.itemsSource = m_Stamps;
        m_List.makeItem = () => MakeStampRow(Refresh);
        m_List.bindItem = BindRow;
        m_List.selectionChanged += picked =>
        {
            if (m_Syncing) return;
            if (picked.FirstOrDefault() is HeightStamp stamp && stamp != null) Selection.activeGameObject = stamp.gameObject;
        };
        m_List.itemIndexChanged += (_, __) => ApplyOrder();
        root.Q<Button>("newSculptButton").clicked += () =>
        {
            if (!Ready) return;
            SculptStamp layer = TerrainStackSculpt.AddLayer(m_Stack, "Sculpt");
            TerrainStackSculpt.SetTarget(m_Stack, layer);
            Selection.activeGameObject = layer.gameObject;
            Refresh();
        };

        root.Q<Button>("newNoiseButton").clicked += () =>
        {
            if (!Ready) return;
            // Rolling ground over a patch the size a heightmap would get, added to what is there, fading out round the edge.
            (float size, float _) = StampSize(true);
            var noise = new NoiseSettings { type = NoiseSettings.Type.FBM, size = Mathf.Max(5f, Mathf.Round(size * 0.15f)), seed = UnityEngine.Random.Range(1, 10000) };
            NoiseStamp stamp = TerrainStackSetup.AddNoiseStamp(m_Stack, noise, TerrainStackSetup.DefaultStampPosition(m_Stack),
                new Vector2(size, size), Mathf.Max(2f, Mathf.Round(size * 0.05f)));
            stamp.falloff = HeightStamp.FalloffShape.Radial;
            stamp.falloffRange = 0.3f;
            NoiseOverlay.Enabled = true;
            Selection.activeGameObject = stamp.gameObject;
            Refresh();
        };

        // ---- selected stamp
        m_StampCard = root.Q("stampCard");
        m_StampTitle = root.Q<Label>("stampTitle");
        m_StampFields = root.Q("stampFields");

        // ---- footer
        m_Status = root.Q<Label>("statusLabel");
        m_AutoToggle = root.Q<Toggle>("autoToggle");
        m_AutoToggle.RegisterValueChangedCallback(e =>
        {
            if (m_Stack == null) return;
            Undo.RecordObject(m_Stack, "Auto Update");
            m_Stack.autoUpdate = e.newValue;
            EditorUtility.SetDirty(m_Stack);
        });
        root.Q<Button>("rebuildButton").clicked += () => TerrainStackCompositor.Rebuild(m_Stack);

        BuildLibrary();
        Refresh();
        // The scene can change behind the window's back (Hierarchy, Inspector, Undo, the command line), so it looks again often.
        root.schedule.Execute(Refresh).Every(150);
    }

    // ------------------------------------------------------------------ state

    private bool Ready => m_Stack != null && m_Stack.terrains.Any(t => t != null && t.terrainData != null);

    private void Refresh()
    {
        if (m_List == null) return;
        if (m_Stack == null) m_Stack = TerrainStackSetup.FindStack();
        bool ready = Ready;

        Show(m_SetupCard, !ready);
        Show(m_TerrainLine, ready);
        Show(m_HeightTab, ready && m_Tab == 0);
        Show(m_TextureTabRoot, ready && m_Tab == 1);
        Show(m_ObjectsTabRoot, ready && m_Tab == 2);
        Show(m_PathsTabRoot, ready && m_Tab == 3);
        m_TabHeight.EnableInClassList("ts-tab--on", m_Tab == 0);
        m_TabTexture.EnableInClassList("ts-tab--on", m_Tab == 1);
        m_TabObjects.EnableInClassList("ts-tab--on", m_Tab == 2);
        m_TabPaths.EnableInClassList("ts-tab--on", m_Tab == 3);

        if (!ready)
        {
            Show(m_StampCard, false);
            m_Status.text = "No terrain stack in this scene";
            return;
        }

        Terrain terrain = m_Stack.terrains.First(t => t != null && t.terrainData != null);
        m_TerrainLabel.text = terrain.name + " · " + terrain.terrainData.size.x.ToString("0") + " m · " + terrain.terrainData.heightmapResolution + " px";
        if (!HasFocus(m_GroundField)) m_GroundField.SetValueWithoutNotify(m_Stack.groundLevel);
        m_AutoToggle.SetValueWithoutNotify(m_Stack.autoUpdate);

        // ---- the list, rebuilt only when something a row shows has changed
        m_Stack.GetAll(true, m_Scratch);
        var hash = new HashCode();
        foreach (HeightStamp s in m_Scratch)
        {
            hash.Add(s.GetInstanceID());
            hash.Add(s.name);
            hash.Add((int)s.mode);
            hash.Add(s.isActiveAndEnabled);
            hash.Add(s.heightmap != null ? s.heightmap.GetInstanceID() : 0);
            hash.Add(s is NoiseStamp n && !n.shapeTerrain);
        }
        hash.Add(m_Stack.sculptTarget != null ? m_Stack.sculptTarget.GetInstanceID() : 0);
        int signature = hash.ToHashCode();
        if (signature != m_ListSignature || m_Stamps.Count != m_Scratch.Count)
        {
            m_ListSignature = signature;
            m_Stamps.Clear();
            m_Stamps.AddRange(m_Scratch);
            m_List.style.height = m_Stamps.Count * RowHeight + 2;
            m_List.Rebuild();
            Show(m_StackEmpty, m_Stamps.Count == 0);
            Show(m_List, m_Stamps.Count > 0);
        }

        // ---- selection
        GameObject active = Selection.activeGameObject;
        HeightStamp selected = active != null ? active.GetComponent<HeightStamp>() : null;
        if (selected != null && TerrainStack.Owner(selected) != m_Stack) selected = null;
        if (selected != m_Selected || (selected != null && m_StampFields.childCount == 0))
        {
            m_Selected = selected;
            BuildStampCard();
        }
        m_Syncing = true;
        int index = m_Selected != null ? m_Stamps.IndexOf(m_Selected) : -1;
        if (m_List.selectedIndex != index)
        {
            if (index >= 0) m_List.SetSelectionWithoutNotify(new[] { index });
            else m_List.ClearSelection();
        }
        m_Syncing = false;
        RefreshStampCard();

        int live = m_Stamps.Count(s => s != null && s.isActiveAndEnabled);
        m_Status.text = live + (live == 1 ? " stamp" : " stamps") + " · " + TerrainStackCompositor.LastMilliseconds.ToString("0.0") + " ms";
        if (m_Tab == 1) m_Status.text = m_Texture.Refresh(m_Stack);
        if (m_Tab == 2) m_Status.text = m_Scatter.Refresh(m_Stack) + " · " + m_Details.Refresh(m_Stack);
        if (m_Tab == 3) m_Status.text = m_Path.Refresh(m_Stack);
    }

    private void SetTab(int tab)
    {
        m_Tab = tab;
        Refresh();
    }

    /// <summary>Selecting a stamp in the Hierarchy or Scene view brings up the tab it belongs to.</summary>
    private void OnSelectionChanged()
    {
        GameObject active = Selection.activeGameObject;
        if (active != null)
        {
            if (active.GetComponent<TextureStamp>() != null || active.GetComponent<TextureGroup>() != null) m_Tab = 1;
            else if (active.GetComponent<PathStamp>() != null) m_Tab = 3;
            else if (active.GetComponent<TreeScatter>() != null) m_Tab = 2;
            else if (active.GetComponent<HeightStamp>() != null) m_Tab = 0;
        }
        Refresh();
    }

    private void OnRebuilt(TerrainStack stack)
    {
        if (stack == m_Stack) Refresh();
    }

    internal static void Show(VisualElement element, bool visible) => element.EnableInClassList("ts-hidden", !visible);

    internal static bool HasFocus(VisualElement field)
    {
        Focusable focused = field.focusController?.focusedElement;
        return focused is VisualElement element && (element == field || field.Contains(element));
    }

    // ------------------------------------------------------------------ setup

    private void CreateTerrain(float size, float height, float depth, int resolution, bool sun)
    {
        m_Stack = TerrainStackSetup.CreateTerrainAndStack(size, height, depth, resolution);
        if (sun && FindFirstObjectByType<Light>() == null)
        {
            var light = new GameObject("Sun");
            Undo.RegisterCreatedObjectUndo(light, "Create Terrain Stack");
            light.AddComponent<Light>().type = LightType.Directional;
            light.transform.rotation = Quaternion.Euler(45f, 35f, 0f);
        }
        SceneView view = SceneView.lastActiveSceneView;
        if (view != null) view.Frame(new Bounds(Vector3.zero, new Vector3(size, size * 0.3f, size)), false);
        Refresh();
    }

    // ------------------------------------------------------------------ library

    private void BuildLibrary()
    {
        if (m_LibraryGrid == null) return;
        m_Texture?.BuildLibrary();
        m_Scatter?.BuildLibrary();
        m_Details?.BuildLibrary();
        m_Path?.BuildLibrary();
        m_LibraryGrid.Clear();
        List<Texture2D> library = TerrainStackSetup.Library();
        m_LibraryCount.text = library.Count + " in library";

        if ("flat pad".Contains(m_Filter.ToLowerInvariant()))
            m_LibraryGrid.Add(MakeTile(null, "Flat pad", "A level plateau with no heightmap: flattens a building pad."));
        foreach (Texture2D tex in library)
        {
            string label = TerrainStackSetup.NiceName(tex.name);
            if (m_Filter.Length > 0 && label.IndexOf(m_Filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
            m_LibraryGrid.Add(MakeTile(tex, label, label + "\n" + tex.width + " × " + tex.height + " · " + tex.format));
        }
        m_TileSizer?.Layout();
    }

    private VisualElement MakeTile(Texture2D heightmap, string label, string tooltip)
    {
        var tile = new VisualElement { tooltip = tooltip };
        tile.AddToClassList("ts-tile");
        var image = new Image { image = StampThumbnails.Get(heightmap), scaleMode = ScaleMode.ScaleAndCrop };
        image.AddToClassList("ts-tile__image");
        var name = new Label(label);
        name.AddToClassList("ts-tile__name");
        tile.Add(image);
        tile.Add(name);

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
            s_DragTexture = heightmap;
            DragAndDrop.PrepareStartDrag();
            DragAndDrop.SetGenericData(DragKey, label);
            DragAndDrop.StartDrag(label);
        });
        tile.RegisterCallback<PointerLeaveEvent>(_ => pressed = false);
        tile.RegisterCallback<PointerUpEvent>(e =>
        {
            if (!pressed || e.button != 0) return;
            pressed = false;
            AddStamp(heightmap, TerrainStackSetup.DefaultStampPosition(m_Stack));
        });
        return tile;
    }

    private void AddStamp(Texture2D heightmap, Vector3 position)
    {
        if (!Ready) return;
        // A flat pad starts small and low; a heightmap starts at a size that reads as a landform.
        (float size, float height) = StampSize(heightmap != null);
        HeightStamp stamp = heightmap != null
            ? TerrainStackSetup.AddStamp(m_Stack, heightmap, position, size, height)
            : TerrainStackSetup.AddStamp(m_Stack, null, position, size, height, HeightStamp.BlendMode.Override);
        if (heightmap == null) stamp.falloff = HeightStamp.FalloffShape.Box;
        Selection.activeGameObject = stamp.gameObject;
        Refresh();
    }

    /// <summary>Footprint across and height, in metres, of a height stamp dropped on the terrain.</summary>
    private (float size, float height) StampSize(bool heightmap)
    {
        Terrain terrain = m_Stack.terrains.First(t => t != null && t.terrainData != null);
        float size = Mathf.Round(terrain.terrainData.size.x * 0.3f);
        return heightmap ? (size, Mathf.Round(size * 0.4f)) : (Mathf.Round(size * 0.2f), 5f);
    }

    // While something from the library is dragged over the Scene view: where it would land, drawn at the cursor.
    private SceneView m_DragView;
    private Vector2 m_DragMouse;
    private readonly List<Vector3> m_Outline = new List<Vector3>();

    private void OnSceneGui(SceneView view)
    {
        Event e = Event.current;
        if (e.type == EventType.DragExited)
        {
            if (m_DragView == view) m_DragView = null;
            view.Repaint();
            return;
        }
        bool heightmap = DragAndDrop.GetGenericData(DragKey) != null, layer = DragAndDrop.GetGenericData(TerrainStackTextureTab.DragKey) != null;
        bool preset = DragAndDrop.GetGenericData(TerrainStackTextureTab.PresetDragKey) != null;
        bool scatter = DragAndDrop.GetGenericData(TerrainStackScatterTab.DragKey) != null;
        bool ours = (heightmap || layer || preset || scatter) && Ready;
        if (e.type == EventType.Repaint)
        {
            if (m_DragView == view && ours) DrawDropPreview(heightmap, preset, scatter);
            return;
        }
        if (e.type != EventType.DragUpdated && e.type != EventType.DragPerform) return;
        if (!ours) { m_DragView = null; return; }

        DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
        m_DragView = e.type == EventType.DragUpdated ? view : null;
        m_DragMouse = e.mousePosition;
        view.Repaint();
        if (e.type == EventType.DragPerform)
        {
            DragAndDrop.AcceptDrag();
            Vector3 at = TerrainStackSetup.ScenePoint(m_Stack, e.mousePosition);
            if (heightmap) AddStamp(s_DragTexture, at);
            else if (preset) m_Texture?.AddPreset(TerrainStackTextureTab.DragPreset, at);
            else if (scatter) m_Scatter?.AddScatter(TerrainStackScatterTab.DragPrefab, at, TextureStamp.Area.Radial);
            else m_Texture?.AddStamp(TerrainStackTextureTab.DragLayer, at, TextureStamp.Area.Radial);
            s_DragTexture = null;
            TerrainStackTextureTab.DragLayer = null;
            TerrainStackTextureTab.DragPreset = null;
            TerrainStackScatterTab.DragPrefab = null;
        }
        e.Use();
    }

    private static GUIStyle s_PreviewLabel;

    /// <summary>
    /// The area the dragged item would cover if dropped here, with the same size, shape and falloff it gets on the drop:
    /// the edge, where the fade starts, the centre, and a label. Draped over the terrain.
    /// </summary>
    private void DrawDropPreview(bool heightmap, bool preset, bool scatter)
    {
        Vector3 at = TerrainStackSetup.ScenePoint(m_Stack, m_DragMouse);
        Vector3 centre = AreaOutline.Drape(at, m_Stack.groundLevel);
        string label;
        Color colour;
        float reach = 0f; // metres from the centre to the edge, for the label

        if (heightmap)
        {
            bool pad = s_DragTexture == null;
            (float size, float height) = StampSize(!pad);
            colour = pad ? new Color(0.85f, 0.85f, 0.85f) : new Color(0.4f, 0.75f, 1f);
            Matrix4x4 footprint = Matrix4x4.TRS(at, Quaternion.identity, new Vector3(size, 1f, size));
            DrawOutline(footprint, false, 0f, colour);                       // a height stamp's footprint is square
            DrawOutline(footprint, !pad, 0.35f, colour * new Color(1f, 1f, 1f, 0.5f)); // full height inside, fades out beyond
            Handles.color = colour;
            Handles.DrawDottedLine(centre, centre + Vector3.up * height, 4f);
            reach = size * 0.5f;
            label = (pad ? "Flat pad" : TerrainStackSetup.NiceName(s_DragTexture.name)) + "\n" + size + " × " + size + " m, " + height + " m high";
        }
        else if (preset)
        {
            colour = new Color(0.45f, 0.85f, 1f);
            GameObject prefab = TerrainStackTextureTab.DragPreset;
            TextureGroup group = prefab != null ? prefab.GetComponent<TextureGroup>() : null;
            if (group != null && group.overrideArea && group.area != TextureStamp.Area.Everywhere)
            {
                Transform t = prefab.transform;
                Matrix4x4 footprint = Matrix4x4.TRS(at, Quaternion.Euler(0f, t.eulerAngles.y, 0f),
                    new Vector3(Mathf.Max(Mathf.Abs(t.localScale.x), 0.001f), 1f, Mathf.Max(Mathf.Abs(t.localScale.z), 0.001f)));
                bool radial = group.area == TextureStamp.Area.Radial;
                DrawOutline(footprint, radial, 0f, colour);
                DrawOutline(footprint, radial, group.falloffRange, colour * new Color(1f, 1f, 1f, 0.5f));
                reach = Mathf.Min(Mathf.Abs(t.localScale.x), Mathf.Abs(t.localScale.z)) * 0.5f;
                label = (prefab != null ? prefab.name : "Preset") + "\n" + (radial ? "Round" : "Box") + " area, " +
                        Mathf.Round(Mathf.Abs(t.localScale.x)) + " × " + Mathf.Round(Mathf.Abs(t.localScale.z)) + " m";
            }
            else
            {
                Handles.color = colour;
                foreach (Terrain terrain in m_Stack.terrains)
                {
                    AreaOutline.TerrainEdge(terrain, m_Outline);
                    if (m_Outline.Count > 1) Handles.DrawAAPolyLine(4f, m_Outline.ToArray());
                }
                label = (prefab != null ? prefab.name : "Preset") + "\nWhole terrain";
            }
        }
        else
        {
            float size = TerrainStackTextureTab.PatchSize(m_Stack);
            colour = scatter ? new Color(0.45f, 0.9f, 0.45f) : new Color(0.95f, 0.8f, 0.3f);
            Matrix4x4 footprint = Matrix4x4.TRS(at, Quaternion.identity, new Vector3(size, 1f, size));
            DrawOutline(footprint, true, 0f, colour);
            DrawOutline(footprint, true, 0.35f, colour * new Color(1f, 1f, 1f, 0.5f));
            reach = size * 0.5f;
            string name = scatter
                ? (TerrainStackScatterTab.DragPrefab != null ? TerrainStackSetup.PrefabName(TerrainStackScatterTab.DragPrefab) : "Trees")
                : (TerrainStackTextureTab.DragLayer != null ? TerrainStackSetup.LayerName(TerrainStackTextureTab.DragLayer) : "Texture");
            label = name + "\n" + size + " m across, " + (scatter ? "thinning out" : "fading") + " over the outer " + Mathf.RoundToInt(size * 0.35f * 0.5f) + " m";
        }

        Handles.color = colour;
        Handles.DrawSolidDisc(centre, Vector3.up, Mathf.Max(0.5f, HandleUtility.GetHandleSize(centre) * 0.05f));
        if (s_PreviewLabel == null)
        {
            var background = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            background.SetPixel(0, 0, new Color(0.1f, 0.1f, 0.1f, 0.85f));
            background.Apply();
            s_PreviewLabel = new GUIStyle(EditorStyles.label)
            {
                fontSize = 11, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(6, 6, 3, 3),
                normal = { background = background, textColor = new Color(0.92f, 0.92f, 0.92f) },
            };
        }
        // On the near edge of the area, so it does not hide the middle.
        Vector3 toCamera = Camera.current != null ? Camera.current.transform.position - at : Vector3.back;
        toCamera.y = 0f;
        Vector3 labelAt = toCamera.sqrMagnitude > 0.01f && reach > 0f ? AreaOutline.Drape(at + toCamera.normalized * reach, m_Stack.groundLevel) : centre;
        Handles.Label(labelAt, label, s_PreviewLabel);
    }

    private void DrawOutline(Matrix4x4 footprint, bool radial, float inset, Color colour)
    {
        AreaOutline.Points(footprint, radial, inset, m_Outline, m_Stack.groundLevel);
        if (m_Outline.Count < 2) return;
        Handles.color = colour;
        Handles.DrawAAPolyLine(inset > 0f ? 2f : 4f, m_Outline.ToArray());
    }

    // ------------------------------------------------------------------ stack list

    /// <summary>A row for a stamp of either kind: on/off dot, thumbnail, name, chip, delete. The stamp is the row's userData.</summary>
    internal static VisualElement MakeStampRow(Action refresh)
    {
        var row = new VisualElement();
        row.AddToClassList("ts-row");

        var eye = new Button { tooltip = "Switch this stamp on or off" };
        eye.AddToClassList("ts-row__eye");
        var dot = new VisualElement();
        dot.AddToClassList("ts-row__dot");
        eye.Add(dot);
        eye.clicked += () =>
        {
            if (!(row.userData is TerrainStamp stamp) || stamp == null) return;
            Undo.RecordObject(stamp.gameObject, "Toggle Stamp");
            stamp.gameObject.SetActive(!stamp.gameObject.activeSelf);
            refresh();
        };

        var thumb = new Image { name = "thumb", scaleMode = ScaleMode.ScaleAndCrop };
        thumb.AddToClassList("ts-row__thumb");
        var name = new Label { name = "name" };
        name.AddToClassList("ts-row__name");
        var chip = new Label { name = "chip" };
        chip.AddToClassList("ts-chip");

        var delete = new Button { text = "×", tooltip = "Delete this stamp (a group goes with everything in it)" };
        delete.AddToClassList("ts-row__delete");
        delete.clicked += () =>
        {
            if (!(row.userData is TerrainStamp stamp) || stamp == null) return;
            Undo.DestroyObjectImmediate(stamp.gameObject);
            refresh();
        };

        row.Add(eye);
        row.Add(thumb);
        row.Add(name);
        row.Add(chip);
        row.Add(delete);
        return row;
    }

    private void BindRow(VisualElement row, int index)
    {
        HeightStamp stamp = index < m_Stamps.Count ? m_Stamps[index] : null;
        row.userData = stamp;
        if (stamp == null) return;
        bool looking = stamp is NoiseStamp ns && !ns.shapeTerrain; // only shown as its overlay, not applied
        row.EnableInClassList("ts-row--off", !stamp.isActiveAndEnabled || looking);
        row.Q<Image>("thumb").image = StampThumbnails.Get(stamp.heightmap);
        row.Q<Label>("name").text = stamp.name;
        var chip = row.Q<Label>("chip");
        bool sculpt = stamp is SculptStamp;
        // A sculpt layer always adds; the dot marks the one brush strokes go into.
        chip.text = sculpt ? (TerrainStackSculpt.Target(m_Stack) == stamp ? "Sculpt ●" : "Sculpt") : stamp.mode.ToString();
        chip.tooltip = sculpt ? "Hand sculpting kept as a layer. ● = brush strokes on the terrain go into this one." : null;
        if (looking)
        {
            chip.text = "Preview";
            chip.tooltip = "Shape terrain is off: this noise stamp only shows its overlay and leaves the terrain alone.";
        }
        foreach (HeightStamp.BlendMode mode in Enum.GetValues(typeof(HeightStamp.BlendMode)))
            chip.EnableInClassList("ts-chip--" + mode.ToString().ToLowerInvariant(), !sculpt && mode == stamp.mode);
        chip.EnableInClassList("ts-chip--sculpt", sculpt);
    }

    /// <summary>After a drag in the list: make the Hierarchy order match it.</summary>
    private void ApplyOrder()
    {
        if (m_Stack == null) return;
        TerrainStackSetup.ApplyOrder(m_Stack, m_Stamps);
        m_ListSignature = 0;
        Refresh();
    }

    // ------------------------------------------------------------------ selected stamp

    private void BuildStampCard()
    {
        m_StampFields.Unbind();
        m_StampFields.Clear();
        m_FalloffButtons.Clear();
        m_SizeField = m_HeightField = null;
        m_RangeRow = null;
        m_LimitRows = null;
        m_RoomRow = m_SpacingRows = null;
        m_SpacingHint = null;
        m_SculptInfo = null;
        m_SculptInfoRevision = -1;
        Show(m_StampCard, m_Selected != null);
        if (m_Selected == null) return;

        var so = new SerializedObject(m_Selected);
        var sculpt = m_Selected as SculptStamp;
        if (sculpt != null)
        {
            m_StampFields.Add(new HelpBox("Hand sculpting, kept as a layer. Sculpt the terrain with Unity's brushes and each stroke " +
                "is added here; move, scale, turn or weaken the layer like any stamp.", HelpBoxMessageType.None));
            var buttons = new VisualElement();
            buttons.AddToClassList("ts-pair");
            var into = new Button(() => { TerrainStackSculpt.SculptInto(sculpt); Refresh(); })
                { text = "Sculpt into this", tooltip = "Make this the layer brush strokes go into and select the terrain, so its sculpt brushes are at hand." };
            var clear = new Button(() =>
            {
                if (EditorUtility.DisplayDialog("Clear sculpt layer", "Remove all the sculpting in '" + sculpt.name + "'? This cannot be undone.", "Clear", "Cancel"))
                    TerrainStackSculpt.Clear(sculpt);
            }) { text = "Clear", tooltip = "Remove all the sculpting in this layer (the layer stays)." };
            buttons.Add(into);
            buttons.Add(clear);
            m_StampFields.Add(buttons);
            m_SculptInfo = new Label();
            m_SculptInfo.AddToClassList("ts-hint");
            m_StampFields.Add(m_SculptInfo);
        }
        else
        {
            // A noise stamp's heightmap is its noise.
            if (m_Selected is NoiseStamp noiseStamp) m_StampFields.Add(new NoiseStampView(noiseStamp, so));
            else m_StampFields.Add(new PropertyField(so.FindProperty("heightmap"), "Heightmap"));
            m_StampFields.Add(new PropertyField(so.FindProperty("mode"), "Blend"));
        }
        m_StampFields.Add(new PropertyField(so.FindProperty("opacity"), "Opacity"));

        VisualElement falloffRow = FieldRow("Falloff");
        var segments = new VisualElement();
        segments.AddToClassList("ts-seg");
        foreach (HeightStamp.FalloffShape shape in Enum.GetValues(typeof(HeightStamp.FalloffShape)))
        {
            HeightStamp.FalloffShape captured = shape;
            var button = new Button { text = shape.ToString() };
            button.AddToClassList("ts-seg__button");
            button.clicked += () =>
            {
                if (m_Selected == null) return;
                Undo.RecordObject(m_Selected, "Falloff");
                m_Selected.falloff = captured;
                EditorUtility.SetDirty(m_Selected);
                RefreshStampCard();
            };
            m_FalloffButtons.Add(button);
            segments.Add(button);
        }
        falloffRow.Add(segments);
        m_StampFields.Add(falloffRow);

        m_RangeRow = new PropertyField(so.FindProperty("falloffRange"), "Range");
        m_StampFields.Add(m_RangeRow);

        m_StampFields.Add(new PropertyField(so.FindProperty("limitChange"), "Limit change"));
        m_LimitRows = new VisualElement();
        VisualElement capRow = FieldRow("Lower · Raise (m)");
        var caps = new VisualElement();
        caps.AddToClassList("ts-pair");
        var lower = new FloatField { bindingPath = "maxLower", tooltip = "The most it may lower the ground, in metres." };
        var raise = new FloatField { bindingPath = "maxRaise", tooltip = "The most it may raise the ground, in metres." };
        caps.Add(lower);
        caps.Add(raise);
        capRow.Add(caps);
        m_LimitRows.Add(capRow);
        m_LimitRows.Add(new PropertyField(so.FindProperty("limitSoftness"), "Softness (m)"));
        if (sculpt == null) m_LimitRows.Add(new PropertyField(so.FindProperty("limitFromGround"), "From ground level"));
        m_StampFields.Add(m_LimitRows);

        VisualElement sizeRow = FieldRow(sculpt != null ? "Size · Strength" : "Size · Height");
        var pair = new VisualElement();
        pair.AddToClassList("ts-pair");
        m_SizeField = new FloatField { tooltip = "Footprint in metres (the stamp's X and Z scale)." };
        m_HeightField = new FloatField
        {
            tooltip = sculpt != null
                ? "Multiplier on the sculpted heights (the layer's Y scale): 1 as sculpted, 2 twice as high, -1 turns hills into pits."
                : "Metres from black to white (the stamp's Y scale).",
        };
        m_SizeField.RegisterValueChangedCallback(e => SetScale(Mathf.Max(e.newValue, 0.01f), null));
        m_HeightField.RegisterValueChangedCallback(e => SetScale(null, e.newValue));
        pair.Add(m_SizeField);
        pair.Add(m_HeightField);
        sizeRow.Add(pair);
        m_StampFields.Add(sizeRow);

        if (sculpt == null)
        {
            m_StampFields.Add(new PropertyField(so.FindProperty("invert"), "Invert"));

            // Spacing: stamps above mark ground with Make room; this one stays clear of it with Keep spacing.
            m_StampFields.Add(new PropertyField(so.FindProperty("makeRoom"), "Make room"));
            m_RoomRow = new PropertyField(so.FindProperty("roomThreshold"), "Room threshold (m)");
            m_StampFields.Add(m_RoomRow);
            m_StampFields.Add(new PropertyField(so.FindProperty("keepSpacing"), "Keep spacing"));
            m_SpacingRows = new VisualElement();
            VisualElement gapRow = FieldRow("Gap · Fade (m)");
            var gaps = new VisualElement();
            gaps.AddToClassList("ts-pair");
            gaps.Add(new FloatField { bindingPath = "spacing", tooltip = "Metres of clear ground left round what the stamps above with Make room made." });
            gaps.Add(new FloatField { bindingPath = "spacingFade", tooltip = "Metres beyond the gap over which this stamp comes back to full strength." });
            gapRow.Add(gaps);
            m_SpacingRows.Add(gapRow);
            m_SpacingHint = new Label();
            m_SpacingHint.AddToClassList("ts-hint");
            m_SpacingHint.AddToClassList("ts-warning");
            m_SpacingRows.Add(m_SpacingHint);
            m_StampFields.Add(m_SpacingRows);
        }
        m_StampFields.Bind(so);
    }

    private VisualElement m_LimitRows, m_RoomRow, m_SpacingRows;
    private Label m_SpacingHint;
    private Label m_SculptInfo;
    private int m_SculptInfoRevision = -1;

    internal static VisualElement FieldRow(string label)
    {
        var row = new VisualElement();
        row.AddToClassList("ts-field-row");
        var text = new Label(label);
        text.AddToClassList("ts-field-row__label");
        row.Add(text);
        return row;
    }

    private void SetScale(float? size, float? height)
    {
        if (m_Selected == null) return;
        Transform t = m_Selected.transform;
        Undo.RecordObject(t, "Resize Height Stamp");
        Vector3 s = t.localScale;
        if (size.HasValue) { s.x = size.Value; s.z = size.Value; }
        if (height.HasValue) s.y = height.Value;
        t.localScale = s;
    }

    private void RefreshStampCard()
    {
        if (m_Selected == null || m_SizeField == null) return;
        m_StampTitle.text = m_Selected.name;
        for (int i = 0; i < m_FalloffButtons.Count; i++)
            m_FalloffButtons[i].EnableInClassList("ts-seg__button--on", i == (int)m_Selected.falloff);
        Show(m_RangeRow, m_Selected.falloff != HeightStamp.FalloffShape.None);
        if (m_LimitRows != null) Show(m_LimitRows, m_Selected.limitChange);
        if (m_RoomRow != null) Show(m_RoomRow, m_Selected.makeRoom);
        if (m_SpacingRows != null)
        {
            Show(m_SpacingRows, m_Selected.keepSpacing);
            // Only stamps above it in the stack (applied before it) with Make room can be kept away from.
            int at = m_Stamps.IndexOf(m_Selected);
            bool any = false;
            for (int i = 0; i < at; i++)
                if (m_Stamps[i] != null && m_Stamps[i].isActiveAndEnabled && m_Stamps[i].makeRoom && !(m_Stamps[i] is SculptStamp)) any = true;
            m_SpacingHint.text = any ? "" : "No stamp above this one has Make room on, so there is nothing to keep away from. Turn it on for the stamp to avoid, and keep that stamp above this one.";
            Show(m_SpacingHint, !any);
        }
        Vector3 s = m_Selected.transform.localScale;
        if (!HasFocus(m_SizeField)) m_SizeField.SetValueWithoutNotify(s.x);
        if (!HasFocus(m_HeightField)) m_HeightField.SetValueWithoutNotify(s.y);
        if (m_Selected is SculptStamp sculpt && m_SculptInfo != null && sculpt.revision != m_SculptInfoRevision)
        {
            m_SculptInfoRevision = sculpt.revision;
            Vector2 range = TerrainStackSculpt.Range(sculpt);
            bool target = TerrainStackSculpt.Target(m_Stack) == sculpt;
            m_SculptInfo.text = (range == Vector2.zero ? "Empty." : "Lowers up to " + (-range.x).ToString("0.##") + " m, raises up to " + range.y.ToString("0.##") + " m (before strength).") +
                (target ? " Brush strokes go into this layer." : "");
        }
    }
}
