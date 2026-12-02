using System.IO;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// Noise Lab (Tools > Noise Lab): a sandbox for noise functions. A square live view on the left, the noise and its
/// settings on the right; drag the view to pan, scroll to zoom, press Play to animate (scroll, evolve, spin).
/// The noises are Noise Lab's own 3D ones (NoiseLab.cginc: a basis run through a fractal, with time as the third axis)
/// or, with Source = Terrain Stack, the stack's NoiseSettings exactly as a NoiseStamp gets them (TerrainStackNoise.cginc).
/// Nothing here changes the Terrain Stack. The settings live on the window, so they survive reloads and undo.
/// Styles in NoiseLabWindow.uss; the view is NoiseLabPreview.shader.
/// </summary>
public class NoiseLabWindow : EditorWindow
{
    public enum Source
    {
        [Tooltip("Noise Lab's own noises: 3D, so they can evolve over time.")] Lab,
        [Tooltip("The Terrain Stack's noise (NoiseSettings), exactly what a NoiseStamp makes. View units are metres. Scrolls, but doesn't evolve.")] TerrainStack,
    }

    public enum Basis
    {
        [Tooltip("A random value per lattice point, smoothly blended: soft and a little blocky.")] Value,
        [Tooltip("Gradient (Perlin) noise: a random slope per lattice point.")] Perlin,
        [Tooltip("Simplex noise: gradients on a triangular grid, fewer straight-line artefacts.")] Simplex,
        [Tooltip("Cellular noise from a scatter of random points.")] Worley,
        [Tooltip("The cells of a scatter of random points: cell values, even-width borders, tiles, distance metrics and smoothing.")] Voronoi,
    }

    public enum WorleyOutput
    {
        [Tooltip("Distance to the nearest point: a round bump per point.")] F1,
        [Tooltip("Distance to the second nearest point: softer, lumpy cells.")] F2,
        [Tooltip("F2 - F1: bright along the cell borders.")] Edges,
        [Tooltip("A flat random value per cell (Voronoi mosaic).")] Cells,
    }

    public enum VoronoiOutput
    {
        [Tooltip("A random value per cell (with Smoothness, blended across the borders).")] Cells,
        [Tooltip("Distance to the nearest point: a bump per point (with Smoothness, the creases between bumps rounded).")] Distance,
        [Tooltip("Distance to the nearest cell border: dark lines of even width, bright cell middles (with Smoothness, rounded domes).")] Borders,
        [Tooltip("Cells with dark grout lines Grout wide: flagstones, cracked mud, scales.")] Tiles,
    }

    public enum VoronoiMetric
    {
        [Tooltip("Straight-line distance: round cells with straight borders.")] Euclidean,
        [Tooltip("x + y + z: diamond-cut cells.")] Manhattan,
        [Tooltip("max(x, y, z): square-cut, blocky cells.")] Chebyshev,
    }

    public enum Fractal
    {
        [Tooltip("One octave, the plain basis.")] None,
        [Tooltip("Fractional Brownian motion: octaves of finer, weaker detail added up.")] FBM,
        [Tooltip("|noise| per octave: puffy, with creases in the dips.")] Billow,
        [Tooltip("(1 - |noise|)^2 per octave: sharp crests.")] Ridged,
        [Tooltip("Ridged multifractal: each octave weighted by the one before, so crests branch off crests.")] RidgedMultifractal,
        [Tooltip("Sum of |noise|: wispy, fire- and smoke-like.")] Turbulence,
    }

    public enum View
    {
        [Tooltip("The value as grey, black 0, white 1.")] Greyscale,
        [Tooltip("A black-purple-orange-yellow ramp.")] Heat,
        [Tooltip("As a height: water, sand, grass, rock, snow, with hill shading.")] Terrain,
        [Tooltip("As a height lit from the side.")] Shaded,
        [Tooltip("Greyscale with contour lines.")] Contours,
        [Tooltip("White above the threshold, black below.")] Threshold,
    }

    public enum Resolution
    {
        [InspectorName("256")] R256 = 256,
        [InspectorName("512")] R512 = 512,
        [InspectorName("1024")] R1024 = 1024,
        [InspectorName("2048")] R2048 = 2048,
    }

    public enum ExportFormat
    {
        [Tooltip("8-bit greyscale PNG, clamped to 0..1.")] PNG,
        [Tooltip("32-bit float EXR, unclamped.")] EXR,
    }

    // ---- Noise
    [SerializeField, Tooltip("Noise Lab's own noises, or the Terrain Stack's.")] Source source = Source.Lab;
    [SerializeField, Tooltip("The noise every octave is made of.")] Basis basis = Basis.Simplex;
    [SerializeField, Tooltip("Which Worley value to show.")] WorleyOutput worley = WorleyOutput.F1;
    [SerializeField, Tooltip("Which Voronoi value to show.")] VoronoiOutput voronoi = VoronoiOutput.Cells;
    [SerializeField, Tooltip("Voronoi: how distance is measured, which shapes the cells.")] VoronoiMetric metric = VoronoiMetric.Euclidean;
    [SerializeField, Range(0f, 1f), Tooltip("Voronoi: blends neighbouring cells, rounds the creases and makes Borders domed. 0 is crisp.")] float smoothness;
    [SerializeField, Range(0f, 0.4f), Tooltip("Voronoi Tiles: width of the grout lines between cells, in cells.")] float grout = 0.06f;
    [SerializeField, Range(0f, 1f), Tooltip("Worley and Voronoi: how far the points wander from a regular grid. 0 is a grid.")] float jitter = 1f;
    [SerializeField, Min(0.001f), Tooltip("Features per view unit.")] float frequency = 1f;
    [SerializeField, Tooltip("A different seed gives a different noise with the same look.")] int seed;
    [SerializeField, Tooltip("The Terrain Stack noise to show. Size is in metres, and so is the view.")] NoiseSettings stackNoise = new NoiseSettings();

    // ---- Fractal
    [SerializeField, Tooltip("How octaves are combined.")] Fractal fractal = Fractal.FBM;
    [SerializeField, Range(1, 10), Tooltip("Layers of detail.")] int octaves = 5;
    [SerializeField, Range(1.2f, 4f), Tooltip("How much finer each octave is than the one before.")] float lacunarity = 2f;
    [SerializeField, Range(0.05f, 0.95f), Tooltip("How much weaker each octave is than the one before.")] float gain = 0.5f;

    // ---- Warp
    [SerializeField, Min(0f), Tooltip("Domain warp: how far (view units) a soft noise pushes each lookup. Swirls and folds.")] float warp;
    [SerializeField, Min(0.01f), Tooltip("Size of the warping noise's features, in view units.")] float warpSize = 2f;

    // ---- Shape
    [SerializeField, Tooltip("Contrast round the middle (0.5). Negative inverts.")] float contrast = 1f;
    [SerializeField, Tooltip("Shifts every value up or down.")] float balance;
    [SerializeField, Tooltip("1 - value.")] bool invert;
    [SerializeField, Range(0.1f, 8f), Tooltip("Power curve: above 1 sinks the lows (sharp peaks), below 1 lifts them (flat tops). Clamps to 0..1.")] float exponent = 1f;
    [SerializeField, Range(0, 32), Tooltip("Steps the value into this many terraces. 0 is off.")] int terraces;
    [SerializeField, Range(0f, 1f), Tooltip("Terraces: 0 hard steps, 1 no steps.")] float terraceSmooth = 0.2f;
    [SerializeField, Tooltip("Clamp the final value to 0..1.")] bool clampOutput;

    // ---- Animation
    [SerializeField, Tooltip("How fast the view slides, in view units per second.")] Vector2 scroll = new Vector2(0.3f, 0f);
    [SerializeField, Tooltip("How fast the noise changes shape (time through the noise's third axis). Lab noises only.")] float evolve = 0.25f;
    [SerializeField, Tooltip("Degrees per second the view turns.")] float spin;

    // ---- View
    [SerializeField, Tooltip("How the value is drawn.")] View view = View.Greyscale;
    [SerializeField, Tooltip("Pixels across the preview.")] Resolution resolution = Resolution.R512;
    [SerializeField, Tooltip("Tint values above 1 red and below 0 blue.")] bool showClipping = true;
    [SerializeField, Range(0f, 1f), Tooltip("Threshold view: the cut.")] float threshold = 0.5f;
    [SerializeField, Range(0f, 1f), Tooltip("Terrain view: values below this are water.")] float waterLevel = 0.4f;
    [SerializeField, Min(0f), Tooltip("Terrain and Shaded views: how steep the relief looks.")] float shadeHeight = 2f;
    [SerializeField, Range(0f, 360f), Tooltip("Terrain and Shaded views: where the light comes from.")] float lightAngle = 135f;
    [SerializeField, Range(1, 50), Tooltip("Contours view: lines between 0 and 1.")] int contours = 10;
    [SerializeField, Tooltip("The point in the middle of the view.")] Vector2 center;
    [SerializeField, Min(0.001f), Tooltip("View units across the view. Scroll the view to zoom.")] float span = 8f;
    [SerializeField, Tooltip("The view's turn, degrees.")] float rotation;

    // ---- Export
    [SerializeField, Tooltip("Pixels across the exported image.")] Resolution exportSize = Resolution.R1024;
    [SerializeField, Tooltip("PNG (8-bit) or EXR (float).")] ExportFormat exportFormat = ExportFormat.PNG;

    // ---- State
    [SerializeField] bool playing;
    [SerializeField] double time;

    const string ShaderName = "Hidden/NoiseLab/Preview";
    static readonly string[] Presets = { "Clouds", "Marble", "Cells", "Cracks", "Mosaic", "Flagstones", "Pebbles", "Ridges", "Terrain", "Terraces", "Fire", "Stack Worley" };

    SerializedObject m_SO;
    Material m_Mat;
    RenderTexture m_RT;
    Image m_Image;
    VisualElement m_ViewArea;
    Label m_Status, m_TimeLabel;
    Button m_PlayButton;
    VisualElement m_LabFields, m_StackFields, m_FractalFields, m_WorleyFields, m_VoronoiFields, m_Jitter, m_Grout, m_TerraceSmooth, m_WarpSize;
    PropertyField m_Threshold, m_Water, m_ShadeHeight, m_Light, m_Contours, m_Evolve;
    double m_LastTick;
    bool m_Visible = true, m_Dragging;
    Vector2 m_LastPointer;
    Source m_LastSource;

    [MenuItem("Tools/Noise Lab")]
    public static void Open()
    {
        var w = GetWindow<NoiseLabWindow>();
        w.titleContent = new GUIContent("Noise Lab");
        w.minSize = new Vector2(640, 420);
    }

    void OnEnable() { m_LastSource = source; m_LastTick = EditorApplication.timeSinceStartup; }

    void OnDisable()
    {
        if (m_RT != null) { m_RT.Release(); DestroyImmediate(m_RT); m_RT = null; }
        if (m_Mat != null) { DestroyImmediate(m_Mat); m_Mat = null; }
    }

    void OnBecameVisible() { m_Visible = true; m_LastTick = EditorApplication.timeSinceStartup; Render(); }
    void OnBecameInvisible() { m_Visible = false; }

    // ------------------------------------------------------------------ UI

    void CreateGUI()
    {
        titleContent = new GUIContent("Noise Lab");
        m_SO = new SerializedObject(this);
        var root = rootVisualElement;
        var uss = LoadStyle();
        if (uss != null) root.styleSheets.Add(uss);
        root.AddToClassList("nl-root");

        // Left: toolbar over the square view.
        var left = new VisualElement();
        left.AddToClassList("nl-left");
        root.Add(left);

        var bar = new VisualElement();
        bar.AddToClassList("nl-bar");
        left.Add(bar);
        m_PlayButton = new Button(TogglePlay);
        m_PlayButton.AddToClassList("nl-play");
        bar.Add(m_PlayButton);
        bar.Add(new Button(() => { Record("Reset time"); time = 0; Render(); }) { text = "Reset time", tooltip = "Back to time 0." });
        bar.Add(new Button(ResetView) { text = "Reset view", tooltip = "Centre the view and fit a few features across it." });
        m_TimeLabel = new Label();
        m_TimeLabel.AddToClassList("nl-time");
        bar.Add(m_TimeLabel);

        m_ViewArea = new VisualElement();
        m_ViewArea.AddToClassList("nl-view-area");
        left.Add(m_ViewArea);
        m_Image = new Image { scaleMode = ScaleMode.StretchToFill };
        m_Image.AddToClassList("nl-view");
        m_ViewArea.Add(m_Image);
        m_ViewArea.RegisterCallback<GeometryChangedEvent>(_ => { FitSquare(); Render(); });
        m_Image.RegisterCallback<PointerDownEvent>(OnPointerDown);
        m_Image.RegisterCallback<PointerMoveEvent>(OnPointerMove);
        m_Image.RegisterCallback<PointerUpEvent>(OnPointerUp);
        m_Image.RegisterCallback<WheelEvent>(OnWheel);
        m_Image.RegisterCallback<PointerLeaveEvent>(_ => UpdateStatus(null));

        m_Status = new Label();
        m_Status.AddToClassList("nl-status");
        left.Add(m_Status);

        // Right: the settings.
        var right = new ScrollView(ScrollViewMode.Vertical);
        right.AddToClassList("nl-controls");
        root.Add(right);

        var presets = Section(right, "Presets", false);
        var presetRow = new VisualElement();
        presetRow.AddToClassList("nl-presets");
        foreach (string p in Presets)
        {
            string name = p;
            presetRow.Add(new Button(() => ApplyPreset(name)) { text = name });
        }
        presets.Add(presetRow);

        var noise = Section(right, "Noise", true);
        noise.Add(Field("source"));
        m_LabFields = new VisualElement();
        noise.Add(m_LabFields);
        m_LabFields.Add(Field("basis"));
        m_WorleyFields = new VisualElement();
        m_WorleyFields.Add(Field("worley"));
        m_LabFields.Add(m_WorleyFields);
        m_VoronoiFields = new VisualElement();
        m_VoronoiFields.Add(Field("voronoi"));
        m_VoronoiFields.Add(Field("metric"));
        m_VoronoiFields.Add(Field("smoothness"));
        m_VoronoiFields.Add(m_Grout = Field("grout"));
        m_LabFields.Add(m_VoronoiFields);
        m_LabFields.Add(m_Jitter = Field("jitter"));
        m_LabFields.Add(Field("frequency"));
        var seedRow = new VisualElement();
        seedRow.AddToClassList("nl-row");
        var seedField = Field("seed");
        seedField.AddToClassList("nl-grow");
        seedRow.Add(seedField);
        seedRow.Add(new Button(RandomSeed) { text = "Random", tooltip = "A new random seed." });
        m_LabFields.Add(seedRow);
        m_StackFields = new VisualElement();
        m_StackFields.Add(Field("stackNoise"));
        noise.Add(m_StackFields);

        var frac = Section(right, "Fractal", true);
        m_FractalFields = frac;
        frac.Add(Field("fractal"));
        var octaveFields = new VisualElement { name = "octave-fields" };
        octaveFields.Add(Field("octaves"));
        octaveFields.Add(Field("lacunarity"));
        octaveFields.Add(Field("gain"));
        frac.Add(octaveFields);

        var warpSec = Section(right, "Warp", true);
        warpSec.Add(Field("warp"));
        m_WarpSize = Field("warpSize");
        warpSec.Add(m_WarpSize);

        var shape = Section(right, "Shape", true);
        shape.Add(Field("contrast"));
        shape.Add(Field("balance"));
        shape.Add(Field("invert"));
        shape.Add(Field("exponent"));
        shape.Add(Field("terraces"));
        m_TerraceSmooth = Field("terraceSmooth");
        shape.Add(m_TerraceSmooth);
        shape.Add(Field("clampOutput"));

        var anim = Section(right, "Animation", true);
        anim.Add(Field("scroll"));
        m_Evolve = Field("evolve");
        anim.Add(m_Evolve);
        anim.Add(Field("spin"));

        var viewSec = Section(right, "View", true);
        viewSec.Add(Field("view"));
        viewSec.Add(Field("resolution"));
        viewSec.Add(Field("showClipping"));
        viewSec.Add(m_Threshold = Field("threshold"));
        viewSec.Add(m_Water = Field("waterLevel"));
        viewSec.Add(m_ShadeHeight = Field("shadeHeight"));
        viewSec.Add(m_Light = Field("lightAngle"));
        viewSec.Add(m_Contours = Field("contours"));
        viewSec.Add(Field("center"));
        viewSec.Add(Field("span"));
        viewSec.Add(Field("rotation"));

        var export = Section(right, "Export", false);
        export.Add(Field("exportSize"));
        export.Add(Field("exportFormat"));
        export.Add(new Button(Export) { text = "Export image…", tooltip = "Save the noise (the raw value, not the view's colours) as an image in the project." });

        root.Bind(m_SO);
        root.TrackSerializedObjectValue(m_SO, _ => OnSettingsChanged());
        root.schedule.Execute(Tick).Every(16);

        UpdateVisibility();
        UpdatePlayButton();
        Render();
    }

    static StyleSheet LoadStyle()
    {
        foreach (string guid in AssetDatabase.FindAssets("NoiseLabWindow t:StyleSheet"))
            return AssetDatabase.LoadAssetAtPath<StyleSheet>(AssetDatabase.GUIDToAssetPath(guid));
        return null;
    }

    static VisualElement Section(VisualElement parent, string title, bool open)
    {
        var f = new Foldout { text = title, value = open };
        f.AddToClassList("nl-section");
        parent.Add(f);
        return f;
    }

    PropertyField Field(string prop) => new PropertyField(m_SO.FindProperty(prop));

    static void Show(VisualElement e, bool on) { if (e != null) e.style.display = on ? DisplayStyle.Flex : DisplayStyle.None; }

    void UpdateVisibility()
    {
        bool lab = source == Source.Lab;
        Show(m_LabFields, lab);
        Show(m_StackFields, !lab);
        Show(m_FractalFields, lab);
        Show(m_WorleyFields, basis == Basis.Worley);
        Show(m_VoronoiFields, basis == Basis.Voronoi);
        Show(m_Grout, voronoi == VoronoiOutput.Tiles);
        Show(m_Jitter, basis == Basis.Worley || basis == Basis.Voronoi);
        Show(m_FractalFields?.Q("octave-fields"), fractal != Fractal.None);
        Show(m_WarpSize, warp > 0f);
        Show(m_TerraceSmooth, terraces > 0);
        Show(m_Evolve, lab);
        Show(m_Threshold, view == View.Threshold);
        Show(m_Water, view == View.Terrain);
        Show(m_ShadeHeight, view == View.Terrain || view == View.Shaded);
        Show(m_Light, view == View.Terrain || view == View.Shaded);
        Show(m_Contours, view == View.Contours);
    }

    void OnSettingsChanged()
    {
        if (source != m_LastSource) { m_LastSource = source; ResetView(); }
        UpdateVisibility();
        Render();
    }

    void FitSquare()
    {
        Rect r = m_ViewArea.contentRect;
        float s = Mathf.Max(16f, Mathf.Floor(Mathf.Min(r.width, r.height)));
        m_Image.style.width = s;
        m_Image.style.height = s;
    }

    // ------------------------------------------------------------------ Rendering

    bool EnsureResources()
    {
        if (m_Mat == null)
        {
            var shader = Shader.Find(ShaderName);
            if (shader == null) return false;
            m_Mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        }
        int res = (int)resolution;
        if (m_RT == null || !m_RT.IsCreated() || m_RT.width != res)
        {
            if (m_RT != null) { m_RT.Release(); DestroyImmediate(m_RT); }
            m_RT = new RenderTexture(res, res, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
            {
                hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
            };
            m_RT.Create();
        }
        return true;
    }

    /// <summary>Everything the shader needs, at the current time. <paramref name="pixels"/> is the target's width.</summary>
    void SetParams(Material m, int pixels, int viewMode)
    {
        float t = (float)time;
        bool lab = source == Source.Lab;
        Vector2 pan = center + scroll * t;
        float angle = (rotation + spin * t) * Mathf.Deg2Rad;

        m.SetVector("_Pan", pan);
        m.SetVector("_Rot", new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)));
        m.SetFloat("_Span", span);
        m.SetFloat("_PixelUV", 1f / pixels);
        m.SetFloat("_Z", lab ? evolve * t : 0f);

        m.SetFloat("_Source", lab ? 0f : 1f);
        m.SetFloat("_Basis", (int)basis);
        m.SetFloat("_WorleyOut", (int)worley);
        m.SetFloat("_VoronoiOut", (int)voronoi);
        m.SetFloat("_Metric", (int)metric);
        m.SetFloat("_Smooth", smoothness);
        m.SetFloat("_Grout", grout);
        m.SetFloat("_Jitter", jitter);
        m.SetFloat("_Fractal", (int)fractal);
        m.SetFloat("_Octaves", octaves);
        m.SetFloat("_Lacunarity", lacunarity);
        m.SetFloat("_Gain", gain);
        m.SetFloat("_Frequency", frequency);
        m.SetVector("_SeedShift", new Vector3(Frac(seed * 0.6180339f) * 997f, Frac(seed * 0.4142136f) * 991f, Frac(seed * 0.7320508f) * 983f));
        m.SetFloat("_Warp", warp);
        m.SetFloat("_WarpSize", warpSize);
        if (!lab) TerrainStackCompositor.SetNoise(m, stackNoise, Matrix4x4.identity);

        m.SetFloat("_Contrast", contrast);
        m.SetFloat("_Balance", balance);
        m.SetFloat("_Invert", invert ? 1f : 0f);
        m.SetFloat("_Exponent", exponent);
        m.SetFloat("_Terraces", terraces);
        m.SetFloat("_TerraceSmooth", terraceSmooth);
        m.SetFloat("_Clamp", clampOutput ? 1f : 0f);

        m.SetFloat("_View", viewMode);
        m.SetFloat("_ShowClip", showClipping ? 1f : 0f);
        m.SetFloat("_Threshold", threshold);
        m.SetFloat("_WaterLevel", waterLevel);
        m.SetFloat("_ShadeHeight", shadeHeight);
        m.SetFloat("_LightAngle", lightAngle);
        m.SetFloat("_Contours", contours);
    }

    static float Frac(float v) => v - Mathf.Floor(v);

    void Render()
    {
        if (m_Image == null || !EnsureResources()) return;
        SetParams(m_Mat, m_RT.width, (int)view);
        // Blit leaves m_RT as the active target; put the old one back, or the editor's next repaint (constant while
        // resizing) draws the window itself into the view.
        var prev = RenderTexture.active;
        Graphics.Blit(null, m_RT, m_Mat);
        RenderTexture.active = prev;
        m_Image.image = m_RT;
        m_Image.MarkDirtyRepaint();
        if (m_TimeLabel != null) m_TimeLabel.text = $"t {time:0.00} s";
        UpdateStatus(null);
    }

    void Tick()
    {
        double now = EditorApplication.timeSinceStartup;
        double dt = now - m_LastTick;
        m_LastTick = now;
        if (m_RT != null && !m_RT.IsCreated() && m_Visible) { Render(); return; } // contents lost (device reset)
        if (!playing || !m_Visible) return;
        time += System.Math.Min(dt, 0.1);
        Render();
    }

    // ------------------------------------------------------------------ Toolbar actions

    void TogglePlay()
    {
        playing = !playing;
        m_LastTick = EditorApplication.timeSinceStartup;
        UpdatePlayButton();
    }

    void UpdatePlayButton()
    {
        if (m_PlayButton == null) return;
        m_PlayButton.text = playing ? "Pause" : "Play";
        m_PlayButton.EnableInClassList("nl-playing", playing);
    }

    void Record(string what) => Undo.RecordObject(this, "Noise Lab: " + what);

    void Changed()
    {
        m_SO?.Update();
        UpdateVisibility();
        Render();
    }

    void ResetView()
    {
        Record("Reset view");
        center = Vector2.zero;
        rotation = 0f;
        span = source == Source.TerrainStack ? Mathf.Max(stackNoise.size, 0.1f) * 6f : 6f / Mathf.Max(frequency, 0.001f);
        Changed();
    }

    void RandomSeed()
    {
        Record("Random seed");
        int s = Random.Range(1, 100000);
        if (source == Source.TerrainStack) stackNoise.seed = s; else seed = s;
        Changed();
    }

    // ------------------------------------------------------------------ Pan and zoom

    Vector2 LocalToUV(Vector2 local)
    {
        Rect r = m_Image.contentRect;
        return new Vector2(local.x / Mathf.Max(r.width, 1f), 1f - local.y / Mathf.Max(r.height, 1f));
    }

    Vector2 Turn(Vector2 v)
    {
        float a = rotation * Mathf.Deg2Rad;
        float c = Mathf.Cos(a), s = Mathf.Sin(a);
        return new Vector2(v.x * c - v.y * s, v.x * s + v.y * c);
    }

    void OnPointerDown(PointerDownEvent e)
    {
        if (e.button != 0) return;
        Record("Pan");
        m_Dragging = true;
        m_LastPointer = e.localPosition;
        m_Image.CapturePointer(e.pointerId);
        e.StopPropagation();
    }

    void OnPointerMove(PointerMoveEvent e)
    {
        Vector2 pos = e.localPosition;
        if (m_Dragging)
        {
            Vector2 d = pos - m_LastPointer;
            m_LastPointer = pos;
            float size = Mathf.Max(m_Image.contentRect.width, 1f);
            center -= Turn(new Vector2(d.x, -d.y) / size * span);
            Changed();
        }
        UpdateStatus(pos);
    }

    void OnPointerUp(PointerUpEvent e)
    {
        if (!m_Dragging) return;
        m_Dragging = false;
        m_Image.ReleasePointer(e.pointerId);
    }

    void OnWheel(WheelEvent e)
    {
        Record("Zoom");
        Vector2 cursor = LocalToUV(e.localMousePosition) - new Vector2(0.5f, 0.5f);
        Vector2 under = center + Turn(cursor * span);
        span = Mathf.Clamp(span * Mathf.Pow(1.15f, Mathf.Sign(e.delta.y)), 0.001f, 100000f);
        center = under - Turn(cursor * span);
        Changed();
        e.StopPropagation();
    }

    void UpdateStatus(Vector2? local)
    {
        if (m_Status == null) return;
        string units = source == Source.TerrainStack ? " m" : "";
        string s = $"{span:0.###}{units} across · centre ({center.x:0.##}, {center.y:0.##})";
        if (local.HasValue)
        {
            Vector2 w = center + Turn((LocalToUV(local.Value) - new Vector2(0.5f, 0.5f)) * span);
            s += $" · cursor ({w.x:0.##}, {w.y:0.##})";
        }
        m_Status.text = s + " · drag to pan, scroll to zoom";
    }

    // ------------------------------------------------------------------ Presets

    void Defaults()
    {
        source = Source.Lab; basis = Basis.Simplex; worley = WorleyOutput.F1; jitter = 1f; frequency = 1f;
        voronoi = VoronoiOutput.Cells; metric = VoronoiMetric.Euclidean; smoothness = 0f; grout = 0.06f;
        fractal = Fractal.FBM; octaves = 5; lacunarity = 2f; gain = 0.5f;
        warp = 0f; warpSize = 2f;
        contrast = 1f; balance = 0f; invert = false; exponent = 1f; terraces = 0; terraceSmooth = 0.2f; clampOutput = false;
        scroll = new Vector2(0.3f, 0f); evolve = 0.25f; spin = 0f;
        view = View.Greyscale; shadeHeight = 2f; center = Vector2.zero; span = 6f; rotation = 0f;
    }

    void ApplyPreset(string name)
    {
        Record("Preset " + name);
        Defaults();
        switch (name)
        {
            case "Clouds":
                basis = Basis.Perlin; octaves = 7; contrast = 1.3f; scroll = new Vector2(0.4f, 0.1f); evolve = 0.15f;
                break;
            case "Marble":
                octaves = 4; warp = 1.6f; warpSize = 1.5f; view = View.Heat; scroll = Vector2.zero; evolve = 0.2f;
                break;
            case "Cells":
                basis = Basis.Worley; fractal = Fractal.None; frequency = 1.5f; scroll = Vector2.zero; evolve = 0.3f;
                break;
            case "Cracks":
                basis = Basis.Worley; worley = WorleyOutput.Edges; fractal = Fractal.None; invert = true; contrast = 1.6f; clampOutput = true;
                frequency = 1.5f; scroll = Vector2.zero; evolve = 0.2f;
                break;
            case "Mosaic":
                basis = Basis.Worley; worley = WorleyOutput.Cells; fractal = Fractal.None; frequency = 2f; view = View.Heat;
                warp = 0.15f; warpSize = 0.4f; scroll = Vector2.zero; evolve = 0.2f;
                break;
            case "Flagstones":
                basis = Basis.Voronoi; voronoi = VoronoiOutput.Tiles; grout = 0.05f; jitter = 0.85f; fractal = Fractal.None;
                frequency = 1.2f; view = View.Shaded; shadeHeight = 1.5f; warp = 0.08f; warpSize = 0.5f; scroll = Vector2.zero; evolve = 0.1f;
                break;
            case "Pebbles":
                basis = Basis.Voronoi; voronoi = VoronoiOutput.Borders; smoothness = 1f; jitter = 0.9f; fractal = Fractal.None;
                frequency = 2.5f; view = View.Shaded; shadeHeight = 1.2f; scroll = Vector2.zero; evolve = 0.15f;
                break;
            case "Ridges":
                fractal = Fractal.RidgedMultifractal; octaves = 7; frequency = 0.6f; view = View.Shaded; shadeHeight = 2.5f;
                scroll = Vector2.zero; evolve = 0.05f;
                break;
            case "Terrain":
                octaves = 7; frequency = 0.5f; warp = 0.6f; warpSize = 2.5f; view = View.Terrain; waterLevel = 0.42f;
                scroll = new Vector2(0.5f, 0f); evolve = 0f;
                break;
            case "Terraces":
                basis = Basis.Perlin; octaves = 4; frequency = 0.6f; terraces = 7; terraceSmooth = 0.3f; view = View.Shaded;
                scroll = Vector2.zero; evolve = 0.1f;
                break;
            case "Fire":
                fractal = Fractal.Turbulence; octaves = 6; frequency = 1.2f; view = View.Heat; contrast = 1.8f; balance = 0.25f; clampOutput = true;
                warp = 0.4f; warpSize = 1f; scroll = new Vector2(0f, -1.2f); evolve = 0.8f;
                break;
            case "Stack Worley":
                // The Terrain Stack's own Worley (mounds), as a NoiseStamp makes it.
                source = Source.TerrainStack;
                stackNoise = new NoiseSettings { type = NoiseSettings.Type.Worley, size = 25f, amplitude = 3f, balance = -0.6f };
                view = View.Terrain; waterLevel = 0.05f; scroll = new Vector2(5f, 0f);
                break;
        }
        if (source == Source.TerrainStack) span = stackNoise.size * 6f;
        m_LastSource = source;
        Changed();
    }

    // ------------------------------------------------------------------ Export

    void Export()
    {
        bool exr = exportFormat == ExportFormat.EXR;
        string ext = exr ? "exr" : "png";
        string path = EditorUtility.SaveFilePanelInProject("Export noise", "Noise", ext, "Save the noise as an image.");
        if (string.IsNullOrEmpty(path) || !EnsureResources()) return;

        int size = (int)exportSize;
        var rt = RenderTexture.GetTemporary(size, size, 0, exr ? RenderTextureFormat.RFloat : RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        SetParams(m_Mat, size, -1);
        Graphics.Blit(null, rt, m_Mat);
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        var tex = new Texture2D(size, size, exr ? TextureFormat.RFloat : TextureFormat.RGBA32, false, true);
        tex.ReadPixels(new Rect(0, 0, size, size), 0, 0);
        tex.Apply();
        RenderTexture.active = prev;
        RenderTexture.ReleaseTemporary(rt);
        byte[] bytes = exr ? tex.EncodeToEXR(Texture2D.EXRFlags.OutputAsFloat) : tex.EncodeToPNG();
        DestroyImmediate(tex);
        File.WriteAllBytes(path, bytes);

        AssetDatabase.ImportAsset(path);
        if (AssetImporter.GetAtPath(path) is TextureImporter ti)
        {
            ti.sRGBTexture = false; // it's data (a height or mask), not a colour
            ti.SaveAndReimport();
        }
        EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<Texture2D>(path));
        Render();
    }
}
