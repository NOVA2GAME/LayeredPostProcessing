using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Nova.LayeredPostProcessing
{
    /// <summary>
    /// RTHandle 格式探测、尺寸换算、有效视口缩放向量与安全分配工具。
    /// </summary>
    internal static class LayeredRTUtility
    {
        /// <summary>
        /// 探测通道 2（VFXColorRT）所需的带 Alpha 浮点渲染格式；须同时支持渲染、混合与线性采样。
        /// </summary>
        public static bool TryGetColorCaptureFormat(out GraphicsFormat format)
        {
            if (SupportsRenderBlendSample(GraphicsFormat.R16G16B16A16_SFloat))
            {
                format = GraphicsFormat.R16G16B16A16_SFloat;
                return true;
            }

            if (SupportsRenderBlendSample(GraphicsFormat.R32G32B32A32_SFloat))
            {
                format = GraphicsFormat.R32G32B32A32_SFloat;
                return true;
            }

            format = GraphicsFormat.None;
            return false;
        }

        /// <summary>
        /// 探测独立 Bloom Mip 链格式：仅需非负 RGB，优先 B10G11R11（4 B/px，带宽减半），不支持时回退 RGBA16F。
        /// </summary>
        public static bool TryGetBloomFormat(out GraphicsFormat format)
        {
            if (SupportsRenderSample(GraphicsFormat.B10G11R11_UFloatPack32))
            {
                format = GraphicsFormat.B10G11R11_UFloatPack32;
                return true;
            }

            if (SupportsRenderSample(GraphicsFormat.R16G16B16A16_SFloat))
            {
                format = GraphicsFormat.R16G16B16A16_SFloat;
                return true;
            }

            format = GraphicsFormat.None;
            return false;
        }

        /// <summary>
        /// 探测通道 3（DistortionRT）所需的有符号浮点格式：优先 RG16F（4 B/px），不可用时回退 RGBA16F。
        /// </summary>
        public static bool TryGetDistortionFormat(out GraphicsFormat format)
        {
            if (SupportsRenderBlendSample(GraphicsFormat.R16G16_SFloat))
            {
                format = GraphicsFormat.R16G16_SFloat;
                return true;
            }

            if (SupportsRenderBlendSample(GraphicsFormat.R16G16B16A16_SFloat))
            {
                format = GraphicsFormat.R16G16B16A16_SFloat;
                return true;
            }

            format = GraphicsFormat.None;
            return false;
        }

        /// <summary>
        /// 根据缩放档位计算离屏纹理尺寸，保证最小为 1x1。
        /// </summary>
        public static Vector2Int GetScaledSize(int baseWidth, int baseHeight, LayeredResolutionScale scale)
        {
            int width;
            int height;
            switch (scale)
            {
                case LayeredResolutionScale.ThreeQuarter:
                    width = Mathf.Max(1, Mathf.RoundToInt(baseWidth * 0.75f));
                    height = Mathf.Max(1, Mathf.RoundToInt(baseHeight * 0.75f));
                    break;
                case LayeredResolutionScale.Half:
                    width = Mathf.Max(1, baseWidth >> 1);
                    height = Mathf.Max(1, baseHeight >> 1);
                    break;
                case LayeredResolutionScale.Quarter:
                    width = Mathf.Max(1, baseWidth >> 2);
                    height = Mathf.Max(1, baseHeight >> 2);
                    break;
                default:
                    width = Mathf.Max(1, baseWidth);
                    height = Mathf.Max(1, baseHeight);
                    break;
            }

            return new Vector2Int(width, height);
        }

        /// <summary>
        /// 按 URP 14.0.11 Bloom 约定计算 Mip 级数，保证下一级任一边不小于 2 像素。
        /// </summary>
        public static int ComputeBloomMipCount(int firstWidth, int firstHeight, int maxIterations)
        {
            int maxDim = Mathf.Max(firstWidth, firstHeight);
            int maxPossible = Mathf.FloorToInt(Mathf.Log(Mathf.Max(1, maxDim), 2f) - 1f);
            int count = Mathf.Clamp(maxPossible, 1, Mathf.Clamp(maxIterations, 1, 8));

            // 双重校验宽高不缩到 1 像素以下
            int w = firstWidth;
            int h = firstHeight;
            int validLevels = 1;
            for (int i = 1; i < count; i++)
            {
                int nextW = w >> 1;
                int nextH = h >> 1;
                if (nextW < 2 || nextH < 2)
                {
                    break;
                }

                w = nextW;
                h = nextH;
                validLevels++;
            }

            return validLevels;
        }

        /// <summary>
        /// 获取 RTHandle 的有效视口缩放向量 (scaleX, scaleY, 0, 0)，兼容缩放池与显式分配。
        /// </summary>
        public static Vector4 GetViewportScaleBias(RTHandle handle)
        {
            if (handle == null)
            {
                return new Vector4(1f, 1f, 0f, 0f);
            }

            if (handle.useScaling)
            {
                Vector4 scale = handle.rtHandleProperties.rtHandleScale;
                return new Vector4(scale.x, scale.y, 0f, 0f);
            }

            return new Vector4(1f, 1f, 0f, 0f);
        }

        /// <summary>
        /// 计算纹理有效视口向内收半个有效纹素的安全钳位边界 (minU, minV, maxU, maxV)。
        /// </summary>
        public static Vector4 GetSafeViewportClampBounds(RTHandle handle, int fallbackWidth, int fallbackHeight)
        {
            int width = fallbackWidth;
            int height = fallbackHeight;
            if (handle != null && handle.rt != null)
            {
                if (handle.useScaling)
                {
                    Vector2Int scaled = handle.GetScaledSize(new Vector2Int(handle.rt.width, handle.rt.height));
                    width = Mathf.Max(1, scaled.x);
                    height = Mathf.Max(1, scaled.y);
                }
                else
                {
                    width = Mathf.Max(1, handle.rt.width);
                    height = Mathf.Max(1, handle.rt.height);
                }
            }

            float halfTexelX = 0.5f / Mathf.Max(1, width);
            float halfTexelY = 0.5f / Mathf.Max(1, height);
            return new Vector4(halfTexelX, halfTexelY, Mathf.Max(halfTexelX, 1f - halfTexelX), Mathf.Max(halfTexelY, 1f - halfTexelY));
        }

        /// <summary>
        /// 判断相机当前颜色目标是否为可采样的中间渲染纹理（非 BuiltinRenderTextureType.CameraTarget）。
        /// </summary>
        public static bool IsCameraColorReadable(RTHandle cameraColorTarget)
        {
            if (cameraColorTarget == null)
            {
                return false;
            }

            if (cameraColorTarget.nameID == BuiltinRenderTextureType.CameraTarget)
            {
                return false;
            }

            return cameraColorTarget.rt != null;
        }

        /// <summary>
        /// 获取当前 RTHandle 底层 RenderTexture 的实际 MSAA 采样数。
        /// </summary>
        public static int GetActualMsaaSamples(RTHandle handle)
        {
            if (handle == null || handle.rt == null)
            {
                return 1;
            }

            return Mathf.Max(1, handle.rt.antiAliasing);
        }

        /// <summary>
        /// 构造单采样、无深度缓冲的离屏纹理描述符。
        /// </summary>
        public static RenderTextureDescriptor CreateOffscreenDescriptor(
            in RenderTextureDescriptor baseDesc,
            int width,
            int height,
            GraphicsFormat format,
            int msaaSamples = 1)
        {
            RenderTextureDescriptor desc = baseDesc;
            desc.width = Mathf.Max(1, width);
            desc.height = Mathf.Max(1, height);
            desc.graphicsFormat = format;
            desc.depthBufferBits = (int)DepthBits.None;
            desc.msaaSamples = Mathf.Max(1, msaaSamples);
            desc.useMipMap = false;
            desc.autoGenerateMips = false;
            desc.bindMS = false;
            desc.enableRandomWrite = false;
            return desc;
        }

        /// <summary>
        /// 构造单采样、无颜色缓冲的私有深度纹理描述符（供 SeedDepth 从 _CameraDepthTexture 还原硬件深度）。
        /// </summary>
        public static RenderTextureDescriptor CreateDepthOnlyDescriptor(
            in RenderTextureDescriptor baseDesc,
            int width,
            int height)
        {
            GraphicsFormat depthFormat = SystemInfo.GetGraphicsFormat(DefaultFormat.DepthStencil);
            if (depthFormat == GraphicsFormat.None)
            {
                depthFormat = GraphicsFormat.D24_UNorm_S8_UInt;
            }

            RenderTextureDescriptor desc = baseDesc;
            desc.width = Mathf.Max(1, width);
            desc.height = Mathf.Max(1, height);
            desc.graphicsFormat = GraphicsFormat.None;
            desc.depthStencilFormat = depthFormat;
            desc.msaaSamples = 1;
            desc.useMipMap = false;
            desc.autoGenerateMips = false;
            desc.bindMS = false;
            desc.enableRandomWrite = false;
            return desc;
        }

        /// <summary>
        /// 同步 URP 屏幕尺寸全局着色器参数（_ScreenParams / _ScaledScreenParams / _ScreenSize），
        /// 供降分辨率离屏捕获前切换并在绘制完成后恢复相机原值。
        /// </summary>
        public static void SetScreenSizeGlobals(
            CommandBuffer cmd,
            int screenWidth,
            int screenHeight,
            int scaledWidth,
            int scaledHeight)
        {
            float sw = Mathf.Max(1, screenWidth);
            float sh = Mathf.Max(1, screenHeight);
            float scw = Mathf.Max(1, scaledWidth);
            float sch = Mathf.Max(1, scaledHeight);

            cmd.SetGlobalVector(LayeredShaderNames.ScreenParamsId, new Vector4(sw, sh, 1f + 1f / sw, 1f + 1f / sh));
            cmd.SetGlobalVector(LayeredShaderNames.ScaledScreenParamsId, new Vector4(scw, sch, 1f + 1f / scw, 1f + 1f / sch));
            cmd.SetGlobalVector(LayeredShaderNames.ScreenSizeId, new Vector4(scw, sch, 1f / scw, 1f / sch));
        }

        /// <summary>
        /// 安全释放 RTHandle 并置空。
        /// </summary>
        public static void SafeRelease(ref RTHandle handle)
        {
            if (handle != null)
            {
                handle.Release();
                handle = null;
            }
        }

        private static bool SupportsRenderBlendSample(GraphicsFormat format)
        {
            return SystemInfo.IsFormatSupported(format, FormatUsage.Render)
                && SystemInfo.IsFormatSupported(format, FormatUsage.Blend)
                && SystemInfo.IsFormatSupported(format, FormatUsage.Sample)
                && SystemInfo.IsFormatSupported(format, FormatUsage.Linear);
        }

        private static bool SupportsRenderSample(GraphicsFormat format)
        {
            return SystemInfo.IsFormatSupported(format, FormatUsage.Render)
                && SystemInfo.IsFormatSupported(format, FormatUsage.Sample)
                && SystemInfo.IsFormatSupported(format, FormatUsage.Linear);
        }
    }
}
