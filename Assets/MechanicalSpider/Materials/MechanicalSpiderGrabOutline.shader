Shader "MechanicalSpider/Grab Outline"
{
    Properties
    {
        _OutlineColor ("Outline Color", Color) = (1, 0.36, 0.055, 0.68)
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "Visible Target Mask"
            Cull Back
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma vertex VertMask
            #pragma fragment FragMask
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            float4 VertMask(float3 positionOS : POSITION) : SV_POSITION
            {
                return TransformObjectToHClip(positionOS);
            }

            float EyeDepth(float rawDepth)
            {
                if (unity_OrthoParams.w == 0.0)
                    return LinearEyeDepth(rawDepth, _ZBufferParams);

                #if UNITY_REVERSED_Z
                    rawDepth = 1.0 - rawDepth;
                #endif
                return lerp(_ProjectionParams.y, _ProjectionParams.z, rawDepth);
            }

            half FragMask(float4 positionCS : SV_POSITION) : SV_Target
            {
                float2 uv = positionCS.xy / _ScaledScreenParams.xy;
                float scene = EyeDepth(SampleSceneDepth(uv));
                float target = EyeDepth(positionCS.z);
                clip(scene - target + 0.012);
                return 1.0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "Orange Silhouette"
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest Always
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragOutline
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _OutlineColor;
            CBUFFER_END

            half Mask(float2 uv)
            {
                return SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv).r;
            }

            half4 FragOutline(Varyings input) : SV_Target
            {
                float2 uv = input.texcoord;
                float2 stepUV = 1.7 / _ScaledScreenParams.xy;
                float2 diag = stepUV * 0.70710678;
                half center = Mask(uv);
                half edge = max(Mask(uv + float2(stepUV.x, 0)), Mask(uv - float2(stepUV.x, 0)));
                edge = max(edge, max(Mask(uv + float2(0, stepUV.y)), Mask(uv - float2(0, stepUV.y))));
                edge = max(edge, max(Mask(uv + diag), Mask(uv - diag)));
                edge = max(edge, max(Mask(uv + float2(diag.x, -diag.y)), Mask(uv + float2(-diag.x, diag.y))));
                return half4(_OutlineColor.rgb, saturate(edge - center) * _OutlineColor.a);
            }
            ENDHLSL
        }
    }
}
