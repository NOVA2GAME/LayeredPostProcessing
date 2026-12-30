using Nova.LayeredPostProcessing;

namespace Nova.LayeredPostProcessingLab
{
    public enum LayeredLabGroup
    {
        Scene,
        Bloom,
        Distortion,
        Protection,
        Coverage,
        Occlusion,
        Tone,
        ColorAdjust,
        Channels,
        Camera
    }

    // 每个按钮都是完整预设，所有组共享同一套基线，禁止从上一次选择增量修改。
    public sealed class LayeredValidationCase
    {
        public LayeredLabGroup Group { get; }
        public string Label { get; }
        public int Scenario { get; }
        public bool Color { get; }
        public bool Distortion { get; }
        public float Intensity { get; }
        public LayeredDistortionTarget Target { get; }
        public LayeredVFXToneMappingMode Tone { get; }
        public bool HighQualityBloom { get; }
        public bool Bilateral { get; }
        public bool Reject { get; }
        public int Layers { get; }
        public bool AddSpark { get; }
        public bool Foreground { get; }
        public bool SoftEdge { get; }
        public bool PostProcessing { get; }
        public bool Fxaa { get; }
        public float PostExposure { get; }
        public float Contrast { get; }
        public float Saturation { get; }
        public UnityEngine.Color ColorFilter { get; }

        internal LayeredValidationCase(LayeredLabGroup group, string label, int scenario = 2,
            bool color = true, bool distortion = false, float intensity = 1.6f,
            LayeredDistortionTarget target = LayeredDistortionTarget.SceneAndVFX,
            LayeredVFXToneMappingMode tone = LayeredVFXToneMappingMode.Neutral,
            bool highQualityBloom = true,
            bool bilateral = true, bool reject = true, int layers = 0, bool addSpark = false,
            bool foreground = false, bool softEdge = false, bool postProcessing = true, bool fxaa = false,
            float postExposure = 0f, float contrast = 0f, float saturation = 0f, UnityEngine.Color? colorFilter = null)
        {
            Group = group;
            Label = label;
            Scenario = scenario;
            Color = color;
            Distortion = distortion;
            Intensity = color ? intensity : 0f;
            Target = target;
            Tone = tone;
            HighQualityBloom = highQualityBloom;
            Bilateral = bilateral;
            Reject = reject;
            Layers = layers;
            AddSpark = addSpark;
            Foreground = foreground;
            SoftEdge = softEdge;
            PostProcessing = postProcessing;
            Fxaa = fxaa;
            PostExposure = postExposure;
            Contrast = contrast;
            Saturation = saturation;
            ColorFilter = colorFilter ?? UnityEngine.Color.white;
        }

        internal LayeredFrameSettings Configure(LayeredFrameSettings settings)
        {
            // 使用统一输入放大各组的观察差异。只改当前相机的局部快照，绝不写回场景 Volume 资产。
            settings.VfxColorResolution = LayeredResolutionScale.Full;
            settings.EnableBloom = Intensity > 0f;
            settings.BloomIntensity = Intensity;
            settings.BloomThreshold = 0.85f;
            settings.BloomScatter = 0.85f;
            settings.BloomDownscale = LayeredBloomDownscaleMode.Half;
            settings.BloomMaxIterations = 6;
            settings.BloomHighQualityFiltering = HighQualityBloom;

            bool hasColorAdjust = UnityEngine.Mathf.Abs(PostExposure) > 1e-5f
                || UnityEngine.Mathf.Abs(Contrast) > 1e-5f
                || UnityEngine.Mathf.Abs(Saturation) > 1e-5f
                || ColorFilter != UnityEngine.Color.white;
            settings.EnableColorAdjustments = hasColorAdjust;
            settings.PostExposure = PostExposure;
            settings.Contrast = Contrast;
            settings.Saturation = Saturation;
            settings.ColorFilter = ColorFilter;

            settings.ToneMappingMode = Tone;

            settings.EnableDistortion = Distortion;
            settings.DistortionTarget = Target;
            settings.DistortionScale = Distortion ? 2.6f : 0f;
            settings.MaxDistortionUV = 0.08f;
            settings.DistortionResolution = Group == LayeredLabGroup.Protection
                ? LayeredResolutionScale.Quarter
                : LayeredResolutionScale.Half;
            settings.EnableBilateralUpsample = Bilateral;
            settings.EnableDepthReject = Reject;
            return settings;
        }
    }

    internal static class LayeredValidationMatrix
    {
        internal static readonly (string Title, string Hint, LayeredValidationCase[] Cases)[] Rows =
        {
            ("跨场景一致性", "看左右两颗火球。切换场景，左边随曝光和泛光变化，右边保持同一套参数。",
                new LayeredValidationCase[]
                {
                    new(LayeredLabGroup.Scene, "A 冷夜", scenario: 0),
                    new(LayeredLabGroup.Scene, "B 暖昼", scenario: 1),
                    new(LayeredLabGroup.Scene, "C 中性")
                }),
            ("独立 Bloom", "看火球外沿和细小火星。关闭光晕仍保留本体，标准与 Kawase 的强度相同。",
                new LayeredValidationCase[]
                {
                    new(LayeredLabGroup.Bloom, "关闭", intensity: 0f),
                    new(LayeredLabGroup.Bloom, "标准"),
                    new(LayeredLabGroup.Bloom, "增强", intensity: 5f),
                    new(LayeredLabGroup.Bloom, "Kawase", highQualityBloom: false)
                }),
            ("热扭曲范围", "看穿过格线的橙色光束。仅背景时光束笔直，一起扭曲时光束和格线同时弯曲。",
                new LayeredValidationCase[]
                {
                    new(LayeredLabGroup.Distortion, "无扭曲"),
                    new(LayeredLabGroup.Distortion, "仅背景", distortion: true, target: LayeredDistortionTarget.SceneOnly),
                    new(LayeredLabGroup.Distortion, "一起扭曲", distortion: true)
                }),
            ("前景保护", "看柱子两侧的拖影。重建抑制低分辨率偏移越界，拒绝采样防止拉入近景。",
                new LayeredValidationCase[]
                {
                    new(LayeredLabGroup.Protection, "关闭", color: false, distortion: true, bilateral: false, reject: false),
                    new(LayeredLabGroup.Protection, "重建", color: false, distortion: true, reject: false),
                    new(LayeredLabGroup.Protection, "拒绝", color: false, distortion: true, bilateral: false),
                    new(LayeredLabGroup.Protection, "两者", color: false, distortion: true)
                }),
            ("覆盖率与加法", "看白色方片重叠区。两层覆盖率为 75%，加入火星后，背景不应变暗。",
                new LayeredValidationCase[]
                {
                    new(LayeredLabGroup.Coverage, "单层 50%", layers: 1, intensity: 0f, tone: LayeredVFXToneMappingMode.None),
                    new(LayeredLabGroup.Coverage, "双层 75%", layers: 2, intensity: 0f, tone: LayeredVFXToneMappingMode.None),
                    new(LayeredLabGroup.Coverage, "加火星", layers: 2, addSpark: true, intensity: 0f, tone: LayeredVFXToneMappingMode.None)
                }),
            ("遮挡与软交界", "看柱子和火球的交界。柱在前时遮住火球，接近火球背面时粒子逐渐淡出。",
                new LayeredValidationCase[]
                {
                    new(LayeredLabGroup.Occlusion, "柱在后", intensity: 0f),
                    new(LayeredLabGroup.Occlusion, "柱在前", foreground: true, intensity: 0f),
                    new(LayeredLabGroup.Occlusion, "软交界", softEdge: true, intensity: 0f)
                }),
            ("固定色调映射", "看火芯和外圈的颜色层次。此组固定曝光、关闭独立光晕，只改变特效映射。",
                new LayeredValidationCase[]
                {
                    new(LayeredLabGroup.Tone, "直出", intensity: 0f, tone: LayeredVFXToneMappingMode.None),
                    new(LayeredLabGroup.Tone, "中性", intensity: 0f),
                    new(LayeredLabGroup.Tone, "ACES", intensity: 0f, tone: LayeredVFXToneMappingMode.ACES),
                    new(LayeredLabGroup.Tone, "软压缩", intensity: 0f, tone: LayeredVFXToneMappingMode.SoftClip)
                }),
            ("独立调色", "看火球整体亮度、饱和度与氛围滤色。黑底严格保持为 0，零额外绘制开销。",
                new LayeredValidationCase[]
                {
                    new(LayeredLabGroup.ColorAdjust, "原色"),
                    new(LayeredLabGroup.ColorAdjust, "压暗", postExposure: -0.8f),
                    new(LayeredLabGroup.ColorAdjust, "去饱和", saturation: -100f),
                    new(LayeredLabGroup.ColorAdjust, "冷滤色", colorFilter: new UnityEngine.Color(0.35f, 0.85f, 1f, 1f))
                }),
            ("通道与旁路", "同一机位切换通道。空帧只有背景，来回切换时不应残留光晕或扭曲。",
                new LayeredValidationCase[]
                {
                    new(LayeredLabGroup.Channels, "空帧", color: false),
                    new(LayeredLabGroup.Channels, "仅颜色"),
                    new(LayeredLabGroup.Channels, "仅扭曲", color: false, distortion: true),
                    new(LayeredLabGroup.Channels, "两路", distortion: true)
                }),
            ("相机后处理", "仅开启热浪。三种相机状态都应保留扭曲的网格，检查是否黑屏或漏画。",
                new LayeredValidationCase[]
                {
                    new(LayeredLabGroup.Camera, "关闭", color: false, distortion: true, postProcessing: false),
                    new(LayeredLabGroup.Camera, "开启", color: false, distortion: true),
                    new(LayeredLabGroup.Camera, "加 FXAA", color: false, distortion: true, fxaa: true)
                })
        };
    }
}
