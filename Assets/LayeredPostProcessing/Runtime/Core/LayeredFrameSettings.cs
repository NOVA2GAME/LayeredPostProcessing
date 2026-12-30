using UnityEngine;
using UnityEngine.Rendering;

namespace Nova.LayeredPostProcessing
{
    /// <summary>
    /// 帧级只读渲染参数快照，由 Feature 管线配置与当前相机 URP VolumeStack 中的独立特效组件共同生成。
    /// </summary>
    public struct LayeredFrameSettings
    {
        public LayeredResolutionScale VfxColorResolution;
        public LayeredCompositeBlendMode CompositeBlendMode;

        public bool EnableBloom;
        public LayeredBloomDownscaleMode BloomDownscale;
        public float BloomThreshold;
        public float BloomSoftKnee;
        public float BloomClampMax;
        public float BloomIntensity;
        public float BloomScatter;
        public Color BloomTint;
        public int BloomMaxIterations;
        public bool BloomHighQualityFiltering;

        public bool EnableColorAdjustments;
        public float PostExposure;
        public float Contrast;
        public Color ColorFilter;
        public float Saturation;

        public LayeredVFXToneMappingMode ToneMappingMode;
        public float SoftClipKnee;

        public bool EnableDistortion;
        public LayeredDistortionTarget DistortionTarget;
        public LayeredResolutionScale DistortionResolution;
        public float DistortionScale;
        public float MaxDistortionUV;
        public float EdgeFadeWidth;
        public bool EnableBilateralUpsample;
        public float BilateralDepthSigma;
        public bool EnableDepthReject;
        public float DepthRejectToleranceMin;
        public float DepthRejectToleranceMax;

        public bool IsBloomActive => EnableBloom && BloomIntensity > 1e-4f && BloomMaxIterations > 0;

        public bool IsColorAdjustmentsActive => EnableColorAdjustments && (
            Mathf.Abs(PostExposure) > 1e-5f
            || Mathf.Abs(Contrast) > 1e-5f
            || ColorFilter != Color.white
            || Mathf.Abs(Saturation) > 1e-5f);

        public bool IsDistortionActive => EnableDistortion && DistortionScale > 1e-5f && MaxDistortionUV > 1e-6f;

        /// <summary>
        /// 返回无额外 Volume 激活时的安全默认快照（仅捕获并合成特效本体，不执行 Bloom、色调映射或扭曲）。
        /// </summary>
        public static LayeredFrameSettings CreateDefault(
            LayeredResolutionScale colorResolution = LayeredResolutionScale.Full,
            LayeredCompositeBlendMode compositeBlendMode = LayeredCompositeBlendMode.Coverage)
        {
            return new LayeredFrameSettings
            {
                VfxColorResolution = colorResolution,
                CompositeBlendMode = compositeBlendMode,

                EnableBloom = false,
                BloomDownscale = LayeredBloomDownscaleMode.Half,
                BloomThreshold = 1.0f,
                BloomSoftKnee = 0.5f,
                BloomClampMax = 65472f,
                BloomIntensity = 0f,
                BloomScatter = 0.7f,
                BloomTint = Color.white,
                BloomMaxIterations = 5,
                BloomHighQualityFiltering = true,

                EnableColorAdjustments = false,
                PostExposure = 0f,
                Contrast = 0f,
                ColorFilter = Color.white,
                Saturation = 0f,

                ToneMappingMode = LayeredVFXToneMappingMode.None,
                SoftClipKnee = 0.8f,

                EnableDistortion = false,
                DistortionTarget = LayeredDistortionTarget.SceneAndVFX,
                DistortionResolution = LayeredResolutionScale.Half,
                DistortionScale = 0f,
                MaxDistortionUV = 0.04f,
                EdgeFadeWidth = 0.05f,
                EnableBilateralUpsample = true,
                BilateralDepthSigma = 0.5f,
                EnableDepthReject = true,
                DepthRejectToleranceMin = 0.05f,
                DepthRejectToleranceMax = 0.25f
            };
        }

        /// <summary>
        /// 从当前相机的 URP VolumeStack 读取三个独立组件，汇总并钳位本帧有效渲染参数。
        /// </summary>
        public static LayeredFrameSettings FromVolumeStack(
            VolumeStack stack,
            LayeredResolutionScale colorResolution,
            LayeredCompositeBlendMode compositeBlendMode = LayeredCompositeBlendMode.Coverage)
        {
            LayeredFrameSettings settings = CreateDefault(colorResolution, compositeBlendMode);
            if (stack == null)
            {
                return settings;
            }

            LayeredVFXBloom bloom = stack.GetComponent<LayeredVFXBloom>();
            if (bloom != null)
            {
                settings.EnableBloom = bloom.IsActive();
                settings.BloomDownscale = bloom.Downscale.value;
                settings.BloomThreshold = Mathf.Max(0f, bloom.Threshold.value);
                // 与 URP 原生 Bloom 一致，内部固定软膝过渡宽度 0.5
                settings.BloomSoftKnee = 0.5f;
                settings.BloomClampMax = Mathf.Max(1f, bloom.ClampMax.value);
                settings.BloomIntensity = Mathf.Max(0f, bloom.Intensity.value);
                settings.BloomScatter = Mathf.Clamp01(bloom.Scatter.value);
                settings.BloomTint = bloom.Tint.value;
                settings.BloomMaxIterations = Mathf.Clamp(bloom.MaxIterations.value, 1, 8);
                settings.BloomHighQualityFiltering = bloom.HighQualityFiltering.value;
            }

            LayeredVFXColorAdjustments colorAdjustments = stack.GetComponent<LayeredVFXColorAdjustments>();
            if (colorAdjustments != null && colorAdjustments.IsActive())
            {
                settings.EnableColorAdjustments = true;
                settings.PostExposure = Mathf.Clamp(colorAdjustments.PostExposure.value, -16f, 16f);
                settings.Contrast = Mathf.Clamp(colorAdjustments.Contrast.value, -100f, 100f);
                settings.ColorFilter = colorAdjustments.ColorFilter.value;
                settings.Saturation = Mathf.Clamp(colorAdjustments.Saturation.value, -100f, 100f);
            }

            LayeredVFXToneMapping toneMapping = stack.GetComponent<LayeredVFXToneMapping>();
            if (toneMapping != null && toneMapping.IsActive())
            {
                settings.ToneMappingMode = toneMapping.Mode.value;
                settings.SoftClipKnee = Mathf.Clamp(toneMapping.SoftClipKnee.value, 0.05f, 0.99f);
            }

            LayeredVFXDistortion distortion = stack.GetComponent<LayeredVFXDistortion>();
            if (distortion != null)
            {
                bool protectDepth = distortion.DepthReject.value;

                settings.EnableDistortion = distortion.IsActive();
                settings.DistortionTarget = distortion.Target.value;
                settings.DistortionResolution = LayeredResolutionScale.Half;
                settings.DistortionScale = Mathf.Max(0f, distortion.Scale.value);
                settings.MaxDistortionUV = Mathf.Clamp(distortion.MaxDistortionUV.value, 0f, 0.25f);
                settings.EdgeFadeWidth = 0.05f;
                settings.EnableBilateralUpsample = protectDepth;
                settings.BilateralDepthSigma = 0.5f;
                settings.EnableDepthReject = protectDepth;
                settings.DepthRejectToleranceMin = 0.05f;
                settings.DepthRejectToleranceMax = 0.25f;
            }

            return settings;
        }
    }
}
