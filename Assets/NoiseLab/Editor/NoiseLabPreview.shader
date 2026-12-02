// Noise Lab's view: evaluates the window's noise for every pixel and shows it as greyscale, a heat ramp, terrain
// colours, hill shading, contour lines or a threshold. _View -1 writes the raw value (exports).
Shader "Hidden/NoiseLab/Preview"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"
            #include "Assets/TerrainStack/Editor/TerrainStackNoise.cginc"
            #include "NoiseLab.cginc"

            // Where the view looks: world = _Pan + rotate(uv - 0.5) * _Span. _Rot = (cos, sin).
            float2 _Pan, _Rot;
            float _Span, _PixelUV, _Z;
            // Noise
            float _Source, _Basis, _WorleyOut, _VoronoiOut, _Metric, _Smooth, _Grout, _Jitter, _Fractal, _Octaves, _Lacunarity, _Gain, _Frequency;
            float3 _SeedShift;
            float _Warp, _WarpSize;
            // Shape
            float _Contrast, _Balance, _Invert, _Exponent, _Terraces, _TerraceSmooth, _Clamp;
            // View
            float _View, _ShowClip, _Threshold, _WaterLevel, _ShadeHeight, _LightAngle, _Contours;

            float2 ToWorld(float2 uv)
            {
                float2 l = (uv - 0.5) * _Span;
                return _Pan + float2(l.x * _Rot.x - l.y * _Rot.y, l.x * _Rot.y + l.y * _Rot.x);
            }

            float Value(float2 world)
            {
                // Domain warp: push the lookup round by a soft noise, in view units.
                if (_Warp > 0.0)
                {
                    float3 q = float3(world / max(_WarpSize, 1e-3), _Z * 0.5) + _SeedShift * 0.37;
                    float2 w = float2(nl_fractal(q, 2, float4(0, 0, 0, 0), 1, 1, 3, 2.0, 0.5),
                                      nl_fractal(q + float3(5.2, 1.3, 2.7), 2, float4(0, 0, 0, 0), 1, 1, 3, 2.0, 0.5));
                    world += w * _Warp;
                }

                float v;
                if (_Source > 0.5)
                    v = TS_Noise(world); // the Terrain Stack's noise, exactly as a NoiseStamp gets it (world in metres)
                else
                {
                    float3 p = float3(world * _Frequency, _Z) + _SeedShift;
                    v = nl_fractal(p, (int)_Basis, float4(_Basis > 3.5 ? _VoronoiOut : _WorleyOut, _Metric, _Smooth, _Grout), _Jitter, (int)_Fractal, (int)_Octaves, _Lacunarity, _Gain) * 0.5 + 0.5;
                }

                v = (v - 0.5) * _Contrast + 0.5 + _Balance;
                if (_Invert > 0.5) v = 1.0 - v;
                if (_Exponent != 1.0) v = pow(saturate(v), _Exponent);
                if (_Terraces > 0.5)
                {
                    float x = v * _Terraces, i = floor(x), f = x - i;
                    float t = saturate((f - (1.0 - _TerraceSmooth)) / max(_TerraceSmooth, 1e-4));
                    v = (i + smoothstep(0.0, 1.0, t)) / _Terraces;
                }
                if (_Clamp > 0.5) v = saturate(v);
                return v;
            }

            float3 Heat(float v)
            {
                v = saturate(v);
                float3 c0 = float3(0.00, 0.00, 0.02), c1 = float3(0.34, 0.06, 0.43), c2 = float3(0.80, 0.22, 0.30);
                float3 c3 = float3(0.98, 0.56, 0.04), c4 = float3(0.99, 1.00, 0.75);
                if (v < 0.25) return lerp(c0, c1, v * 4.0);
                if (v < 0.5)  return lerp(c1, c2, v * 4.0 - 1.0);
                if (v < 0.75) return lerp(c2, c3, v * 4.0 - 2.0);
                return lerp(c3, c4, v * 4.0 - 3.0);
            }

            float3 TerrainColour(float v)
            {
                float w = _WaterLevel;
                if (v < w) return lerp(float3(0.03, 0.10, 0.25), float3(0.12, 0.38, 0.55), saturate(v / max(w, 1e-3)));
                float t = saturate((v - w) / max(1.0 - w, 1e-3));
                if (t < 0.05) return float3(0.76, 0.70, 0.50);
                if (t < 0.45) return lerp(float3(0.30, 0.52, 0.20), float3(0.18, 0.36, 0.14), (t - 0.05) / 0.4);
                if (t < 0.75) return lerp(float3(0.40, 0.34, 0.26), float3(0.50, 0.47, 0.44), (t - 0.45) / 0.3);
                return lerp(float3(0.85, 0.85, 0.88), float3(1, 1, 1), (t - 0.75) / 0.25);
            }

            // Hill shading from the slope between neighbouring pixels; _ShadeHeight exaggerates it.
            float Shade(float2 uv, float v)
            {
                float vx = Value(ToWorld(uv + float2(_PixelUV, 0)));
                float vy = Value(ToWorld(uv + float2(0, _PixelUV)));
                float k = _ShadeHeight * 0.1 / _PixelUV; // slope per view width
                float3 n = normalize(float3((v - vx) * k, (v - vy) * k, 1.0));
                float a = radians(_LightAngle);
                float3 l = normalize(float3(cos(a), sin(a), 1.0));
                return saturate(dot(n, l));
            }

            float4 frag(v2f_img i) : SV_Target
            {
                float v = Value(ToWorld(i.uv));
                int view = (int)round(_View);
                if (view < 0) return float4(v, v, v, 1);

                float3 col;
                float g = saturate(v);
                if (view == 0) col = g.xxx;
                else if (view == 1) col = Heat(v);
                else if (view == 2)
                {
                    float s = Shade(i.uv, v);
                    col = TerrainColour(v) * (v < _WaterLevel ? 1.0 : lerp(0.45, 1.15, s));
                }
                else if (view == 3) col = (Shade(i.uv, v) * 0.85 + 0.1).xxx;
                else if (view == 4)
                {
                    float x = v * _Contours;
                    float d = abs(frac(x + 0.5) - 0.5) / max(fwidth(x), 1e-5);
                    float ln = 1.0 - saturate(d - 0.5);
                    col = lerp(g.xxx * 0.8 + 0.1, float3(0.95, 0.55, 0.1), ln);
                }
                else
                {
                    float aa = max(fwidth(v), 1e-5);
                    col = smoothstep(_Threshold - aa, _Threshold + aa, v).xxx;
                }

                if (_ShowClip > 0.5 && view != 5)
                {
                    if (v > 1.0) col = lerp(col, float3(1.0, 0.15, 0.15), 0.6);
                    else if (v < 0.0) col = lerp(col, float3(0.15, 0.35, 1.0), 0.6);
                }
                return float4(col, 1);
            }
            ENDCG
        }
    }
}
