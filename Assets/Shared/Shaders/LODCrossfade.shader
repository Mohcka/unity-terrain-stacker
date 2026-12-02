// Standard-lit shader that dissolves between LOD levels instead of popping (LODGroup fade mode Cross Fade). Shared:
// the Terrain Stack's trees (TreeBillboards) and the footbridges (FootbridgeBuilder) both use it.
//
// It takes the Standard shader's property names and keywords (_Color, _MainTex, _Cutoff, _BumpMap, _Glossiness,
// _Metallic, _MetallicGlossMap, _GlossMapScale, _OcclusionMap, _OcclusionStrength, _ALPHATEST_ON, _NORMALMAP,
// _METALLICGLOSSMAP, _SPECULARHIGHLIGHTS_OFF, _GLOSSYREFLECTIONS_OFF; _OCCLUSIONMAP is this shader's own switch, as
// Standard has none), so a Standard material switches to it without losing anything, and it is lit by the same BRDF
// (Unity picks the mobile BRDF on Quest, as for Standard), so the billboard brightness tuned in TreeBillboards still matches.
//
// The fade is a screen-space dither: while a tree changes level both levels draw, each throwing away a growing share of
// its pixels. The clip only exists in the LOD_FADE_CROSSFADE variant, which Unity uses only for trees in the middle of a
// change; every other tree draws with the plain variant, so solid parts (the bark) keep the GPU's early depth test.
// Surface shader: single-pass stereo and GPU instancing (with the per-instance fade) come for free.
//
// Shadows dissolve the same way, in the explicit ShadowCaster pass below: each level throws away the same growing share
// of its shadow-map texels, which the soft-shadow filter blurs into a lighter shadow. It dithers on the rasterizer's own
// pixel position (SV_POSITION), as Unity's Standard shader does. The surface shader's generated pass (addshadow) dithered
// on screenPos, which in the shadow pass is not the shadow-map pixel: the dither collapsed into one on/off threshold, and
// the shadow switched levels in a single step halfway through each fade band.
Shader "Shared/LOD Crossfade"
{
    Properties
    {
        _Color ("Color", Color) = (1,1,1,1)
        _MainTex ("Albedo", 2D) = "white" {}
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.5
        _Glossiness ("Smoothness", Range(0,1)) = 0.5
        [Gamma] _Metallic ("Metallic", Range(0,1)) = 0
        _BumpScale ("Normal Scale", Float) = 1
        [Normal] _BumpMap ("Normal Map", 2D) = "bump" {}
        _MetallicGlossMap ("Metallic (R) Smoothness (A)", 2D) = "white" {}
        _GlossMapScale ("Smoothness Scale", Range(0,1)) = 1
        _OcclusionMap ("Occlusion (G)", 2D) = "white" {}
        _OcclusionStrength ("Occlusion Strength", Range(0,1)) = 1
        [Toggle(_METALLICGLOSSMAP)] _UseMetallicGlossMap ("Use Metallic Map", Float) = 0
        [Toggle(_OCCLUSIONMAP)] _UseOcclusionMap ("Use Occlusion Map", Float) = 0
        [Toggle(_ALPHATEST_ON)] _AlphaTest ("Alpha Cutout", Float) = 0
        [ToggleOff(_SPECULARHIGHLIGHTS_OFF)] _SpecularHighlights ("Specular Highlights", Float) = 1
        [ToggleOff(_GLOSSYREFLECTIONS_OFF)] _GlossyReflections ("Reflections", Float) = 1
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "IgnoreProjector"="True" }
        LOD 300

        CGPROGRAM
        #pragma surface surf Standard nometa
        #pragma target 3.0
        #pragma multi_compile_instancing
        #pragma instancing_options lodfade
        #pragma multi_compile _ LOD_FADE_CROSSFADE
        #pragma shader_feature_local _ALPHATEST_ON
        #pragma shader_feature_local _NORMALMAP
        #pragma shader_feature_local _METALLICGLOSSMAP
        #pragma shader_feature_local _OCCLUSIONMAP
        #pragma shader_feature_local _SPECULARHIGHLIGHTS_OFF
        #pragma shader_feature_local _GLOSSYREFLECTIONS_OFF

        sampler2D _MainTex;
        sampler2D _BumpMap;
        sampler2D _MetallicGlossMap;
        sampler2D _OcclusionMap;
        fixed4 _Color;
        half _Cutoff;
        half _Glossiness;
        half _GlossMapScale;
        half _Metallic;
        half _OcclusionStrength;
        half _BumpScale;

        struct Input
        {
            float2 uv_MainTex;
            float4 screenPos;
        };

        void surf(Input IN, inout SurfaceOutputStandard o)
        {
            #ifdef LOD_FADE_CROSSFADE
            // Pixel position for the 4x4 dither pattern; unity_LODFade.x is this level's share of the fade.
            float2 pixel = IN.screenPos.xy / max(IN.screenPos.w, 1e-5) * _ScreenParams.xy;
            UnityApplyDitherCrossFade(pixel);
            #endif

            fixed4 c = tex2D(_MainTex, IN.uv_MainTex) * _Color;
            #ifdef _ALPHATEST_ON
            clip(c.a - _Cutoff);
            #endif
            o.Albedo = c.rgb;
            o.Alpha = c.a;
            #ifdef _NORMALMAP
            o.Normal = UnpackScaleNormal(tex2D(_BumpMap, IN.uv_MainTex), _BumpScale);
            #endif
            #ifdef _METALLICGLOSSMAP
            // As Standard: metallic in R, smoothness in A scaled by _GlossMapScale.
            fixed4 mg = tex2D(_MetallicGlossMap, IN.uv_MainTex);
            o.Metallic = mg.r;
            o.Smoothness = mg.a * _GlossMapScale;
            #else
            o.Metallic = _Metallic;
            o.Smoothness = _Glossiness;
            #endif
            #ifdef _OCCLUSIONMAP
            o.Occlusion = lerp(1.0, tex2D(_OcclusionMap, IN.uv_MainTex).g, _OcclusionStrength);
            #endif
        }
        ENDCG

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On ZTest LEqual

            CGPROGRAM
            #pragma vertex vertShadow
            #pragma fragment fragShadow
            #pragma target 3.0
            #pragma multi_compile_shadowcaster
            #pragma multi_compile_instancing
            #pragma instancing_options lodfade
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma shader_feature_local _ALPHATEST_ON
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _Color;
            half _Cutoff;

            struct VertexInput
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv0 : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            // The clip-space position goes out separately and comes back into the fragment as the pixel position,
            // as in UnityStandardShadow.cginc (on some platforms both map to POSITION).
            struct VertexOutput
            {
                UNITY_POSITION(pos);
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct ShadowOutput
            {
                V2F_SHADOW_CASTER_NOPOS
                float2 tex : TEXCOORD1;
            };

            // Single-pass instanced VR (as in UnityStandardShadow.cginc): this pass also draws the camera depth texture
            // that screen-space sun shadows read, so it must write both eyes.
            #ifdef UNITY_STEREO_INSTANCING_ENABLED
            struct StereoOutput
            {
                UNITY_VERTEX_OUTPUT_STEREO
            };
            #endif

            void vertShadow(VertexInput v, out VertexOutput output, out ShadowOutput o
                #ifdef UNITY_STEREO_INSTANCING_ENABLED
                , out StereoOutput os
                #endif
            )
            {
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, output);
                #ifdef UNITY_STEREO_INSTANCING_ENABLED
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(os);
                #endif
                TRANSFER_SHADOW_CASTER_NOPOS(o, output.pos)
                o.tex = TRANSFORM_TEX(v.uv0, _MainTex);
            }

            half4 fragShadow(VertexOutput input, ShadowOutput i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                #ifdef _ALPHATEST_ON
                clip(tex2D(_MainTex, i.tex).a * _Color.a - _Cutoff);
                #endif
                #ifdef LOD_FADE_CROSSFADE
                UnityApplyDitherCrossFade(input.pos.xy);
                #endif
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }

    FallBack Off
}
