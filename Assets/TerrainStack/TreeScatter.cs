using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Spreads trees (or any prefab with an LODGroup or MeshRenderer at its root: rocks, stumps, logs) across the
/// terrain, as Unity terrain tree instances, under a <see cref="TerrainStack"/>. Like MicroVerse's Tree Stamp: one
/// scatter is one "system" with variations: several prefabs picked by weight, at a density, with random size and turn.
///
/// Placement is filtering, not spawning around things: candidate spots are laid over the area (a jittered grid at the
/// density, kept apart by the spacing), then each spot's chance is lowered by the area's falloff and the filters: height,
/// slope, noise, the terrain layers painted there, and the water. A spot that is not kept gets nothing.
///
/// Scatters run after all height and texture stamps, in hierarchy order. The same seed always gives the same trees, so
/// they only move when something about them changes.
///
/// The area can also be drawn: a <see cref="TerrainSpline"/> outline (trees inside it) or line (a band along it), like
/// MicroVerse's spline areas, made with the Objects tab's Line and Area tools. The trees are written into the terrain, so they ship with the
/// world without any script; the scatter itself is EditorOnly like the rest of the stack.
/// </summary>
[ExecuteAlways]
[AddComponentMenu("Terrain Stack/Tree Scatter")]
public class TreeScatter : TerrainStamp
{
    [Serializable]
    public class Item
    {
        [Tooltip("A prefab with an LODGroup or a MeshRenderer at its root (Unity's terrain tree rule).")]
        public GameObject prefab;

        [Min(0f)]
        [Tooltip("How often this one is picked, relative to the others in the scatter.")]
        public float weight = 1f;

        [Tooltip("Random size between these, 1 being the prefab's own size.")]
        [MinMaxRange(0.2f, 3f)]
        public Vector2 scale = new Vector2(0.8f, 1.2f);
    }

    public enum TextureMode { Off, OnlyOn, NotOn }

    [Tooltip("What to scatter, and how often each one is picked.")]
    public List<Item> items = new List<Item>();

    /// <summary>Highest density: five times as many trees as the spacing alone allows.</summary>
    public const float MaxDensity = 5f;

    [Range(0f, MaxDensity)]
    [Tooltip("How full the area is, where every filter lets trees through. 1 packs them as close as the spacing allows, 0.5 is half that, " +
             "0.1 a few lone trees; above 1 they stand closer than the spacing (5 is five times as many as 1).")]
    public float density = 0.5f;

    [Min(0.5f)]
    [Tooltip("How far apart trees stand, in metres: about a tree's crown width. No two trees of this scatter come closer than this.")]
    public float spacing = 5f;

    [Tooltip("Change it for a different arrangement with the same settings.")]
    public int seed = 1;

    [Tooltip("Everywhere: the whole terrain. Box or Radial: only inside the scatter's footprint.")]
    public TextureStamp.Area area = TextureStamp.Area.Everywhere;

    [Range(0f, 1f)]
    [Tooltip("How far in from the edge the trees thin out. 0 is a hard edge.")]
    public float falloffRange = 0.35f;

    [Tooltip("A drawn outline or line on the ground. While it is switched on it is the area, instead of Everywhere, Box or Radial.")]
    public TerrainSpline spline;

    [Tooltip("Takes trees away inside this scatter's area. Earlier: the trees of the scatters before it, so a patch of birch can " +
             "replace part of a pine forest instead of mixing into it (a MicroVerse clear stamp). Later: keeps the scatters after it " +
             "out (an occlusion stamp). All: both. Its own trees always stay.")]
    public TreeClearing clearTrees = TreeClearing.Off;

    /// <summary>The old on/off "clears earlier" setting; <see cref="MigrateClearing"/> turns it into <see cref="clearTrees"/>.</summary>
    [HideInInspector] public bool clearEarlier;

    /// <summary>A scatter saved with "clears earlier" on: make that clearTrees Earlier. Returns whether it changed.</summary>
    public bool MigrateClearing()
    {
        if (!clearEarlier) return false;
        if (clearTrees == TreeClearing.Off) clearTrees = TreeClearing.Earlier;
        clearEarlier = false;
        return true;
    }

    private void OnValidate() => MigrateClearing();

    [Tooltip("Only between two world heights.")]
    public bool heightFilter;

    [Tooltip("World heights in metres the trees grow between.")]
    [MinMaxRange]
    public Vector2 heightRange = new Vector2(0f, 100f);

    [Min(0f)]
    [Tooltip("Metres over which they thin out below the range and above it.")]
    public float heightSmoothing = 5f;

    [Tooltip("Only on ground of a certain steepness.")]
    public bool slopeFilter = true;

    [Tooltip("Slope in degrees the trees grow on: 0 is level, 90 a cliff.")]
    [MinMaxRange(0f, 90f)]
    public Vector2 slopeRange = new Vector2(0f, 30f);

    [Min(0f)]
    [Tooltip("Degrees over which they thin out beyond the range.")]
    public float slopeSmoothing = 8f;

    [Tooltip("Break them up into patches with noise.")]
    public bool noise;

    [Min(0.1f)]
    [Tooltip("Size of the patches in metres.")]
    public float noiseScale = 60f;

    [Range(0f, 1f)]
    [Tooltip("How much of the scatter the noise removes. 0 leaves it whole.")]
    public float noiseAmount = 0.6f;

    [Tooltip("Off: any ground. Only on: just where these layers are painted. Not on: anywhere but there.")]
    public TextureMode textureFilter = TextureMode.Off;

    [Tooltip("The terrain layers the texture filter looks at.")]
    public List<TerrainLayer> layers = new List<TerrainLayer>();

    [Range(0.05f, 1f)]
    [Tooltip("How much of the ground the listed layers must cover to count, 0..1.")]
    public float layerThreshold = 0.5f;

    [Tooltip("No trees below the stack's water level.")]
    public bool avoidWater = true;

    /// <summary>How many trees this scatter placed the last time the stack ran it.</summary>
    [HideInInspector] public int placed;

    /// <summary>Footprint to world: X/Z in -0.5..0.5.</summary>
    public Matrix4x4 Footprint => TextureStamp.FootprintOf(transform);

    /// <summary>The drawn shape is the area: there is one, it is switched on and has enough points.</summary>
    public bool UsesSpline => spline != null && spline.isActiveAndEnabled && spline.IsValid;

    private void OnDrawGizmos()
    {
        if (enabled && area != TextureStamp.Area.Everywhere && !UsesSpline)
            AreaOutline.DrawGizmo(transform, area == TextureStamp.Area.Radial, falloffRange, new Color(0.45f, 0.9f, 0.45f, 0.35f));
    }

    private void OnDrawGizmosSelected()
    {
        if (enabled && area != TextureStamp.Area.Everywhere && !UsesSpline)
            AreaOutline.DrawGizmo(transform, area == TextureStamp.Area.Radial, falloffRange, new Color(0.45f, 0.9f, 0.45f, 1f));
    }
}
