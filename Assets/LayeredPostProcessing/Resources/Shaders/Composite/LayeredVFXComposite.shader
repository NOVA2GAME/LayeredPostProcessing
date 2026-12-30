Shader "Hidden/Nova/LayeredPostProcessing/Composite"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest Always

        HLSLINCLUDE
        #pragma target 3.5

        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/ACES.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

        TEXTURE2D_X(_LayeredVFXColorTex);
        TEXTURE2D_X(_LayeredVFXBloomTex);
        TEXTURE2D_X(_LayeredSourceColorTex);

        float4 _LayeredVFXColorScale;
        float4 _LayeredVFXBloomScale;
        float4 _LayeredSourceColorScale;
        float4 _LayeredBloomTintIntensity; // RGB 为线性染色乘以光晕强度
        float4 _LayeredCompositeParams;        // x 表示光晕是否有效，z 表示是否处于 AdditiveOnly 模式（忽略覆盖率）
        float4 _LayeredToneMappingParams;      // x 为映射模式，y 为软压缩拐点
        float4 _LayeredColorAdjustmentsParams; // x 为曝光倍率，y 为对比度指数，z 为饱和度倍率，w 为是否启用独立调色
        float4 _LayeredColorFilter;            // rgb 为线性滤色乘数

        float3 SanitizeNonNegative(float3 c)
        {
            return float3(SanitizePositiveFinite(c.r), SanitizePositiveFinite(c.g), SanitizePositiveFinite(c.b));
        }

        // 特效独立调色（零额外 Pass），所有分支均严格保持 0 -> 0，不抬升空背景
        float3 ApplyVFXColorAdjustments(float3 hdrColor)
        {
            if (_LayeredColorAdjustmentsParams.w <= 0.5)
            {
                return hdrColor;
            }

            float maxComp = max(hdrColor.r, max(hdrColor.g, hdrColor.b));
            if (maxComp <= 0.0)
            {
                return float3(0.0, 0.0, 0.0);
            }

            float3 color = hdrColor * _LayeredColorAdjustmentsParams.x;

            float contrastExp = _LayeredColorAdjustmentsParams.y;
            if (abs(contrastExp - 1.0) > 1e-4)
            {
                color = PositivePow(max(color, 0.0) * (1.0 / 0.18), contrastExp.xxx) * 0.18;
            }

            color *= _LayeredColorFilter.rgb;

            float luma = Luminance(color);
            color = max(luma.xxx + (color - luma.xxx) * _LayeredColorAdjustmentsParams.z, 0.0);

            return min(color, HALF_MAX);
        }

        // 特效专属固定色调映射，严格满足 T(0) = 0，完全独立于场景曝光与 LUT
        float3 ApplyVFXToneMapping(float3 hdrColor)
        {
            float maxComp = max(hdrColor.r, max(hdrColor.g, hdrColor.b));
            if (maxComp <= 0.0)
            {
                return float3(0.0, 0.0, 0.0);
            }

            int mode = (int)(_LayeredToneMappingParams.x + 0.5);
            if (mode == 0)
            {
                return hdrColor;
            }
            if (mode == 1)
            {
                return max(NeutralTonemap(hdrColor), 0.0);
            }
            if (mode == 2)
            {
                float3 aces = unity_to_ACES(hdrColor);
                return max(AcesTonemap(aces), 0.0);
            }

            // SoftClip：C1 连续亮部平滑压缩，h ∈ (0, 1)
            float h = clamp(_LayeredToneMappingParams.y, 0.05, 0.99);
            if (maxComp <= h)
            {
                return hdrColor;
            }

            float invRange = 1.0 - h;
            float compressed = h + invRange * (1.0 - exp(-(maxComp - h) / invRange));
            return hdrColor * (compressed / maxComp);
        }

        void EvaluateVFXContribution(float2 uv, out float3 mappedContribution, out float coverage)
        {
            float2 vfxUV = saturate(uv) * _LayeredVFXColorScale.xy + _LayeredVFXColorScale.zw;
            float4 vfxSample = SAMPLE_TEXTURE2D_X(_LayeredVFXColorTex, sampler_LinearClamp, UnityStereoTransformScreenSpaceTex(vfxUV));

            // 光晕提取的亮度上限只作用于预过滤，调低上限时本体亮度保持不变。
            float3 vfxColor = SanitizeNonNegative(vfxSample.rgb);
            coverage = saturate(SanitizeFinite(vfxSample.a));

            float3 bloomColor = float3(0.0, 0.0, 0.0);
            if (_LayeredCompositeParams.x > 0.5)
            {
                float2 bloomUV = saturate(uv) * _LayeredVFXBloomScale.xy + _LayeredVFXBloomScale.zw;
                float3 rawBloom = SAMPLE_TEXTURE2D_X(_LayeredVFXBloomTex, sampler_LinearClamp, UnityStereoTransformScreenSpaceTex(bloomUV)).rgb;
                bloomColor = SanitizeNonNegative(rawBloom * _LayeredBloomTintIntensity.rgb);
            }

            // 映射前先合并本体与光晕，并按需执行独立调色，避免极亮输入在半精度转换时溢出。
            float3 hdrColor = min(vfxColor + bloomColor, HALF_MAX);
            hdrColor = ApplyVFXColorAdjustments(hdrColor);
            mappedContribution = SanitizeNonNegative(ApplyVFXToneMapping(hdrColor));
        }

        // Pass 0：仅颜色路径，使用硬件混合 Blend One OneMinusSrcAlpha, Zero One 直接合成回相机颜色
        half4 FragDirectBlend(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float3 F;
            float A;
            EvaluateVFXContribution(input.texcoord, F, A);
            return half4(F, A);
        }

        // Pass 1：显式背景合成（SceneAndVFX 输出到 Temp，或 SceneOnly 读取已扭曲 Temp 写回 Camera）
        half4 FragExplicitComposite(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 uv = input.texcoord;

            float3 F;
            float A;
            EvaluateVFXContribution(uv, F, A);

            float2 srcUV = saturate(uv) * _LayeredSourceColorScale.xy + _LayeredSourceColorScale.zw;
            float4 sceneSample = SAMPLE_TEXTURE2D_X(_LayeredSourceColorTex, sampler_LinearClamp, UnityStereoTransformScreenSpaceTex(srcUV));
            float effectiveCoverage = _LayeredCompositeParams.z > 0.5 ? 0.0 : A;
            float3 finalRgb = F + sceneSample.rgb * (1.0 - effectiveCoverage);
            return half4(min(finalRgb, HALF_MAX), sceneSample.a);
        }

        // Pass 2：仅供 Lab 定量校验读取合成前 F(p) 与覆盖率 A(p)
        float4 FragDebugContribution(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float3 F;
            float A;
            EvaluateVFXContribution(input.texcoord, F, A);
            return float4(F, A);
        }
        ENDHLSL

        Pass
        {
            Name "LayeredVFXCompositeDirectBlend"
            Blend One OneMinusSrcAlpha, Zero One
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragDirectBlend
            ENDHLSL
        }

        Pass
        {
            Name "LayeredVFXCompositeExplicit"
            Blend Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragExplicitComposite
            ENDHLSL
        }

        Pass
        {
            Name "LayeredVFXCompositeDebug"
            Blend Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragDebugContribution
            ENDHLSL
        }

        Pass
        {
            Name "LayeredVFXCompositeDirectAdditive"
            Blend One One, Zero One
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragDirectBlend
            ENDHLSL
        }
    }
}
