namespace Nova.LayeredPostProcessing
{
    /// <summary>
    /// 离屏纹理相对相机渲染尺寸的分辨率缩放档位。
    /// </summary>
    public enum LayeredResolutionScale
    {
        Full = 0,
        ThreeQuarter = 1,
        Half = 2,
        Quarter = 3
    }

    /// <summary>
    /// 特效独立 Bloom 预过滤起始降采样倍率。
    /// </summary>
    public enum LayeredBloomDownscaleMode
    {
        Half = 0,
        Quarter = 1
    }

    /// <summary>
    /// 特效专属固定色调映射模式，完全独立于场景 Volume 的曝光与调色。
    /// </summary>
    public enum LayeredVFXToneMappingMode
    {
        None = 0,
        Neutral = 1,
        ACES = 2,
        SoftClip = 3
    }

    /// <summary>
    /// 屏幕空间热扭曲的作用范围。
    /// </summary>
    public enum LayeredDistortionTarget
    {
        /// <summary>
        /// 先合成场景与特效，再统一扭曲（冲击波同时扭曲火焰与光晕）。
        /// </summary>
        SceneAndVFX = 0,

        /// <summary>
        /// 先扭曲场景背景，再将特效合成到扭曲后的背景上（保持特效本体轮廓稳定）。
        /// </summary>
        SceneOnly = 1
    }

    /// <summary>
    /// 离屏特效通道的帧内调度路径分类，供诊断与 Lab 回归校验使用。
    /// </summary>
    public enum LayeredExecutionPathKind
    {
        Bypassed = 0,
        ColorOnlyDirectBlend = 1,
        DistortionOnly = 2,
        ColorAndDistortionSceneAndVFX = 3,
        ColorAndDistortionSceneOnly = 4,
        FallbackColorOnlyUnreadableBackground = 5,
        Incompatible = 6
    }

    /// <summary>
    /// 离屏特效合回主画面时的混合模式。
    /// </summary>
    public enum LayeredCompositeBlendMode
    {
        /// <summary>
        /// 精确覆盖率合成（C = F + S * (1 - A)），同时支持半透明遮挡与分离 Alpha 的加法发光粒子。
        /// </summary>
        Coverage = 0,

        /// <summary>
        /// 纯加法发光兼容模式（C = F + S，忽略离屏 Alpha），兼容未分离 Alpha 的老式 Additive 粒子，零黑边、零改 Shader。
        /// </summary>
        AdditiveOnly = 1
    }

    /// <summary>
    /// 通道 2 模板 Shader 的覆盖率混合预设。
    /// </summary>
    public enum LayeredColorBlendPreset
    {
        AlphaBlend = 0,
        PremultipliedAlpha = 1,
        AdditiveAlpha = 2,
        Additive = 3,
        OpaqueCutout = 4
    }
}
