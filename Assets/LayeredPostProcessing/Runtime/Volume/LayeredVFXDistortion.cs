using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Nova.LayeredPostProcessing
{
    [Serializable]
    public sealed class LayeredDistortionTargetParameter : VolumeParameter<LayeredDistortionTarget>
    {
        public LayeredDistortionTargetParameter(LayeredDistortionTarget value, bool overrideState = false)
            : base(value, overrideState)
        {
        }
    }

    /// <summary>
    /// 屏幕空间热扭曲 Volume 组件（通道 3）。
    /// 遵循 URP 原生激活约定：未添加到 Volume 或 Scale 为 0 时自动休眠，不分配任何扭曲与临时背景纹理。
    /// </summary>
    [Serializable]
    [VolumeComponentMenuForRenderPipeline("Nova/Layered VFX/Distortion", typeof(UniversalRenderPipeline))]
    public sealed class LayeredVFXDistortion : VolumeComponent, IPostProcessComponent
    {
        [Tooltip("全局热扭曲强度乘数。为 0 时整条热扭曲通道自动跳过，不产生额外临时纹理开销。")]
        public MinFloatParameter Scale = new MinFloatParameter(0f, 0f);

        [Tooltip("SceneAndVFX：先合成再扭曲（热浪连发光特效一起弯曲）；SceneOnly：先扭曲场景再合成特效（保持特效轮廓稳定）。")]
        public LayeredDistortionTargetParameter Target = new LayeredDistortionTargetParameter(LayeredDistortionTarget.SceneAndVFX);

        [Tooltip("单像素最大 UV 偏移上限（经归一化 tanh 软限幅，防止多层热浪叠加撕裂画面）。")]
        public ClampedFloatParameter MaxDistortionUV = new ClampedFloatParameter(0.04f, 0f, 0.25f);

        [Tooltip("开启前景深度保护（自动启用双边重建与前景采样拒绝），防止热浪把近处立柱或角色轮廓拉入扭曲区。")]
        public BoolParameter DepthReject = new BoolParameter(true);

        public bool IsActive()
        {
            return active && Scale.value > 1e-5f && MaxDistortionUV.value > 1e-6f;
        }

        public bool IsTileCompatible()
        {
            return false;
        }
    }
}
