Shader "Nova/LayeredPostProcessing/VFXDistortionTemplate"
{
    Properties
    {
        [Normal] _DistortionMap ("Distortion Normal / Noise Map", 2D) = "bump" {}
        _MaskMap ("Mask Map", 2D) = "white" {}
        _DistortionStrength ("Strength (Viewport UV)", Range(0, 0.2)) = 0.02
        _UVSpeed ("UV Scroll Speed (XY)", Vector) = (0.1, 0.25, 0, 0)
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull Mode", Float) = 0
        _DepthBias ("Sampled Depth Bias", Float) = 0.002
        [ToggleUI] _SoftParticlesEnabled ("Enable Soft Fade", Float) = 1
        _SoftNearFade ("Soft Near Fade", Float) = 0.0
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

        Pass
        {
            Name "VFXDistortion"
            Tags { "LightMode" = "VFXDistortion" }

            // 偏移向量叠加：输出有符号屏幕空间 UV 偏移 (du, dv) 至 RG16F；依托私有 SeedDepth 硬件深度自动遮挡
            Blend One One
            ZWrite Off
            ZTest LEqual
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex VertVFXDistortion
            #pragma fragment FragVFXDistortion

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            TEXTURE2D(_DistortionMap);
            SAMPLER(sampler_DistortionMap);
            TEXTURE2D(_MaskMap);
            SAMPLER(sampler_MaskMap);

            float _LayeredUseSampledDepth;
            float4 _LayeredDepthTexScale;

            CBUFFER_START(UnityPerMaterial)
                float4 _DistortionMap_ST;
                float4 _MaskMap_ST;
                float4 _UVSpeed;
                float _DistortionStrength;
                float _DepthBias;
                float _SoftParticlesEnabled;
                float _SoftNearFade;
                float _SoftFadeWidth;
            CBUFFER_END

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

            float RawDepthToPositiveEyeDepth(float rawDepth)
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

            Varyings VertVFXDistortion(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = posInputs.positionCS;
                output.uvDistortion = TRANSFORM_TEX(input.uv, _DistortionMap) + _UVSpeed.xy * _Time.y;
                output.uvMask = TRANSFORM_TEX(input.uv, _MaskMap);
                output.color = input.color;
                output.screenPos = ComputeScreenPos(posInputs.positionCS);
                return output;
            }

            float4 FragVFXDistortion(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float2 screenUV = input.screenPos.xy / max(input.screenPos.w, 1e-6);
                float2 depthUV = saturate(screenUV) * _LayeredDepthTexScale.xy + _LayeredDepthTexScale.zw;

                float softFade = 1.0;
                if (_LayeredUseSampledDepth > 0.5 || _SoftParticlesEnabled > 0.5)
                {
                    float sceneEyeDepth = RawDepthToPositiveEyeDepth(SampleSceneDepth(depthUV));
                    float fragEyeDepth = RawDepthToPositiveEyeDepth(input.positionCS.z);
                    float gap = sceneEyeDepth - fragEyeDepth;

                    // 硬件 SeedDepth 不可用时的软深度兜底剔除
                    if (_LayeredUseSampledDepth > 0.5)
                    {
                        clip(gap + _DepthBias);
                    }

                    if (_SoftParticlesEnabled > 0.5)
                    {
                        softFade = saturate((gap - _SoftNearFade) / max(_SoftFadeWidth, 1e-4));
                    }
                }

                float3 normalTS = UnpackNormal(SAMPLE_TEXTURE2D(_DistortionMap, sampler_DistortionMap, input.uvDistortion));
                float mask = SAMPLE_TEXTURE2D(_MaskMap, sampler_MaskMap, input.uvMask).r * input.color.a * softFade;
                float2 offsetUV = normalTS.xy * (_DistortionStrength * mask);

                return float4(offsetUV, 0.0, 0.0);
            }
            ENDHLSL
        }
    }
}
