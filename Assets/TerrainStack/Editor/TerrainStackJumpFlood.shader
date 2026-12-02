// Distance field for height stamp spacing (TerrainStackCompositor.Spacing): the jump flood algorithm (Rong & Tan 2006)
// over a heightmap-sized mask. Pass 0 seeds every marked texel with its own position, pass 1 is one flood step (each
// texel takes the nearest seed among its neighbours _Jump.y texels away), pass 2 turns the nearest seed into metres.
// Positions are texel indices in RG; texels with no seed yet hold a large negative number.
Shader "Hidden/TerrainStack/JumpFlood"
{
    Properties { _MainTex ("", 2D) = "black" {} }

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        CGINCLUDE
        #include "UnityCG.cginc"

        sampler2D _MainTex;
        float4 _Jump; // x resolution, y step (texels), zw metres per texel (x, z)

        static const float NoSeed = -100000.0;

        float2 Texel(float2 uv) { return floor(uv * _Jump.x); }
        float2 UV(float2 texel) { return (texel + 0.5) / _Jump.x; }
        float Metres(float2 a, float2 b) { return length((a - b) * _Jump.zw); }

        float4 fragSeed(v2f_img i) : SV_Target
        {
            float marked = tex2Dlod(_MainTex, float4(i.uv, 0, 0)).r;
            return marked > 0.5 ? float4(Texel(i.uv), 0, 1) : float4(NoSeed, NoSeed, 0, 1);
        }

        float4 fragStep(v2f_img i) : SV_Target
        {
            float2 me = Texel(i.uv);
            float2 best = float2(NoSeed, NoSeed);
            float bestD = 1e20;
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
            {
                float2 at = me + float2(x, y) * _Jump.y;
                if (any(at < 0.0) || any(at > _Jump.x - 1.0)) continue;
                float2 seed = tex2Dlod(_MainTex, float4(UV(at), 0, 0)).rg;
                if (seed.x < NoSeed * 0.5) continue;
                float d = Metres(seed, me);
                if (d < bestD) { bestD = d; best = seed; }
            }
            return float4(best, 0, 1);
        }

        float4 fragDistance(v2f_img i) : SV_Target
        {
            float2 seed = tex2Dlod(_MainTex, float4(i.uv, 0, 0)).rg;
            return float4(seed.x < NoSeed * 0.5 ? 1e6 : Metres(seed, Texel(i.uv)), 0, 0, 1);
        }
        ENDCG

        Pass { CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragSeed
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragStep
            #pragma target 3.0
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragDistance
            ENDCG }
    }
}
