using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Nova.LayeredPostProcessing
{
    /// <summary>
    /// Event 600：对离屏 VFXColorRT 执行独立固定参数 Bloom（完全隔离场景 Volume 参数）。
    /// 支持 HighQuality（13-tap 降采样 + 9-tap Tent 升采样）与 Performance（Dual Kawase）双模式。
    /// </summary>
    internal sealed class LayeredVFXBloomPass : ScriptableRenderPass
    {
        private const int PassPrefilter = 0;
        private const int PassHqDownsample = 1;
        private const int PassHqUpsample = 2;
        private const int PassKawaseDownsample = 3;
        private const int PassKawaseUpsample = 4;

        private static readonly string[] s_BloomDownNames =
        {
            "_LayeredBloomDown_0", "_LayeredBloomDown_1", "_LayeredBloomDown_2", "_LayeredBloomDown_3",
            "_LayeredBloomDown_4", "_LayeredBloomDown_5", "_LayeredBloomDown_6", "_LayeredBloomDown_7"
        };

        private static readonly string[] s_BloomUpNames =
        {
            "_LayeredBloomUp_0", "_LayeredBloomUp_1", "_LayeredBloomUp_2", "_LayeredBloomUp_3",
            "_LayeredBloomUp_4", "_LayeredBloomUp_5", "_LayeredBloomUp_6", "_LayeredBloomUp_7"
        };

        private readonly LayeredPostProcessingContext context;
        readonly MaterialPropertyBlock drawProperties = new();

        public LayeredVFXBloomPass(LayeredPostProcessingContext context)
        {
            this.context = context;
            profilingSampler = new ProfilingSampler("LayeredVFX.Bloom");
            renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;
        }

        public override void OnCameraSetup(CommandBuffer cmd, ref RenderingData renderingData)
        {
            ResetTarget();

            context.BloomActiveThisFrame = false;
            context.ActiveBloomMipCount = 0;
            context.ActiveBloomOutputRT = null;

            if (!context.HasColor || !context.Settings.IsBloomActive || context.VfxColorRT == null)
            {
                return;
            }

            ref RenderTextureDescriptor cameraDesc = ref renderingData.cameraData.cameraTargetDescriptor;
            int shift = context.Settings.BloomDownscale == LayeredBloomDownscaleMode.Quarter ? 2 : 1;
            int width = Mathf.Max(1, cameraDesc.width >> shift);
            int height = Mathf.Max(1, cameraDesc.height >> shift);

            int mipCount = LayeredRTUtility.ComputeBloomMipCount(width, height, context.Settings.BloomMaxIterations);
            context.ActiveBloomMipCount = mipCount;

            int mipWidth = width;
            int mipHeight = height;
            for (int i = 0; i < mipCount; i++)
            {
                RenderTextureDescriptor mipDesc = LayeredRTUtility.CreateOffscreenDescriptor(
                    in cameraDesc,
                    mipWidth,
                    mipHeight,
                    context.BloomFormat,
                    1);

                RenderingUtils.ReAllocateIfNeeded(
                    ref context.BloomMipDown[i],
                    mipDesc,
                    FilterMode.Bilinear,
                    TextureWrapMode.Clamp,
                    name: s_BloomDownNames[i]);

                if (mipCount > 1 && i < mipCount - 1)
                {
                    RenderingUtils.ReAllocateIfNeeded(
                        ref context.BloomMipUp[i],
                        mipDesc,
                        FilterMode.Bilinear,
                        TextureWrapMode.Clamp,
                        name: s_BloomUpNames[i]);
                }

                mipWidth = Mathf.Max(1, mipWidth >> 1);
                mipHeight = Mathf.Max(1, mipHeight >> 1);
            }
        }

        public override void Execute(ScriptableRenderContext renderContext, ref RenderingData renderingData)
        {
            if (!context.HasColor
                || !context.Settings.IsBloomActive
                || context.VfxColorRT == null
                || context.BloomMaterial == null
                || context.ActiveBloomMipCount <= 0)
            {
                return;
            }

            CommandBuffer cmd = CommandBufferPool.Get();
            Material material = context.BloomMaterial;
            LayeredFrameSettings settings = context.Settings;
            int mipCount = context.ActiveBloomMipCount;

            float linearThreshold = Mathf.GammaToLinearSpace(settings.BloomThreshold);
            float softKnee = linearThreshold * settings.BloomSoftKnee;
            // 与 URP 14.0.11 PostProcessPass.SetupBloom 保持一致的散射权重区间
            float scatter = Mathf.Lerp(0.05f, 0.95f, settings.BloomScatter);

            Vector4 bloomParams = new Vector4(scatter, settings.BloomClampMax, linearThreshold, softKnee);

            CoreUtils.SetKeyword(material, LayeredShaderNames.KeywordBloomHighQualityPrefilter, settings.BloomHighQualityFiltering);
            material.SetVector(LayeredShaderNames.BloomParamsId, bloomParams);

            try
            {
                using (new ProfilingScope(cmd, profilingSampler))
                {
                    // ===== 预过滤 =====
                    // 同一命令缓冲中的绘制共享材质，逐次修改材质可能使所有层都读到最后一次绑定的纹理。
                    // 每次绘制时让命令缓冲复制属性块，锁定当次的输入、视口和纹素大小。
                    RTHandle mip0 = context.BloomMipDown[0];
                    DrawMip(cmd, context.VfxColorRT, mip0, PassPrefilter);

                    if (mipCount == 1)
                    {
                        // 仅有一层时直接使用预过滤输出，避免读取未写入的升采样纹理
                        context.ActiveBloomOutputRT = mip0;
                    }
                    else
                    {
                        bool highQuality = settings.BloomHighQualityFiltering;
                        int downPass = highQuality ? PassHqDownsample : PassKawaseDownsample;
                        int upPass = highQuality ? PassHqUpsample : PassKawaseUpsample;

                        // ===== 降采样 =====
                        RTHandle lastDown = mip0;
                        for (int i = 1; i < mipCount; i++)
                        {
                            RTHandle targetDown = context.BloomMipDown[i];
                            DrawMip(cmd, lastDown, targetDown, downPass);
                            lastDown = targetDown;
                        }

                        // ===== 升采样，按散射权重融合相邻层 =====
                        RTHandle lastUp = context.BloomMipDown[mipCount - 1];
                        for (int i = mipCount - 2; i >= 0; i--)
                        {
                            RTHandle highMip = context.BloomMipDown[i];
                            RTHandle targetUp = context.BloomMipUp[i];

                            DrawMip(cmd, lastUp, targetUp, upPass, highMip);
                            lastUp = targetUp;
                        }

                        context.ActiveBloomOutputRT = lastUp;
                    }

                    context.BloomActiveThisFrame = context.ActiveBloomOutputRT != null;
                    context.LastStats.BloomExecuted = context.BloomActiveThisFrame;
                    context.LastStats.BloomMipCount = mipCount;
                }

                renderContext.ExecuteCommandBuffer(cmd);
                cmd.Clear();
            }
            finally
            {
                CommandBufferPool.Release(cmd);
            }
        }

        void DrawMip(CommandBuffer cmd, RTHandle source, RTHandle target, int pass, RTHandle highMip = null)
        {
            int width = source.rt.width;
            int height = source.rt.height;
            drawProperties.Clear();
            drawProperties.SetVector(LayeredShaderNames.BlitScaleBiasId, new Vector4(1f, 1f, 0f, 0f));
            drawProperties.SetVector(LayeredShaderNames.BloomTexelSizeId, new Vector4(1f / width, 1f / height, width, height));
            if (highMip == null)
            {
                drawProperties.SetTexture(LayeredShaderNames.BloomSourceTexId, source);
                drawProperties.SetVector(LayeredShaderNames.BloomSourceScaleId, LayeredRTUtility.GetViewportScaleBias(source));
            }
            else
            {
                drawProperties.SetTexture(LayeredShaderNames.BloomLowMipTexId, source);
                drawProperties.SetVector(LayeredShaderNames.BloomLowMipScaleId, LayeredRTUtility.GetViewportScaleBias(source));
                drawProperties.SetTexture(LayeredShaderNames.BloomHighMipTexId, highMip);
                drawProperties.SetVector(LayeredShaderNames.BloomHighMipScaleId, LayeredRTUtility.GetViewportScaleBias(highMip));
            }

            CoreUtils.SetRenderTarget(cmd, target, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store, ClearFlag.None, Color.clear);
            CoreUtils.DrawFullScreen(cmd, context.BloomMaterial, drawProperties, pass);
        }
    }
}
