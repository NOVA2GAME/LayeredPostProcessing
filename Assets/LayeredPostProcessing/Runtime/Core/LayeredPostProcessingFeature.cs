using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Nova.LayeredPostProcessing
{
    /// <summary>
    /// 单相机分层特效后处理 RendererFeature 入口。
    /// 特效后处理参数直接由场景/全局 URP Volume 中的独立组件（LayeredVFXBloom / LayeredVFXColorAdjustments / LayeredVFXToneMapping / LayeredVFXDistortion）驱动。
    /// </summary>
    [DisallowMultipleRendererFeature("Nova Layered Post Processing")]
    public sealed class LayeredPostProcessingFeature : ScriptableRendererFeature
    {
        /// <summary>
        /// 运行时全局总开关（仅 PlayMode 的 Game 相机生效，不影响 Scene View 预览）。
        /// 业务特效对象池可在 0 活跃特效或纯 UI 界面时置为 false，实现空帧零开销跳过。
        /// </summary>
        public static bool GlobalEnabled { get; set; } = true;

        [Header("基础配置")]
        [Tooltip("通道 2（颜色）与通道 3（扭曲）使用的专用图层；须从主 Renderer 的 Transparent Layer Mask 中剔除以避免双画。")]
        public LayerMask VfxLayerMask;

        [Tooltip("离屏特效颜色与私有深度的分辨率缩放（按需在不同画质 Renderer 上分别配置）。")]
        public LayeredResolutionScale VfxColorResolution = LayeredResolutionScale.Full;

        [Tooltip("Coverage：完整覆盖率合成（支持半透明与分离 Alpha 的加法粒子）；AdditiveOnly：纯加法发光兼容模式（兼容未分离 Alpha 的老式 Additive 粒子，零黑边）。")]
        public LayeredCompositeBlendMode CompositeBlendMode = LayeredCompositeBlendMode.Coverage;

        [Header("高级注入时机")]
        [Tooltip("离屏颜色与热扭曲的捕获时机，默认 AfterRenderingTransparents（500）。")]
        public RenderPassEvent CaptureEvent = RenderPassEvent.AfterRenderingTransparents;

        [Tooltip("特效独立 Bloom、合成与热扭曲应用的时机，默认 AfterRenderingPostProcessing（600，早于 URP 内置 FinalPost）。")]
        public RenderPassEvent CompositeEvent = RenderPassEvent.AfterRenderingPostProcessing;

        private LayeredPostProcessingContext context;
        private LayeredVFXDepthRequestPass depthRequestPass;
        private LayeredVFXCapturePass colorCapturePass;
        private LayeredVFXDistortionCapturePass distortionCapturePass;
        private LayeredVFXBloomPass bloomPass;
        private LayeredVFXCompositePass compositePass;
        private LayeredVFXDistortionApplyPass distortionApplyPass;

        private bool loggedIncompatibleFormat;
        private bool loggedMissingShader;
        private bool loggedMissingDistortionFormat;

        /// <summary>
        /// 最近一次主相机调度的诊断快照（供自动化测试读取）。
        /// </summary>
        public LayeredCameraFrameStats LastFrameStats => context != null ? context.LastStats : default;

        internal LayeredPostProcessingContext RuntimeContext => context;

        /// <summary>
        /// 供 Lab 定量验证使用的运行时参数临时覆盖委托，不序列化，不暴露到 Inspector。
        /// </summary>
        internal Func<LayeredFrameSettings, LayeredFrameSettings> SettingsOverrideHook { get; set; }

        // 仅在调度目标相机时修改局部副本，避免调试场景污染共享 Volume 或其他相机。
        internal delegate void CameraOverride(
            Camera camera,
            ref LayeredFrameSettings settings,
            ref bool color,
            ref bool distortion);
        internal event CameraOverride OnCameraOverride;

        public override void Create()
        {
            context?.Dispose();
            context = new LayeredPostProcessingContext();

            depthRequestPass = new LayeredVFXDepthRequestPass();
            colorCapturePass = new LayeredVFXCapturePass(context);
            distortionCapturePass = new LayeredVFXDistortionCapturePass(context);
            bloomPass = new LayeredVFXBloomPass(context);
            compositePass = new LayeredVFXCompositePass(context);
            distortionApplyPass = new LayeredVFXDistortionApplyPass(context);

            loggedIncompatibleFormat = false;
            loggedMissingShader = false;
            loggedMissingDistortionFormat = false;

            EnsureDefaultLayerMask();
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (context == null)
            {
                return;
            }

            ref CameraData cameraData = ref renderingData.cameraData;
            if (!ShouldProcessCamera(in cameraData))
            {
                return;
            }

            Camera camera = cameraData.camera;
            context.BeginCameraFrame(camera != null ? camera.GetInstanceID() : 0);

            if (Application.isPlaying && cameraData.cameraType == CameraType.Game && !GlobalEnabled)
            {
                context.TickDistortionIdle(false, Time.frameCount);
                context.LastStats.PathKind = LayeredExecutionPathKind.Bypassed;
                return;
            }

            int effectiveMask = VfxLayerMask.value;
            if (effectiveMask == 0 || (camera != null && (camera.cullingMask & effectiveMask) == 0))
            {
                context.LastStats.PathKind = LayeredExecutionPathKind.Bypassed;
                return;
            }

            if (!context.EnsureMaterials(out string shaderError))
            {
                context.LastStats.PathKind = LayeredExecutionPathKind.Incompatible;
                context.LastStats.DiagnosticMessage = shaderError;
                if (!loggedMissingShader)
                {
                    loggedMissingShader = true;
                    Debug.LogError($"[Nova.LayeredPostProcessing] {shaderError}");
                }

                return;
            }

            if (!LayeredRTUtility.TryGetColorCaptureFormat(out GraphicsFormat colorFormat))
            {
                context.LastStats.PathKind = LayeredExecutionPathKind.Incompatible;
                context.LastStats.DiagnosticMessage = "当前设备不支持带 Alpha 的浮点渲染/混合/采样格式，无法启用离屏颜色捕获。";
                if (!loggedIncompatibleFormat)
                {
                    loggedIncompatibleFormat = true;
                    Debug.LogError($"[Nova.LayeredPostProcessing] {context.LastStats.DiagnosticMessage}");
                }

                return;
            }

            LayeredRTUtility.TryGetBloomFormat(out GraphicsFormat bloomFormat);
            bool distortionFormatSupported = LayeredRTUtility.TryGetDistortionFormat(out GraphicsFormat distortionFormat);

            context.ColorFormat = colorFormat;
            context.BloomFormat = bloomFormat != GraphicsFormat.None ? bloomFormat : colorFormat;
            context.DistortionFormat = distortionFormat;
            context.VfxLayerMask = VfxLayerMask;

            LayeredFrameSettings settings = LayeredFrameSettings.FromVolumeStack(
                VolumeManager.instance.stack,
                VfxColorResolution,
                CompositeBlendMode);

            if (SettingsOverrideHook != null)
            {
                settings = SettingsOverrideHook(settings);
            }

            bool hasColor = true;
            bool distortionEnabled = settings.IsDistortionActive;
            OnCameraOverride?.Invoke(camera, ref settings, ref hasColor, ref distortionEnabled);
            context.Settings = settings;
            context.LastStats.ToneMappingMode = settings.ToneMappingMode;

            bool hasDistortion = distortionEnabled && settings.IsDistortionActive && distortionFormatSupported;
            if (distortionEnabled && settings.IsDistortionActive && !distortionFormatSupported && !loggedMissingDistortionFormat)
            {
                loggedMissingDistortionFormat = true;
                Debug.LogWarning("[Nova.LayeredPostProcessing] 当前设备不支持有符号浮点偏移纹理（RG16F/RGBA16F），已自动停用屏幕空间热扭曲。");
            }

            context.HasColor = hasColor;
            context.HasDistortion = hasDistortion;
            context.LastStats.HasColor = hasColor;
            context.LastStats.HasDistortion = hasDistortion;
            context.TickDistortionIdle(hasDistortion, Time.frameCount);

            if (!hasColor && !hasDistortion)
            {
                context.LastStats.PathKind = LayeredExecutionPathKind.Bypassed;
                return;
            }

            RenderPassEvent compositeEvent = CompositeEvent <= RenderPassEvent.AfterRenderingPostProcessing
                ? CompositeEvent
                : RenderPassEvent.AfterRenderingPostProcessing;
            RenderPassEvent captureEvent = CaptureEvent <= compositeEvent
                ? CaptureEvent
                : RenderPassEvent.AfterRenderingTransparents;
            if (captureEvent > compositeEvent)
            {
                captureEvent = RenderPassEvent.AfterRenderingTransparents;
                compositeEvent = RenderPassEvent.AfterRenderingPostProcessing;
            }

            colorCapturePass.renderPassEvent = captureEvent;
            distortionCapturePass.renderPassEvent = captureEvent;
            bloomPass.renderPassEvent = compositeEvent;
            compositePass.renderPassEvent = compositeEvent;
            distortionApplyPass.renderPassEvent = compositeEvent;

            // 当捕获晚于 BeforeRenderingTransparents(450) 时，提前声明 Depth 输入以确保 URP 在主透明物之前完成 CopyDepth
            if (captureEvent >= RenderPassEvent.BeforeRenderingTransparents)
            {
                renderer.EnqueuePass(depthRequestPass);
            }

            // CaptureEvent：按需捕获通道 2（颜色 + SeedDepth 私有深度）与通道 3（扭曲 + SeedDepth 私有深度）
            if (hasColor)
            {
                renderer.EnqueuePass(colorCapturePass);
            }

            if (hasDistortion)
            {
                renderer.EnqueuePass(distortionCapturePass);
            }

            // CompositeEvent：先按需执行独立 Bloom，再按扭曲作用范围决定合成与扭曲应用先后顺序
            if (hasColor && settings.IsBloomActive)
            {
                renderer.EnqueuePass(bloomPass);
            }

            if (hasColor && !hasDistortion)
            {
                renderer.EnqueuePass(compositePass);
            }
            else if (!hasColor && hasDistortion)
            {
                renderer.EnqueuePass(distortionApplyPass);
            }
            else if (settings.DistortionTarget == LayeredDistortionTarget.SceneAndVFX)
            {
                renderer.EnqueuePass(compositePass);
                renderer.EnqueuePass(distortionApplyPass);
            }
            else
            {
                renderer.EnqueuePass(distortionApplyPass);
                renderer.EnqueuePass(compositePass);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                context?.Dispose();
                context = null;
            }
        }

        private bool ShouldProcessCamera(in CameraData cameraData)
        {
            if (cameraData.camera == null)
            {
                return false;
            }

            if (cameraData.renderType != CameraRenderType.Base)
            {
                return false;
            }

            CameraType cameraType = cameraData.cameraType;
            if (cameraType != CameraType.Game && cameraType != CameraType.SceneView)
            {
                return false;
            }

            if (cameraData.cameraTargetDescriptor.graphicsFormat == GraphicsFormat.None)
            {
                return false;
            }

            return true;
        }

        private void EnsureDefaultLayerMask()
        {
            if (VfxLayerMask.value != 0)
            {
                return;
            }

            int layer = LayerMask.NameToLayer(LayeredShaderNames.DefaultVFXLayerName);
            if (layer >= 0)
            {
                VfxLayerMask = 1 << layer;
            }
        }
    }
}
