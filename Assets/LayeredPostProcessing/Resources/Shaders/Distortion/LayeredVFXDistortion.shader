Shader "Hidden/Nova/LayeredPostProcessing/Distortion"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest Always
        Blend Off

        HLSLINCLUDE
        #pragma target 3.5
        #pragma multi_compile_local _ _LAYERED_DISTORTION_BILATERAL
        #pragma multi_compile_local _ _LAYERED_DISTORTION_DEPTH_REJECT

        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

        TEXTURE2D_X(_LayeredSourceColorTex);
        TEXTURE2D_X(_LayeredDistortionTex);

        float4 _LayeredSourceColorScale;
        float4 _LayeredDistortionScale;
        float4 _LayeredDistortionTexelSize; // 前两项为纹素尺寸，后两项为宽高
        float4 _LayeredDistortionParams;    // 依次为强度、偏移上限和边缘衰减宽度
        float4 _LayeredDistortionDepthParams; // 依次为双边滤波宽度、前景回退起点和终点
        float4 _LayeredDistortionClampBounds; // 有效视口的最小和最大采样坐标
        float4 _LayeredDepthTexScale;

        // 兼容透视与正交投影（含 Reversed-Z）的正值线性眼深换算
        float SamplePositiveEyeDepth(float2 viewportUV)
        {
            float2 depthUV = saturate(viewportUV) * _LayeredDepthTexScale.xy + _LayeredDepthTexScale.zw;
            float rawDepth = SampleSceneDepth(depthUV);
            if (unity_OrthoParams.w > 0.5)
            {
            #if UNITY_REVERSED_Z
                rawDepth = 1.0 - rawDepth;
            #endif
                return lerp(_ProjectionParams.y, _ProjectionParams.z, rawDepth);
            }

            return LinearEyeDepth(rawDepth, _ZBufferParams);
        }

        float2 SampleDistortionRaw(float2 viewportUV)
        {
            float2 halfTexel = _LayeredDistortionTexelSize.xy * 0.5;
            float2 uv = clamp(viewportUV, halfTexel, 1.0 - halfTexel) * _LayeredDistortionScale.xy + _LayeredDistortionScale.zw;
            float2 raw = SAMPLE_TEXTURE2D_X(_LayeredDistortionTex, sampler_LinearClamp, UnityStereoTransformScreenSpaceTex(uv)).rg;
            return float2(SanitizeFinite(raw.x), SanitizeFinite(raw.y));
        }

        float2 ReconstructDistortionOffset(float2 uv, float centerEyeDepth)
        {
        #if defined(_LAYERED_DISTORTION_BILATERAL)
            // 低分辨率偏移图按邻域场景深度差降权双边重建，减少向量跨过前景立柱轮廓
            float2 texel = _LayeredDistortionTexelSize.xy;
            float2 grid = uv * _LayeredDistortionTexelSize.zw - 0.5;
            float2 baseIdx = floor(grid);
            float2 fracCoord = saturate(grid - baseIdx);

            // 边缘邻居复用最近的有效纹素中心，深度与偏移必须来自同一位置。
            float2 uv00 = max((baseIdx + 0.5) * texel, 0.5 * texel);
            float2 uv11 = min((baseIdx + 1.5) * texel, 1.0 - 0.5 * texel);
            float2 uv10 = float2(uv11.x, uv00.y);
            float2 uv01 = float2(uv00.x, uv11.y);

            float invSigma = rcp(max(_LayeredDistortionDepthParams.x, 1e-3));

            float d00 = abs(SamplePositiveEyeDepth(uv00) - centerEyeDepth) * invSigma;
            float d10 = abs(SamplePositiveEyeDepth(uv10) - centerEyeDepth) * invSigma;
            float d01 = abs(SamplePositiveEyeDepth(uv01) - centerEyeDepth) * invSigma;
            float d11 = abs(SamplePositiveEyeDepth(uv11) - centerEyeDepth) * invSigma;

            float w00 = (1.0 - fracCoord.x) * (1.0 - fracCoord.y) * exp(-d00 * d00);
            float w10 = fracCoord.x * (1.0 - fracCoord.y) * exp(-d10 * d10);
            float w01 = (1.0 - fracCoord.x) * fracCoord.y * exp(-d01 * d01);
            float w11 = fracCoord.x * fracCoord.y * exp(-d11 * d11);

            float weightSum = w00 + w10 + w01 + w11;
            if (weightSum <= 1e-4)
            {
                return float2(0.0, 0.0);
            }

            float2 sum = SampleDistortionRaw(uv00) * w00
                       + SampleDistortionRaw(uv10) * w10
                       + SampleDistortionRaw(uv01) * w01
                       + SampleDistortionRaw(uv11) * w11;
            return sum / weightSum;
        #else
            return SampleDistortionRaw(uv);
        #endif
        }

        // Pass 0：将相机颜色安全复制/解析到单采样临时纹理
        half4 FragCopyColor(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 srcUV = saturate(input.texcoord) * _LayeredSourceColorScale.xy + _LayeredSourceColorScale.zw;
            return SAMPLE_TEXTURE2D_X(_LayeredSourceColorTex, sampler_LinearClamp, UnityStereoTransformScreenSpaceTex(srcUV));
        }

        // Pass 1：应用屏幕空间热扭曲（归一化 tanh 限幅 + 边缘衰减 + 可选平滑 Depth Reject）
        half4 FragApplyDistortion(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 p = input.texcoord;

            float limit = max(_LayeredDistortionParams.y, 0.0);
            float scale = max(_LayeredDistortionParams.x, 0.0);
            float edgeWidth = max(_LayeredDistortionParams.z, 1e-6);

            float centerEyeDepth = 0.0;
        #if defined(_LAYERED_DISTORTION_BILATERAL) || defined(_LAYERED_DISTORTION_DEPTH_REJECT)
            centerEyeDepth = SamplePositiveEyeDepth(p);
        #endif

            float2 rawOffset = ReconstructDistortionOffset(p, centerEyeDepth);

            // 只扭曲背景颜色，相机覆盖率仍属于原像素。无热浪时直接透传。
            float2 directUV = saturate(p) * _LayeredSourceColorScale.xy + _LayeredSourceColorScale.zw;
            float4 original = SAMPLE_TEXTURE2D_X(_LayeredSourceColorTex, sampler_LinearClamp, UnityStereoTransformScreenSpaceTex(directUV));
            if (limit <= 1e-6 || scale <= 1e-6 || dot(rawOffset, rawOffset) <= 1e-12)
            {
                return original;
            }

            float2 delta = rawOffset * scale;
            float2 offset = limit * tanh(delta / max(limit, 1e-6));

            // 贴近有效视口边缘时减弱偏移，并向内收半个有效纹素避免越界采样脏区
            float2 edge = min(p, 1.0 - p);
            float fade = saturate(min(edge.x, edge.y) / edgeWidth);
            float2 q = clamp(p + offset * fade, _LayeredDistortionClampBounds.xy, _LayeredDistortionClampBounds.zw);

        #if defined(_LAYERED_DISTORTION_DEPTH_REJECT)
            // 若偏移后的采样点落在更靠前的前景遮挡物上，按深度差平滑回退至原坐标 p，避免硬切闪烁
            float sampleEyeDepth = SamplePositiveEyeDepth(q);
            float frontDelta = centerEyeDepth - sampleEyeDepth;
            float rejectWeight = 1.0 - smoothstep(_LayeredDistortionDepthParams.y, _LayeredDistortionDepthParams.z, frontDelta);
            q = lerp(p, q, rejectWeight);
        #endif

            float2 sampleUV = q * _LayeredSourceColorScale.xy + _LayeredSourceColorScale.zw;
            float3 warped = SAMPLE_TEXTURE2D_X(_LayeredSourceColorTex, sampler_LinearClamp, UnityStereoTransformScreenSpaceTex(sampleUV)).rgb;
            return half4(warped, original.a);
        }
        ENDHLSL

        Pass
        {
            Name "LayeredVFXDistortionCopyColor"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragCopyColor
            ENDHLSL
        }

        Pass
        {
            Name "LayeredVFXDistortionApply"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragApplyDistortion
            ENDHLSL
        }
    }
}
