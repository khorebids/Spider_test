Shader "MechanicalSpider/Blade Sweep"
{
    Properties
    {
        [HDR] _TrailColor ("Trail Color", Color) = (2.15, 0.37, 0.035, 1)
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent+15" "RenderType" = "Transparent" }
        Pass
        {
            Name "Blade Sweep"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend SrcAlpha One
            Cull Off
            ZWrite Off
            ZTest LEqual
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                half4 _TrailColor;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.color = input.color;
                output.uv = input.uv;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half blade = saturate(input.uv.x);
                half cuttingEdge = smoothstep(.77h, 1.0h, blade);
                half wake = smoothstep(.08h, .68h, blade) * (1.0h - .35h * cuttingEdge);
                half hot = cuttingEdge * cuttingEdge;
                half3 color = lerp(_TrailColor.rgb, half3(2.2h, 1.28h, .61h), hot);
                return half4(color, (wake * .37h + hot * .77h) * input.color.a * _TrailColor.a);
            }
            ENDHLSL
        }
    }
}
