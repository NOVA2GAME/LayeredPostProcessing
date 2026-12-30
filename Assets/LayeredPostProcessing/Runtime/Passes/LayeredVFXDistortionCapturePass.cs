using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Nova.LayeredPostProcessing
{
    /// <summary>
    /// 通道 3（Event 500）：捕获屏幕空间热扭曲有符号 UV 偏移向量至单采样 DistortionRT。
    /// 同步通过 SeedDepth 还原同尺寸私有 DistortionDepthRT，使热扭曲 Shader 无需手写深度 clip 即可直接获得硬件 3D 遮挡。
    /// </summary>
    internal sealed class LayeredVFXDistortionCapturePass : ScriptableRenderPass
    {
        private const int PassSeedDepthPoint = 0;
        private const int PassSeedDepthClosest = 1;

        private readonly LayeredPostProcessingContext context;
        private readonly MaterialPropertyBlock seedDepthProperties = new MaterialPropertyBlock();

        public LayeredVFXDistortionCapturePass(LayeredPostProcessingContext context)
        {
            this.context = context;
            profilingSampler = new ProfilingSampler("LayeredVFX.DistortionCapture");
            renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
            // 声明深度输入，保证事件 500 之前 _CameraDepthTexture 已就绪（供 SeedDepth 与软淡出使用）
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
            Vector2Int size = LayeredRTUtility.GetScaledSize(
                cameraDesc.width,
                cameraDesc.height,
                context.Settings.DistortionResolution);

            RenderTextureDescriptor desc = LayeredRTUtility.CreateOffscreenDescriptor(
                in cameraDesc,
                size.x,
                size.y,
                context.DistortionFormat,
                1);

            RenderingUtils.ReAllocateIfNeeded(
                ref context.DistortionRT,
                desc,
                FilterMode.Bilinear,
                TextureWrapMode.Clamp,
                name: "_LayeredDistortionRT");

            RenderTextureDescriptor depthDesc = LayeredRTUtility.CreateDepthOnlyDescriptor(
                in cameraDesc,
                size.x,
                size.y);

            RenderingUtils.ReAllocateIfNeeded(
                ref context.DistortionDepthRT,
                depthDesc,
                FilterMode.Point,
                TextureWrapMode.Clamp,
                name: "_LayeredDistortionDepthRT");

            context.LastStats.DistortionSize = size;
        }

        public override void Execute(ScriptableRenderContext renderContext, ref RenderingData renderingData)
        {
            if (!context.HasDistortion || context.DistortionRT == null)
            {
                return;
            }

            CommandBuffer cmd = CommandBufferPool.Get();
            bool useSeededDepth = context.DistortionDepthRT != null && context.SeedDepthMaterial != null;

            ref CameraData cameraData = ref renderingData.cameraData;
            int srcW = Mathf.Max(1, cameraData.cameraTargetDescriptor.width);
            int srcH = Mathf.Max(1, cameraData.cameraTargetDescriptor.height);
            int dstW = Mathf.Max(1, context.DistortionRT.rt.width);
            int dstH = Mathf.Max(1, context.DistortionRT.rt.height);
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
                            context.DistortionRT,
                            RenderBufferLoadAction.DontCare,
                            RenderBufferStoreAction.Store,
                            context.DistortionDepthRT,
                            RenderBufferLoadAction.DontCare,
                            RenderBufferStoreAction.Store,
                            ClearFlag.Color,
                            Color.clear);

                        int dw = Mathf.Max(1, context.DistortionDepthRT.rt.width);
                        int dh = Mathf.Max(1, context.DistortionDepthRT.rt.height);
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
                            context.DistortionRT,
                            RenderBufferLoadAction.DontCare,
                            RenderBufferStoreAction.Store,
                            ClearFlag.Color,
                            Color.clear);

                        cmd.SetGlobalFloat(LayeredShaderNames.CaptureUseSampledDepthId, 1f);
                    }

                    if (overrideScreenParams)
                    {
                        LayeredRTUtility.SetScreenSizeGlobals(cmd, dstW, dstH, dstW, dstH);
                    }

                    renderContext.ExecuteCommandBuffer(cmd);
                    cmd.Clear();

                    DrawingSettings drawingSettings = CreateDrawingSettings(
                        LayeredShaderNames.VFXDistortionTagId,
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
