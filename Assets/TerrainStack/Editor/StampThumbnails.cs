using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Thumbnails for the Terrain Stack window: each heightmap drawn through a height ramp, made once and kept until the
/// scripts reload. Heightmap imports are not readable, so the picture is rendered on the GPU and read back.
/// </summary>
public static class StampThumbnails
{
    private const int Size = 96;
    private static readonly Dictionary<int, Texture2D> s_Cache = new Dictionary<int, Texture2D>();
    private static Material s_Material;

    static StampThumbnails()
    {
        AssemblyReloadEvents.beforeAssemblyReload += Clear;
    }

    /// <summary>The thumbnail for a heightmap; null gives the flat pad's.</summary>
    public static Texture2D Get(Texture2D heightmap)
    {
        int key = heightmap != null ? heightmap.GetInstanceID() : 0;
        if (s_Cache.TryGetValue(key, out Texture2D cached) && cached != null) return cached;

        if (s_Material == null)
        {
            Shader shader = Shader.Find("Hidden/TerrainStack/StampPreview");
            if (shader == null) return null;
            s_Material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        }

        RenderTexture active = RenderTexture.active;
        RenderTexture rt = RenderTexture.GetTemporary(Size, Size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        Graphics.Blit(heightmap != null ? heightmap : Texture2D.whiteTexture, rt, s_Material);
        RenderTexture.active = rt;
        var thumb = new Texture2D(Size, Size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
        thumb.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
        thumb.Apply();
        RenderTexture.active = active;
        RenderTexture.ReleaseTemporary(rt);

        s_Cache[key] = thumb;
        return thumb;
    }

    private static void Clear()
    {
        foreach (Texture2D t in s_Cache.Values)
            if (t != null) Object.DestroyImmediate(t);
        s_Cache.Clear();
    }
}
