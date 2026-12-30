Shader "Hidden/Nova/LayeredPostProcessing/SeedDepth"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite On
        ZTest Always
        ColorMask 0

        HLSLINCLUDE
        #pragma target 3.5

        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

        float4 _LayeredDepthTexScale;
        float4 _LayeredSeedDepthTexelSize;  // xy: 目标离屏深度纹素尺寸 (1/dstW, 1/dstH), zw: (dstW, dstH)
        float4 _LayeredSeedDepthSourceSize; // xy: 源场景深度尺寸 (srcW, srcH), zw: (1/srcW, 1/srcH)

        // Pass 0：全分辨率 1:1 点采样无损还原场景原始深度至私有深度缓冲
        float FragSeedDepthPoint(Varyings input) : SV_Depth
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 depthUV = saturate(input.texcoord) * _LayeredDepthTexScale.xy + _LayeredDepthTexScale.zw;
            return SAMPLE_TEXTURE2D_X(_CameraDepthTexture, sampler_PointClamp, UnityStereoTransformScreenSpaceTex(depthUV)).r;
        }

        // Pass 1：降分辨率保守最近深度归约
        // 按目标像素精确映射对应的全部源深度像素区间（Half 2x2、ThreeQuarter/奇数尺寸精确覆盖、Quarter 完整 4x4+），
        // 避免固定边界偏移漏掉 1 像素宽细前景遮挡物。
        float FragSeedDepthClosest(Varyings input) : SV_Depth
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

            float2 dstSize = max(_LayeredSeedDepthTexelSize.zw, float2(1.0, 1.0));
            float2 invDstSize = _LayeredSeedDepthTexelSize.xy;
            float2 srcSize = max(_LayeredSeedDepthSourceSize.xy, float2(1.0, 1.0));
            float2 invSrcSize = _LayeredSeedDepthSourceSize.zw;

            int2 dstMaxBound = int2(dstSize) - int2(1, 1);
            int2 srcMaxBound = int2(srcSize) - int2(1, 1);
            int2 dstPixel = clamp((int2)floor(saturate(input.texcoord) * dstSize), int2(0, 0), dstMaxBound);

            float2 uvMin = float2(dstPixel) * invDstSize;
            float2 uvMax = float2(dstPixel + int2(1, 1)) * invDstSize;

            int2 srcMin = clamp((int2)floor(uvMin * srcSize + 1e-5), int2(0, 0), srcMaxBound);
            int2 srcMax = clamp((int2)ceil(uvMax * srcSize - 1e-5) - int2(1, 1), srcMin, srcMaxBound);
            srcMax = min(srcMax, srcMin + int2(4, 4));

        #if UNITY_REVERSED_Z
            float closest = 0.0;
        #else
            float closest = 1.0;
        #endif

            for (int dy = 0; dy < 5; dy++)
            {
                int sy = srcMin.y + dy;
                if (sy > srcMax.y)
                {
                    break;
                }

                for (int dx = 0; dx < 5; dx++)
                {
                    int sx = srcMin.x + dx;
                    if (sx > srcMax.x)
                    {
                        break;
                    }

                    float2 sampleUV = (float2(sx, sy) + 0.5) * invSrcSize;
                    float2 depthUV = sampleUV * _LayeredDepthTexScale.xy + _LayeredDepthTexScale.zw;
                    float d = SAMPLE_TEXTURE2D_X(_CameraDepthTexture, sampler_PointClamp, UnityStereoTransformScreenSpaceTex(depthUV)).r;

                #if UNITY_REVERSED_Z
                    closest = max(closest, d);
                #else
                    closest = min(closest, d);
                #endif
                }
            }

            return closest;
        }
        ENDHLSL

        Pass
        {
            Name "LayeredVFXSeedDepthPoint"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragSeedDepthPoint
            ENDHLSL
        }

        Pass
        {
            Name "LayeredVFXSeedDepthClosest"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragSeedDepthClosest
            ENDHLSL
        }
    }
}
