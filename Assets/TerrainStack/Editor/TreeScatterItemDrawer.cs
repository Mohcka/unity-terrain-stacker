using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>One kind in a scatter as a compact block: the prefab, how often it is picked, and its size range.</summary>
[CustomPropertyDrawer(typeof(TreeScatter.Item))]
public class TreeScatterItemDrawer : PropertyDrawer
{
    public override VisualElement CreatePropertyGUI(SerializedProperty property)
    {
        var box = new VisualElement();
        box.AddToClassList("ts-scatter-item");
        box.style.paddingTop = 2;
        box.style.paddingBottom = 4;

        var prefab = new PropertyField(property.FindPropertyRelative("prefab"), "Prefab");
        prefab.RegisterValueChangeCallback(e =>
        {
            // Unity's terrain only takes prefabs with an LODGroup or MeshRenderer at the root.
            var go = e.changedProperty.objectReferenceValue as GameObject;
            if (go != null && !TerrainStackScatterer.IsTreePrefab(go))
                Debug.LogWarning("Terrain Stack: '" + go.name + "' has no LODGroup or MeshRenderer at its root, so the terrain cannot use it as a tree; it is skipped.");
        });
        box.Add(prefab);
        box.Add(new PropertyField(property.FindPropertyRelative("weight"), "Weight"));
        box.Add(new PropertyField(property.FindPropertyRelative("scale"), "Size"));
        return box;
    }
}
