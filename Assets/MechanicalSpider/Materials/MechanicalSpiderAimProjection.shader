Shader "MechanicalSpider/Aim Projection"
{
    Properties
    {
        _RingColor ("Ring Color", Color) = (1, 0.035, 0.02, 1)
        [HideInInspector] _AimCenter ("Hit Position", Vector) = (0, 0, 0, 0)
        [HideInInspector] _AimNormalRadius ("Hit Normal and Radius", Vector) = (0, 1, 0, 1)
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }

        Pass
        {
            Name "Aim Projection"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest Always
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _RingColor;
                float4 _AimCenter;
                float4 _AimNormalRadius;
            CBUFFER_END

            float4 Vert(float3 positionOS : POSITION) : SV_POSITION
            {
                return TransformObjectToHClip(positionOS);
            }

            half4 Frag(float4 positionCS : SV_POSITION) : SV_Target
            {
                float2 uv = positionCS.xy / _ScaledScreenParams.xy;
                float depth = SampleSceneDepth(uv);
                #if UNITY_REVERSED_Z
                    clip(depth - 0.000001);
                #else
                    clip(0.999999 - depth);
                    depth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, depth);
                #endif

                // Project only onto visible geometry near the surface hit by the center ray.
                float3 delta = ComputeWorldSpacePosition(uv, depth, UNITY_MATRIX_I_VP) - _AimCenter.xyz;
                float height = dot(delta, _AimNormalRadius.xyz);
                float3 tangent = delta - height * _AimNormalRadius.xyz;
                float radial = length(tangent) / _AimNormalRadius.w;
                float distance = abs(radial - 0.89);
                float aa = clamp(fwidth(radial), 0.008, 0.12);
                float ring = 1.0 - smoothstep(0.038, 0.038 + aa, distance);
                float glow = (1.0 - smoothstep(0.035, 0.20, distance)) * 0.22;
                float skin = 1.0 - smoothstep(0.012, 0.050, abs(height));
                return half4(_RingColor.rgb, saturate(ring + glow) * skin * _RingColor.a);
            }
            ENDHLSL
        }
    }
}
