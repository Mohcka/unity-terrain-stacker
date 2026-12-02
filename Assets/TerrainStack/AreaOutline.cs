using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The outline of a stamp's area on the ground, for gizmos and drag previews: a box or a circle (an ellipse when the
/// footprint is stretched), draped over the terrain so it is not hidden under hills. The inner outline is where the
/// falloff starts: inside it the stamp is at full strength, between the two it fades out.
/// </summary>
public static class AreaOutline
{
    private const float Lift = 0.4f;   // metres above the ground, so the line is not lost in it
    private const int CircleSegments = 64;
    private const int BoxSegmentsPerSide = 16;

    /// <summary>
    /// Points of the outline in world space, closed (the last point repeats the first). <paramref name="inset"/> 0 is the
    /// edge of the footprint, 1 its centre: pass the falloff range for the inner outline.
    /// </summary>
    public static void Points(Matrix4x4 footprint, bool radial, float inset, List<Vector3> into, float fallbackY = 0f)
    {
        into.Clear();
        float half = 0.5f * Mathf.Clamp01(1f - inset);
        if (half <= 0.0001f) return;
        if (radial)
        {
            for (int i = 0; i <= CircleSegments; i++)
            {
                float a = i * Mathf.PI * 2f / CircleSegments;
                into.Add(Drape(footprint.MultiplyPoint3x4(new Vector3(Mathf.Cos(a) * half, 0f, Mathf.Sin(a) * half)), fallbackY));
            }
            return;
        }
        Vector2[] corners = { new Vector2(-half, -half), new Vector2(half, -half), new Vector2(half, half), new Vector2(-half, half) };
        for (int c = 0; c < 4; c++)
        {
            Vector2 from = corners[c], to = corners[(c + 1) % 4];
            for (int i = 0; i < BoxSegmentsPerSide; i++)
            {
                Vector2 p = Vector2.Lerp(from, to, i / (float)BoxSegmentsPerSide);
                into.Add(Drape(footprint.MultiplyPoint3x4(new Vector3(p.x, 0f, p.y)), fallbackY));
            }
        }
        into.Add(into[0]);
    }

    /// <summary>The edges of these terrains, draped, closed: the "whole terrain" outline of an Everywhere area.</summary>
    public static void TerrainEdge(Terrain terrain, List<Vector3> into)
    {
        into.Clear();
        if (terrain == null || terrain.terrainData == null) return;
        Vector3 o = terrain.GetPosition(), s = terrain.terrainData.size;
        var footprint = Matrix4x4.TRS(new Vector3(o.x + s.x * 0.5f, 0f, o.z + s.z * 0.5f), Quaternion.identity, new Vector3(s.x * 0.999f, 1f, s.z * 0.999f));
        Points(footprint, false, 0f, into, o.y);
    }

    /// <summary>A world X/Z point lifted onto the terrain under it (or to <paramref name="fallbackY"/> off the terrain).</summary>
    public static Vector3 Drape(Vector3 p, float fallbackY = 0f)
    {
        foreach (Terrain terrain in Terrain.activeTerrains)
        {
            if (terrain == null || terrain.terrainData == null) continue;
            Vector3 o = terrain.GetPosition(), s = terrain.terrainData.size;
            if (p.x < o.x || p.z < o.z || p.x > o.x + s.x || p.z > o.z + s.z) continue;
            return new Vector3(p.x, o.y + terrain.SampleHeight(p) + Lift, p.z);
        }
        return new Vector3(p.x, fallbackY + Lift, p.z);
    }

    private static readonly List<Vector3> s_Points = new List<Vector3>();

    /// <summary>Draw a stamp's area as gizmos: the edge, and fainter, where the falloff starts.</summary>
    public static void DrawGizmo(Transform transform, bool radial, float falloff, Color colour)
    {
        Matrix4x4 footprint = TextureStamp.FootprintOf(transform);
        Gizmos.color = colour;
        Points(footprint, radial, 0f, s_Points, transform.position.y);
        for (int i = 1; i < s_Points.Count; i++) Gizmos.DrawLine(s_Points[i - 1], s_Points[i]);
        if (falloff <= 0.01f) return;
        Gizmos.color = new Color(colour.r, colour.g, colour.b, colour.a * 0.5f);
        Points(footprint, radial, falloff, s_Points, transform.position.y);
        for (int i = 1; i < s_Points.Count; i++) Gizmos.DrawLine(s_Points[i - 1], s_Points[i]);
    }
}
