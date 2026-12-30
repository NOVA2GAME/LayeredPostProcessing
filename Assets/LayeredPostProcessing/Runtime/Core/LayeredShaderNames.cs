using UnityEngine;
using UnityEngine.Rendering;

namespace Nova.LayeredPostProcessing
{
    /// <summary>
    /// 集中管理插件内置 Hidden Shader、模板 Shader、LightMode 标签与着色器属性 ID。
    /// </summary>
    public static class LayeredShaderNames
    {
        public const string BloomShader = "Hidden/Nova/LayeredPostProcessing/Bloom";
        public const string CompositeShader = "Hidden/Nova/LayeredPostProcessing/Composite";
        public const string DistortionShader = "Hidden/Nova/LayeredPostProcessing/Distortion";
        public const string SeedDepthShader = "Hidden/Nova/LayeredPostProcessing/SeedDepth";

        public const string VFXColorTemplateShader = "Nova/LayeredPostProcessing/VFXColorTemplate";
        public const string VFXDistortionTemplateShader = "Nova/LayeredPostProcessing/VFXDistortionTemplate";
        public const string VFXDualPassTemplateShader = "Nova/LayeredPostProcessing/VFXDualPassTemplate";

        public const string VFXColorLightMode = "VFXColor";
        public const string VFXDistortionLightMode = "VFXDistortion";

        public const string DefaultVFXLayerName = "LayeredVFX";

        public static readonly ShaderTagId VFXColorTagId = new ShaderTagId(VFXColorLightMode);
        public static readonly ShaderTagId VFXDistortionTagId = new ShaderTagId(VFXDistortionLightMode);
        public static readonly ShaderTagId UniversalForwardTagId = new ShaderTagId("UniversalForward");
        public static readonly ShaderTagId UniversalForwardOnlyTagId = new ShaderTagId("UniversalForwardOnly");
        public static readonly ShaderTagId SRPDefaultUnlitTagId = new ShaderTagId("SRPDefaultUnlit");

        public static readonly int BlitTextureId = Shader.PropertyToID("_BlitTexture");
        public static readonly int BlitScaleBiasId = Shader.PropertyToID("_BlitScaleBias");

        public static readonly int BloomParamsId = Shader.PropertyToID("_LayeredBloomParams");
        public static readonly int BloomTexelSizeId = Shader.PropertyToID("_LayeredBloomTexelSize");
        public static readonly int BloomSourceTexId = Shader.PropertyToID("_LayeredBloomSourceTex");
        public static readonly int BloomSourceScaleId = Shader.PropertyToID("_LayeredBloomSourceScale");
        public static readonly int BloomLowMipTexId = Shader.PropertyToID("_LayeredBloomLowMipTex");
        public static readonly int BloomLowMipScaleId = Shader.PropertyToID("_LayeredBloomLowMipScale");
        public static readonly int BloomHighMipTexId = Shader.PropertyToID("_LayeredBloomHighMipTex");
        public static readonly int BloomHighMipScaleId = Shader.PropertyToID("_LayeredBloomHighMipScale");
        public static readonly int BloomTintIntensityId = Shader.PropertyToID("_LayeredBloomTintIntensity");

        public static readonly int VFXColorTexId = Shader.PropertyToID("_LayeredVFXColorTex");
        public static readonly int VFXColorScaleId = Shader.PropertyToID("_LayeredVFXColorScale");
        public static readonly int VFXBloomTexId = Shader.PropertyToID("_LayeredVFXBloomTex");
        public static readonly int VFXBloomScaleId = Shader.PropertyToID("_LayeredVFXBloomScale");
        public static readonly int SourceColorTexId = Shader.PropertyToID("_LayeredSourceColorTex");
        public static readonly int SourceColorScaleId = Shader.PropertyToID("_LayeredSourceColorScale");
        public static readonly int CompositeParamsId = Shader.PropertyToID("_LayeredCompositeParams");
        public static readonly int ToneMappingParamsId = Shader.PropertyToID("_LayeredToneMappingParams");
        public static readonly int ColorAdjustmentsParamsId = Shader.PropertyToID("_LayeredColorAdjustmentsParams");
        public static readonly int ColorFilterId = Shader.PropertyToID("_LayeredColorFilter");

        public static readonly int DistortionTexId = Shader.PropertyToID("_LayeredDistortionTex");
        public static readonly int DistortionScaleId = Shader.PropertyToID("_LayeredDistortionScale");
        public static readonly int DistortionTexelSizeId = Shader.PropertyToID("_LayeredDistortionTexelSize");
        public static readonly int DistortionParamsId = Shader.PropertyToID("_LayeredDistortionParams");
        public static readonly int DistortionDepthParamsId = Shader.PropertyToID("_LayeredDistortionDepthParams");
        public static readonly int DistortionClampBoundsId = Shader.PropertyToID("_LayeredDistortionClampBounds");
        public static readonly int DepthTexScaleId = Shader.PropertyToID("_LayeredDepthTexScale");
        public static readonly int SeedDepthTexelSizeId = Shader.PropertyToID("_LayeredSeedDepthTexelSize");
        public static readonly int SeedDepthSourceSizeId = Shader.PropertyToID("_LayeredSeedDepthSourceSize");

        public static readonly int ScreenParamsId = Shader.PropertyToID("_ScreenParams");
        public static readonly int ScaledScreenParamsId = Shader.PropertyToID("_ScaledScreenParams");
        public static readonly int ScreenSizeId = Shader.PropertyToID("_ScreenSize");

        public static readonly int CaptureUseSampledDepthId = Shader.PropertyToID("_LayeredUseSampledDepth");

        public const string KeywordBloomHighQualityPrefilter = "_LAYERED_BLOOM_HQ_PREFILTER";
        public const string KeywordDistortionBilateral = "_LAYERED_DISTORTION_BILATERAL";
        public const string KeywordDistortionDepthReject = "_LAYERED_DISTORTION_DEPTH_REJECT";
    }
}
