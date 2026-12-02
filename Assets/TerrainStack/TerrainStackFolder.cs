using UnityEngine;

/// <summary>
/// One of the folders a <see cref="TerrainStack"/> keeps its stamps in ("Height Stamps", "Texture Stamps", "Scatters", "Details", "Paths"), the way a
/// MicroVerse scene is laid out by kind. The Terrain Stack files every new stamp into the folder for its kind, and
/// moves stamps dropped straight under the stack into it, keeping the order they are applied in. Folders only sort
/// the Hierarchy: height stamps are always applied before texture stamps, whatever folder they are in. Rename a
/// folder freely; this component is how the stack finds it. Plain objects inside a folder, for sorting stamps further
/// ("Mountains", "Town"), are left alone.
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("Terrain Stack/Terrain Stack Folder")]
public class TerrainStackFolder : MonoBehaviour
{
    public enum Kind { Height, Texture, Scatter, Path, Detail }

    /// <summary>Where each folder sits under the stack: the order things are applied in (heights, textures, trees, details, paths).</summary>
    public static int Rank(Kind kind) => kind == Kind.Height ? 0 : kind == Kind.Texture ? 1 : kind == Kind.Scatter ? 2 : kind == Kind.Detail ? 3 : 4;

    [Tooltip("What the stack files into this folder.")]
    public Kind kind;

    public static string DefaultName(Kind kind) => kind == Kind.Height ? "Height Stamps" : kind == Kind.Texture ? "Texture Stamps" : kind == Kind.Scatter ? "Scatters" : kind == Kind.Detail ? "Details" : "Paths";
}
