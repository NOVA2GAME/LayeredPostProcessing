Shader "Hidden/Nova/LayeredPostProcessing/Bloom"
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
        #pragma multi_compile_local _ _LAYERED_BLOOM_HQ_PREFILTER

        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

        TEXTURE2D_X(_LayeredBloomSourceTex);
        TEXTURE2D_X(_LayeredBloomLowMipTex);
        TEXTURE2D_X(_LayeredBloomHighMipTex);

        float4 _LayeredBloomParams;       // 依次为扩散权重、亮度上限、线性阈值和软过渡宽度
        float4 _LayeredBloomTexelSize;    // 前两项为纹素尺寸，后两项为宽高
        float4 _LayeredBloomSourceScale;  // 前两项为缩放，后两项为偏移
        float4 _LayeredBloomLowMipScale;
        float4 _LayeredBloomHighMipScale;

        #define BLOOM_SCATTER     _LayeredBloomParams.x
        #define BLOOM_CLAMP_MAX   _LayeredBloomParams.y
        #define BLOOM_THRESHOLD   _LayeredBloomParams.z
        #define BLOOM_SOFT_KNEE   _LayeredBloomParams.w

        // 使用渲染管线的位级检查，避免 FXC 将非有限值判断优化掉。
        float3 SanitizeBloomColor(float3 c)
        {
            float3 clean = float3(SanitizePositiveFinite(c.r), SanitizePositiveFinite(c.g), SanitizePositiveFinite(c.b));
            return min(clean, min(BLOOM_CLAMP_MAX, HALF_MAX));
        }

        float3 SampleSourceClamped(float2 uv)
        {
            float2 halfTexel = _LayeredBloomTexelSize.xy * 0.5;
            float2 safeUV = clamp(uv, halfTexel, 1.0 - halfTexel);
            float2 scaledUV = safeUV * _LayeredBloomSourceScale.xy + _LayeredBloomSourceScale.zw;
            float3 c = SAMPLE_TEXTURE2D_X(_LayeredBloomSourceTex, sampler_LinearClamp, UnityStereoTransformScreenSpaceTex(scaledUV)).rgb;
            return SanitizeBloomColor(c);
        }

        float3 SampleLowMipClamped(float2 uv)
        {
            float2 halfTexel = _LayeredBloomTexelSize.xy * 0.5;
            float2 safeUV = clamp(uv, halfTexel, 1.0 - halfTexel);
            float2 scaledUV = safeUV * _LayeredBloomLowMipScale.xy + _LayeredBloomLowMipScale.zw;
            return SAMPLE_TEXTURE2D_X(_LayeredBloomLowMipTex, sampler_LinearClamp, UnityStereoTransformScreenSpaceTex(scaledUV)).rgb;
        }

        float3 SampleHighMipClamped(float2 uv)
        {
            float2 scaledUV = saturate(uv) * _LayeredBloomHighMipScale.xy + _LayeredBloomHighMipScale.zw;
            return SAMPLE_TEXTURE2D_X(_LayeredBloomHighMipTex, sampler_LinearClamp, UnityStereoTransformScreenSpaceTex(scaledUV)).rgb;
        }

        float KarisWeight(float3 c)
        {
            float luma = max(c.r, max(c.g, c.b));
            return rcp(1.0 + luma);
        }

        float3 ApplySoftKneeThreshold(float3 color)
        {
            float brightness = max(color.r, max(color.g, color.b));
            float softness = clamp(brightness - BLOOM_THRESHOLD + BLOOM_SOFT_KNEE, 0.0, 2.0 * BLOOM_SOFT_KNEE);
            softness = (softness * softness) / (4.0 * BLOOM_SOFT_KNEE + 1e-4);
            float weight = max(brightness - BLOOM_THRESHOLD, softness) / max(brightness, 1e-4);
            return color * saturate(weight);
        }

        // Pass 0: 预过滤（可选 4-tap Karis 加权抑制萤火虫闪烁）
        half4 FragPrefilter(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 uv = input.texcoord;

        #if defined(_LAYERED_BLOOM_HQ_PREFILTER)
            float2 d = _LayeredBloomTexelSize.xy;
            float3 c0 = SampleSourceClamped(uv + float2(-d.x, -d.y));
            float3 c1 = SampleSourceClamped(uv + float2( d.x, -d.y));
            float3 c2 = SampleSourceClamped(uv + float2(-d.x,  d.y));
            float3 c3 = SampleSourceClamped(uv + float2( d.x,  d.y));

            float w0 = KarisWeight(c0);
            float w1 = KarisWeight(c1);
            float w2 = KarisWeight(c2);
            float w3 = KarisWeight(c3);

            float3 color = (c0 * w0 + c1 * w1 + c2 * w2 + c3 * w3) / max(w0 + w1 + w2 + w3, 1e-5);
        #else
            float3 color = SampleSourceClamped(uv);
        #endif

            color = ApplySoftKneeThreshold(color);
            return half4(color, 1.0h);
        }

        // Pass 1: HighQuality 13-tap 降采样
        half4 FragHqDownsample(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 uv = input.texcoord;
            float2 d = _LayeredBloomTexelSize.xy;

            float3 a = SampleSourceClamped(uv + float2(-2.0 * d.x,  2.0 * d.y));
            float3 b = SampleSourceClamped(uv + float2( 0.0,        2.0 * d.y));
            float3 c = SampleSourceClamped(uv + float2( 2.0 * d.x,  2.0 * d.y));

            float3 d0 = SampleSourceClamped(uv + float2(-2.0 * d.x, 0.0));
            float3 e  = SampleSourceClamped(uv);
            float3 f  = SampleSourceClamped(uv + float2( 2.0 * d.x, 0.0));

            float3 g = SampleSourceClamped(uv + float2(-2.0 * d.x, -2.0 * d.y));
            float3 h = SampleSourceClamped(uv + float2( 0.0,       -2.0 * d.y));
            float3 i = SampleSourceClamped(uv + float2( 2.0 * d.x, -2.0 * d.y));

            float3 j = SampleSourceClamped(uv + float2(-d.x,  d.y));
            float3 k = SampleSourceClamped(uv + float2( d.x,  d.y));
            float3 l = SampleSourceClamped(uv + float2(-d.x, -d.y));
            float3 m = SampleSourceClamped(uv + float2( d.x, -d.y));

            float3 result = e * 0.125;
            result += (a + c + g + i) * 0.03125;
            result += (b + d0 + f + h) * 0.0625;
            result += (j + k + l + m) * 0.125;

            return half4(max(result, 0.0), 1.0h);
        }

        // Pass 2: HighQuality 9-tap Tent 升采样 + Scatter 累加
        half4 FragHqUpsample(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 uv = input.texcoord;
            float2 d = _LayeredBloomTexelSize.xy;

            float3 a = SampleLowMipClamped(uv + float2(-d.x,  d.y));
            float3 b = SampleLowMipClamped(uv + float2( 0.0,  d.y));
            float3 c = SampleLowMipClamped(uv + float2( d.x,  d.y));

            float3 d0 = SampleLowMipClamped(uv + float2(-d.x, 0.0));
            float3 e  = SampleLowMipClamped(uv);
            float3 f  = SampleLowMipClamped(uv + float2( d.x, 0.0));

            float3 g = SampleLowMipClamped(uv + float2(-d.x, -d.y));
            float3 h = SampleLowMipClamped(uv + float2( 0.0, -d.y));
            float3 i = SampleLowMipClamped(uv + float2( d.x, -d.y));

            float3 lowMip = e * 4.0 + (b + d0 + f + h) * 2.0 + (a + c + g + i);
            lowMip *= (1.0 / 16.0);

            float3 highMip = SampleHighMipClamped(uv);
            float3 result = lerp(highMip, lowMip, BLOOM_SCATTER);
            return half4(max(result, 0.0), 1.0h);
        }

        // Pass 3: Performance Dual Kawase 5-tap 降采样
        half4 FragKawaseDownsample(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 uv = input.texcoord;
            float2 d = _LayeredBloomTexelSize.xy;

            float3 sum = SampleSourceClamped(uv) * 4.0;
            sum += SampleSourceClamped(uv + float2(-d.x, -d.y));
            sum += SampleSourceClamped(uv + float2( d.x, -d.y));
            sum += SampleSourceClamped(uv + float2(-d.x,  d.y));
            sum += SampleSourceClamped(uv + float2( d.x,  d.y));

            return half4(max(sum * 0.125, 0.0), 1.0h);
        }

        // Pass 4: Performance Dual Kawase 8-tap 升采样 + Scatter 累加
        half4 FragKawaseUpsample(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 uv = input.texcoord;
            float2 d = _LayeredBloomTexelSize.xy;

            float3 sum = SampleLowMipClamped(uv + float2(-2.0 * d.x, 0.0));
            sum += SampleLowMipClamped(uv + float2(-d.x,  d.y)) * 2.0;
            sum += SampleLowMipClamped(uv + float2( 0.0,  2.0 * d.y));
            sum += SampleLowMipClamped(uv + float2( d.x,  d.y)) * 2.0;
            sum += SampleLowMipClamped(uv + float2( 2.0 * d.x, 0.0));
            sum += SampleLowMipClamped(uv + float2( d.x, -d.y)) * 2.0;
            sum += SampleLowMipClamped(uv + float2( 0.0, -2.0 * d.y));
            sum += SampleLowMipClamped(uv + float2(-d.x, -d.y)) * 2.0;
            float3 lowMip = sum * (1.0 / 12.0);

            float3 highMip = SampleHighMipClamped(uv);
            float3 result = lerp(highMip, lowMip, BLOOM_SCATTER);
            return half4(max(result, 0.0), 1.0h);
        }
        ENDHLSL

        Pass
        {
            Name "LayeredVFXBloomPrefilter"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragPrefilter
            ENDHLSL
        }

        Pass
        {
            Name "LayeredVFXBloomHqDownsample"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragHqDownsample
            ENDHLSL
        }

        Pass
        {
            Name "LayeredVFXBloomHqUpsample"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragHqUpsample
            ENDHLSL
        }

        Pass
        {
            Name "LayeredVFXBloomKawaseDownsample"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragKawaseDownsample
            ENDHLSL
        }

        Pass
        {
            Name "LayeredVFXBloomKawaseUpsample"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragKawaseUpsample
            ENDHLSL
        }
    }
}
