using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Keeps every <see cref="TerrainStack"/>'s Hierarchy sorted by kind, the way a MicroVerse scene is laid out: height
/// stamps in a "Height Stamps" folder, texture stamps and groups in a "Texture Stamps" folder. After any Hierarchy
/// change, anything put straight under the stack (a stamp added from the Hierarchy, a duplicate, a group dragged out)
/// is moved into its folder, in the place that keeps the order the stamps are applied in, so the terrain does not
/// change. An object holding stamps of both kinds, or of neither, is left where it is.
///
/// Undo: the move is its own step. Undoing it puts the object back and is not redone straight away; the next
/// Hierarchy change files it again.
/// </summary>
[InitializeOnLoad]
public static class TerrainStackOrganizer
{
    private static bool s_Scheduled, s_SkipNext;

    static TerrainStackOrganizer()
    {
        EditorApplication.hierarchyChanged += Schedule;
        // Also from the change stream: it reports objects made, re-parented or reordered from scripts and the command
        // line too, which hierarchyChanged can miss while the Editor is in the background.
        ObjectChangeEvents.changesPublished += (ref ObjectChangeEventStream stream) =>
        {
            for (int i = 0; i < stream.length; i++)
            {
                ObjectChangeKind kind = stream.GetEventType(i);
                if (kind == ObjectChangeKind.CreateGameObjectHierarchy || kind == ObjectChangeKind.ChangeGameObjectParent ||
                    kind == ObjectChangeKind.ChangeGameObjectStructureHierarchy || kind == ObjectChangeKind.ChangeGameObjectStructure)
                {
                    Schedule();
                    return;
                }
            }
        };
        EditorSceneManager.sceneOpened += (_, __) => Schedule();
        Undo.undoRedoPerformed += () => s_SkipNext = true;
        Schedule(); // after scripts reload, for scenes already open
    }

    private static void Schedule()
    {
        // On the next editor tick, once whatever changed the Hierarchy has finished. (EditorApplication.update rather
        // than delayCall, which does not run while the Editor is in the background.)
        if (s_Scheduled) return;
        s_Scheduled = true;
        EditorApplication.update += RunOnce;
    }

    private static void RunOnce()
    {
        EditorApplication.update -= RunOnce;
        s_Scheduled = false;
        if (s_SkipNext) { s_SkipNext = false; return; }
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;
        foreach (TerrainStack stack in TerrainStack.Active.ToArray())
            if (stack != null) Organize(stack);
        TagOutsideStamps();
    }

    private static readonly HashSet<int> s_Warned = new HashSet<int>();

    /// <summary>
    /// A stamp outside the stack (a pad kept with the town it flattens) is editor data like the stack itself, so its
    /// object is tagged EditorOnly and never ships. Only an object that holds nothing but stamp data is tagged: one
    /// with children or other components (the town itself) would take them out of the build too, so it gets a warning
    /// instead; give the stamp its own child object.
    /// </summary>
    private static void TagOutsideStamps()
    {
        foreach (TerrainStamp stamp in TerrainStamp.Enabled.ToArray())
        {
            if (stamp == null || !TerrainStack.IsOutside(stamp)) continue;
            GameObject go = stamp.gameObject;
            if (go.CompareTag("EditorOnly")) continue;
            bool onlyStampData = go.transform.childCount == 0 &&
                go.GetComponents<Component>().All(c => c is Transform || c is TerrainStamp || c is TerrainSpline);
            if (onlyStampData)
            {
                Undo.RecordObject(go, "Tag stamp EditorOnly");
                go.tag = "EditorOnly";
                EditorSceneManager.MarkSceneDirty(go.scene);
            }
            else if (s_Warned.Add(go.GetInstanceID()))
                Debug.LogWarning($"Terrain Stack: '{go.name}' holds a stamp outside the stack but also other things, so it cannot be tagged EditorOnly and the stamp would ship. Put the stamp on its own child object.", go);
        }
    }

    /// <summary>The stack's folder for a kind of stamp, or null when it has none yet.</summary>
    public static Transform FindFolder(TerrainStack stack, TerrainStackFolder.Kind kind)
    {
        foreach (Transform child in stack.transform)
            if (child.TryGetComponent(out TerrainStackFolder folder) && folder.kind == kind) return child;
        return null;
    }

    /// <summary>The stack's folder for a kind of stamp, made (at the top of the stack, heights first) if it has none.</summary>
    public static Transform EnsureFolder(TerrainStack stack, TerrainStackFolder.Kind kind)
    {
        Transform found = FindFolder(stack, kind);
        if (found != null) return found;
        var go = new GameObject(TerrainStackFolder.DefaultName(kind));
        Undo.RegisterCreatedObjectUndo(go, "Organize Terrain Stack");
        go.AddComponent<TerrainStackFolder>().kind = kind;
        go.transform.SetParent(stack.transform, false);
        // Folders sit at the top of the stack in the order things are applied: heights, textures, scatters, details, paths.
        int index = 0;
        foreach (TerrainStackFolder.Kind k in System.Enum.GetValues(typeof(TerrainStackFolder.Kind)))
            if (TerrainStackFolder.Rank(k) < TerrainStackFolder.Rank(kind) && FindFolder(stack, k) != null) index++;
        go.transform.SetSiblingIndex(index);
        EditorSceneManager.MarkSceneDirty(stack.gameObject.scene);
        return go.transform;
    }

    /// <summary>File everything under the stack into its folder. Returns how many objects were moved.</summary>
    public static int Organize(TerrainStack stack)
    {
        // The order stamps are applied in now, so it can be kept: heights among heights, textures among textures.
        var all = new List<TerrainStamp>();
        stack.GetComponentsInChildren(true, all);
        var heightOrder = new Dictionary<TerrainStamp, int>();
        var textureOrder = new Dictionary<TerrainStamp, int>();
        var scatterOrder = new Dictionary<TerrainStamp, int>();
        var pathOrder = new Dictionary<TerrainStamp, int>();
        var detailOrder = new Dictionary<TerrainStamp, int>();
        foreach (TerrainStamp s in all)
        {
            if (s is HeightStamp) heightOrder[s] = heightOrder.Count;
            else if (s is TextureStamp || s is TextureGroup) textureOrder[s] = textureOrder.Count;
            else if (s is TreeScatter) scatterOrder[s] = scatterOrder.Count;
            else if (s is PathStamp) pathOrder[s] = pathOrder.Count;
            else if (s is DetailScatter) detailOrder[s] = detailOrder.Count;
        }

        var strays = new List<(Transform t, TerrainStackFolder.Kind kind)>();
        foreach (Transform child in stack.transform)
        {
            if (child.GetComponent<TerrainStackFolder>() != null) continue;
            bool heights = child.GetComponentInChildren<HeightStamp>(true) != null;
            bool textures = child.GetComponentInChildren<TextureStamp>(true) != null || child.GetComponentInChildren<TextureGroup>(true) != null;
            bool scatters = child.GetComponentInChildren<TreeScatter>(true) != null;
            bool paths = child.GetComponentInChildren<PathStamp>(true) != null;
            bool details = child.GetComponentInChildren<DetailScatter>(true) != null;
            if ((heights ? 1 : 0) + (textures ? 1 : 0) + (scatters ? 1 : 0) + (paths ? 1 : 0) + (details ? 1 : 0) != 1) continue; // several kinds, or none: not ours to sort
            // Unity cannot take an object out of a prefab instance; those stay where they are.
            if (PrefabUtility.IsPartOfPrefabInstance(child.gameObject) && !PrefabUtility.IsOutermostPrefabInstanceRoot(child.gameObject)) continue;
            strays.Add((child, heights ? TerrainStackFolder.Kind.Height : textures ? TerrainStackFolder.Kind.Texture : scatters ? TerrainStackFolder.Kind.Scatter : details ? TerrainStackFolder.Kind.Detail : TerrainStackFolder.Kind.Path));
        }
        if (strays.Count == 0) return 0;

        foreach (TerrainStackFolder.Kind kind in new[] { TerrainStackFolder.Kind.Height, TerrainStackFolder.Kind.Texture, TerrainStackFolder.Kind.Scatter, TerrainStackFolder.Kind.Detail, TerrainStackFolder.Kind.Path })
        {
            List<Transform> moving = strays.Where(s => s.kind == kind).Select(s => s.t).ToList();
            if (moving.Count == 0) continue;
            Transform folder = EnsureFolder(stack, kind);
            foreach (Transform t in moving) Undo.SetTransformParent(t, folder, "Organize Terrain Stack");

            // Sort the folder by where each child's first stamp was in the applied order. A child with no stamps
            // keeps its place after the child before it.
            Dictionary<TerrainStamp, int> order = kind == TerrainStackFolder.Kind.Height ? heightOrder : kind == TerrainStackFolder.Kind.Texture ? textureOrder
                : kind == TerrainStackFolder.Kind.Scatter ? scatterOrder : kind == TerrainStackFolder.Kind.Detail ? detailOrder : pathOrder;
            var children = new List<(Transform t, int rank, int index)>();
            int last = -1;
            for (int i = 0; i < folder.childCount; i++)
            {
                Transform c = folder.GetChild(i);
                int rank = c.GetComponentsInChildren<TerrainStamp>(true).Select(s => order.TryGetValue(s, out int o) ? o : int.MaxValue).DefaultIfEmpty(int.MaxValue).Min();
                if (rank == int.MaxValue) rank = last;
                last = rank;
                children.Add((c, rank, i));
            }
            Undo.RegisterFullObjectHierarchyUndo(folder.gameObject, "Organize Terrain Stack");
            int sibling = 0;
            foreach (var c in children.OrderBy(c => c.rank).ThenBy(c => c.index)) c.t.SetSiblingIndex(sibling++);
        }
        EditorSceneManager.MarkSceneDirty(stack.gameObject.scene);
        return strays.Count;
    }
}
