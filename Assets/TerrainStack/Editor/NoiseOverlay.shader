// The noise stamp overlay (NoiseOverlay.cs). Pass 0 colours a mesh draped over the terrain in the Scene view with the
// stamp's noise; pass 1 draws the same top-down into the window's preview. Both read the noise exactly as the bake does
// (HeightStampComposite.shader, fragStamp): TerrainStackNoise.cginc fed by TerrainStackCompositor.SetNoise, clamped
// 0..1, inverted, inside the footprint, times the stamp's falloff.
Shader "Hidden/TerrainStack/NoiseOverlay"
{
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" }

        CGINCLUDE
        #include "UnityCG.cginc"
        #include "TerrainStackNoise.cginc"

        float4x4 _WorldToStamp;   // world -> footprint, X/Z -0.5..0.5 across the stamp
        float4x4 _StampToWorld;   // the other way, for the preview
        float4 _Stamp;            // x falloff shape (0 none, 1 box, 2 radial), y falloff range, z invert, w overlay opacity
        sampler2D _Heightmap;     // the terrain's own GPU heightmap (TerrainData.heightmapTexture), current even mid-drag
        float4 _TerrainOrigin;    // xyz world position of the terrain, w lift in metres
        float4 _TerrainSize;      // xyz size in metres, w heightmap resolution
        sampler2D _SpacingTex;    // Keep spacing: metres to what earlier Make room stamps made (as the last build saw it)
        float4 _Spacing;          // x 1 = keep spacing, y gap, z fade

        float FalloffMask(float2 p)
        {
            float range = max(_Stamp.y, 0.0001);
            float mask = 1.0;
            if (_Stamp.x > 1.5) mask = saturate((1.0 - length(p) * 2.0) / range);
            else if (_Stamp.x > 0.5) mask = saturate((1.0 - max(abs(p.x), abs(p.y)) * 2.0) / range);
            return mask * mask * (3.0 - 2.0 * mask);
        }

        // The stamp's height there, 0..1, as the bake reads it.
        float StampValue(float2 world)
        {
            float h = saturate(TS_Noise(world));
            return lerp(h, 1.0 - h, _Stamp.z);
        }

        // Black-to-white as the thumbnails show it: dark blue low, teal middle, pale high.
        float3 Ramp(float h)
        {
            float3 low = float3(0.05, 0.10, 0.16), mid = float3(0.10, 0.68, 0.62), high = float3(0.88, 0.98, 0.92);
            return h < 0.5 ? lerp(low, mid, h * 2.0) : lerp(mid, high, h * 2.0 - 1.0);
        }

        float3 Output(float3 col)
        {
            #ifndef UNITY_COLORSPACE_GAMMA
            col = GammaToLinearSpace(col);
            #endif
            return col;
        }
        ENDCG

        // 0: draped over the terrain in the Scene view.
        Pass
        {
            ZWrite Off
            ZTest LEqual
            Cull Off
            Offset -1, -4
            Blend SrcAlpha OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 world : TEXCOORD0;
                float2 t : TEXCOORD1;  // 0..1 across the terrain; outside it is not drawn
            };

            // The terrain's height at a heightmap position (0..1 across it), bilinear between its vertices like the terrain.
            float GroundAt(float2 t)
            {
                float res = _TerrainSize.w;
                float2 g = saturate(t) * (res - 1.0);
                float2 i0 = min(floor(g), res - 2.0);
                float2 f = g - i0;
                float2 uv = (i0 + 0.5) / res;
                float2 d = float2(1.0 / res, 0.0);
                float a = tex2Dlod(_Heightmap, float4(uv, 0, 0)).r;
                float b = tex2Dlod(_Heightmap, float4(uv + d.xy, 0, 0)).r;
                float c = tex2Dlod(_Heightmap, float4(uv + d.yx, 0, 0)).r;
                float e = tex2Dlod(_Heightmap, float4(uv + d.xx, 0, 0)).r;
                float h = lerp(lerp(a, b, f.x), lerp(c, e, f.x), f.y);
                return h * (65535.0 / 32766.0) * _TerrainSize.y + _TerrainOrigin.y; // 16-bit encoding: 0.5 is full height
            }

            v2f vert(float4 vertex : POSITION)
            {
                v2f o;
                float3 world = mul(unity_ObjectToWorld, vertex).xyz; // the grid laid over the footprint
                o.t = (world.xz - _TerrainOrigin.xz) / _TerrainSize.xz;
                world.y = GroundAt(o.t) + _TerrainOrigin.w;
                o.world = world;
                o.pos = UnityWorldToClipPos(world);
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                if (any(i.t < 0.0) || any(i.t > 1.0)) discard;
                float2 p = mul(_WorldToStamp, float4(i.world.x, 0.0, i.world.z, 1.0)).xz;
                float inside = step(abs(p.x), 0.5) * step(abs(p.y), 0.5);
                if (inside < 0.5) discard;
                float h = StampValue(i.world.xz);
                float mask = FalloffMask(p);
                if (_Spacing.x > 0.5)
                {
                    float res = _TerrainSize.w;
                    float2 huv = (saturate(i.t) * (res - 1.0) + 0.5) / res;
                    float d = tex2Dlod(_SpacingTex, float4(huv, 0, 0)).r - _Spacing.y;
                    float k = _Spacing.z <= 0.0001 ? step(0.0, d) : saturate(d / _Spacing.z);
                    mask *= k * k * (3.0 - 2.0 * k);
                }

                float3 col = Ramp(h);
                // Contour lines every tenth of the height, a pixel or so wide at any distance.
                float c = h * 10.0;
                float iso = 1.0 - saturate(abs(frac(c + 0.5) - 0.5) / max(fwidth(c) * 1.2, 0.0001));
                col = lerp(col, col * 0.35, iso * 0.6);
                // Where the falloff takes the stamp away the overlay fades too, so what you see is what it does.
                float alpha = _Stamp.w * lerp(0.2, 1.0, mask);
                return float4(Output(col), alpha);
            }
            ENDCG
        }

        // 1: the window's preview, the footprint seen from above (UV 0..1 across it), with a little hill shading.
        Pass
        {
            Cull Off ZWrite Off ZTest Always

            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0

            float4 frag(v2f_img i) : SV_Target
            {
                float2 p = i.uv - 0.5;
                const float e = 1.0 / 128.0;
                float2 w0 = mul(_StampToWorld, float4(p.x, 0.0, p.y, 1.0)).xz;
                float2 wx = mul(_StampToWorld, float4(p.x + e, 0.0, p.y, 1.0)).xz;
                float2 wy = mul(_StampToWorld, float4(p.x, 0.0, p.y + e, 1.0)).xz;
                float h = StampValue(w0);
                float dx = StampValue(wx) - h, dy = StampValue(wy) - h;
                float shade = saturate(0.85 + (dy - dx) * 8.0);

                float mask = FalloffMask(p);
                float3 col = Ramp(h) * shade;
                col = lerp(col * 0.3, col, mask); // the falloff darkens what the stamp leaves alone
                return float4(Output(col), 1.0);
            }
            ENDCG
        }
    }
}
