using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Nova.LayeredPostProcessing
{
    /// <summary>
    /// 通道 2（Event 500）：捕获离屏特效预乘 HDR 颜色与覆盖率（RGBA16F）至 VFXColorRT。
    /// 统一通过 SeedDepth 从 _CameraDepthTexture 还原同尺寸单采样私有 VFXDepthRT，
    /// 并默认兼容 VFXColor、UniversalForward、UniversalForwardOnly 与 SRPDefaultUnlit。
    /// </summary>
    internal sealed class LayeredVFXCapturePass : ScriptableRenderPass
    {
        private const int PassSeedDepthPoint = 0;
        private const int PassSeedDepthClosest = 1;

        private static readonly List<ShaderTagId> s_ColorTagIds = new List<ShaderTagId>
        {
            LayeredShaderNames.VFXColorTagId,
            LayeredShaderNames.UniversalForwardTagId,
            LayeredShaderNames.UniversalForwardOnlyTagId,
            LayeredShaderNames.SRPDefaultUnlitTagId
        };

        private readonly LayeredPostProcessingContext context;
        private readonly MaterialPropertyBlock seedDepthProperties = new MaterialPropertyBlock();

        public LayeredVFXCapturePass(LayeredPostProcessingContext context)
        {
            this.context = context;
            profilingSampler = new ProfilingSampler("LayeredVFX.ColorCapture");
            renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
            // 声明深度输入，保证事件 500 之前 _CameraDepthTexture 已就绪（供 SeedDepth 与软粒子使用）
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public override void OnCameraSetup(CommandBuffer cmd, ref RenderingData renderingData)
        {
            ResetTarget();

            if (!context.HasColor)
            {
                return;
            }

            ref RenderTextureDescriptor cameraDesc = ref renderingData.cameraData.cameraTargetDescriptor;
            Vector2Int size = LayeredRTUtility.GetScaledSize(
                cameraDesc.width,
                cameraDesc.height,
                context.Settings.VfxColorResolution);

            RenderTextureDescriptor colorDesc = LayeredRTUtility.CreateOffscreenDescriptor(
                in cameraDesc,
                size.x,
                size.y,
                context.ColorFormat,
                1);

            RenderingUtils.ReAllocateIfNeeded(
                ref context.VfxColorRT,
                colorDesc,
                FilterMode.Bilinear,
                TextureWrapMode.Clamp,
                name: "_LayeredVFXColorRT");

            RenderTextureDescriptor depthDesc = LayeredRTUtility.CreateDepthOnlyDescriptor(
                in cameraDesc,
                size.x,
                size.y);

            RenderingUtils.ReAllocateIfNeeded(
                ref context.VfxDepthRT,
                depthDesc,
                FilterMode.Point,
                TextureWrapMode.Clamp,
                name: "_LayeredVFXDepthRT");

            context.LastStats.VfxColorSize = size;
        }

        public override void Execute(ScriptableRenderContext renderContext, ref RenderingData renderingData)
        {
            if (!context.HasColor || context.VfxColorRT == null)
            {
                return;
            }

            CommandBuffer cmd = CommandBufferPool.Get();
            bool useSeededDepth = context.VfxDepthRT != null && context.SeedDepthMaterial != null;
            context.LastStats.UsedSeededDepth = useSeededDepth;

            ref CameraData cameraData = ref renderingData.cameraData;
            int srcW = Mathf.Max(1, cameraData.cameraTargetDescriptor.width);
            int srcH = Mathf.Max(1, cameraData.cameraTargetDescriptor.height);
            int dstW = Mathf.Max(1, context.VfxColorRT.rt.width);
            int dstH = Mathf.Max(1, context.VfxColorRT.rt.height);
            bool overrideScreenParams = dstW != srcW || dstH != srcH;

            try
            {
                using (new ProfilingScope(cmd, profilingSampler))
                {
                    cmd.SetGlobalVector(LayeredShaderNames.DepthTexScaleId, new Vector4(1f, 1f, 0f, 0f));

                    if (useSeededDepth)
                    {
                        CoreUtils.SetRenderTarget(
                            cmd,
                            context.VfxColorRT,
                            RenderBufferLoadAction.DontCare,
                            RenderBufferStoreAction.Store,
                            context.VfxDepthRT,
                            RenderBufferLoadAction.DontCare,
                            RenderBufferStoreAction.Store,
                            ClearFlag.Color,
                            Color.clear);

                        int dw = Mathf.Max(1, context.VfxDepthRT.rt.width);
                        int dh = Mathf.Max(1, context.VfxDepthRT.rt.height);
                        seedDepthProperties.Clear();
                        seedDepthProperties.SetVector(LayeredShaderNames.BlitScaleBiasId, new Vector4(1f, 1f, 0f, 0f));
                        seedDepthProperties.SetVector(LayeredShaderNames.DepthTexScaleId, new Vector4(1f, 1f, 0f, 0f));
                        seedDepthProperties.SetVector(LayeredShaderNames.SeedDepthTexelSizeId, new Vector4(1f / dw, 1f / dh, dw, dh));
                        seedDepthProperties.SetVector(LayeredShaderNames.SeedDepthSourceSizeId, new Vector4(srcW, srcH, 1f / srcW, 1f / srcH));

                        int seedPass = dw == srcW && dh == srcH
                            ? PassSeedDepthPoint
                            : PassSeedDepthClosest;
                        CoreUtils.DrawFullScreen(cmd, context.SeedDepthMaterial, seedDepthProperties, seedPass);

                        cmd.SetGlobalFloat(LayeredShaderNames.CaptureUseSampledDepthId, 0f);
                    }
                    else
                    {
                        CoreUtils.SetRenderTarget(
                            cmd,
                            context.VfxColorRT,
                            RenderBufferLoadAction.DontCare,
                            RenderBufferStoreAction.Store,
                            ClearFlag.Color,
                            Color.clear);

                        cmd.SetGlobalFloat(LayeredShaderNames.CaptureUseSampledDepthId, 1f);
                    }

                    // 降分辨率离屏绘制时同步屏幕尺寸参数，确保依赖 GetNormalizedScreenSpaceUV 的 Shader 坐标正确
                    if (overrideScreenParams)
                    {
                        LayeredRTUtility.SetScreenSizeGlobals(cmd, dstW, dstH, dstW, dstH);
                    }

                    renderContext.ExecuteCommandBuffer(cmd);
                    cmd.Clear();

                    DrawingSettings drawingSettings = CreateDrawingSettings(
                        s_ColorTagIds,
                        ref renderingData,
                        SortingCriteria.CommonTransparent);

                    FilteringSettings filteringSettings = new FilteringSettings(
                        RenderQueueRange.transparent,
                        context.VfxLayerMask);

                    renderContext.DrawRenderers(renderingData.cullResults, ref drawingSettings, ref filteringSettings);

                    if (overrideScreenParams)
                    {
                        int camW = Mathf.Max(1, cameraData.camera != null ? cameraData.camera.pixelWidth : srcW);
                        int camH = Mathf.Max(1, cameraData.camera != null ? cameraData.camera.pixelHeight : srcH);
                        LayeredRTUtility.SetScreenSizeGlobals(cmd, camW, camH, srcW, srcH);
                    }

                    cmd.SetGlobalFloat(LayeredShaderNames.CaptureUseSampledDepthId, 1f);
                }

                renderContext.ExecuteCommandBuffer(cmd);
                cmd.Clear();
            }
            finally
            {
                CommandBufferPool.Release(cmd);
            }
        }
    }
}
