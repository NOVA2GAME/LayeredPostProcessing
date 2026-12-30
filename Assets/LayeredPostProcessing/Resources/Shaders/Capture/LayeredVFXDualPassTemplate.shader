Shader "Nova/LayeredPostProcessing/VFXDualPassTemplate"
{
    Properties
    {
        [Header(Channel 2 Color)]
        _BaseMap ("Base Map", 2D) = "white" {}
        [HDR] _BaseColor ("HDR Base Color", Color) = (2.5, 0.9, 0.25, 1)
        _EmissionStrength ("Emission Multiplier", Float) = 1.0
        _UVSpeed ("Color UV Speed (XY)", Vector) = (0, 0.2, 0, 0)
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src Color Blend", Float) = 5
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst Color Blend", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcAlphaBlend ("Src Alpha Blend", Float) = 0
        [Enum(UnityEngine.Rendering.BlendMode)] _DstAlphaBlend ("Dst Alpha Blend", Float) = 1

        [Header(Channel 3 Distortion)]
        [Normal] _DistortionMap ("Distortion Normal Map", 2D) = "bump" {}
        _MaskMap ("Distortion Mask", 2D) = "white" {}
        _DistortionStrength ("Distortion Strength (UV)", Range(0, 0.2)) = 0.025
        _DistortionUVSpeed ("Distortion UV Speed (XY)", Vector) = (0.15, 0.35, 0, 0)

        [Header(Shared Depth)]
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull Mode", Float) = 0
        _DepthBias ("Sampled Depth Bias", Float) = 0.002
        _SoftFadeWidth ("Soft Fade Width", Float) = 0.4
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
        }

        HLSLINCLUDE
        #pragma target 3.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

        float _LayeredUseSampledDepth;
        float4 _LayeredDepthTexScale;

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            float4 _BaseColor;
            float4 _UVSpeed;
            float _EmissionStrength;
            float _SrcBlend;
            float _DstBlend;
            float4 _DistortionMap_ST;
            float4 _MaskMap_ST;
            float4 _DistortionUVSpeed;
            float _DistortionStrength;
            float _DepthBias;
            float _SoftFadeWidth;
        CBUFFER_END

        float DualPassRawDepthToEye(float rawDepth)
        {
            if (unity_OrthoParams.w > 0.5)
            {
            #if UNITY_REVERSED_Z
                rawDepth = 1.0 - rawDepth;
            #endif
                return lerp(_ProjectionParams.y, _ProjectionParams.z, rawDepth);
            }

            return LinearEyeDepth(rawDepth, _ZBufferParams);
        }
        ENDHLSL

        // Pass 1：通道 2（VFXColor），参与离屏独立 Bloom 与固定色调映射
        Pass
        {
            Name "VFXColor"
            Tags { "LightMode" = "VFXColor" }

            Blend [_SrcBlend] [_DstBlend], [_SrcAlphaBlend] [_DstAlphaBlend]
            ZWrite Off
            ZTest LEqual
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex VertColor
            #pragma fragment FragColor

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                float4 screenPos : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings VertColor(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = posInputs.positionCS;
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap) + _UVSpeed.xy * _Time.y;
                output.color = input.color;
                output.screenPos = ComputeScreenPos(posInputs.positionCS);
                return output;
            }

            float4 FragColor(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 screenUV = input.screenPos.xy / max(input.screenPos.w, 1e-6);
                float2 depthUV = saturate(screenUV) * _LayeredDepthTexScale.xy + _LayeredDepthTexScale.zw;

                float sceneEye = DualPassRawDepthToEye(SampleSceneDepth(depthUV));
                float fragEye = DualPassRawDepthToEye(input.positionCS.z);
                float gap = sceneEye - fragEye;
                if (_LayeredUseSampledDepth > 0.5)
                {
                    clip(gap + _DepthBias);
                }

                float softFade = saturate(gap / max(_SoftFadeWidth, 1e-4));
                float4 texSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv);
                float3 rgb = texSample.rgb * _BaseColor.rgb * input.color.rgb * max(_EmissionStrength, 0.0);
                float alpha = saturate(texSample.a * _BaseColor.a * input.color.a);

                // 目标因子为 One 的加法只淡出颜色。普通透明还要淡出覆盖率，
                // 否则颜色消失后仍会遮暗背景。预乘使用 One 作源因子，须自行乘入覆盖率。
                if (_DstBlend == 1.0)
                {
                    rgb *= softFade;
                }
                else
                {
                    alpha *= softFade;
                    if (_SrcBlend == 1.0)
                    {
                        rgb *= alpha;
                    }
                }
                return float4(max(rgb, 0.0), alpha);
            }
            ENDHLSL
        }

        // Pass 2：通道 3（VFXDistortion），同一材质/Renderer 同步输出热浪偏移向量
        Pass
        {
            Name "VFXDistortion"
            Tags { "LightMode" = "VFXDistortion" }

            Blend One One
            ZWrite Off
            ZTest LEqual
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex VertDistortion
            #pragma fragment FragDistortion

            TEXTURE2D(_DistortionMap);
            SAMPLER(sampler_DistortionMap);
            TEXTURE2D(_MaskMap);
            SAMPLER(sampler_MaskMap);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uvDistortion : TEXCOORD0;
                float2 uvMask : TEXCOORD1;
                float4 color : COLOR;
                float4 screenPos : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings VertDistortion(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = posInputs.positionCS;
                output.uvDistortion = TRANSFORM_TEX(input.uv, _DistortionMap) + _DistortionUVSpeed.xy * _Time.y;
                output.uvMask = TRANSFORM_TEX(input.uv, _MaskMap);
                output.color = input.color;
                output.screenPos = ComputeScreenPos(posInputs.positionCS);
                return output;
            }

            float4 FragDistortion(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 screenUV = input.screenPos.xy / max(input.screenPos.w, 1e-6);
                float2 depthUV = saturate(screenUV) * _LayeredDepthTexScale.xy + _LayeredDepthTexScale.zw;

                float sceneEye = DualPassRawDepthToEye(SampleSceneDepth(depthUV));
                float fragEye = DualPassRawDepthToEye(input.positionCS.z);
                float gap = sceneEye - fragEye;
                if (_LayeredUseSampledDepth > 0.5)
                {
                    clip(gap + _DepthBias);
                }

                float softFade = saturate(gap / max(_SoftFadeWidth, 1e-4));
                float3 normalTS = UnpackNormal(SAMPLE_TEXTURE2D(_DistortionMap, sampler_DistortionMap, input.uvDistortion));
                float mask = SAMPLE_TEXTURE2D(_MaskMap, sampler_MaskMap, input.uvMask).r * input.color.a * softFade;
                return float4(normalTS.xy * (_DistortionStrength * mask), 0.0, 0.0);
            }
            ENDHLSL
        }
    }
}
