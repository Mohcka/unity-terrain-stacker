using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// The noise's settings as plain rows, showing only those the chosen type uses: octaves, lacunarity and gain for FBM
/// and WormFBM, jitter for Worley, the texture for Texture. Used wherever a <see cref="NoiseSettings"/> is drawn.
/// </summary>
[CustomPropertyDrawer(typeof(NoiseSettings))]
public class NoiseSettingsDrawer : PropertyDrawer
{
    public override VisualElement CreatePropertyGUI(SerializedProperty property)
    {
        var root = new VisualElement();
        SerializedProperty type = property.FindPropertyRelative("type");
        PropertyField Row(string name, string label)
        {
            var field = new PropertyField(property.FindPropertyRelative(name), label);
            root.Add(field);
            return field;
        }

        Row("type", "Type");
        Row("space", "Space");
        PropertyField scaleWith = Row("scaleWithStamp", "Scale with stamp");
        SerializedProperty reference = property.FindPropertyRelative("scaleReference");
        SerializedProperty scaleProp = property.FindPropertyRelative("scaleWithStamp");
        var referenceNote = new Label();
        referenceNote.style.opacity = 0.65f;
        referenceNote.style.whiteSpace = WhiteSpace.Normal;
        referenceNote.style.marginLeft = 3;
        root.Add(referenceNote);
        Row("size", "Size (m)");
        Row("amplitude", "Amplitude");
        Row("balance", "Balance");
        Row("offset", "Offset (m)");
        Row("seed", "Seed");
        PropertyField octaves = Row("octaves", "Octaves");
        PropertyField lacunarity = Row("lacunarity", "Lacunarity");
        PropertyField gain = Row("gain", "Gain");
        PropertyField jitter = Row("jitter", "Jitter");
        PropertyField texture = Row("texture", "Texture");

        SerializedProperty spaceProp = property.FindPropertyRelative("space");
        void UpdateScale(SerializedProperty _)
        {
            bool stamp = spaceProp.hasMultipleDifferentValues || (NoiseSettings.Space)spaceProp.enumValueIndex == NoiseSettings.Space.Stamp;
            Show(scaleWith, stamp);
            Vector2 r = reference.vector2Value;
            bool on = stamp && scaleProp.boolValue && !scaleProp.hasMultipleDifferentValues;
            Show(referenceNote, on);
            referenceNote.text = on ? "Size measured at a " + r.x.ToString("0.#") + " × " + r.y.ToString("0.#") + " m stamp; scaling stretches the noise." : "";
        }
        // Turning it on: the stamp's footprint now is where Size is measured, so nothing jumps.
        root.TrackPropertyValue(scaleProp, p =>
        {
            if (p.boolValue)
            {
                bool changed = false;
                foreach (Object o in property.serializedObject.targetObjects)
                {
                    if (!(o is NoiseStamp stamp) || stamp.noise.scaleReference.x > 0.001f && stamp.noise.scaleReference == stamp.Size) continue;
                    Undo.RecordObject(stamp, "Scale Noise With Stamp");
                    stamp.noise.scaleReference = stamp.Size;
                    EditorUtility.SetDirty(stamp);
                    changed = true;
                }
                if (changed) property.serializedObject.Update();
            }
            UpdateScale(p);
        });
        root.TrackPropertyValue(spaceProp, UpdateScale);
        root.TrackPropertyValue(reference, UpdateScale);
        UpdateScale(spaceProp);

        void Update(SerializedProperty p)
        {
            bool mixed = p.hasMultipleDifferentValues;
            var t = (NoiseSettings.Type)p.enumValueIndex;
            bool layers = mixed || t == NoiseSettings.Type.FBM || t == NoiseSettings.Type.WormFBM;
            Show(octaves, layers);
            Show(lacunarity, layers);
            Show(gain, layers);
            Show(jitter, mixed || t == NoiseSettings.Type.Worley);
            Show(texture, mixed || t == NoiseSettings.Type.Texture);
        }
        Update(type);
        root.TrackPropertyValue(type, Update);
        return root;
    }

    private static void Show(VisualElement e, bool visible) => e.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
}

/// <summary>
/// A noise stamp's noise, in one block: a top-down preview of what the stamp makes (noise, invert and falloff, as the
/// bake reads them), the Scene view overlay switch and its opacity, a new-seed button, and the noise settings.
/// Bind it to the stamp's SerializedObject (the window's stamp card, the Inspector and the Scene view panel do).
/// </summary>
public class NoiseStampView : VisualElement
{
    private const int PreviewSize = 160;

    private readonly NoiseStamp m_Stamp;
    private readonly Image m_Preview;
    private readonly Toggle m_Overlay;
    private readonly Slider m_Opacity;
    private RenderTexture m_Texture;
    private int m_PreviewKey;

    public NoiseStampView(NoiseStamp stamp, SerializedObject so, bool preview = true)
    {
        m_Stamp = stamp;
        AddToClassList("ts-noise");

        if (preview)
        {
            m_Preview = new Image { scaleMode = ScaleMode.ScaleToFit, tooltip = "The stamp from above: dark is where the noise's black sits (position Y), pale its white (Y + height). Darkened where the falloff fades it out." };
            m_Preview.AddToClassList("ts-noise__preview");
            m_Preview.style.height = PreviewSize;
            m_Preview.style.marginTop = 2;
            m_Preview.style.marginBottom = 4;
            Add(m_Preview);
        }

        var shape = new Toggle("Shape terrain")
        {
            bindingPath = "shapeTerrain",
            tooltip = "Off: the stamp leaves the terrain alone, so the overlay shows its noise over the ground as it is without it. " +
                      "Turn it back on to apply it.",
        };
        Add(shape);

        var overlayRow = new VisualElement();
        overlayRow.style.flexDirection = FlexDirection.Row;
        overlayRow.style.alignItems = Align.Center;
        m_Overlay = new Toggle("Show on terrain")
        {
            tooltip = "Colour the terrain under the selected noise stamp with its noise in the Scene view (dark low, pale high, a contour every tenth). " +
                      "Only an aid: nothing is painted or saved. Also in the Scene view's Noise Stamp panel.",
        };
        m_Overlay.style.flexGrow = 1;
        m_Overlay.RegisterValueChangedCallback(e => NoiseOverlay.Enabled = e.newValue);
        m_Opacity = new Slider(0.1f, 1f) { tooltip = "How solid the overlay is." };
        m_Opacity.style.width = 80;
        m_Opacity.RegisterValueChangedCallback(e => NoiseOverlay.Opacity = e.newValue);
        overlayRow.Add(m_Overlay);
        overlayRow.Add(m_Opacity);
        Add(overlayRow);

        Add(new PropertyField(so.FindProperty("noise"), "Noise") { name = "noiseFields" });

        var seed = new Button(() =>
        {
            Undo.RecordObjects(so.targetObjects, "New Noise Seed");
            foreach (Object o in so.targetObjects)
                if (o is NoiseStamp s) { s.noise.seed = Random.Range(1, 10000); EditorUtility.SetDirty(s); }
            so.Update();
        }) { text = "New seed", tooltip = "The same noise with a different random layout." };
        Add(seed);

        SyncOverlay();
        NoiseOverlay.Changed += SyncOverlay;
        RegisterCallback<DetachFromPanelEvent>(_ =>
        {
            NoiseOverlay.Changed -= SyncOverlay;
            if (m_Texture != null) { m_Texture.Release(); Object.DestroyImmediate(m_Texture); m_Texture = null; }
        });
        if (m_Preview != null)
        {
            RegisterCallback<AttachToPanelEvent>(_ => m_PreviewKey = 0);
            schedule.Execute(UpdatePreview).Every(100);
        }
    }

    private void SyncOverlay()
    {
        m_Overlay.SetValueWithoutNotify(NoiseOverlay.Enabled);
        m_Opacity.SetValueWithoutNotify(NoiseOverlay.Opacity);
        m_Opacity.SetEnabled(NoiseOverlay.Enabled);
    }

    /// <summary>Re-render the preview when anything it shows has changed (noise, footprint shape, falloff, invert).</summary>
    private void UpdatePreview()
    {
        if (m_Stamp == null || m_Preview == null) return;
        var hash = new System.HashCode();
        m_Stamp.noise.AddTo(ref hash);
        Transform t = m_Stamp.transform;
        hash.Add(t.position); hash.Add(t.eulerAngles.y); hash.Add(t.lossyScale);
        hash.Add((int)m_Stamp.falloff); hash.Add(m_Stamp.falloffRange); hash.Add(m_Stamp.invert);
        int key = hash.ToHashCode();
        if (key == m_PreviewKey && m_Texture != null && m_Texture.IsCreated()) return;
        m_PreviewKey = key;

        // Square pixels: the image keeps the footprint's proportions.
        Vector2 size = m_Stamp.Size;
        float aspect = Mathf.Clamp(size.x / Mathf.Max(size.y, 0.001f), 0.25f, 4f);
        int w = aspect >= 1f ? PreviewSize : Mathf.RoundToInt(PreviewSize * aspect);
        int h = aspect >= 1f ? Mathf.RoundToInt(PreviewSize / aspect) : PreviewSize;
        if (m_Texture == null || m_Texture.width != w || m_Texture.height != h)
        {
            if (m_Texture != null) { m_Texture.Release(); Object.DestroyImmediate(m_Texture); }
            m_Texture = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                { hideFlags = HideFlags.HideAndDontSave, name = "Noise Preview" };
        }
        NoiseOverlay.RenderPreview(m_Stamp, m_Texture);
        m_Preview.image = m_Texture;
        m_Preview.MarkDirtyRepaint();
    }
}
