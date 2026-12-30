using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Nova.LayeredPostProcessing
{
    /// <summary>
    /// 单相机单帧调度诊断快照，供编辑器观察与 Lab 自动化测试校验路径与资源计数。
    /// </summary>
    public struct LayeredCameraFrameStats
    {
        public int FrameCount;
        public int CameraInstanceId;
        public bool HasColor;
        public bool HasDistortion;
        public bool BloomExecuted;
        public int BloomMipCount;
        public LayeredVFXToneMappingMode ToneMappingMode;
        public bool UsedSeededDepth;
        public bool UsedMsaaResolve;
        public int FullScreenDrawCount;
        public Vector2Int VfxColorSize;
        public Vector2Int DistortionSize;
        public LayeredExecutionPathKind PathKind;
        public string DiagnosticMessage;
    }

    /// <summary>
    /// 持有 5 个核心 Pass 共享的帧级状态、RTHandle 纹理与运行时材质，并负责统一释放。
    /// </summary>
    internal sealed class LayeredPostProcessingContext : IDisposable
    {
        public const int MaxBloomMipLevels = 8;
        public const int DistortionIdleReleaseFrames = 60;

        public LayeredFrameSettings Settings;
        public LayerMask VfxLayerMask;

        public bool HasColor;
        public bool HasDistortion;
        public bool BloomActiveThisFrame;
        public int ActiveBloomMipCount;

        public GraphicsFormat ColorFormat;
        public GraphicsFormat BloomFormat;
        public GraphicsFormat DistortionFormat;

        public RTHandle VfxColorRT;
        public RTHandle VfxDepthRT;
        public RTHandle[] BloomMipDown = new RTHandle[MaxBloomMipLevels];
        public RTHandle[] BloomMipUp = new RTHandle[MaxBloomMipLevels];
        public RTHandle ActiveBloomOutputRT;
        public RTHandle DistortionRT;
        public RTHandle DistortionDepthRT;
        public RTHandle SourceColorRT;
        public RTHandle SecondaryColorRT;

        // 仅供 Lab 定量校验读取合成前 F(p) 使用，不参与正式运行时分配。
        public bool CaptureDebugVfxContribution;
        public RTHandle DebugVfxContributionRT;

        public Material BloomMaterial;
        public Material CompositeMaterial;
        public Material DistortionMaterial;
        public Material SeedDepthMaterial;

        public LayeredCameraFrameStats LastStats;

        private int distortionIdleFrames;
        private int lastDistortionIdleFrame = -1;

        public bool HasAllocatedDistortionTargets =>
            DistortionRT != null
            || DistortionDepthRT != null
            || SourceColorRT != null
            || SecondaryColorRT != null;

        /// <summary>
        /// 按需创建并缓存 4 个内部后处理运行时材质。
        /// </summary>
        public bool EnsureMaterials(out string errorMessage)
        {
            errorMessage = null;

            if (!EnsureMaterial(ref BloomMaterial, LayeredShaderNames.BloomShader, out errorMessage))
            {
                return false;
            }

            if (!EnsureMaterial(ref CompositeMaterial, LayeredShaderNames.CompositeShader, out errorMessage))
            {
                return false;
            }

            if (!EnsureMaterial(ref DistortionMaterial, LayeredShaderNames.DistortionShader, out errorMessage))
            {
                return false;
            }

            if (!EnsureMaterial(ref SeedDepthMaterial, LayeredShaderNames.SeedDepthShader, out errorMessage))
            {
                return false;
            }

            return true;
        }

        /// <summary>
        /// 每次相机开始调度前重置当帧有效标记与输出引用，严禁跨相机残留状态。
        /// </summary>
        public void BeginCameraFrame(int cameraInstanceId)
        {
            HasColor = false;
            HasDistortion = false;
            BloomActiveThisFrame = false;
            ActiveBloomMipCount = 0;
            ActiveBloomOutputRT = null;

            LastStats = new LayeredCameraFrameStats
            {
                FrameCount = Time.frameCount,
                CameraInstanceId = cameraInstanceId,
                PathKind = LayeredExecutionPathKind.Bypassed
            };
        }

        /// <summary>
        /// 跟踪热扭曲相关临时纹理的连续空闲帧数，超时后自动释放显存；每帧仅推进一次以兼容多相机。
        /// </summary>
        public void TickDistortionIdle(bool distortionActiveThisFrame, int frameCount)
        {
            if (distortionActiveThisFrame)
            {
                distortionIdleFrames = 0;
                lastDistortionIdleFrame = frameCount;
                return;
            }

            if (!HasAllocatedDistortionTargets)
            {
                distortionIdleFrames = 0;
                return;
            }

            if (frameCount == lastDistortionIdleFrame)
            {
                return;
            }

            lastDistortionIdleFrame = frameCount;
            distortionIdleFrames++;
            if (distortionIdleFrames >= DistortionIdleReleaseFrames)
            {
                ReleaseDistortionTargets();
            }
        }

        public void ReleaseDistortionTargets()
        {
            LayeredRTUtility.SafeRelease(ref DistortionRT);
            LayeredRTUtility.SafeRelease(ref DistortionDepthRT);
            LayeredRTUtility.SafeRelease(ref SourceColorRT);
            LayeredRTUtility.SafeRelease(ref SecondaryColorRT);
            distortionIdleFrames = 0;
        }

        public void ReleaseDebugTarget()
        {
            LayeredRTUtility.SafeRelease(ref DebugVfxContributionRT);
        }

        public void Dispose()
        {
            LayeredRTUtility.SafeRelease(ref VfxColorRT);
            LayeredRTUtility.SafeRelease(ref VfxDepthRT);
            ReleaseDistortionTargets();
            LayeredRTUtility.SafeRelease(ref DebugVfxContributionRT);

            for (int i = 0; i < MaxBloomMipLevels; i++)
            {
                LayeredRTUtility.SafeRelease(ref BloomMipDown[i]);
                LayeredRTUtility.SafeRelease(ref BloomMipUp[i]);
            }

            ActiveBloomOutputRT = null;

            CoreUtils.Destroy(BloomMaterial);
            CoreUtils.Destroy(CompositeMaterial);
            CoreUtils.Destroy(DistortionMaterial);
            CoreUtils.Destroy(SeedDepthMaterial);
            BloomMaterial = null;
            CompositeMaterial = null;
            DistortionMaterial = null;
            SeedDepthMaterial = null;
        }

        private static bool EnsureMaterial(ref Material material, string shaderName, out string errorMessage)
        {
            if (material != null)
            {
                errorMessage = null;
                return true;
            }

            Shader shader = Shader.Find(shaderName);
            if (shader == null)
            {
                errorMessage = $"缺少内置着色器：{shaderName}";
                return false;
            }

            material = CoreUtils.CreateEngineMaterial(shader);
            errorMessage = null;
            return true;
        }
    }
}
