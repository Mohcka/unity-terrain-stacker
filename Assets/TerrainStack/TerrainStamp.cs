using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Which trees an area takes away (on a scatter or a height stamp such as a pad). "Earlier" and "later" are the
/// order the tree pass runs things in: the stack's own scatters and clearing stamps in Hierarchy order, then the ones
/// outside the stack (a pad under the town) in Hierarchy order. MicroVerse splits this into a clear stamp (Earlier)
/// and an occlusion stamp (Later).
/// </summary>
public enum TreeClearing
{
    [Tooltip("Takes no trees away.")] Off,
    [Tooltip("Removes the trees of the scatters before it (like a MicroVerse clear stamp). Scatters after it can still plant here.")] Earlier,
    [Tooltip("Keeps the scatters after it from planting here (like a MicroVerse occlusion stamp). Trees already there stay.")] Later,
    [Tooltip("No trees here at all, whatever the order.")] All,
}

/// <summary>
/// What every stamp shares: an id the command line can name it by.
///
/// A stamp usually lives under a <see cref="TerrainStack"/>, but it can also sit anywhere else in the scene, for
/// example a flat pad under the town it flattens, so the two move together. Such an outside stamp belongs to the
/// stack in its scene whose terrain it stands on and goes on after that stack's own stamps of its kind
/// (see <see cref="TerrainStack.GetAll{T}"/>). Its GameObject is tagged EditorOnly so it never ships.
/// </summary>
public abstract class TerrainStamp : MonoBehaviour
{
    /// <summary>
    /// A short id that stays with the stamp when it is renamed or reordered, so the command line can name it.
    /// Handed out by the editor (TerrainStackSetup.EnsureIds); a duplicated stamp gets a new one.
    /// </summary>
    [HideInInspector] public string id = "";

    /// <summary>Every enabled stamp in the loaded scenes, inside a stack or not. (Each subclass is [ExecuteAlways].)</summary>
    public static readonly List<TerrainStamp> Enabled = new List<TerrainStamp>();

    protected virtual void OnEnable()
    {
        if (!Enabled.Contains(this)) Enabled.Add(this);
    }

    protected virtual void OnDisable()
    {
        Enabled.Remove(this);
    }
}
