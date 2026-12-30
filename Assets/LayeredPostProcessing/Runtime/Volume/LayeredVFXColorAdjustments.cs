using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Nova.LayeredPostProcessing
{
    /// <summary>
    /// 特效独立调色 Volume 组件（参数手感对齐 URP 原生 ColorAdjustments，零额外 RT 与 DrawCall）。
    /// 在特效独立色调映射之前作用于 (V + B)，严格保持 0 -> 0 不抬升空背景亮度。
    /// </summary>
    [Serializable]
    [VolumeComponentMenuForRenderPipeline("Nova/Layered VFX/Color Adjustments", typeof(UniversalRenderPipeline))]
    public sealed class LayeredVFXColorAdjustments : VolumeComponent, IPostProcessComponent
    {
        [Tooltip("以 EV 为单位调节特效整体曝光亮度（例如夜景压暗 -0.3 EV）；在独立色调映射之前生效。")]
        public FloatParameter PostExposure = new FloatParameter(0f);

        [Tooltip("调节特效明暗对比度（-100 ~ 100），以中灰为枢轴并连续保持纯黑为 0。")]
        public ClampedFloatParameter Contrast = new ClampedFloatParameter(0f, -100f, 100f);

        [Tooltip("对特效整体乘算线性滤色，用于微调关卡氛围而不受主场景 LUT 污染。")]
        public ColorParameter ColorFilter = new ColorParameter(Color.white, true, false, true);

        [Tooltip("调节特效整体色彩饱和度（-100 为去色灰度，0 为原色，100 为双倍饱和）。")]
        public ClampedFloatParameter Saturation = new ClampedFloatParameter(0f, -100f, 100f);

        public bool IsActive()
        {
            return active && (
                Mathf.Abs(PostExposure.value) > 1e-5f
                || Mathf.Abs(Contrast.value) > 1e-5f
                || ColorFilter.value != Color.white
                || Mathf.Abs(Saturation.value) > 1e-5f);
        }

        public bool IsTileCompatible()
        {
            return false;
        }
    }
}
