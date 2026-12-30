using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Nova.LayeredPostProcessing
{
    /// <summary>
    /// Event 600：重建屏幕空间热扭曲偏移并应用边缘保护与深度保护。
    /// - 仅扭曲：复制（并按需 Resolve）Camera 至 SourceColorRT，再扭曲写回 Camera；
    /// - SceneAndVFX：晚于 CompositePass 执行，读取已含合成结果 C 的 SourceColorRT，扭曲写回 Camera；
    /// - SceneOnly：先于 CompositePass 执行，读取 Camera（MSAA 时先 Resolve），扭曲写入 SourceColorRT 供后续合成读取。
    /// </summary>
    internal sealed class LayeredVFXDistortionApplyPass : ScriptableRenderPass
    {
        private const int PassCopyColor = 0;
        private const int PassApplyDistortion = 1;

        private readonly LayeredPostProcessingContext context;
        readonly MaterialPropertyBlock drawProperties = new();

        public LayeredVFXDistortionApplyPass(LayeredPostProcessingContext context)
        {
            this.context = context;
            profilingSampler = new ProfilingSampler("LayeredVFX.DistortionApply");
            renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;
            // 深度加权重建与 Depth Reject 需要 _CameraDepthTexture
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public override void OnCameraSetup(CommandBuffer cmd, ref RenderingData renderingData)
        {
            ResetTarget();

            if (!context.HasDistortion)
            {
                return;
            }

            ref RenderTextureDescriptor cameraDesc = ref renderingData.cameraData.cameraTargetDescriptor;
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

            // SceneOnly 下若相机目标为 MSAA，预备单采样 Resolve 缓冲避免随机 UV 采样未解析的 MSAA 源
            if (context.HasColor
                && context.Settings.DistortionTarget == LayeredDistortionTarget.SceneOnly
                && cameraDesc.msaaSamples > 1)
            {
                RenderingUtils.ReAllocateIfNeeded(
                    ref context.SecondaryColorRT,
                    tempDesc,
                    FilterMode.Bilinear,
                    TextureWrapMode.Clamp,
                    name: "_LayeredSecondaryColorRT");
            }
        }

        public override void Execute(ScriptableRenderContext renderContext, ref RenderingData renderingData)
        {
            if (!context.HasDistortion || context.DistortionRT == null || context.DistortionMaterial == null)
            {
                return;
            }

            CommandBuffer cmd = CommandBufferPool.Get();
            Material material = context.DistortionMaterial;
            ref CameraData cameraData = ref renderingData.cameraData;
            RTHandle cameraColor = cameraData.renderer.cameraColorTargetHandle;

            ConfigureDistortionParams(material);

            try
            {
                using (new ProfilingScope(cmd, profilingSampler))
                {
                    if (!context.HasColor)
                    {
                        // 路径 B：仅扭曲，先复制（并按需 Resolve）Camera 至 SourceColorRT，再扭曲写回 Camera
                        if (!LayeredRTUtility.IsCameraColorReadable(cameraColor) || context.SourceColorRT == null)
                        {
                            context.HasDistortion = false;
                            context.LastStats.HasDistortion = false;
                            context.LastStats.PathKind = LayeredExecutionPathKind.Bypassed;
                            context.LastStats.DiagnosticMessage = "仅扭曲路径无法采样相机颜色目标（请将 Renderer 的 Intermediate Texture 设为 Always），已跳过热扭曲。";
                        }
                        else
                        {
                            if (LayeredRTUtility.GetActualMsaaSamples(cameraColor) > 1)
                            {
                                context.LastStats.UsedMsaaResolve = true;
                            }

                            DrawToTarget(cmd, cameraColor, context.SourceColorRT, PassCopyColor);
                            DrawToTarget(cmd, context.SourceColorRT, cameraColor, PassApplyDistortion);
                            context.LastStats.FullScreenDrawCount += 2;
                            context.LastStats.PathKind = LayeredExecutionPathKind.DistortionOnly;
                        }
                    }
                    else if (context.Settings.DistortionTarget == LayeredDistortionTarget.SceneAndVFX)
                    {
                        // 路径 C（第二步）：SourceColorRT 已由 CompositePass 写入完整合成色 C，直接扭曲写回 Camera
                        if (context.SourceColorRT != null)
                        {
                            DrawToTarget(cmd, context.SourceColorRT, cameraColor, PassApplyDistortion);
                            context.LastStats.FullScreenDrawCount += 1;
                        }
                    }
                    else
                    {
                        // 路径 D（第一步）：SceneOnly 先读取 Camera 并扭曲写入 SourceColorRT，供后续 CompositePass 合成
                        if (!LayeredRTUtility.IsCameraColorReadable(cameraColor) || context.SourceColorRT == null)
                        {
                            // 通知后续 CompositePass 统一降级为仅颜色硬件直混，不读未写入的 Temp
                            context.HasDistortion = false;
                            context.LastStats.HasDistortion = false;
                            context.LastStats.PathKind = LayeredExecutionPathKind.FallbackColorOnlyUnreadableBackground;
                            context.LastStats.DiagnosticMessage = "相机颜色目标不可采样（请将 Renderer 的 Intermediate Texture 设为 Always），SceneOnly 已降级为仅颜色直接混合。";
                        }
                        else
                        {
                            RTHandle readableSource = cameraColor;
                            if (LayeredRTUtility.GetActualMsaaSamples(cameraColor) > 1 && context.SecondaryColorRT != null)
                            {
                                DrawToTarget(cmd, cameraColor, context.SecondaryColorRT, PassCopyColor);
                                readableSource = context.SecondaryColorRT;
                                context.LastStats.UsedMsaaResolve = true;
                                context.LastStats.FullScreenDrawCount += 1;
                            }

                            DrawToTarget(cmd, readableSource, context.SourceColorRT, PassApplyDistortion);
                            context.LastStats.FullScreenDrawCount += 1;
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

        private void ConfigureDistortionParams(Material material)
        {
            LayeredFrameSettings settings = context.Settings;

            material.SetTexture(LayeredShaderNames.DistortionTexId, context.DistortionRT);
            material.SetVector(LayeredShaderNames.DistortionScaleId, LayeredRTUtility.GetViewportScaleBias(context.DistortionRT));

            int dw = context.DistortionRT != null && context.DistortionRT.rt != null ? Mathf.Max(1, context.DistortionRT.rt.width) : 1;
            int dh = context.DistortionRT != null && context.DistortionRT.rt != null ? Mathf.Max(1, context.DistortionRT.rt.height) : 1;
            material.SetVector(LayeredShaderNames.DistortionTexelSizeId, new Vector4(1f / dw, 1f / dh, dw, dh));

            material.SetVector(
                LayeredShaderNames.DistortionParamsId,
                new Vector4(settings.DistortionScale, settings.MaxDistortionUV, settings.EdgeFadeWidth, 0f));

            material.SetVector(
                LayeredShaderNames.DistortionDepthParamsId,
                new Vector4(
                    settings.BilateralDepthSigma,
                    settings.DepthRejectToleranceMin,
                    settings.DepthRejectToleranceMax,
                    0f));

            material.SetVector(LayeredShaderNames.DepthTexScaleId, new Vector4(1f, 1f, 0f, 0f));

            bool useBilateral = settings.EnableBilateralUpsample && settings.DistortionResolution != LayeredResolutionScale.Full;
            CoreUtils.SetKeyword(material, LayeredShaderNames.KeywordDistortionBilateral, useBilateral);
            CoreUtils.SetKeyword(material, LayeredShaderNames.KeywordDistortionDepthReject, settings.EnableDepthReject);
        }

        void DrawToTarget(CommandBuffer cmd, RTHandle source, RTHandle destination, int pass)
        {
            // 复制与扭曲在同一命令缓冲中以相反方向读写。每次绘制单独记录源纹理，
            // 防止后一次绑定覆盖前一次，导致复制时同时读写临时目标。
            drawProperties.Clear();
            drawProperties.SetVector(LayeredShaderNames.BlitScaleBiasId, new Vector4(1f, 1f, 0f, 0f));
            drawProperties.SetTexture(LayeredShaderNames.SourceColorTexId, source);
            drawProperties.SetVector(LayeredShaderNames.SourceColorScaleId, LayeredRTUtility.GetViewportScaleBias(source));
            if (pass == PassApplyDistortion)
            {
                drawProperties.SetVector(
                    LayeredShaderNames.DistortionClampBoundsId,
                    LayeredRTUtility.GetSafeViewportClampBounds(source, source.rt.width, source.rt.height));
            }

            CoreUtils.SetRenderTarget(
                cmd,
                destination,
                RenderBufferLoadAction.DontCare,
                RenderBufferStoreAction.Store,
                ClearFlag.None,
                Color.clear);
            CoreUtils.DrawFullScreen(cmd, context.DistortionMaterial, drawProperties, pass);
        }
    }
}
