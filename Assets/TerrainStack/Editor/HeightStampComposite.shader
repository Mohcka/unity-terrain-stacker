// Composites one HeightStamp into a terrain heightmap. Heights are 0..1 across the terrain's full height while the
// stack is being built (passes 0, 2 and 3); pass 1 converts the result to the terrain's own heightmap encoding.
// Pass 3 lays a PathStamp: the ground flattened to the line's height across the path, blending back over its banks.
Shader "Hidden/TerrainStack/HeightStamp"
{
    Properties { _MainTex ("", 2D) = "black" {} }

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        CGINCLUDE
        #include "UnityCG.cginc"

        sampler2D _MainTex;
        sampler2D _StampTex;
        float4x4 _WorldToStamp;   // world XZ -> stamp footprint, -0.5..0.5
        float4 _TerrainOrigin;    // xyz world position, w heightmap resolution
        float4 _TerrainSize;      // xyz size in metres
        float4 _StampHeight;      // x height of black, y black-to-white, both 0..1 of the terrain height; z opacity; w invert
        float4 _StampBlend;       // x mode, y falloff shape, z falloff range
        float _BaseHeight;
        float4 _Limit;            // x 0 off, 1 from prev, 2 from ground level; y max lower, z max raise, w softness (0..1 of the terrain height)
        sampler2D _SpacingTex;    // metres to the nearest ground taken by an earlier Make room stamp (TerrainStackJumpFlood)
        float4 _Spacing;          // x 1 = keep spacing, y gap (m), z fade (m)
        sampler2D _BeforeTex, _AfterTex;
        float _RoomThreshold;     // share of the terrain height a Make room stamp must move the ground by

        // Keep spacing: 0 within the gap of what earlier stamps made, easing to 1 over the fade beyond it.
        float SpacingKeep(float2 uv)
        {
            if (_Spacing.x < 0.5) return 1.0;
            float d = tex2Dlod(_SpacingTex, float4(uv, 0.0, 0.0)).r - _Spacing.y;
            if (_Spacing.z <= 0.0001) return step(0.0, d);
            float k = saturate(d / _Spacing.z);
            return k * k * (3.0 - 2.0 * k);
        }

        // Make room: mark where the stamp just applied moved the ground (kept with what earlier stamps marked).
        float4 fragMark(v2f_img i) : SV_Target
        {
            float prev = tex2D(_MainTex, i.uv).r;
            float moved = abs(tex2D(_AfterTex, i.uv).r - tex2D(_BeforeTex, i.uv).r);
            return float4(max(prev, step(_RoomThreshold, moved)), 0.0, 0.0, 1.0);
        }

        // min(a, b), rounded over k (quadratic smooth min). Equal to a while a <= b - k, so no change stays no change
        // as long as k <= b.
        float SoftMin(float a, float b, float k)
        {
            if (k <= 1e-7) return min(a, b);
            float h = max(k - abs(a - b), 0.0) / k;
            return min(a, b) - h * h * k * 0.25;
        }

        // Cap how far a stamp moves the ground from prev: past the cap the change is flat (following prev).
        float LimitChange(float prev, float result)
        {
            if (_Limit.x < 0.5) return result;
            if (_Limit.x > 1.5)
            {
                // From ground level: the stamp can't take the ground below base - lower or above base + raise, and never
                // undoes what came before, so overlapping digs reach the cap together instead of adding up.
                if (result < prev)
                {
                    float below = _BaseHeight - result;
                    if (below > 0.0) result = min(prev, _BaseHeight - SoftMin(below, _Limit.y, min(_Limit.w, _Limit.y)));
                }
                else if (result > prev)
                {
                    float above = result - _BaseHeight;
                    if (above > 0.0) result = max(prev, _BaseHeight + SoftMin(above, _Limit.z, min(_Limit.w, _Limit.z)));
                }
                return result;
            }
            float c = result - prev;
            if (c > 0.0) c = SoftMin(c, _Limit.z, min(_Limit.w, _Limit.z));
            else c = -SoftMin(-c, _Limit.y, min(_Limit.w, _Limit.y));
            return prev + c;
        }
        float4 _PathShape;        // x half width, y bank falloff (metres), z height offset (metres), w strength
        #include "TerrainStackPath.cginc"
        #include "TerrainStackNoise.cginc"

        float4 fragStamp(v2f_img i) : SV_Target
        {
            float prev = tex2D(_MainTex, i.uv).r;

            // Heightmap texels sit on the terrain's vertices: texel 0 is one edge, texel res-1 the other.
            float res = _TerrainOrigin.w;
            float2 t = (i.uv * res - 0.5) / (res - 1.0);
            float2 world = _TerrainOrigin.xz + t * _TerrainSize.xz;
            float2 p = mul(_WorldToStamp, float4(world.x, 0.0, world.y, 1.0)).xz;

            float inside = step(abs(p.x), 0.5) * step(abs(p.y), 0.5);
            // A NoiseStamp's heightmap is its noise (clamped, so it stays inside the stamp's box).
            float h = _NoiseA.x > 0.5 ? saturate(TS_Noise(world)) : tex2Dlod(_StampTex, float4(saturate(p + 0.5), 0.0, 0.0)).r;
            h = lerp(h, 1.0 - h, _StampHeight.w);

            float range = max(_StampBlend.z, 0.0001);
            float mask = 1.0;
            if (_StampBlend.y > 1.5) mask = saturate((1.0 - length(p) * 2.0) / range);                    // radial
            else if (_StampBlend.y > 0.5) mask = saturate((1.0 - max(abs(p.x), abs(p.y)) * 2.0) / range); // box
            mask = mask * mask * (3.0 - 2.0 * mask);
            float w = inside * mask * _StampHeight.z * SpacingKeep(i.uv);

            float level = _StampHeight.x + h * _StampHeight.y; // the stamp's surface
            float delta = h * _StampHeight.y;                  // what it adds or removes

            float result;
            if (_StampBlend.x < 0.5) result = lerp(prev, level, w);                 // override
            else if (_StampBlend.x < 1.5) result = prev + delta * w;                // add
            else if (_StampBlend.x < 2.5) result = prev - delta * w;                // subtract
            else if (_StampBlend.x < 3.5) result = lerp(prev, max(prev, level), w); // max
            else if (_StampBlend.x < 4.5) result = lerp(prev, min(prev, level), w); // min
            else result = _BaseHeight + (prev - _BaseHeight) * lerp(1.0, h, w);     // multiply, about ground level
            return float4(LimitChange(prev, result), 0.0, 0.0, 1.0);
        }

        // Terrain heightmaps store 0..1 as 0..32766 of a 16-bit value.
        float4 fragEncode(v2f_img i) : SV_Target
        {
            return float4(saturate(tex2D(_MainTex, i.uv).r) * (32766.0 / 65535.0), 0.0, 0.0, 1.0);
        }

        float4 fragBase(v2f_img i) : SV_Target
        {
            return float4(_BaseHeight, 0.0, 0.0, 1.0);
        }

        // ---- sculpt layers (SculptStamp): a float texture of height changes in metres
        sampler2D _CurTex;          // the terrain's own heightmap (encoded), as sculpted
        sampler2D _BaseTex;         // what the stack makes, 0..1, before any sculpting in this stroke
        float4x4 _StampToWorld;     // sculpt layer footprint (-0.5..0.5) -> world
        float4 _Capture;            // x terrain height (m), y 1 / strength, z heightmap resolution
        float4 _LimitMetres;        // the layer's limit: x on, y max lower, z max raise, w softness (metres)

        // The same cap as LimitChange, on a change in metres.
        float LimitMetres(float c)
        {
            if (_LimitMetres.x < 0.5) return c;
            if (c > 0.0) return SoftMin(c, _LimitMetres.z, min(_LimitMetres.w, _LimitMetres.z));
            return -SoftMin(-c, _LimitMetres.y, min(_LimitMetres.w, _LimitMetres.y));
        }

        // Inverse of SoftMin(x, L, k) for x >= 0: x itself below L - k, L + k - 2 sqrt(k (L - y)) on the curve, and
        // L + k (where the curve reaches the cap) for anything at or past the cap.
        float UnSoftMin(float y, float L, float k)
        {
            if (k <= 1e-7) return min(y, L);
            if (y <= L - k) return y;
            if (y >= L) return L + k;
            return L + k - 2.0 * sqrt(k * (L - y));
        }

        // The stored change that shows c: past the cap only as far as the cap shows, so nothing hidden is kept.
        float UnlimitMetres(float c)
        {
            if (_LimitMetres.x < 0.5) return c;
            if (c > 0.0) return UnSoftMin(c, _LimitMetres.z, min(_LimitMetres.w, _LimitMetres.z));
            return -UnSoftMin(-c, _LimitMetres.y, min(_LimitMetres.w, _LimitMetres.y));
        }

        float FalloffMask(float2 p)
        {
            float range = max(_StampBlend.z, 0.0001);
            float mask = 1.0;
            if (_StampBlend.y > 1.5) mask = saturate((1.0 - length(p) * 2.0) / range);
            else if (_StampBlend.y > 0.5) mask = saturate((1.0 - max(abs(p.x), abs(p.y)) * 2.0) / range);
            return mask * mask * (3.0 - 2.0 * mask);
        }

        // Add the layer: metres x strength, as a share of the terrain's height (_StampHeight.y), x opacity and falloff.
        float4 fragSculpt(v2f_img i) : SV_Target
        {
            float prev = tex2D(_MainTex, i.uv).r;
            float res = _TerrainOrigin.w;
            float2 t = (i.uv * res - 0.5) / (res - 1.0);
            float2 world = _TerrainOrigin.xz + t * _TerrainSize.xz;
            float2 p = mul(_WorldToStamp, float4(world.x, 0.0, world.y, 1.0)).xz;
            float inside = step(abs(p.x), 0.5) * step(abs(p.y), 0.5);
            float d = tex2Dlod(_StampTex, float4(saturate(p + 0.5), 0.0, 0.0)).r;
            return float4(LimitChange(prev, prev + d * _StampHeight.y * inside * FalloffMask(p) * _StampHeight.z), 0.0, 0.0, 1.0);
        }

        // Rendered over the layer's own texels: add what the brush changed (terrain now minus what the stack makes),
        // undone by the layer's strength, opacity and falloff so that the rebuilt terrain matches the sculpted one.
        float4 fragCapture(v2f_img i) : SV_Target
        {
            float prev = tex2D(_MainTex, i.uv).r;
            float2 p = i.uv - 0.5;
            float3 world = mul(_StampToWorld, float4(p.x, 0.0, p.y, 1.0)).xyz;
            float2 t = (world.xz - _TerrainOrigin.xz) / _TerrainSize.xz;
            if (any(t < -0.0001) || any(t > 1.0001)) return float4(prev, 0.0, 0.0, 1.0);
            float res = _Capture.z;
            float2 huv = (saturate(t) * (res - 1.0) + 0.5) / res;
            // Both are the terrain's own 16-bit encoding (the baseline went through the same encode pass as the
            // terrain), so untouched ground compares exactly equal and no rounding creeps into the layer.
            float cur = tex2Dlod(_CurTex, float4(huv, 0.0, 0.0)).r;
            float base = tex2Dlod(_BaseTex, float4(huv, 0.0, 0.0)).r;
            float w = FalloffMask(p) * _StampHeight.z;
            if (w < 0.02 || abs(cur - base) < 0.5 / 65535.0) return float4(prev, 0.0, 0.0, 1.0);
            float diff = (cur - base) * (65535.0 / 32766.0) * _Capture.x; // metres
            // Work in the change the layer shows (metres: stored x strength x weight, through its limit): add the
            // brush to that, then turn it back into a stored value. Exact both ways, so undoing a stroke (which puts
            // the old heights back) returns the layer to what it was, limit or not.
            float sw = w / _Capture.y;
            float shown = LimitMetres(prev * sw) + diff;
            return float4(UnlimitMetres(shown) / sw, 0.0, 0.0, 1.0);
        }

        float4 fragPath(v2f_img i) : SV_Target
        {
            float prev = tex2D(_MainTex, i.uv).r;
            float res = _TerrainOrigin.w;
            float2 t = (i.uv * res - 0.5) / (res - 1.0);
            float2 world = _TerrainOrigin.xz + t * _TerrainSize.xz;
            float2 dh = pathDistance(world);
            // Full strength across the path, easing back to the ground over the banks.
            float m = saturate(1.0 - (dh.x - _PathShape.x) / max(_PathShape.y, 0.0001));
            m = m * m * (3.0 - 2.0 * m);
            float target = (dh.y + _PathShape.z - _TerrainOrigin.y) / _TerrainSize.y;
            return float4(lerp(prev, target, m * _PathShape.w), 0.0, 0.0, 1.0);
        }
        ENDCG

        Pass { CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragStamp
            #pragma target 3.0
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragEncode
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
        Pass { CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragSculpt
            #pragma target 3.0
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragCapture
            #pragma target 3.0
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragMark
            ENDCG }
    }
}
