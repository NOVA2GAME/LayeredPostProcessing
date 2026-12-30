using System.Collections.Generic;
using System.Linq;
using Nova.LayeredPostProcessing;
using Nova.LayeredPostProcessing.Editor;
using Nova.LayeredPostProcessingLab;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Nova.LayeredPostProcessing.Tests.EditMode
{
    public sealed class LayeredPostProcessingEditModeTests
    {
        const string ValidationScenePath = "Assets/LayeredPostProcessingLab/Scenes/LayeredVFXValidation.unity";

        // 着色器与渲染通道
        [Test]
        public void HiddenAndTemplateShaders_AreResolvable()
        {
            Assert.IsNotNull(Shader.Find(LayeredShaderNames.BloomShader), "缺少 Bloom Hidden Shader");
            Assert.IsNotNull(Shader.Find(LayeredShaderNames.CompositeShader), "缺少 Composite Hidden Shader");
            Assert.IsNotNull(Shader.Find(LayeredShaderNames.DistortionShader), "缺少 Distortion Hidden Shader");
            Assert.IsNotNull(Shader.Find(LayeredShaderNames.SeedDepthShader), "缺少 SeedDepth Hidden Shader");
            Assert.IsNotNull(Shader.Find(LayeredShaderNames.VFXColorTemplateShader), "缺少 VFXColor 模板 Shader");
            Assert.IsNotNull(Shader.Find(LayeredShaderNames.VFXDistortionTemplateShader), "缺少 VFXDistortion 模板 Shader");
            Assert.IsNotNull(Shader.Find(LayeredShaderNames.VFXDualPassTemplateShader), "缺少 VFXDualPass 模板 Shader");
        }

        [Test]
        public void HiddenShaderPassIndicesMatchRuntimeDraws()
        {
            using LayeredPostProcessingContext context = new();
            Assert.IsTrue(context.EnsureMaterials(out string error), error);

            // 运行时按索引绘制。即使 Shader.Find 能找到资源，交换两个 Pass 仍会选错着色器程序。
            AssertPassOrder(context.BloomMaterial, "LayeredVFXBloomPrefilter", "LayeredVFXBloomHqDownsample",
                "LayeredVFXBloomHqUpsample", "LayeredVFXBloomKawaseDownsample", "LayeredVFXBloomKawaseUpsample");
            AssertPassOrder(context.CompositeMaterial, "LayeredVFXCompositeDirectBlend",
                "LayeredVFXCompositeExplicit", "LayeredVFXCompositeDebug", "LayeredVFXCompositeDirectAdditive");
            AssertPassOrder(context.DistortionMaterial, "LayeredVFXDistortionCopyColor", "LayeredVFXDistortionApply");
            AssertPassOrder(context.SeedDepthMaterial, "LayeredVFXSeedDepthPoint", "LayeredVFXSeedDepthClosest");
        }

        static void AssertPassOrder(Material material, params string[] passNames)
        {
            Assert.IsFalse(ShaderUtil.ShaderHasError(material.shader), material.shader.name);
            for (int index = 0; index < passNames.Length; index++)
                Assert.AreEqual(index, material.FindPass(passNames[index]), passNames[index]);
        }

        [Test]
        public void PassEventsAndDepthInputsMatchUrpScheduling()
        {
            using LayeredPostProcessingContext context = new();
            LayeredVFXDepthRequestPass depthRequest = new();
            LayeredVFXCapturePass color = new(context);
            LayeredVFXDistortionCapturePass distortion = new(context);
            LayeredVFXDistortionApplyPass apply = new(context);

            Assert.AreEqual(RenderPassEvent.BeforeRenderingTransparents, depthRequest.renderPassEvent);
            Assert.AreEqual(ScriptableRenderPassInput.Depth, depthRequest.input & ScriptableRenderPassInput.Depth);
            Assert.AreEqual(RenderPassEvent.AfterRenderingTransparents, color.renderPassEvent);
            Assert.AreEqual(RenderPassEvent.AfterRenderingTransparents, distortion.renderPassEvent);
            Assert.AreEqual(RenderPassEvent.AfterRenderingPostProcessing, new LayeredVFXBloomPass(context).renderPassEvent);
            Assert.AreEqual(RenderPassEvent.AfterRenderingPostProcessing, new LayeredVFXCompositePass(context).renderPassEvent);
            Assert.AreEqual(RenderPassEvent.AfterRenderingPostProcessing, apply.renderPassEvent);

            foreach (ScriptableRenderPass pass in new ScriptableRenderPass[] { color, distortion, apply })
                Assert.AreEqual(ScriptableRenderPassInput.Depth, pass.input & ScriptableRenderPassInput.Depth, pass.GetType().Name);
        }

        // 独立 Volume 组件与帧级快照
        [Test]
        public void VolumeComponents_DefaultInactiveAndActivateIndependently()
        {
            var bloom = ScriptableObject.CreateInstance<LayeredVFXBloom>();
            var colorAdjust = ScriptableObject.CreateInstance<LayeredVFXColorAdjustments>();
            var tone = ScriptableObject.CreateInstance<LayeredVFXToneMapping>();
            var distortion = ScriptableObject.CreateInstance<LayeredVFXDistortion>();
            try
            {
                Assert.IsFalse(bloom.IsActive(), "默认 Intensity=0 时 Bloom 应休眠");
                Assert.IsFalse(colorAdjust.IsActive(), "默认参数下 ColorAdjustments 应休眠");
                Assert.IsFalse(tone.IsActive(), "默认 Mode=None 时 ToneMapping 应休眠");
                Assert.IsFalse(distortion.IsActive(), "默认 Scale=0 时 Distortion 应休眠");

                bloom.Intensity.Override(1.2f);
                Assert.IsTrue(bloom.IsActive());

                colorAdjust.PostExposure.Override(-0.5f);
                Assert.IsTrue(colorAdjust.IsActive());
                colorAdjust.PostExposure.Override(0f);
                colorAdjust.Saturation.Override(-50f);
                Assert.IsTrue(colorAdjust.IsActive());

                tone.Mode.Override(LayeredVFXToneMappingMode.SoftClip);
                Assert.IsTrue(tone.IsActive());

                distortion.Scale.Override(1.5f);
                Assert.IsTrue(distortion.IsActive());
            }
            finally
            {
                Object.DestroyImmediate(bloom);
                Object.DestroyImmediate(colorAdjust);
                Object.DestroyImmediate(tone);
                Object.DestroyImmediate(distortion);
            }
        }

        [Test]
        public void FrameSettings_DefaultDisablesEffectsWhilePreservingColorResolution()
        {
            LayeredFrameSettings defaults = LayeredFrameSettings.CreateDefault(LayeredResolutionScale.ThreeQuarter);
            Assert.AreEqual(LayeredResolutionScale.ThreeQuarter, defaults.VfxColorResolution);
            Assert.IsFalse(defaults.IsBloomActive);
            Assert.IsFalse(defaults.IsColorAdjustmentsActive);
            Assert.IsFalse(defaults.IsDistortionActive);
            Assert.AreEqual(LayeredVFXToneMappingMode.None, defaults.ToneMappingMode);
        }

        [Test]
        public void NextCameraClearsTransientOutputsButRetainsReusableTargets()
        {
            using LayeredPostProcessingContext context = new();
            context.BeginCameraFrame(11);
            context.HasColor = true;
            context.HasDistortion = true;
            context.BloomActiveThisFrame = true;
            context.ActiveBloomMipCount = 1;
            context.LastStats.UsedSeededDepth = true;
            context.LastStats.FullScreenDrawCount = 3;
            context.LastStats.PathKind = LayeredExecutionPathKind.ColorAndDistortionSceneOnly;
            context.BloomMipDown[0] = RTHandles.Alloc(new RenderTexture(8, 4, 0));
            context.ActiveBloomOutputRT = context.BloomMipDown[0];

            // 同一帧可以连续渲染多个相机，第二台的空帧必须与第一台的输出解绑。
            context.BeginCameraFrame(22);
            Assert.AreEqual(22, context.LastStats.CameraInstanceId);
            Assert.AreEqual(0, context.LastStats.FullScreenDrawCount);
            Assert.AreEqual(LayeredExecutionPathKind.Bypassed, context.LastStats.PathKind);
            Assert.IsFalse(context.HasColor || context.HasDistortion || context.BloomActiveThisFrame);
            Assert.IsFalse(context.LastStats.UsedSeededDepth);
            Assert.AreEqual(0, context.ActiveBloomMipCount);
            Assert.IsNull(context.ActiveBloomOutputRT);
            Assert.IsNotNull(context.BloomMipDown[0].rt);
        }

        [Test]
        public void BloomMipCount_NeverDropsBelowTwoPixels()
        {
            Assert.AreEqual(1, LayeredRTUtility.ComputeBloomMipCount(2, 2, 6));
            Assert.AreEqual(1, LayeredRTUtility.ComputeBloomMipCount(3, 100, 6));
            Assert.GreaterOrEqual(LayeredRTUtility.ComputeBloomMipCount(960, 540, 6), 5);
            Assert.LessOrEqual(LayeredRTUtility.ComputeBloomMipCount(960, 540, 3), 3);
        }

        [Test]
        public void CameraColorReadability_RejectsBackBuffer()
        {
            RTHandle color = RTHandles.Alloc(new RenderTexture(16, 8, 0));
            RTHandle backBuffer = RTHandles.Alloc(new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget));
            try
            {
                Assert.IsTrue(LayeredRTUtility.IsCameraColorReadable(color));
                Assert.IsFalse(LayeredRTUtility.IsCameraColorReadable(backBuffer));
            }
            finally
            {
                color.Release();
                backBuffer.Release();
            }
        }

        // 材质审计
        [TestCase(2451, false)]
        [TestCase(2500, false)]
        [TestCase(2501, true)]
        [TestCase(3501, true)]
        [TestCase(5000, true)]
        public void MaterialAuditMatchesTransparentCaptureRange(int queue, bool captured)
        {
            Material material = new(Shader.Find(LayeredShaderNames.VFXColorTemplateShader))
            {
                renderQueue = queue
            };
            try
            {
                List<LayeredDiagnosticIssue> issues = new();
                LayeredPostProcessingConfigurationCheck.AuditMaterial(material, issues);
                Assert.AreEqual(!captured, issues.Exists(issue => issue.Severity == LayeredDiagnosticSeverity.Error));
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void MaterialAudit_DetectsInvalidAdditiveAlphaBlend()
        {
            Shader shader = Shader.Find(LayeredShaderNames.VFXColorTemplateShader);
            Assert.IsNotNull(shader);

            Material mat = new Material(shader);
            try
            {
                // 故意制造未分离的加法 Alpha 混合错误
                mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                mat.SetFloat("_DstBlend", (float)BlendMode.One);
                mat.SetFloat("_SrcAlphaBlend", (float)BlendMode.SrcAlpha);
                mat.SetFloat("_DstAlphaBlend", (float)BlendMode.One);
                mat.renderQueue = (int)RenderQueue.Transparent;

                List<LayeredDiagnosticIssue> issues = new();
                LayeredPostProcessingConfigurationCheck.AuditMaterial(mat, issues);
                Assert.IsTrue(issues.Exists(x => x.Severity == LayeredDiagnosticSeverity.Error), "应检测到加法 Alpha 混合错误");

                LayeredMaterialBlendUtility.ApplyColorBlendPreset(mat, LayeredColorBlendPreset.AdditiveAlpha);
                issues.Clear();
                LayeredPostProcessingConfigurationCheck.AuditMaterial(mat, issues);
                Assert.IsFalse(issues.Exists(x => x.Severity == LayeredDiagnosticSeverity.Error), "修复为 Zero One 后不应再报错误");
            }
            finally
            {
                Object.DestroyImmediate(mat);
            }
        }

        [Test]
        public void MaterialAudit_AdditiveOnlySkipsLegacyAdditiveAlphaError()
        {
            Shader shader = Shader.Find(LayeredShaderNames.VFXColorTemplateShader);
            Assert.IsNotNull(shader);

            Material mat = new Material(shader);
            try
            {
                mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                mat.SetFloat("_DstBlend", (float)BlendMode.One);
                mat.SetFloat("_SrcAlphaBlend", (float)BlendMode.SrcAlpha);
                mat.SetFloat("_DstAlphaBlend", (float)BlendMode.One);
                mat.renderQueue = (int)RenderQueue.Transparent;

                List<LayeredDiagnosticIssue> coverageIssues = new();
                LayeredPostProcessingConfigurationCheck.AuditMaterial(mat, coverageIssues, LayeredCompositeBlendMode.Coverage);
                Assert.IsTrue(coverageIssues.Exists(x => x.Severity == LayeredDiagnosticSeverity.Error), "Coverage 模式应报未分离 Alpha 错误");

                List<LayeredDiagnosticIssue> additiveOnlyIssues = new();
                LayeredPostProcessingConfigurationCheck.AuditMaterial(mat, additiveOnlyIssues, LayeredCompositeBlendMode.AdditiveOnly);
                Assert.IsFalse(additiveOnlyIssues.Exists(x => x.Severity == LayeredDiagnosticSeverity.Error), "AdditiveOnly 模式应兼容老式未分离 Alpha 的加法材质");
            }
            finally
            {
                Object.DestroyImmediate(mat);
            }
        }

        [Test]
        public void RendererAudit_DetectsInvertedCaptureAndCompositeEvents()
        {
            UniversalRendererData rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
            LayeredPostProcessingFeature feature = ScriptableObject.CreateInstance<LayeredPostProcessingFeature>();

            try
            {
                feature.VfxLayerMask = 1 << 8;
                feature.CaptureEvent = RenderPassEvent.AfterRenderingPostProcessing;
                feature.CompositeEvent = RenderPassEvent.AfterRenderingTransparents;
                rendererData.transparentLayerMask = ~(1 << 8);
                rendererData.intermediateTextureMode = IntermediateTextureMode.Always;

                List<LayeredDiagnosticIssue> issues = new List<LayeredDiagnosticIssue>();
                LayeredPostProcessingConfigurationCheck.AuditRenderer(rendererData, feature, issues);

                LayeredDiagnosticIssue orderIssue = issues.Find(x => x.Severity == LayeredDiagnosticSeverity.Error && x.Message.Contains("CaptureEvent"));
                Assert.IsNotNull(orderIssue, "CaptureEvent 晚于 CompositeEvent 时应报告错误");
                Assert.IsNotNull(orderIssue.FixAction, "应提供一键恢复默认注入时机的修复动作");

                orderIssue.FixAction.Invoke();
                Assert.AreEqual(RenderPassEvent.AfterRenderingTransparents, feature.CaptureEvent);
                Assert.AreEqual(RenderPassEvent.AfterRenderingPostProcessing, feature.CompositeEvent);
            }
            finally
            {
                Object.DestroyImmediate(feature);
                Object.DestroyImmediate(rendererData);
            }
        }

        [Test]
        public void RendererAudit_DetectsDisabledFeatureAndInvalidCompositeEvent()
        {
            UniversalRendererData rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
            LayeredPostProcessingFeature feature = ScriptableObject.CreateInstance<LayeredPostProcessingFeature>();

            try
            {
                feature.VfxLayerMask = 1 << 8;
                rendererData.transparentLayerMask = ~(1 << 8);
                rendererData.intermediateTextureMode = IntermediateTextureMode.Always;

                // 1. 禁用的 Feature 应报告 Error 并支持一键启用
                feature.SetActive(false);
                List<LayeredDiagnosticIssue> issues = new();
                LayeredPostProcessingConfigurationCheck.AuditRenderer(rendererData, feature, issues);
                LayeredDiagnosticIssue disabledIssue = issues.Find(x => x.Severity == LayeredDiagnosticSeverity.Error && x.Message.Contains("禁用"));
                Assert.IsNotNull(disabledIssue, "禁用 Feature 应报错防静默丢特效");
                disabledIssue.FixAction.Invoke();
                Assert.IsTrue(feature.isActive);

                // 2. CompositeEvent > 600 应报告 Error 并支持重置回 600
                feature.CompositeEvent = RenderPassEvent.AfterRendering;
                issues.Clear();
                LayeredPostProcessingConfigurationCheck.AuditRenderer(rendererData, feature, issues);
                LayeredDiagnosticIssue lateIssue = issues.Find(x => x.Severity == LayeredDiagnosticSeverity.Error && x.Message.Contains("CompositeEvent"));
                Assert.IsNotNull(lateIssue, "CompositeEvent > 600 应报错防错过 FinalPost");
                lateIssue.FixAction.Invoke();
                Assert.AreEqual(RenderPassEvent.AfterRenderingPostProcessing, feature.CompositeEvent);

                // 3. CompositeEvent = 550 应报告 Warning 并支持重置回 600
                feature.CompositeEvent = RenderPassEvent.BeforeRenderingPostProcessing;
                issues.Clear();
                LayeredPostProcessingConfigurationCheck.AuditRenderer(rendererData, feature, issues);
                LayeredDiagnosticIssue earlyIssue = issues.Find(x => x.Severity == LayeredDiagnosticSeverity.Warning && x.Message.Contains("CompositeEvent"));
                Assert.IsNotNull(earlyIssue, "CompositeEvent 偏离 600 应给出警告");
                earlyIssue.FixAction.Invoke();
                Assert.AreEqual(RenderPassEvent.AfterRenderingPostProcessing, feature.CompositeEvent);
            }
            finally
            {
                Object.DestroyImmediate(feature);
                Object.DestroyImmediate(rendererData);
            }
        }

        [Test]
        public void MaterialAudit_DetectsStandardParticlesUnlitAdditiveAlphaError()
        {
            Shader particlesUnlit = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            Assert.IsNotNull(particlesUnlit);

            Material mat = new Material(particlesUnlit)
            {
                renderQueue = (int)RenderQueue.Transparent
            };

            try
            {
                mat.SetFloat("_Surface", 1f);
                mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                mat.SetFloat("_DstBlend", (float)BlendMode.One);
                mat.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
                mat.SetFloat("_DstBlendAlpha", (float)BlendMode.One);

                List<LayeredDiagnosticIssue> coverageIssues = new();
                LayeredPostProcessingConfigurationCheck.AuditMaterial(mat, coverageIssues, LayeredCompositeBlendMode.Coverage);
                LayeredDiagnosticIssue alphaIssue = coverageIssues.Find(x => x.Severity == LayeredDiagnosticSeverity.Error);
                Assert.IsNotNull(alphaIssue, "标准 URP Particles/Unlit 加法默认 Alpha (One, One) 在 Coverage 下应报错");
                Assert.IsNotNull(alphaIssue.FixAction);

                // AdditiveOnly 模式下兼容不报错
                List<LayeredDiagnosticIssue> additiveIssues = new();
                LayeredPostProcessingConfigurationCheck.AuditMaterial(mat, additiveIssues, LayeredCompositeBlendMode.AdditiveOnly);
                Assert.IsFalse(additiveIssues.Exists(x => x.Severity == LayeredDiagnosticSeverity.Error));

                // 一键修复后 Coverage 审计应通过
                alphaIssue.FixAction.Invoke();
                Assert.AreEqual((float)BlendMode.Zero, mat.GetFloat("_SrcBlendAlpha"));
                Assert.AreEqual((float)BlendMode.One, mat.GetFloat("_DstBlendAlpha"));
                coverageIssues.Clear();
                LayeredPostProcessingConfigurationCheck.AuditMaterial(mat, coverageIssues, LayeredCompositeBlendMode.Coverage);
                Assert.IsFalse(coverageIssues.Exists(x => x.Severity == LayeredDiagnosticSeverity.Error));
            }
            finally
            {
                Object.DestroyImmediate(mat);
            }
        }

        [Test]
        public void Context_TickDistortionIdle_ReleasesTargetsAfterIdleThreshold()
        {
            using LayeredPostProcessingContext context = new();
            context.DistortionRT = RTHandles.Alloc(new RenderTexture(8, 4, 0));
            context.DistortionDepthRT = RTHandles.Alloc(new RenderTexture(8, 4, 24));
            context.SourceColorRT = RTHandles.Alloc(new RenderTexture(16, 8, 0));
            context.SecondaryColorRT = RTHandles.Alloc(new RenderTexture(16, 8, 0));

            Assert.IsTrue(context.HasAllocatedDistortionTargets);

            // 同帧多相机重复调用不应提前推进空闲帧计数
            for (int cam = 0; cam < 10; cam++)
            {
                context.TickDistortionIdle(false, 100);
            }

            Assert.IsTrue(context.HasAllocatedDistortionTargets);

            // 推进至阈值前一帧仍保留缓存（避免频繁抖动分配）
            for (int f = 1; f < LayeredPostProcessingContext.DistortionIdleReleaseFrames - 1; f++)
            {
                context.TickDistortionIdle(false, 100 + f);
            }

            Assert.IsTrue(context.HasAllocatedDistortionTargets);

            // 达到空闲阈值帧后自动释放全部扭曲相关 RT
            context.TickDistortionIdle(false, 100 + LayeredPostProcessingContext.DistortionIdleReleaseFrames);
            Assert.IsFalse(context.HasAllocatedDistortionTargets);
            Assert.IsNull(context.DistortionRT);
            Assert.IsNull(context.DistortionDepthRT);
            Assert.IsNull(context.SourceColorRT);
            Assert.IsNull(context.SecondaryColorRT);
        }

        [Test]
        public void MaterialAudit_AcceptsStandardUrpTransparentShadersByDefault()
        {
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit");
            Assert.IsNotNull(unlit);
            Material mat = new Material(unlit)
            {
                renderQueue = (int)RenderQueue.Transparent
            };

            try
            {
                List<LayeredDiagnosticIssue> issues = new List<LayeredDiagnosticIssue>();
                LayeredPostProcessingConfigurationCheck.AuditMaterial(mat, issues);
                Assert.IsFalse(issues.Exists(x => x.Severity >= LayeredDiagnosticSeverity.Warning), "默认应直接兼容标准 URP 透明材质");
            }
            finally
            {
                Object.DestroyImmediate(mat);
            }
        }

        [Test]
        public void RendererAudit_PassesWithoutProfileAssetAndAtDownsampledResolution()
        {
            UniversalRendererData rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
            LayeredPostProcessingFeature feature = ScriptableObject.CreateInstance<LayeredPostProcessingFeature>();

            try
            {
                feature.VfxLayerMask = 1 << 8;
                feature.VfxColorResolution = LayeredResolutionScale.ThreeQuarter;
                rendererData.transparentLayerMask = ~(1 << 8);
                rendererData.intermediateTextureMode = IntermediateTextureMode.Auto;

                List<LayeredDiagnosticIssue> issues = new List<LayeredDiagnosticIssue>();
                LayeredPostProcessingConfigurationCheck.AuditRenderer(rendererData, feature, issues);
                Assert.IsFalse(
                    issues.Exists(x => x.Severity >= LayeredDiagnosticSeverity.Warning),
                    "无独立 Profile 且为 ThreeQuarter 分辨率时不应产生错误或告警");
            }
            finally
            {
                Object.DestroyImmediate(feature);
                Object.DestroyImmediate(rendererData);
            }
        }

        // 直接检查已保存的工程资产，避免重新生成场景时掩盖错误引用
        [Test]
        public void QualityLevelsMountFeatureAndExcludeTheVfxLayerFromTransparentDraws()
        {
            int layer = LayerMask.NameToLayer(LayeredShaderNames.DefaultVFXLayerName);
            Assert.GreaterOrEqual(layer, 0, "未找到 LayeredVFX 图层");

            var qualityNames = QualitySettings.names;
            Assert.IsNotEmpty(qualityNames);
            for (int index = 0; index < qualityNames.Length; index++)
            {
                string name = qualityNames[index];
                var pipeline = (QualitySettings.GetRenderPipelineAssetAt(index) ?? GraphicsSettings.defaultRenderPipeline)
                    as UniversalRenderPipelineAsset;
                Assert.IsNotNull(pipeline, name);

                using SerializedObject settings = new(pipeline);
                int defaultIndex = settings.FindProperty("m_DefaultRendererIndex").intValue;
                SerializedProperty renderers = settings.FindProperty("m_RendererDataList");
                Assert.That(defaultIndex, Is.InRange(0, renderers.arraySize - 1), name);
                var renderer = renderers.GetArrayElementAtIndex(defaultIndex).objectReferenceValue as UniversalRendererData;
                Assert.IsNotNull(renderer, name);
                var features = renderer.rendererFeatures.OfType<LayeredPostProcessingFeature>().ToArray();
                Assert.AreEqual(1, features.Length, name);
                var feature = features[0];
                string location = $"{name}（{AssetDatabase.GetAssetPath(renderer)}）";
                Assert.IsTrue(feature.isActive, $"分层 Feature 已停用：{location}");
                Assert.AreNotEqual(0, feature.VfxLayerMask.value & (1 << layer), $"{location} 未捕获 LayeredVFX 层");
                Assert.AreEqual(0, renderer.transparentLayerMask.value & feature.VfxLayerMask.value,
                    $"{location} 的透明渲染掩码与特效层重叠，可能双画");
                Assert.AreEqual(IntermediateTextureMode.Always, renderer.intermediateTextureMode,
                    $"{location} 的 Intermediate Texture 未设为 Always");
            }
        }

        [Test]
        public void ValidationSceneProvidesBothChannelsAndThreeDistinctVolumeInputs()
        {
            Scene scene = SceneManager.GetSceneByPath(ValidationScenePath);
            bool wasListed = scene.IsValid();
            bool openedByTest = !wasListed || !scene.isLoaded;
            if (openedByTest)
                scene = EditorSceneManager.OpenScene(ValidationScenePath, OpenSceneMode.Additive);

            try
            {
                var roots = scene.GetRootGameObjects();
                var controllers = roots.SelectMany(root => root.GetComponentsInChildren<LayeredValidationController>(true)).ToArray();
                Assert.AreEqual(1, controllers.Length);
                var controller = controllers[0];
                Assert.IsNotNull(controller.TargetCamera);
                Assert.IsNotNull(controller.SceneVolume);
                Assert.IsTrue(controller.Stage.IsBound, "场景对照物引用不完整");
                Assert.IsTrue(controller.SceneVolume.isGlobal);
                Assert.IsNotNull(controller.RealBackdropRoot);
                Assert.IsNotNull(controller.BlackBackdropRoot);
                Assert.AreNotSame(controller.RealBackdropRoot, controller.BlackBackdropRoot);
                var data = controller.TargetCamera.GetComponent<UniversalAdditionalCameraData>();
                Assert.IsNotNull(data);
                Assert.AreEqual(CameraRenderType.Base, data.renderType);
                Assert.IsTrue(data.renderPostProcessing);
                Assert.AreNotEqual(0, data.volumeLayerMask.value & (1 << controller.SceneVolume.gameObject.layer));
                AssertScenario(controller.ScenarioAProfile, 3f, TonemappingMode.ACES);
                AssertScenario(controller.ScenarioBProfile, 0f, TonemappingMode.Neutral);
                AssertScenario(controller.ScenarioCProfile, 0.4f, TonemappingMode.Neutral);
                AssertValidationObjects(controller);
            }
            finally
            {
                if (openedByTest && scene.isLoaded)
                    EditorSceneManager.CloseScene(scene, !wasListed);
            }
        }

        [Test]
        public void PixelProbe_RejectsEmptyOrMismatchedComparisons()
        {
            var frame = new Color[16];
            Assert.Throws<System.ArgumentException>(() =>
                LayeredPixelProbe.ComparePixels(frame, frame, 5, 4, new RectInt(0, 0, 1, 1)));
            Assert.Throws<System.ArgumentOutOfRangeException>(() =>
                LayeredPixelProbe.ComparePixels(frame, frame, 4, 4, new RectInt(4, 0, 1, 1)));
            var clipped = LayeredPixelProbe.ComparePixels(frame, frame, 4, 4, new RectInt(-1, -1, 3, 3));
            Assert.AreEqual(4, clipped.SampleCount);
        }

        static void AssertValidationObjects(LayeredValidationController controller)
        {
            int layer = LayerMask.NameToLayer(LayeredShaderNames.DefaultVFXLayerName);
            Assert.GreaterOrEqual(layer, 0);
            Assert.AreNotEqual(0, controller.TargetCamera.cullingMask & (1 << layer));

            LayeredValidationStage stage = controller.Stage;
            Assert.IsNotNull(stage);
            Assert.IsTrue(stage.IsBound, "控制器 Stage 引用不完整");

            GameObject CheckStageNode(GameObject node, string fieldName)
            {
                Assert.IsNotNull(node, $"Stage.{fieldName} 为空");
                Assert.AreEqual(controller.gameObject.scene, node.scene, $"Stage.{fieldName} 不在验证场景内");
                return node;
            }

            GameObject alphaBack = CheckStageNode(stage.AlphaBack, nameof(stage.AlphaBack));
            GameObject alphaFront = CheckStageNode(stage.AlphaFront, nameof(stage.AlphaFront));
            GameObject sparkNode = CheckStageNode(stage.Spark, nameof(stage.Spark));
            GameObject fireballNode = CheckStageNode(stage.Fireball, nameof(stage.Fireball));
            GameObject beamNode = CheckStageNode(stage.Beam, nameof(stage.Beam));
            GameObject shockwaveNode = CheckStageNode(stage.Shockwave, nameof(stage.Shockwave));

            Assert.AreEqual("Ch2_AlphaWhite_Back", alphaBack.name);
            Assert.AreEqual("Ch2_AlphaWhite_Front", alphaFront.name);
            Assert.AreEqual("Ch2_AdditiveSparkHDR", sparkNode.name);
            Assert.AreEqual("Ch2_Ch3_DualPassFireball", fireballNode.name);
            Assert.AreEqual("Ch2_TargetSparkBehindWave", beamNode.name);
            Assert.AreEqual("Ch3_ShockwaveDistortion", shockwaveNode.name);

            (GameObject Node, bool Color, bool Distortion)[] sources =
            {
                (alphaBack, true, false),
                (alphaFront, true, false),
                (sparkNode, true, false),
                (fireballNode, true, true),
                (beamNode, true, false),
                (shockwaveNode, false, true)
            };
            HashSet<GameObject> seen = new();
            foreach (var (node, color, distortion) in sources)
            {
                Assert.IsNotNull(node, "控制器丢失特效节点引用");
                Assert.IsTrue(seen.Add(node), $"控制器重复引用了 {node.name}");
                Assert.AreEqual(layer, node.layer, node.name);
                var renderer = node.GetComponent<Renderer>();
                Assert.IsNotNull(renderer, node.name);
                Material material = renderer.sharedMaterial;
                Assert.IsNotNull(material, node.name);
                Assert.IsNotNull(material.shader, node.name);
                Assert.IsFalse(ShaderUtil.ShaderHasError(material.shader), material.name);
                List<LayeredDiagnosticIssue> issues = new();
                LayeredPostProcessingConfigurationCheck.AuditMaterial(material, issues);
                Assert.IsEmpty(issues, material.name);
                var tags = Enumerable.Range(0, material.passCount)
                    .Select(pass => material.shader.FindPassTagValue(pass, new ShaderTagId("LightMode"))).ToArray();
                Assert.AreEqual(color, tags.Contains(LayeredShaderNames.VFXColorTagId), node.name);
                Assert.AreEqual(distortion, tags.Contains(LayeredShaderNames.VFXDistortionTagId), node.name);
                if (color)
                {
                    Assert.IsTrue(material.GetShaderPassEnabled(LayeredShaderNames.VFXColorLightMode), node.name);
                    Assert.IsNotNull(material.GetTexture("_BaseMap"), node.name);
                }

                if (distortion)
                {
                    Assert.IsTrue(material.GetShaderPassEnabled(LayeredShaderNames.VFXDistortionLightMode), node.name);
                    Assert.IsNotNull(material.GetTexture("_DistortionMap"), node.name);
                    Assert.IsNotNull(material.GetTexture("_MaskMap"), node.name);
                }
            }

            Material alpha = alphaBack.GetComponent<Renderer>().sharedMaterial;
            Assert.AreSame(alpha, alphaFront.GetComponent<Renderer>().sharedMaterial);
            Assert.AreEqual(0.5f, alpha.GetColor("_BaseColor").a, 1e-5f);
            Assert.AreEqual((float)BlendMode.OneMinusSrcAlpha, alpha.GetFloat("_DstBlend"));
            Material spark = sparkNode.GetComponent<Renderer>().sharedMaterial;
            Assert.AreEqual((float)BlendMode.One, spark.GetFloat("_DstBlend"));
            Assert.AreEqual((float)BlendMode.Zero, spark.GetFloat("_SrcAlphaBlend"));

            GameObject[] references =
            {
                CheckStageNode(stage.Pillar, nameof(stage.Pillar)),
                CheckStageNode(stage.Wall, nameof(stage.Wall)),
                CheckStageNode(stage.Ground, nameof(stage.Ground))
            };
            foreach (var node in references)
            {
                Assert.IsNotNull(node, "控制器丢失场景对照物引用");
                Assert.IsTrue(seen.Add(node), $"控制器重复引用了 {node.name}");
                Assert.AreNotEqual(layer, node.layer, node.name);
                Assert.IsNotNull(node.GetComponent<Renderer>(), node.name);
            }
        }

        static void AssertScenario(VolumeProfile profile, float bloomIntensity, TonemappingMode mapping)
        {
            Assert.IsNotNull(profile);
            Assert.IsTrue(profile.TryGet(out Bloom bloom), profile.name);
            Assert.IsTrue(bloom.active && bloom.intensity.overrideState, profile.name);
            Assert.AreEqual(bloomIntensity, bloom.intensity.value, 1e-5f, profile.name);
            Assert.IsTrue(profile.TryGet(out Tonemapping toneMapping), profile.name);
            Assert.IsTrue(toneMapping.active && toneMapping.mode.overrideState, profile.name);
            Assert.AreEqual(mapping, toneMapping.mode.value, profile.name);
        }

        [Test]
        public void Feature_CreateAndDispose_CompletesCleanly()
        {
            LayeredPostProcessingFeature feature = ScriptableObject.CreateInstance<LayeredPostProcessingFeature>();
            try
            {
                feature.Create();
                LayeredPostProcessingContext first = feature.RuntimeContext;
                Assert.IsNotNull(first);
                first.VfxColorRT = RTHandles.Alloc(new RenderTexture(8, 4, 0));
                first.VfxDepthRT = RTHandles.Alloc(new RenderTexture(8, 4, 24));
                first.DistortionRT = RTHandles.Alloc(new RenderTexture(4, 2, 0));
                first.DistortionDepthRT = RTHandles.Alloc(new RenderTexture(4, 2, 24));
                first.SourceColorRT = RTHandles.Alloc(new RenderTexture(8, 4, 0));
                first.BloomMipDown[0] = RTHandles.Alloc(new RenderTexture(4, 2, 0));
                first.BloomMipUp[0] = RTHandles.Alloc(new RenderTexture(4, 2, 0));
                first.ActiveBloomOutputRT = first.BloomMipUp[0];
                RTHandle[] handles =
                {
                    first.VfxColorRT, first.VfxDepthRT, first.DistortionRT, first.DistortionDepthRT,
                    first.SourceColorRT, first.BloomMipDown[0], first.BloomMipUp[0]
                };

                feature.Create();
                Assert.AreNotSame(first, feature.RuntimeContext);
                Assert.IsNull(first.ActiveBloomOutputRT);
                foreach (RTHandle handle in handles)
                    Assert.IsNull(handle.rt, "重建后旧纹理仍由 RTHandle 持有");

                feature.Dispose();
                Assert.IsNull(feature.RuntimeContext);
            }
            finally
            {
                Object.DestroyImmediate(feature);
            }
        }
    }
}
