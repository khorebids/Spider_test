Shader "MechanicalSpider/World Triplanar Lit"
{
    Properties
    {
        [NoScaleOffset] _BaseMap ("Base Map", 2D) = "white" {}
        _BaseColor ("Base Color", Color) = (1, 1, 1, 1)
        [Normal][NoScaleOffset] _BumpMap ("Normal Map", 2D) = "bump" {}
        _BumpScale ("Normal Strength", Range(0, 2)) = 1
        [NoScaleOffset] _OcclusionMap ("Occlusion Map", 2D) = "white" {}
        _OcclusionStrength ("Occlusion Strength", Range(0, 1)) = 1
        _Metallic ("Metallic", Range(0, 1)) = 0
        _Smoothness ("Smoothness", Range(0, 1)) = 0.5
        [HDR] _EmissionColor ("Emission Color", Color) = (0, 0, 0, 1)
        _TilesPerMeter ("Tiles Per Meter", Float) = 0.1
        _BlendSharpness ("Projection Blend Sharpness", Range(1, 12)) = 10
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

        TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
        TEXTURE2D(_BumpMap); SAMPLER(sampler_BumpMap);
        TEXTURE2D(_OcclusionMap); SAMPLER(sampler_OcclusionMap);

        CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            half4 _EmissionColor;
            half _BumpScale;
            half _OcclusionStrength;
            half _Metallic;
            half _Smoothness;
            float _TilesPerMeter;
            float _BlendSharpness;
        CBUFFER_END

        struct Attributes
        {
            float3 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float2 lightmapUV : TEXCOORD1;
            float2 dynamicLightmapUV : TEXCOORD2;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Projection
        {
            float3 normal;
            float3 weight;
            float3 faceSign;
            float2 uvX;
            float2 uvY;
            float2 uvZ;
        };

        Projection GetProjection(float3 positionWS, float3 normalWS)
        {
            Projection p;
            p.normal = normalize(normalWS);
            p.faceSign = step(0.0, p.normal) * 2.0 - 1.0;
            // Give the floor-facing projection priority on equal-angle ramps to avoid doubled panel seams.
            float3 dominant = max(abs(p.normal) * float3(1.0, 1.22, 0.84) - 0.2, 0.0);
            p.weight = pow(dominant, _BlendSharpness);
            p.weight /= dot(p.weight, 1.0);
            float3 world = GetAbsolutePositionWS(positionWS) * _TilesPerMeter;
            p.uvX = float2(-world.z * p.faceSign.x, -world.y);
            // The top projection keeps the original floor's orientation.
            p.uvY = float2(-world.x * p.faceSign.y, -world.z);
            p.uvZ = float2(-world.x * p.faceSign.z, -world.y);
            return p;
        }

        half4 SampleProjection(TEXTURE2D_PARAM(map, mapSampler), Projection p)
        {
            return SAMPLE_TEXTURE2D(map, mapSampler, p.uvX) * p.weight.x
                 + SAMPLE_TEXTURE2D(map, mapSampler, p.uvY) * p.weight.y
                 + SAMPLE_TEXTURE2D(map, mapSampler, p.uvZ) * p.weight.z;
        }

        float3 ReorientNormal(float3 detail, float3 axis, float3 normal)
        {
            // Rotate a projection's normal into the geometric normal's frame.
            float3 rotationAxis = cross(axis, normal);
            float3 first = cross(rotationAxis, detail);
            return detail + first + cross(rotationAxis, first) / (1.0 + dot(axis, normal));
        }

        half3 SampleWorldNormal(Projection p)
        {
            half3 x = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, p.uvX), _BumpScale);
            half3 y = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, p.uvY), _BumpScale);
            half3 z = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, p.uvZ), _BumpScale);
            float3 xFace = float3(p.faceSign.x, 0, 0);
            float3 yFace = float3(0, p.faceSign.y, 0);
            float3 zFace = float3(0, 0, p.faceSign.z);
            float3 nx = float3(x.z * p.faceSign.x, -x.y, -x.x * p.faceSign.x);
            float3 ny = float3(-y.x * p.faceSign.y, y.z * p.faceSign.y, -y.y);
            float3 nz = float3(-z.x * p.faceSign.z, -z.y, z.z * p.faceSign.z);
            return NormalizeNormalPerPixel(
                ReorientNormal(nx, xFace, p.normal) * p.weight.x +
                ReorientNormal(ny, yFace, p.normal) * p.weight.y +
                ReorientNormal(nz, zFace, p.normal) * p.weight.z);
        }

        struct DepthVaryings
        {
            float4 positionCS : SV_POSITION;
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };

        DepthVaryings VertDepth(Attributes input)
        {
            DepthVaryings output = (DepthVaryings)0;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, output);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            output.positionCS = TransformObjectToHClip(input.positionOS);
            return output;
        }

        half FragDepth(DepthVaryings input) : SV_Target
        {
            return input.positionCS.z;
        }
        ENDHLSL

        Pass
        {
            Name "Forward Lit"
            Tags { "LightMode" = "UniversalForwardOnly" }
            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile _ DYNAMICLIGHTMAP_ON
            #pragma multi_compile _ LIGHTMAP_SHADOW_MIXING
            #pragma multi_compile _ SHADOWS_SHADOWMASK
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                half4 fogAndVertexLight : TEXCOORD2;
                DECLARE_LIGHTMAP_OR_SH(lightmapUV, vertexSH, 3);
                #if defined(DYNAMICLIGHTMAP_ON)
                    float2 dynamicLightmapUV : TEXCOORD4;
                #endif
                #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                    float4 shadowCoord : TEXCOORD5;
                #endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                VertexPositionInputs pos = GetVertexPositionInputs(input.positionOS);
                output.positionCS = pos.positionCS;
                output.positionWS = pos.positionWS;
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                OUTPUT_LIGHTMAP_UV(input.lightmapUV, unity_LightmapST, output.lightmapUV);
                #if defined(DYNAMICLIGHTMAP_ON)
                    output.dynamicLightmapUV = input.dynamicLightmapUV * unity_DynamicLightmapST.xy + unity_DynamicLightmapST.zw;
                #endif
                OUTPUT_SH4(output.positionWS, output.normalWS, GetWorldSpaceNormalizeViewDir(output.positionWS), output.vertexSH, output.probeOcclusion);
                #if !defined(_FOG_FRAGMENT)
                    output.fogAndVertexLight.x = ComputeFogFactor(output.positionCS.z);
                #endif
                #if defined(_ADDITIONAL_LIGHTS_VERTEX)
                    output.fogAndVertexLight.yzw = VertexLighting(output.positionWS, output.normalWS);
                #endif
                #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                    output.shadowCoord = GetShadowCoord(pos);
                #endif
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                Projection p = GetProjection(input.positionWS, input.normalWS);
                SurfaceData surface = (SurfaceData)0;
                surface.albedo = SampleProjection(TEXTURE2D_ARGS(_BaseMap, sampler_BaseMap), p).rgb * _BaseColor.rgb;
                surface.normalTS = half3(0, 0, 1);
                surface.metallic = _Metallic;
                surface.smoothness = _Smoothness;
                surface.occlusion = lerp(1.0h, SampleProjection(TEXTURE2D_ARGS(_OcclusionMap, sampler_OcclusionMap), p).g, _OcclusionStrength);
                surface.emission = _EmissionColor.rgb;
                surface.alpha = 1.0h;

                InputData lighting = (InputData)0;
                lighting.positionWS = input.positionWS;
                lighting.positionCS = input.positionCS;
                lighting.normalWS = SampleWorldNormal(p);
                lighting.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                lighting.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                lighting.vertexLighting = input.fogAndVertexLight.yzw;
                lighting.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1), input.fogAndVertexLight.x);
                #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                    lighting.shadowCoord = input.shadowCoord;
                #elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                    lighting.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                #endif
                #if defined(DYNAMICLIGHTMAP_ON)
                    lighting.bakedGI = SAMPLE_GI(input.lightmapUV, input.dynamicLightmapUV, input.vertexSH, lighting.normalWS);
                #else
                    lighting.bakedGI = SAMPLE_GI(input.lightmapUV, input.vertexSH, lighting.normalWS);
                #endif
                lighting.shadowMask = SAMPLE_SHADOWMASK(input.lightmapUV);
                half4 color = UniversalFragmentPBR(lighting, surface);
                color.rgb = MixFog(color.rgb, lighting.fogCoord);
                return color;
            }
            ENDHLSL
        }

        Pass
        {
            Name "Shadow Caster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma vertex VertShadow
            #pragma fragment FragDepth
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            float3 _LightDirection;
            float3 _LightPosition;

            DepthVaryings VertShadow(Attributes input)
            {
                DepthVaryings output = VertDepth(input);
                float3 world = TransformObjectToWorld(input.positionOS);
                float3 normal = TransformObjectToWorldNormal(input.normalOS);
                #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                    float3 direction = normalize(_LightPosition - world);
                #else
                    float3 direction = _LightDirection;
                #endif
                output.positionCS = ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(world, normal, direction)));
                return output;
            }
            ENDHLSL
        }

        Pass
        {
            Name "Depth Only"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull Back

            HLSLPROGRAM
            #pragma vertex VertDepth
            #pragma fragment FragDepth
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "Depth Normals"
            Tags { "LightMode" = "DepthNormalsOnly" }
            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex VertNormals
            #pragma fragment FragNormals
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            struct NormalVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            NormalVaryings VertNormals(Attributes input)
            {
                NormalVaryings output = (NormalVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionWS = TransformObjectToWorld(input.positionOS);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }

            half4 FragNormals(NormalVaryings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half3 normal = SampleWorldNormal(GetProjection(input.positionWS, input.normalWS));
                #if defined(_GBUFFER_NORMALS_OCT)
                    float2 octNormal = PackNormalOctQuadEncode(normal);
                    normal = PackFloat2To888(saturate(octNormal * .5 + .5));
                #endif
                return half4(normal, 0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Baked Lighting"
            Tags { "LightMode" = "Meta" }
            Cull Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex VertMeta
            #pragma fragment FragMeta
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/MetaInput.hlsl"

            struct MetaVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
            };

            MetaVaryings VertMeta(Attributes input)
            {
                MetaVaryings output;
                output.positionCS = UnityMetaVertexPosition(input.positionOS, input.lightmapUV, input.dynamicLightmapUV);
                output.positionWS = TransformObjectToWorld(input.positionOS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }

            half4 FragMeta(MetaVaryings input) : SV_Target
            {
                Projection p = GetProjection(input.positionWS, input.normalWS);
                half3 albedo = SampleProjection(TEXTURE2D_ARGS(_BaseMap, sampler_BaseMap), p).rgb * _BaseColor.rgb;
                BRDFData brdf;
                half alpha = 1.0h;
                InitializeBRDFData(albedo, _Metallic, half3(0, 0, 0), _Smoothness, alpha, brdf);
                MetaInput meta = (MetaInput)0;
                meta.Albedo = brdf.diffuse + brdf.specular * brdf.roughness * .5h;
                meta.Emission = _EmissionColor.rgb;
                return UnityMetaFragment(meta);
            }
            ENDHLSL
        }
    }
}
