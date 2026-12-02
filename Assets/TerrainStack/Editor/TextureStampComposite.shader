// Composites one TextureStamp into one of a terrain's control (splat) maps. Each control map holds the weights of four
// layers. A stamp with weight w scales every layer under it by 1 - w and adds w to its own layer, so the weights at a
// point always add up to 1. The stamp's weight reads the finished heights (_HeightTex, 0..1 of the terrain height).
// Pass 2 paints along a PathStamp: full weight in a band of distances from its line, with the edge broken by noise.
Shader "Hidden/TerrainStack/TextureStamp"
{
    Properties { _MainTex ("", 2D) = "black" {} }

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        CGINCLUDE
        #include "UnityCG.cginc"

        sampler2D _MainTex;
        sampler2D _HeightTex;
        float _HeightRes;         // heightmap resolution
        float4x4 _WorldToStamp;   // world XZ -> stamp footprint, -0.5..0.5
        float4 _TerrainOrigin;    // xyz world position, w control map resolution
        float4 _TerrainSize;      // xyz size in metres
        float4 _Channels;         // which channel of this control map the stamp's layer is, or 0 if it is in another map
        float4 _Area;             // x shape (0 everywhere, 1 box, 2 radial), y falloff range, z weight
        float4 _HeightFilter;     // x on, y min, z max (world metres), w smoothing
        float4 _SlopeFilter;      // x on, y min, z max (degrees), w smoothing
        float4 _Noise;            // x on, y 1 / patch size, z amount
        float4 _PathBand;         // x, y: distances from the line (metres) painted fully; z fade (metres); w edge noise 0..1
        #include "TerrainStackPath.cginc"

        float heightAt(float2 t)
        {
            return tex2Dlod(_HeightTex, float4((t * (_HeightRes - 1.0) + 0.5) / _HeightRes, 0.0, 0.0)).r * _TerrainSize.y;
        }

        // 1 between lo and hi, fading to 0 over 'fade' outside them.
        float band(float v, float lo, float hi, float fade)
        {
            fade = max(fade, 0.0001);
            float a = saturate((v - lo) / fade + 1.0), b = saturate((hi - v) / fade + 1.0);
            a = a * a * (3.0 - 2.0 * a);
            b = b * b * (3.0 - 2.0 * b);
            return a * b;
        }

        float hash(float2 p)
        {
            p = frac(p * float2(0.1031, 0.1030));
            p += dot(p, p.yx + 33.33);
            return frac((p.x + p.y) * p.x);
        }

        float valueNoise(float2 p)
        {
            float2 i = floor(p), f = frac(p);
            f = f * f * (3.0 - 2.0 * f);
            return lerp(lerp(hash(i), hash(i + float2(1.0, 0.0)), f.x), lerp(hash(i + float2(0.0, 1.0)), hash(i + float2(1.0, 1.0)), f.x), f.y);
        }

        float4 fragStamp(v2f_img i) : SV_Target
        {
            float4 prev = tex2D(_MainTex, i.uv);

            // Control map texels sit on the terrain's edges the same way heightmap texels do.
            float res = _TerrainOrigin.w;
            float2 t = (i.uv * res - 0.5) / (res - 1.0);
            float2 world = _TerrainOrigin.xz + t * _TerrainSize.xz;

            float w = _Area.z;
            if (_Area.x > 0.5)
            {
                float2 p = mul(_WorldToStamp, float4(world.x, 0.0, world.y, 1.0)).xz;
                float range = max(_Area.y, 0.0001);
                float edge = _Area.x > 1.5 ? length(p) * 2.0 : max(abs(p.x), abs(p.y)) * 2.0;
                float mask = saturate((1.0 - edge) / range);
                w *= mask * mask * (3.0 - 2.0 * mask);
            }

            if (_HeightFilter.x > 0.5)
                w *= band(_TerrainOrigin.y + heightAt(t), _HeightFilter.y, _HeightFilter.z, _HeightFilter.w);

            if (_SlopeFilter.x > 0.5)
            {
                float e = 1.0 / (_HeightRes - 1.0);
                float dx = (heightAt(t + float2(e, 0.0)) - heightAt(t - float2(e, 0.0))) / (2.0 * e * _TerrainSize.x);
                float dz = (heightAt(t + float2(0.0, e)) - heightAt(t - float2(0.0, e))) / (2.0 * e * _TerrainSize.z);
                float slope = degrees(atan(length(float2(dx, dz))));
                w *= band(slope, _SlopeFilter.y, _SlopeFilter.z, _SlopeFilter.w);
            }

            if (_Noise.x > 0.5)
            {
                float2 q = world * _Noise.y + 17.3;
                float n = valueNoise(q) * 0.55 + valueNoise(q * 2.03 + 5.1) * 0.3 + valueNoise(q * 4.01 + 9.7) * 0.15;
                n = saturate((n - 0.5) * 4.0 + 0.5); // patches, not haze
                w *= lerp(1.0, n, _Noise.z);
            }

            w = saturate(w);
            return prev * (1.0 - w) + _Channels * w;
        }

        float4 fragBase(v2f_img i) : SV_Target
        {
            return _Channels;
        }

        float4 fragPath(v2f_img i) : SV_Target
        {
            float4 prev = tex2D(_MainTex, i.uv);
            float res = _TerrainOrigin.w;
            float2 t = (i.uv * res - 0.5) / (res - 1.0);
            float2 world = _TerrainOrigin.xz + t * _TerrainSize.xz;
            float d = pathDistance(world).x;
            // A ragged edge: the distance wanders by up to about 1.5 m with noise, more with more noise.
            float n = valueNoise(world * 0.35) * 0.6 + valueNoise(world * 0.9 + 3.7) * 0.4;
            d += (n - 0.5) * 3.0 * _PathBand.w;
            float w = saturate(band(d, _PathBand.x, _PathBand.y, _PathBand.z));
            return prev * (1.0 - w) + _Channels * w;
        }
        ENDCG

        Pass { CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragStamp
            #pragma target 3.0
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragBase
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragPath
            #pragma target 3.0
            ENDCG }
    }
}
