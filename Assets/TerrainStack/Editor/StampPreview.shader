// Turns a greyscale heightmap into the Terrain Stack window's thumbnail: a teal height ramp with a little hill shading.
Shader "Hidden/TerrainStack/StampPreview"
{
    Properties { _MainTex ("", 2D) = "white" {} }

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;

            float4 frag(v2f_img i) : SV_Target
            {
                const float e = 1.0 / 96.0;
                float h = tex2D(_MainTex, i.uv).r;
                float dx = tex2D(_MainTex, i.uv + float2(e, 0)).r - tex2D(_MainTex, i.uv - float2(e, 0)).r;
                float dy = tex2D(_MainTex, i.uv + float2(0, e)).r - tex2D(_MainTex, i.uv - float2(0, e)).r;
                float shade = saturate(0.82 + (dy - dx) * 5.0);

                float3 low = float3(0.05, 0.10, 0.16), mid = float3(0.10, 0.68, 0.62), high = float3(0.88, 0.98, 0.92);
                float3 col = h < 0.5 ? lerp(low, mid, h * 2.0) : lerp(mid, high, h * 2.0 - 1.0);
                col *= shade;
                #ifndef UNITY_COLORSPACE_GAMMA
                col = GammaToLinearSpace(col);
                #endif
                return float4(col, 1.0);
            }
            ENDCG
        }
    }
}
