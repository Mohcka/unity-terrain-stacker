using UnityEditor;
using UnityEditor.Overlays;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

/// <summary>
/// A Scene view panel shown while a noise stamp is selected: the noise overlay switch and opacity, and the noise's
/// settings, so the noise can be tuned while looking at it on the terrain.
/// </summary>
[Overlay(typeof(SceneView), Id, "Noise Stamp", true)]
public class NoiseStampOverlay : Overlay, ITransientOverlay
{
    private const string Id = "terrain-stack-noise";

    private VisualElement m_Root;
    private NoiseStamp m_Shown;

    public bool visible => Selection.activeGameObject != null && Selection.activeGameObject.GetComponent<NoiseStamp>() != null;

    public override VisualElement CreatePanelContent()
    {
        m_Root = new VisualElement();
        m_Root.style.width = 290;
        m_Shown = null;
        // A transient panel is detached while hidden and attached again when shown, without a new CreatePanelContent:
        // listen only while attached, and catch up on what was selected in between.
        m_Root.RegisterCallback<AttachToPanelEvent>(_ =>
        {
            Selection.selectionChanged -= Rebuild;
            Selection.selectionChanged += Rebuild;
            Rebuild();
        });
        m_Root.RegisterCallback<DetachFromPanelEvent>(_ => Selection.selectionChanged -= Rebuild);
        Rebuild();
        return m_Root;
    }

    private void Rebuild()
    {
        if (m_Root == null) return;
        NoiseStamp stamp = Selection.activeGameObject != null ? Selection.activeGameObject.GetComponent<NoiseStamp>() : null;
        if (stamp == m_Shown && m_Root.childCount > 0) return;
        m_Shown = stamp;
        m_Root.Unbind();
        m_Root.Clear();
        if (stamp == null) return;
        displayName = "Noise · " + stamp.name;
        var so = new SerializedObject(stamp);
        // No preview here: the terrain under it is the preview.
        m_Root.Add(new NoiseStampView(stamp, so, preview: false));
        m_Root.Bind(so);
    }
}
