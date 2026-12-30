using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Nova.LayeredPostProcessing
{
    [Serializable]
    public sealed class LayeredBloomDownscaleParameter : VolumeParameter<LayeredBloomDownscaleMode>
    {
        public LayeredBloomDownscaleParameter(LayeredBloomDownscaleMode value, bool overrideState = false)
            : base(value, overrideState)
        {
        }
    }

    /// <summary>
    /// 特效专属独立 Bloom Volume 组件（完全隔离场景原生 Bloom 参数，面板结构与 URP 原生 Bloom 对齐）。
    /// 遵循 URP 原生激活约定：Intensity > 0 时激活，为 0 时跳过整条 Bloom 链但仍保留特效本体合成。
    /// </summary>
    [Serializable]
    [VolumeComponentMenuForRenderPipeline("Nova/Layered VFX/Bloom", typeof(UniversalRenderPipeline))]
    public sealed class LayeredVFXBloom : VolumeComponent, IPostProcessComponent
    {
        [Tooltip("特效独立 Bloom 强度。为 0 时自动跳过整条 Bloom Mip 链。")]
        public MinFloatParameter Intensity = new MinFloatParameter(0f, 0f);

        [Tooltip("泛光提取阈值（Gamma 面板语义，运行时按 GammaToLinearSpace 转为线性阈值）。")]
        public MinFloatParameter Threshold = new MinFloatParameter(1.0f, 0f);

        [Tooltip("扩散半径权重，运行时按 URP 约定映射至 [0.05, 0.95]。")]
        public ClampedFloatParameter Scatter = new ClampedFloatParameter(0.7f, 0f, 1f);

        [Tooltip("特效 Bloom 叠加着色（按线性空间应用一次）。")]
        public ColorParameter Tint = new ColorParameter(Color.white, false, false, true);

        [Tooltip("预过滤亮度上限，仅作用于光晕提取，防止极端高能粒子把全屏炸白。")]
        public MinFloatParameter ClampMax = new MinFloatParameter(65472f, 1f);

        [Tooltip("开启时使用高质量滤波（4-tap Karis 预过滤 + 13-tap 降采样 + 9-tap Tent 升采样）；关闭时使用轻量 Dual Kawase 滤波。")]
        public BoolParameter HighQualityFiltering = new BoolParameter(true);

        [Tooltip("预过滤起始分辨率倍率，默认 Half（半分辨率）。")]
        public LayeredBloomDownscaleParameter Downscale = new LayeredBloomDownscaleParameter(LayeredBloomDownscaleMode.Half);

        [Tooltip("最大 Mip 迭代层级，运行时受分辨率下限 (>= 2px) 自动钳位。")]
        public ClampedIntParameter MaxIterations = new ClampedIntParameter(5, 1, 8);

        public bool IsActive()
        {
            return active && Intensity.value > 1e-4f && MaxIterations.value > 0;
        }

        public bool IsTileCompatible()
        {
            return false;
        }
    }
}
