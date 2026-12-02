// A tree billboard that is one card turning round its upright axis to face the camera (TreeBillboards, "Facing" style).
// The card stays upright, so trees do not tip over when you look down at them; it only turns. Lit like the model it
// stands in for (Standard, rough, no specular), with the baked normal map turned along with the card.
//
// The mesh is one quad standing on the tree's base: vertex X is the corner's offset from the tree's centre plus that
// centre, and the centre's object-space X/Z is in UV1. Everything is done in the tree's own space, so terrain trees
// with their own turn and size work, GPU-instanced.
Shader "TerrainStack/Billboard Facing"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Color", Color) = (1,1,1,1)
        [Normal] _BumpMap ("Normal Map", 2D) = "bump" {}
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.45
    }

    SubShader
    {
        Tags { "Queue"="AlphaTest" "RenderType"="TransparentCutout" "IgnoreProjector"="True" "DisableBatching"="True" }
        Cull Off

        CGPROGRAM
        #pragma surface surf Standard alphatest:_Cutoff vertex:vert nolightmap nodynlightmap nodirlightmap nometa noforwardadd
        #pragma multi_compile_instancing
        #pragma instancing_options lodfade
        #pragma multi_compile _ LOD_FADE_CROSSFADE
        #pragma target 3.0

        sampler2D _MainTex;
        sampler2D _BumpMap;
        fixed4 _Color;

        struct Input
        {
            float2 uv_MainTex;
            float4 screenPos;
        };

        void vert(inout appdata_full v)
        {
            float3 centre = float3(v.texcoord1.x, 0, v.texcoord1.y);
            float offset = v.vertex.x - centre.x;

            // From the tree towards the camera, flat on the ground, in the tree's own space.
            float3 cam = mul(unity_WorldToObject, float4(_WorldSpaceCameraPos, 1)).xyz;
            float2 d = cam.xz - centre.xz;
            float len = length(d);
            d = len > 1e-4 ? d / len : float2(0, -1);
            float3 toCamera = float3(d.x, 0, d.y);
            // The camera's right as it looks at the tree: the texture's +u, like the baked front view.
            float3 right = normalize(cross(float3(0, 1, 0), -toCamera));

            v.vertex.xyz = float3(centre.x, v.vertex.y, centre.z) + right * offset;
            v.normal = toCamera;
            v.tangent = float4(right, -1); // bitangent = cross(normal, tangent) * w = up
        }

        void surf(Input IN, inout SurfaceOutputStandard o)
        {
            #ifdef LOD_FADE_CROSSFADE
            // Dissolve in from the model's last level instead of popping (LODGroup Cross Fade), as LODCrossfade (Assets/Shared/Shaders) does.
            UnityApplyDitherCrossFade(IN.screenPos.xy / max(IN.screenPos.w, 1e-5) * _ScreenParams.xy);
            #endif
            fixed4 c = tex2D(_MainTex, IN.uv_MainTex) * _Color;
            o.Albedo = c.rgb;
            o.Alpha = c.a;
            o.Normal = UnpackNormal(tex2D(_BumpMap, IN.uv_MainTex));
            o.Metallic = 0;
            o.Smoothness = 0;
        }
        ENDCG
    }

    FallBack Off
}
