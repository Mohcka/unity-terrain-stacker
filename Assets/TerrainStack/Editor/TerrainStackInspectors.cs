using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

/// <summary>Inspector for a height stamp: its fields, a reminder of what the transform does, and a way to the window.</summary>
[CustomEditor(typeof(HeightStamp))]
[CanEditMultipleObjects]
public class HeightStampEditor : Editor
{
    public override VisualElement CreateInspectorGUI()
    {
        var root = new VisualElement();
        InspectorElement.FillDefaultInspector(root, serializedObject, this);
        root.Add(new HelpBox("Position is the centre, scale X/Z the footprint in metres, scale Y the height in metres, rotation Y the turn.", HelpBoxMessageType.None));
        root.Add(new Button(TerrainStackWindow.Open) { text = "Open Terrain Stack" });
        return root;
    }
}

/// <summary>Inspector for a sculpt layer: what applies to it (no heightmap, blend or invert), and sculpting into it.</summary>
[CustomEditor(typeof(SculptStamp))]
[CanEditMultipleObjects]
public class SculptStampEditor : Editor
{
    public override VisualElement CreateInspectorGUI()
    {
        var root = new VisualElement();
        var texture = new PropertyField(serializedObject.FindProperty("sculpt"), "Sculpt Data");
        texture.SetEnabled(false);
        root.Add(texture);
        root.Add(new PropertyField(serializedObject.FindProperty("opacity")));
        root.Add(new PropertyField(serializedObject.FindProperty("falloff")));
        root.Add(new PropertyField(serializedObject.FindProperty("falloffRange")));
        root.Add(new PropertyField(serializedObject.FindProperty("limitChange")));
        root.Add(new PropertyField(serializedObject.FindProperty("maxLower")));
        root.Add(new PropertyField(serializedObject.FindProperty("maxRaise")));
        root.Add(new PropertyField(serializedObject.FindProperty("limitSoftness")));
        root.Add(new HelpBox("Hand sculpting kept as a layer: sculpt the terrain with Unity's brushes and each stroke is added here. " +
            "Position is the centre, scale X/Z the footprint, rotation Y the turn, scale Y the strength (1 = as sculpted, -1 inverts).", HelpBoxMessageType.None));
        var layer = (SculptStamp)target;
        root.Add(new Button(() => TerrainStackSculpt.SculptInto(layer)) { text = "Sculpt into this layer" });
        root.Add(new Button(() =>
        {
            if (EditorUtility.DisplayDialog("Clear sculpt layer", "Remove all the sculpting in '" + layer.name + "'? This cannot be undone.", "Clear", "Cancel"))
                TerrainStackSculpt.Clear(layer);
        }) { text = "Clear" });
        root.Add(new Button(TerrainStackWindow.Open) { text = "Open Terrain Stack" });
        root.Bind(serializedObject);
        return root;
    }
}

/// <summary>Inspector for a noise stamp: a height stamp's fields without the heightmap, and its noise.</summary>
[CustomEditor(typeof(NoiseStamp))]
[CanEditMultipleObjects]
public class NoiseStampEditor : Editor
{
    public override VisualElement CreateInspectorGUI()
    {
        var root = new VisualElement();
        root.Add(new NoiseStampView((NoiseStamp)target, serializedObject));
        foreach (string field in new[] { "mode", "opacity", "invert", "falloff", "falloffRange", "limitChange", "maxLower", "maxRaise",
                     "limitSoftness", "limitFromGround", "makeRoom", "roomThreshold", "keepSpacing", "spacing", "spacingFade", "clearTrees", "clearMargin", "clearFalloff" })
            root.Add(new PropertyField(serializedObject.FindProperty(field)));
        root.Add(new HelpBox("Position is the centre, and its Y where the noise's black (0) sits; scale Y is the metres from black to white, " +
            "scale X/Z the footprint, rotation Y the turn. The noise is clamped to 0..1.", HelpBoxMessageType.None));
        root.Add(new Button(TerrainStackWindow.Open) { text = "Open Terrain Stack" });
        root.Bind(serializedObject);
        return root;
    }
}

/// <summary>Inspector for a texture stamp: its fields, what the transform does, and a way to the window.</summary>
[CustomEditor(typeof(TextureStamp))]
[CanEditMultipleObjects]
public class TextureStampEditor : Editor
{
    public override VisualElement CreateInspectorGUI()
    {
        var root = new VisualElement();
        InspectorElement.FillDefaultInspector(root, serializedObject, this);
        root.Add(new HelpBox("Applied after all height stamps, over the texture stamps above it. With Area set to Box or Radial, position is the centre, scale X/Z the footprint in metres and rotation Y the turn.", HelpBoxMessageType.None));
        root.Add(new Button(TerrainStackWindow.Open) { text = "Open Terrain Stack" });
        return root;
    }
}

/// <summary>Inspector for the stack: its fields and a rebuild button.</summary>
[CustomEditor(typeof(TerrainStack))]
public class TerrainStackEditor : Editor
{
    public override VisualElement CreateInspectorGUI()
    {
        var root = new VisualElement();
        InspectorElement.FillDefaultInspector(root, serializedObject, this);
        root.Add(new HelpBox("Height stamps under this object are applied top to bottom. Keep the Terrain outside it: this object is EditorOnly and does not ship.", HelpBoxMessageType.None));
        root.Add(new Button(() => TerrainStackCompositor.Rebuild((TerrainStack)target)) { text = "Rebuild Terrain" });
        root.Add(new Button(TerrainStackWindow.Open) { text = "Open Terrain Stack" });
        return root;
    }
}

/// <summary>Inspector for a texture group: its area and weight, the layers in it, and saving it as a preset.</summary>
[CustomEditor(typeof(TextureGroup))]
public class TextureGroupEditor : Editor
{
    public override VisualElement CreateInspectorGUI()
    {
        var root = new VisualElement();
        root.styleSheets.Add(AssetDatabase.LoadAssetAtPath<StyleSheet>("Assets/TerrainStack/Editor/TerrainStackWindow.uss"));
        var panel = new VisualElement();
        panel.AddToClassList("ts-root");
        panel.AddToClassList("ts-root--inspector");
        panel.Add(new TextureGroupView((TextureGroup)target));
        panel.Add(new HelpBox("The stamps under this object are applied top to bottom. With 'Sets the area' on, position is the centre, scale X/Z the footprint in metres and rotation Y the turn for all of them.", HelpBoxMessageType.None));
        panel.Add(new Button(TerrainStackWindow.Open) { text = "Open Terrain Stack" });
        root.Add(panel);
        return root;
    }
}
