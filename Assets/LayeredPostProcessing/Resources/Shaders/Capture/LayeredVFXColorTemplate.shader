Shader "Nova/LayeredPostProcessing/VFXColorTemplate"
{
    Properties
    {
        _BaseMap ("Base Map", 2D) = "white" {}
        [HDR] _BaseColor ("HDR Base Color", Color) = (1, 1, 1, 1)
        _EmissionStrength ("Emission Multiplier", Float) = 1.0
        _UVSpeed ("UV Scroll Speed (XY)", Vector) = (0, 0, 0, 0)

        [Header(Coverage Blend State)]
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src Color Blend", Float) = 5
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst Color Blend", Float) = 10
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcAlphaBlend ("Src Alpha Blend", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstAlphaBlend ("Dst Alpha Blend", Float) = 10
        [ToggleUI] _PremultiplyInput ("Premultiply RGB By Alpha", Float) = 0
        [ToggleUI] _AdditiveMode ("Additive No-Coverage Mode", Float) = 0
        [ToggleUI] _AlphaClip ("Alpha Cutout", Float) = 0
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5

        [Header(Depth And Soft Particles)]
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull Mode", Float) = 0
        _DepthBias ("Sampled Depth Bias", Float) = 0.002
        [ToggleUI] _SoftParticlesEnabled ("Enable Soft Particles", Float) = 1
        _SoftNearFade ("Soft Near Fade", Float) = 0.0
        _SoftFadeWidth ("Soft Fade Width", Float) = 0.5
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
            Name "VFXColor"
            Tags { "LightMode" = "VFXColor" }

            Blend [_SrcBlend] [_DstBlend], [_SrcAlphaBlend] [_DstAlphaBlend]
            ZWrite Off
            ZTest LEqual
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex VertVFXColor
            #pragma fragment FragVFXColor

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            float _LayeredUseSampledDepth;
            float4 _LayeredDepthTexScale;

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float4 _BaseColor;
                float4 _UVSpeed;
                float _EmissionStrength;
                float _PremultiplyInput;
                float _AdditiveMode;
                float _AlphaClip;
                float _Cutoff;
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
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                float4 screenPos : TEXCOORD1;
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

            Varyings VertVFXColor(Attributes input)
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

            float4 FragVFXColor(Varyings input) : SV_Target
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

                    // 单采样离屏捕获路径：手动剔除被场景不透明物体遮挡的片元
                    if (_LayeredUseSampledDepth > 0.5)
                    {
                        clip(gap + _DepthBias);
                    }

                    if (_SoftParticlesEnabled > 0.5)
                    {
                        softFade = saturate((gap - _SoftNearFade) / max(_SoftFadeWidth, 1e-4));
                    }
                }

                float4 texSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv);
                float3 rgb = texSample.rgb * _BaseColor.rgb * input.color.rgb * max(_EmissionStrength, 0.0);
                float alpha = saturate(texSample.a * _BaseColor.a * input.color.a);

                // 镂空预设直接覆盖目标，保留片元必须完全遮挡背景。
                if (_AlphaClip > 0.5)
                {
                    clip(alpha - _Cutoff);
                    return float4(max(rgb, 0.0), 1.0);
                }

                // 加法预设可能不使用源透明度，统一在颜色端应用一次软交界。
                if (_AdditiveMode > 0.5)
                {
                    rgb *= softFade;
                }
                else
                {
                    // 普通透明由混合器预乘。预乘预设使用 One，在片元端乘入完整覆盖率。
                    alpha *= softFade;
                    if (_PremultiplyInput > 0.5)
                    {
                        rgb *= alpha;
                    }
                }

                return float4(max(rgb, 0.0), alpha);
            }
            ENDHLSL
        }
    }
}
