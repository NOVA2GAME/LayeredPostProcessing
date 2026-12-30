using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Nova.LayeredPostProcessing
{
    /// <summary>
    /// Event 600：执行特效专属固定色调映射与覆盖率合成。
    /// - 仅颜色：直接硬件混合回 Camera（无临时纹理分配）；
    /// - SceneAndVFX：先于扭曲执行，将合成结果 C 写入单采样 SourceColorRT；
    /// - SceneOnly：晚于扭曲执行，读取已扭曲的场景色 SourceColorRT 并将最终结果写回 Camera。
    /// </summary>
    internal sealed class LayeredVFXCompositePass : ScriptableRenderPass
    {
        private const int PassDirectHardwareBlend = 0;
        private const int PassExplicitComposite = 1;
        private const int PassDebugContribution = 2;
        private const int PassDirectAdditiveBlend = 3;

        private const int DistortionPassCopyColor = 0;

        private readonly LayeredPostProcessingContext context;
        private readonly MaterialPropertyBlock resolveProperties = new MaterialPropertyBlock();

        public LayeredVFXCompositePass(LayeredPostProcessingContext context)
        {
            this.context = context;
            profilingSampler = new ProfilingSampler("LayeredVFX.Composite");
            renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;
        }

        public override void OnCameraSetup(CommandBuffer cmd, ref RenderingData renderingData)
        {
            ResetTarget();

            if (!context.HasColor)
            {
                return;
            }

            ref RenderTextureDescriptor cameraDesc = ref renderingData.cameraData.cameraTargetDescriptor;

            if (context.HasDistortion)
            {
                RenderTextureDescriptor tempDesc = LayeredRTUtility.CreateOffscreenDescriptor(
                    in cameraDesc,
                    cameraDesc.width,
                    cameraDesc.height,
                    cameraDesc.graphicsFormat,
                    1);

                RenderingUtils.ReAllocateIfNeeded(
                    ref context.SourceColorRT,
                    tempDesc,
                    FilterMode.Bilinear,
                    TextureWrapMode.Clamp,
                    name: "_LayeredSourceColorRT");

                // 当相机为 MSAA 且 SceneAndVFX 路径需显式读取背景时，预备单采样 Resolve 缓冲
                if (context.Settings.DistortionTarget == LayeredDistortionTarget.SceneAndVFX && cameraDesc.msaaSamples > 1)
                {
                    RenderingUtils.ReAllocateIfNeeded(
                        ref context.SecondaryColorRT,
                        tempDesc,
                        FilterMode.Bilinear,
                        TextureWrapMode.Clamp,
                        name: "_LayeredSecondaryColorRT");
                }
            }

            if (context.CaptureDebugVfxContribution)
            {
                RenderTextureDescriptor debugDesc = LayeredRTUtility.CreateOffscreenDescriptor(
                    in cameraDesc,
                    cameraDesc.width,
                    cameraDesc.height,
                    context.ColorFormat,
                    1);

                RenderingUtils.ReAllocateIfNeeded(
                    ref context.DebugVfxContributionRT,
                    debugDesc,
                    FilterMode.Point,
                    TextureWrapMode.Clamp,
                    name: "_LayeredDebugVfxContributionRT");
            }
        }

        public override void Execute(ScriptableRenderContext renderContext, ref RenderingData renderingData)
        {
            if (!context.HasColor || context.VfxColorRT == null || context.CompositeMaterial == null)
            {
                return;
            }

            CommandBuffer cmd = CommandBufferPool.Get();
            Material material = context.CompositeMaterial;
            // 在 Execute 阶段实时获取当前相机颜色句柄，防止 URP 主后处理 SwapBuffer 后句柄陈旧
            RTHandle cameraColor = renderingData.cameraData.renderer.cameraColorTargetHandle;

            ConfigureCompositeMaterial(material);

            int directPass = context.Settings.CompositeBlendMode == LayeredCompositeBlendMode.AdditiveOnly
                ? PassDirectAdditiveBlend
                : PassDirectHardwareBlend;

            try
            {
                using (new ProfilingScope(cmd, profilingSampler))
                {
                    if (context.CaptureDebugVfxContribution && context.DebugVfxContributionRT != null)
                    {
                        CoreUtils.SetRenderTarget(
                            cmd,
                            context.DebugVfxContributionRT,
                            RenderBufferLoadAction.DontCare,
                            RenderBufferStoreAction.Store,
                            ClearFlag.None,
                            Color.clear);
                        Blitter.BlitTexture(cmd, new Vector4(1f, 1f, 0f, 0f), material, PassDebugContribution);
                    }

                    // 路径 A：仅颜色，或因前序背景不可读已安全降级为仅颜色
                    if (!context.HasDistortion)
                    {
                        CoreUtils.SetRenderTarget(
                            cmd,
                            cameraColor,
                            RenderBufferLoadAction.Load,
                            RenderBufferStoreAction.Store,
                            ClearFlag.None,
                            Color.clear);
                        Blitter.BlitTexture(cmd, new Vector4(1f, 1f, 0f, 0f), material, directPass);
                        context.LastStats.FullScreenDrawCount += 1;
                        if (context.LastStats.PathKind != LayeredExecutionPathKind.FallbackColorOnlyUnreadableBackground)
                        {
                            context.LastStats.PathKind = LayeredExecutionPathKind.ColorOnlyDirectBlend;
                        }
                    }
                    else if (context.Settings.DistortionTarget == LayeredDistortionTarget.SceneAndVFX)
                    {
                        // 路径 C（第一步）：SceneAndVFX 先将 Camera 与 VFX 合成到 SourceColorRT
                        if (!LayeredRTUtility.IsCameraColorReadable(cameraColor) || context.SourceColorRT == null)
                        {
                            // 背景不可读时统一安全降级为仅颜色直混，并置扭曲标记失效以跳过后续扭曲应用
                            context.HasDistortion = false;
                            context.LastStats.HasDistortion = false;
                            context.LastStats.PathKind = LayeredExecutionPathKind.FallbackColorOnlyUnreadableBackground;
                            context.LastStats.DiagnosticMessage = "相机颜色目标不可采样（请将 Renderer 的 Intermediate Texture 设为 Always），当帧已降级为仅颜色直接混合。";

                            CoreUtils.SetRenderTarget(
                                cmd,
                                cameraColor,
                                RenderBufferLoadAction.Load,
                                RenderBufferStoreAction.Store,
                                ClearFlag.None,
                                Color.clear);
                            Blitter.BlitTexture(cmd, new Vector4(1f, 1f, 0f, 0f), material, directPass);
                            context.LastStats.FullScreenDrawCount += 1;
                        }
                        else
                        {
                            RTHandle readableBackground = cameraColor;
                            if (LayeredRTUtility.GetActualMsaaSamples(cameraColor) > 1
                                && context.SecondaryColorRT != null
                                && context.DistortionMaterial != null)
                            {
                                // URP 14 无 FinalPost 时 Event 600 的 Camera 为 rtMSAA，使用属性块做标准单采样 Resolve 拷贝
                                resolveProperties.Clear();
                                resolveProperties.SetVector(LayeredShaderNames.BlitScaleBiasId, new Vector4(1f, 1f, 0f, 0f));
                                resolveProperties.SetTexture(LayeredShaderNames.SourceColorTexId, cameraColor);
                                resolveProperties.SetVector(
                                    LayeredShaderNames.SourceColorScaleId,
                                    LayeredRTUtility.GetViewportScaleBias(cameraColor));
                                CoreUtils.SetRenderTarget(
                                    cmd,
                                    context.SecondaryColorRT,
                                    RenderBufferLoadAction.DontCare,
                                    RenderBufferStoreAction.Store,
                                    ClearFlag.None,
                                    Color.clear);
                                CoreUtils.DrawFullScreen(cmd, context.DistortionMaterial, resolveProperties, DistortionPassCopyColor);
                                readableBackground = context.SecondaryColorRT;
                                context.LastStats.UsedMsaaResolve = true;
                                context.LastStats.FullScreenDrawCount += 1;
                            }

                            material.SetTexture(LayeredShaderNames.SourceColorTexId, readableBackground);
                            material.SetVector(
                                LayeredShaderNames.SourceColorScaleId,
                                LayeredRTUtility.GetViewportScaleBias(readableBackground));

                            CoreUtils.SetRenderTarget(
                                cmd,
                                context.SourceColorRT,
                                RenderBufferLoadAction.DontCare,
                                RenderBufferStoreAction.Store,
                                ClearFlag.None,
                                Color.clear);
                            Blitter.BlitTexture(cmd, new Vector4(1f, 1f, 0f, 0f), material, PassExplicitComposite);
                            context.LastStats.FullScreenDrawCount += 1;
                            context.LastStats.PathKind = LayeredExecutionPathKind.ColorAndDistortionSceneAndVFX;
                        }
                    }
                    else
                    {
                        // 路径 D（第二步）：SceneOnly 读取已扭曲的场景色 SourceColorRT，合成后写回 Camera
                        if (context.SourceColorRT == null)
                        {
                            CoreUtils.SetRenderTarget(
                                cmd,
                                cameraColor,
                                RenderBufferLoadAction.Load,
                                RenderBufferStoreAction.Store,
                                ClearFlag.None,
                                Color.clear);
                            Blitter.BlitTexture(cmd, new Vector4(1f, 1f, 0f, 0f), material, directPass);
                            context.LastStats.FullScreenDrawCount += 1;
                        }
                        else
                        {
                            material.SetTexture(LayeredShaderNames.SourceColorTexId, context.SourceColorRT);
                            material.SetVector(
                                LayeredShaderNames.SourceColorScaleId,
                                LayeredRTUtility.GetViewportScaleBias(context.SourceColorRT));

                            CoreUtils.SetRenderTarget(
                                cmd,
                                cameraColor,
                                RenderBufferLoadAction.DontCare,
                                RenderBufferStoreAction.Store,
                                ClearFlag.None,
                                Color.clear);
                            Blitter.BlitTexture(cmd, new Vector4(1f, 1f, 0f, 0f), material, PassExplicitComposite);
                            context.LastStats.FullScreenDrawCount += 1;
                            context.LastStats.PathKind = LayeredExecutionPathKind.ColorAndDistortionSceneOnly;
                        }
                    }
                }

                renderContext.ExecuteCommandBuffer(cmd);
                cmd.Clear();
            }
            finally
            {
                CommandBufferPool.Release(cmd);
            }
        }

        private void ConfigureCompositeMaterial(Material material)
        {
            LayeredFrameSettings settings = context.Settings;

            material.SetTexture(LayeredShaderNames.VFXColorTexId, context.VfxColorRT);
            material.SetVector(LayeredShaderNames.VFXColorScaleId, LayeredRTUtility.GetViewportScaleBias(context.VfxColorRT));

            bool hasBloom = context.BloomActiveThisFrame && context.ActiveBloomOutputRT != null;
            if (hasBloom)
            {
                material.SetTexture(LayeredShaderNames.VFXBloomTexId, context.ActiveBloomOutputRT);
                material.SetVector(LayeredShaderNames.VFXBloomScaleId, LayeredRTUtility.GetViewportScaleBias(context.ActiveBloomOutputRT));
            }
            else
            {
                material.SetTexture(LayeredShaderNames.VFXBloomTexId, Texture2D.blackTexture);
                material.SetVector(LayeredShaderNames.VFXBloomScaleId, new Vector4(1f, 1f, 0f, 0f));
            }

            Color linearTint = settings.BloomTint.linear;
            float bloomWeight = hasBloom ? settings.BloomIntensity : 0f;
            material.SetVector(
                LayeredShaderNames.BloomTintIntensityId,
                new Vector4(linearTint.r * bloomWeight, linearTint.g * bloomWeight, linearTint.b * bloomWeight, bloomWeight));

            float additiveOnly = settings.CompositeBlendMode == LayeredCompositeBlendMode.AdditiveOnly ? 1f : 0f;
            material.SetVector(
                LayeredShaderNames.CompositeParamsId,
                new Vector4(hasBloom ? 1f : 0f, settings.BloomClampMax, additiveOnly, 0f));

            material.SetVector(
                LayeredShaderNames.ToneMappingParamsId,
                new Vector4((float)settings.ToneMappingMode, settings.SoftClipKnee, 0f, 0f));

            bool hasColorAdjustments = settings.IsColorAdjustmentsActive;
            float postExposureLinear = hasColorAdjustments
                ? Mathf.Pow(2f, Mathf.Clamp(settings.PostExposure, -16f, 16f))
                : 1f;
            float contrastExponent = hasColorAdjustments
                ? Mathf.Pow(2f, Mathf.Clamp(settings.Contrast, -100f, 100f) / 100f)
                : 1f;
            float saturationFactor = hasColorAdjustments
                ? Mathf.Clamp(settings.Saturation, -100f, 100f) / 100f + 1f
                : 1f;
            Color linearFilter = hasColorAdjustments ? settings.ColorFilter.linear : Color.white;

            material.SetVector(
                LayeredShaderNames.ColorAdjustmentsParamsId,
                new Vector4(postExposureLinear, contrastExponent, saturationFactor, hasColorAdjustments ? 1f : 0f));
            material.SetVector(
                LayeredShaderNames.ColorFilterId,
                new Vector4(Mathf.Max(0f, linearFilter.r), Mathf.Max(0f, linearFilter.g), Mathf.Max(0f, linearFilter.b), 1f));
        }
    }
}
