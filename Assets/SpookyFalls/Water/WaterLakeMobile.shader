// A Built-in, Quest-friendly port of the "Water Lake" Shader Graph from Unity's Production Ready Shaders sample
// (Shader Graph 17.0, Environment/Water/WaterLake.shadergraph), which only targets URP and HDRP.
//
// Kept from the graph, with its numbers:
//   - ripples: four scrolling samples of a ripple normal map in world XZ (scales 0.45/0.35/0.17/0.4, speeds
//     -0.4/0.02/-0.1/-0.4 x 2, a second pair at x(0.17, 0.19, -0.13, 0.23)), each expanded from 0..1 to -1..1 and summed;
//   - ripples fade out with camera distance (DistanceMask: offset 8 m, over 80 m);
//   - the normal is normalize(N.x + ripple.x, 5, N.z + ripple.y): gentle, lake-like;
//   - colour runs from Color in the shallows to DepthColor in deep water, by pow(depth / OpaqueDepth, 0.1);
//   - the edge fades in over the first 0.25 m of depth; smoothness 1, metallic 0.
// Changed for VRChat on Quest:
//   - depth comes from a texture baked from the terrain (water level minus ground height), not the camera depth
//     texture, which costs a depth pre-pass on mobile. The Terrain Stack bakes it (stack's Water field).
//   - no refraction (the graph's Scene Color): shallow water is see-through by alpha instead of a screen grab.
//   - lighting is one directional light (Blinn-Phong) plus the reflection probe and ambient, with fog.
Shader "Spooky Falls/Water Lake (Mobile)"
{
    Properties
    {
        _Color ("Shallow Color", Color) = (0.898, 0.914, 0.808, 1)
        _DepthColor ("Depth Color", Color) = (0.161, 0.165, 0.125, 1)
        _OpaqueDepth ("Opaque Depth (m)", Float) = 4
        _ShallowAlpha ("Shallow Alpha", Range(0, 1)) = 0.35
        _EdgeFade ("Edge Fade (m)", Float) = 0.25

        [NoScaleOffset] _RippleTex ("Ripple Normal (RG)", 2D) = "bump" {}
        _RippleScale ("Ripple Scale (xy, zw)", Vector) = (0.45, 0.35, 0.17, 0.4)
        _RippleSpeed ("Ripple Speed (xy, zw)", Vector) = (-0.4, 0.02, -0.1, -0.4)
        _RippleScale2 ("Second Ripple Scale", Vector) = (0.17, 0.19, -0.13, 0.23)
        _RippleFlatten ("Ripple Flatness", Float) = 5
        _RippleFade ("Ripple Fade (offset m, over m)", Vector) = (8, 80, 0, 0)

        _Smoothness ("Smoothness", Range(0, 1)) = 1
        _SpecularColor ("Specular", Color) = (0.25, 0.25, 0.25, 1)

        [NoScaleOffset] _DepthTex ("Baked Depth (R)", 2D) = "white" {}
        _DepthArea ("Depth Area (x0, z0, 1/width, 1/depth)", Vector) = (0, 0, 0, 0)
        _DepthRange ("Depth Range (m at white)", Float) = 16
    }

    SubShader
    {
        Tags { "Queue" = "Transparent-50" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        LOD 100

        Pass
        {
            Tags { "LightMode" = "ForwardBase" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Back

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #pragma target 3.0
            #include "UnityCG.cginc"
            #include "UnityLightingCommon.cginc"

            fixed4 _Color, _DepthColor, _SpecularColor;
            float _OpaqueDepth, _ShallowAlpha, _EdgeFade;
            sampler2D _RippleTex;
            float4 _RippleScale, _RippleSpeed, _RippleScale2, _RippleFade;
            float _RippleFlatten, _Smoothness;
            sampler2D _DepthTex;
            float4 _DepthArea;
            float _DepthRange;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 worldPos : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                float4 rippleUV : TEXCOORD2;  // two ripple layers
                float4 rippleUV2 : TEXCOORD3; // the second pair
                UNITY_FOG_COORDS(4)
            };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                // The graph: (x, z, x, z) * RippleScale + Time * 2 * RippleSpeed; the second pair is that times RippleScale2.
                float4 uv = o.worldPos.xzxz * _RippleScale + _Time.y * 2.0 * _RippleSpeed;
                o.rippleUV = uv;
                o.rippleUV2 = uv * _RippleScale2;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            float2 Ripple(float2 uv) { return tex2D(_RippleTex, uv).rg * 2.0 - 1.0; } // ExpandVec2

            fixed4 frag (v2f i) : SV_Target
            {
                // ---- ripples, fading out with distance from the camera
                float2 ripple = Ripple(i.rippleUV.xy) + Ripple(i.rippleUV.zw) + Ripple(i.rippleUV2.xy) + Ripple(i.rippleUV2.zw);
                float camDist = distance(_WorldSpaceCameraPos, i.worldPos);
                ripple *= 1.0 - saturate((camDist - _RippleFade.x) / max(_RippleFade.y, 0.001));
                float3 n = normalize(i.worldNormal);
                float3 normal = normalize(float3(n.x + ripple.x, _RippleFlatten, n.z + ripple.y));

                // ---- depth below the surface, baked from the terrain
                float depth = _DepthRange;
                if (_DepthArea.z > 0.0)
                {
                    float2 duv = (i.worldPos.xz - _DepthArea.xy) * _DepthArea.zw;
                    depth = tex2D(_DepthTex, duv).r * _DepthRange;
                }
                float deep = saturate(depth / max(_OpaqueDepth, 0.001));
                float colourT = pow(deep, 0.1);
                fixed3 albedo = lerp(_Color.rgb, _DepthColor.rgb, colourT);
                float alpha = saturate(depth / max(_EdgeFade, 0.001)) * lerp(_ShallowAlpha, 1.0, colourT);

                // ---- light: sun (Blinn-Phong), reflection probe, ambient
                float3 viewDir = normalize(_WorldSpaceCameraPos - i.worldPos);
                float3 lightDir = normalize(_WorldSpaceLightPos0.xyz);
                float ndl = saturate(dot(normal, lightDir));
                float3 h = normalize(lightDir + viewDir);
                float specPower = exp2(_Smoothness * 10.0 + 1.0);
                float3 spec = _LightColor0.rgb * _SpecularColor.rgb * pow(saturate(dot(normal, h)), specPower) * ndl;

                float3 reflDir = reflect(-viewDir, normal);
                half4 probe = UNITY_SAMPLE_TEXCUBE_LOD(unity_SpecCube0, reflDir, (1.0 - _Smoothness) * 6.0);
                float3 reflection = DecodeHDR(probe, unity_SpecCube0_HDR);
                float fresnel = 0.02 + 0.98 * pow(1.0 - saturate(dot(normal, viewDir)), 5.0);

                float3 diffuse = albedo * (_LightColor0.rgb * ndl + ShadeSH9(float4(normal, 1.0)));
                float3 colour = lerp(diffuse, reflection, fresnel) + spec;
                // Reflections show even where the water is clear.
                alpha = saturate(alpha + fresnel * 0.5 * saturate(depth / max(_EdgeFade, 0.001)));

                fixed4 result = fixed4(colour, alpha);
                UNITY_APPLY_FOG(i.fogCoord, result);
                return result;
            }
            ENDCG
        }
    }
    Fallback Off
}
