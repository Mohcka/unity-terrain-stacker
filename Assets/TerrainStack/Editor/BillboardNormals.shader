// Billboard baking only (TreeBillboards): replaces a tree's own shaders while its normals are rendered.
// RGB: world-space normal as n * 0.5 + 0.5, facing the camera. A: how deep the surface sits in the tree, 0 at the
// front of its bounds to 1 at the back (never 0, so A > 0 also means "something is here").
// Picked by the materials' RenderType tag, so cutout needles are clipped like in the real shader.
Shader "Hidden/TerrainStack/BillboardNormals"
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
    float _BakeNear, _BakeFar; // view depth of the front and back of the tree's bounds

    struct v2f
    {
        float4 pos : SV_POSITION;
        float2 uv : TEXCOORD0;
        float3 normal : TEXCOORD1;
        float depth : TEXCOORD2;
    };

    v2f vert(appdata_base v)
    {
        v2f o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.uv = TRANSFORM_TEX(v.texcoord, _MainTex);
        o.normal = UnityObjectToWorldNormal(v.normal);
        o.depth = -UnityObjectToViewPos(v.vertex).z;
        return o;
    }

    fixed4 shade(v2f i)
    {
        float3 n = normalize(i.normal);
        float d = saturate((i.depth - _BakeNear) / max(_BakeFar - _BakeNear, 0.001));
        return fixed4(n * 0.5 + 0.5, max(d, 1.0 / 255.0));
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
            fixed4 frag(v2f i) : SV_Target { return shade(i); }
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
                clip(tex2D(_MainTex, i.uv).a * _Color.a - _Cutoff);
                return shade(i);
            }
            ENDCG
        }
    }
}
