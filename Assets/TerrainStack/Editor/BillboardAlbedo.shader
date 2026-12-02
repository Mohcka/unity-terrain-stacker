// Billboard baking only (TreeBillboards): replaces a tree's own shaders while its colour is rendered. Writes the
// material's albedo (texture x colour) with no lighting at all, so the billboard is lit only once, at runtime, like
// the model. (Lighting the bake with "flat white ambient" did not work: the editor keeps using the scene's sky until
// its environment lighting is recomputed, so billboards came out darker and bluer than the trees.)
// Picked by the materials' RenderType tag, so cutout needles are clipped like in the real shader.
Shader "Hidden/TerrainStack/BillboardAlbedo"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Color", Color) = (1,1,1,1)
        _Cutoff ("Cutoff", Range(0,1)) = 0.5
    }

    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D _MainTex;
    float4 _MainTex_ST;
    fixed4 _Color;
    fixed _Cutoff;

    struct v2f
    {
        float4 pos : SV_POSITION;
        float2 uv : TEXCOORD0;
    };

    v2f vert(appdata_base v)
    {
        v2f o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.uv = TRANSFORM_TEX(v.texcoord, _MainTex);
        return o;
    }
    ENDCG

    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Cull Back
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            fixed4 frag(v2f i) : SV_Target { return fixed4(tex2D(_MainTex, i.uv).rgb * _Color.rgb, 1); }
            ENDCG
        }
    }

    SubShader
    {
        Tags { "RenderType"="TransparentCutout" }
        Cull Back
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 c = tex2D(_MainTex, i.uv) * _Color;
                clip(c.a - _Cutoff);
                return fixed4(c.rgb, 1);
            }
            ENDCG
        }
    }
}
