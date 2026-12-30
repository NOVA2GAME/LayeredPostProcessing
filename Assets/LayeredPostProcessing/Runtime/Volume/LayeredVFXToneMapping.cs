using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Nova.LayeredPostProcessing
{
    [Serializable]
    public sealed class LayeredVFXToneMappingModeParameter : VolumeParameter<LayeredVFXToneMappingMode>
    {
        public LayeredVFXToneMappingModeParameter(LayeredVFXToneMappingMode value, bool overrideState = false)
            : base(value, overrideState)
        {
        }
    }

    /// <summary>
    /// 特效专属固定色调映射 Volume 组件（完全独立于场景曝光、LUT 与场景 Tonemapping）。
    /// 对合并后的特效颜色与独立光晕 (V + B) 执行固定映射，严格满足 T(0) = 0。
    /// </summary>
    [Serializable]
    [VolumeComponentMenuForRenderPipeline("Nova/Layered VFX/Tone Mapping", typeof(UniversalRenderPipeline))]
    public sealed class LayeredVFXToneMapping : VolumeComponent, IPostProcessComponent
    {
        [Tooltip("特效固定色调映射曲线；None 表示直接线性叠加。")]
        public LayeredVFXToneMappingModeParameter Mode = new LayeredVFXToneMappingModeParameter(LayeredVFXToneMappingMode.None);

        [Tooltip("仅 SoftClip 模式生效：亮部平滑压缩拐点 h ∈ (0, 1)，默认 0.8。")]
        public ClampedFloatParameter SoftClipKnee = new ClampedFloatParameter(0.8f, 0.05f, 0.99f);

        public bool IsActive()
        {
            return active && Mode.value != LayeredVFXToneMappingMode.None;
        }

        public bool IsTileCompatible()
        {
            return false;
        }
    }
}
