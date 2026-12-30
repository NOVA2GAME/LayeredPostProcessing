using System.Collections;
using System.Collections.Generic;
using Nova.LayeredPostProcessing;
using Nova.LayeredPostProcessingLab;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.TestTools;

namespace Nova.LayeredPostProcessing.Tests.PlayMode
{
    public sealed class LayeredPostProcessingPlayModeTests
    {
        // 独立像素夹具
        const int Size = 256;
        const int Center = Size / 2 * Size + Size / 2;
        const float PixelTolerance = 1f / 255f;

        readonly List<Material> materials = new();
        readonly List<VolumeProfile> volumes = new();
        GameObject testRoot;
        Camera testCamera;
        RenderTexture targetRT;
        Volume sceneVolume;
        int vfxLayer;
        LayeredPostProcessingFeature activeFeature;
        LayeredFrameSettings settings;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            // 只等管线初始化。场景对象与共享 Feature 在测试开始后才会被访问。
            yield return null;

            vfxLayer = LayerMask.NameToLayer(LayeredShaderNames.DefaultVFXLayerName);
            Assert.GreaterOrEqual(vfxLayer, 0, "项目缺少 LayeredVFX 图层");
            Assert.IsTrue(SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf), "测试需要半精度 HDR 渲染目标");
            Assert.IsTrue(SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat), "测试需要浮点纹理回读");

            // 将测试视锥移到验证场景之外，避免其他同层特效和普通场景 Volume 干扰。
            testRoot = new GameObject("LayeredPixelTest");
            testRoot.transform.position = new Vector3(2048f, 0f, 0f);
            GameObject cameraObject = new("ManualCamera");
            cameraObject.transform.SetParent(testRoot.transform, false);
            cameraObject.transform.localPosition = new Vector3(0f, 0f, -5f);
            testCamera = cameraObject.AddComponent<Camera>();
            testCamera.enabled = false;
            testCamera.cullingMask = 1 << vfxLayer;
            testCamera.clearFlags = CameraClearFlags.SolidColor;
            testCamera.backgroundColor = Color.black;
            testCamera.allowHDR = true;
            testCamera.allowMSAA = false;
            testCamera.orthographic = true;
            testCamera.orthographicSize = 2f;
            testCamera.farClipPlane = 10f;
            UniversalAdditionalCameraData data = cameraObject.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = true;
            data.volumeLayerMask = 1 << vfxLayer;

            targetRT = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            Assert.IsTrue(targetRT.Create(), "测试相机颜色目标创建失败");
            testCamera.targetTexture = targetRT;

            GameObject volumeObject = new("PixelTestVolume") { layer = vfxLayer };
            volumeObject.transform.SetParent(testRoot.transform, false);
            sceneVolume = volumeObject.AddComponent<Volume>();
            sceneVolume.isGlobal = true;
            sceneVolume.priority = 999f;

            // 首次手动出图可能触发 URP 重建 Renderer 和运行时上下文，预热后再绑定调试输出。
            testCamera.Render();
            activeFeature = LayeredPixelProbe.FindActiveFeature(testCamera);
            Assert.IsNotNull(activeFeature, "相机 Renderer 缺少 LayeredPostProcessingFeature");
            Assert.IsTrue(activeFeature.isActive, "相机 Renderer 上的 Feature 未启用");
            Assert.IsNotNull(activeFeature.RuntimeContext, "Feature 尚未创建渲染上下文");
            Assert.AreNotEqual(0, activeFeature.VfxLayerMask.value & testCamera.cullingMask, "Feature 未包含 LayeredVFX 图层");

            settings = LayeredFrameSettings.CreateDefault(LayeredResolutionScale.Full);
            settings.ToneMappingMode = LayeredVFXToneMappingMode.None;
            settings.EnableBloom = false;
            settings.BloomTint = Color.white;
            settings.BloomIntensity = 1f;
            settings.BloomThreshold = 1f;
            settings.BloomSoftKnee = 0f;
            settings.BloomClampMax = 8f;
            settings.BloomMaxIterations = 4;
            settings.BloomHighQualityFiltering = true;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (testCamera != null)
                testCamera.targetTexture = null;
            if (sceneVolume != null)
                sceneVolume.sharedProfile = null;
            if (testRoot != null)
            {
                testRoot.SetActive(false);
                Object.Destroy(testRoot);
            }

            if (targetRT != null)
            {
                targetRT.Release();
                Object.Destroy(targetRT);
            }

            foreach (var material in materials)
                Object.Destroy(material);
            materials.Clear();
            foreach (var volume in volumes)
            {
                foreach (var component in volume.components)
                    Object.Destroy(component);
                Object.Destroy(volume);
            }
            volumes.Clear();
            yield return null;
        }

        // 跨场景一致性
        [Test]
        public void CrossSceneVolume_ProducesIdenticalVFXContribution()
        {
            var profiles = new[]
            {
                CreateSceneVolume(0.2f, 3f, -0.5f, new Color(0.65f, 0.85f, 1f), TonemappingMode.ACES),
                CreateSceneVolume(0.9f, 0f, 1.5f, new Color(1f, 0.88f, 0.65f), TonemappingMode.Neutral),
                CreateSceneVolume(1f, 0.4f, 0f, Color.white, TonemappingMode.Neutral)
            };
            AddQuad(1f, 4f, true);
            settings.EnableBloom = true;
            settings.ToneMappingMode = LayeredVFXToneMappingMode.Neutral;
            Color[] baselineFrame = null;
            Color[] baselineContribution = null;
            RectInt roi = new(32, 32, 192, 192);
            for (int i = 0; i < profiles.Length; i++)
            {
                sceneVolume.sharedProfile = profiles[i];
                var contribution = RenderContribution();
                var frame = ReadPixels(targetRT);
                Assert.Greater(frame[Center].r, 0.1f, "最终画面缺少发光本体");
                Assert.AreEqual(0f, contribution[Center].a, 0.001f, "加法发光不应增加覆盖率");

                // 正交视野宽 4，单位方片从中心向右覆盖 32 像素。在边界外取样以区分光晕与本体。
                Assert.Greater(contribution[Center + 34].r, 0.001f, "本体外没有可测量的 Bloom");
                if (i == 0)
                {
                    baselineFrame = frame;
                    baselineContribution = contribution;
                    continue;
                }

                string scenario = $"场景 A 与 {(char)('A' + i)}";
                AssertPixelsMatch(baselineContribution, contribution, roi, scenario + " 的独立贡献");
                AssertPixelsMatch(baselineFrame, frame, roi, scenario + " 的黑底画面");
            }
        }

        // 原生 Volume 驱动验证
        [Test]
        public void VolumeComponents_DriveBloomAndToneMappingWithoutProfileAsset()
        {
            AddQuad(1f, 4f, true);

            var profileOff = ScriptableObject.CreateInstance<VolumeProfile>();
            volumes.Add(profileOff);

            var profileOn = ScriptableObject.CreateInstance<VolumeProfile>();
            volumes.Add(profileOn);
            var vfxBloom = profileOn.Add<LayeredVFXBloom>(true);
            vfxBloom.Intensity.value = 1.5f;
            vfxBloom.Threshold.value = 1f;
            vfxBloom.MaxIterations.value = 4;
            var vfxTone = profileOn.Add<LayeredVFXToneMapping>(true);
            vfxTone.Mode.value = LayeredVFXToneMappingMode.Neutral;

            var prevHook = activeFeature.SettingsOverrideHook;
            try
            {
                activeFeature.SettingsOverrideHook = null;

                // 未添加 LayeredVFX 组件时，本体依然正常显示，Bloom 与 ToneMapping 保持关闭
                sceneVolume.sharedProfile = profileOff;
                testCamera.Render();
                Assert.IsFalse(activeFeature.LastFrameStats.BloomExecuted);
                Assert.AreEqual(LayeredVFXToneMappingMode.None, activeFeature.LastFrameStats.ToneMappingMode);
                Color[] offFrame = ReadPixels(targetRT);
                Assert.Greater(offFrame[Center].r, 1f, "未配置特效 Volume 时本体仍应正常显示");
                Assert.Less(offFrame[Center + 34].r, 0.001f, "未启用特效 Bloom 时本体外不应产生光晕");

                // 添加原生 LayeredVFXBloom + LayeredVFXToneMapping 后自动激活
                sceneVolume.sharedProfile = profileOn;
                testCamera.Render();
                Assert.IsTrue(activeFeature.LastFrameStats.BloomExecuted);
                Assert.AreEqual(LayeredVFXToneMappingMode.Neutral, activeFeature.LastFrameStats.ToneMappingMode);
                Color[] onFrame = ReadPixels(targetRT);
                Assert.Greater(onFrame[Center + 34].r, 0.001f, "通过原生 Volume 启用后应在本体外产生光晕");
            }
            finally
            {
                activeFeature.SettingsOverrideHook = prevHook;
            }
        }

        // 覆盖率与亮度
        [Test]
        public void CoverageComposition_TwoHalfAlphaAndAdditive_MatchesExpectedCoverage()
        {
            AddQuad(0.5f, 1f, false, 0.2f);
            AddQuad(0.5f, 1f, false, 0.1f);
            AddQuad(1f, 0.2f, true);
            Color center = RenderContribution()[Center];
            Assert.AreEqual(0.75f, center.a, 0.002f, "两层半透明叠加后，加法火星应保留 0.75 的覆盖率");
            Assert.AreEqual(0.95f, center.r, 0.003f, "两层白色贡献 0.75，加法火星贡献 0.20");
        }

        [Test]
        public void PremultipliedAlpha_AppliesCoverageExactlyOnce()
        {
            var quad = AddQuad(0.25f, 2f, false);
            var straight = RenderContribution();
            Material material = quad.GetComponent<MeshRenderer>().sharedMaterial;
            material.SetFloat("_PremultiplyInput", 1f);
            material.SetFloat("_SrcBlend", (float)BlendMode.One);
            var premultiplied = RenderContribution();

            Assert.AreEqual(0.5f, premultiplied[Center].r, 0.002f);
            Assert.AreEqual(0.25f, premultiplied[Center].a, 0.002f);
            AssertPixelsMatch(straight, premultiplied, new RectInt(96, 96, 64, 64), "预乘与普通透明");
        }

        [Test]
        public void Cutout_SurvivingFragmentFullyCoversTheBackground()
        {
            AddQuad(0.5f, 1f, false, 0.1f);
            var quad = AddQuad(0.6f, 2f, false);
            var material = quad.GetComponent<Renderer>().sharedMaterial;
            material.SetFloat("_SrcBlend", (float)BlendMode.One);
            material.SetFloat("_DstBlend", (float)BlendMode.Zero);
            material.SetFloat("_DstAlphaBlend", (float)BlendMode.Zero);
            material.SetFloat("_AlphaClip", 1f);
            material.SetFloat("_Cutoff", 0.5f);
            var solid = RenderContribution()[Center];
            Assert.AreEqual(1f, solid.a, 0.001f);
            Assert.AreEqual(2f, solid.r, 0.001f);
            material.SetFloat("_Cutoff", 0.7f);
            var hole = RenderContribution()[Center];
            Assert.AreEqual(0.5f, hole.a, 0.001f);
            Assert.AreEqual(0.5f, hole.r, 0.001f);
        }

        [Test]
        public void LowBloomClamp_LimitsGlowButPreservesHdrSource()
        {
            AddQuad(1f, 4f, true);
            Color original = RenderContribution()[Center];
            Assert.AreEqual(4f, original.r, 0.01f, "关闭 Bloom 后应保留 HDR 本体");

            settings.EnableBloom = true;
            settings.BloomMaxIterations = 1;
            Color bright = RenderContribution()[Center];
            Assert.AreEqual(7f, bright.r, 0.08f, "高上限时应同时包含本体和光晕");

            settings.BloomClampMax = 1f;
            Color limited = RenderContribution()[Center];
            Assert.AreEqual(original.r, limited.r, 0.01f, "预过滤上限降到阈值时只应去掉光晕");
            settings.EnableBloom = false;
            Assert.AreEqual(original.r, RenderContribution()[Center].r, 0.01f, "关闭 Bloom 后低上限不应裁剪本体");
        }

        [Test]
        public void StandardUniversalParticle_CapturesAndOccludesAcrossResolutions()
        {
            Shader urpUnlit = Shader.Find("Universal Render Pipeline/Unlit");
            Assert.IsNotNull(urpUnlit);

            Material standardVfxMat = new(urpUnlit) { renderQueue = (int)RenderQueue.Transparent };
            materials.Add(standardVfxMat);
            standardVfxMat.SetFloat("_Surface", 1f);
            standardVfxMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            standardVfxMat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            standardVfxMat.SetFloat("_ZWrite", 0f);
            standardVfxMat.SetColor("_BaseColor", new Color(1f, 0.5f, 0.25f, 1f));

            GameObject vfxQuad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            vfxQuad.transform.SetParent(testRoot.transform, false);
            vfxQuad.transform.localPosition = new Vector3(0f, 0f, 0.5f);
            vfxQuad.layer = vfxLayer;
            vfxQuad.GetComponent<MeshRenderer>().sharedMaterial = standardVfxMat;

            Material opaqueMat = new(urpUnlit);
            materials.Add(opaqueMat);
            opaqueMat.SetColor("_BaseColor", Color.black);

            GameObject occluder = GameObject.CreatePrimitive(PrimitiveType.Quad);
            occluder.transform.SetParent(testRoot.transform, false);
            occluder.transform.localPosition = new Vector3(0f, 0f, -0.5f);
            occluder.transform.localScale = Vector3.one * 2f;
            occluder.layer = 0;
            occluder.GetComponent<MeshRenderer>().sharedMaterial = opaqueMat;

            int prevMask = testCamera.cullingMask;
            var prevHook = activeFeature.SettingsOverrideHook;

            try
            {
                testCamera.cullingMask = (1 << 0) | (1 << vfxLayer);

                foreach (LayeredResolutionScale res in new[] { LayeredResolutionScale.Full, LayeredResolutionScale.ThreeQuarter })
                {
                    LayeredFrameSettings resSettings = settings;
                    resSettings.VfxColorResolution = res;
                    activeFeature.SettingsOverrideHook = _ => resSettings;

                    occluder.SetActive(false);
                    testCamera.Render();
                    RenderTexture vfxRt = activeFeature.RuntimeContext.VfxColorRT.rt;
                    int vfxCenter = (vfxRt.height / 2) * vfxRt.width + (vfxRt.width / 2);
                    Color onCenter = LayeredPixelProbe.ReadRenderTexturePixels(vfxRt)[vfxCenter];
                    Assert.IsTrue(activeFeature.LastFrameStats.UsedSeededDepth, $"{res} 下应启用私有 SeedDepth 硬件深度");
                    Assert.Greater(onCenter.r, 0.5f, $"{res} 下默认应直接捕获标准 URP 透明材质");

                    occluder.SetActive(true);
                    testCamera.Render();
                    Color occludedCenter = LayeredPixelProbe.ReadRenderTexturePixels(vfxRt)[vfxCenter];
                    Assert.Less(occludedCenter.r, 0.01f, $"{res} 下前景不透明物体应通过 SeedDepth 硬件深度遮挡标准粒子");
                }
            }
            finally
            {
                activeFeature.SettingsOverrideHook = prevHook;
                testCamera.cullingMask = prevMask;
            }
        }

        [Test]
        public void AdditiveOnly_PreventsBlackHaloOnLegacyAdditiveBlend()
        {
            Shader urpUnlit = Shader.Find("Universal Render Pipeline/Unlit");
            Assert.IsNotNull(urpUnlit);

            Material bgMat = new(urpUnlit);
            materials.Add(bgMat);
            bgMat.SetColor("_BaseColor", Color.white);

            GameObject bgQuad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            bgQuad.transform.SetParent(testRoot.transform, false);
            bgQuad.transform.localPosition = new Vector3(0f, 0f, 1f);
            bgQuad.transform.localScale = Vector3.one * 3f;
            bgQuad.layer = 0;
            bgQuad.GetComponent<MeshRenderer>().sharedMaterial = bgMat;

            // 故意构造未分离 Alpha 的老式加法材质（Blend SrcAlpha One, SrcAlpha One）
            GameObject legacyAdditiveQuad = AddQuad(0.8f, 0.2f, true, 0f);
            Material legacyMat = legacyAdditiveQuad.GetComponent<MeshRenderer>().sharedMaterial;
            legacyMat.SetFloat("_SrcAlphaBlend", (float)BlendMode.SrcAlpha);
            legacyMat.SetFloat("_DstAlphaBlend", (float)BlendMode.One);

            int prevMask = testCamera.cullingMask;
            var prevHook = activeFeature.SettingsOverrideHook;
            try
            {
                testCamera.cullingMask = (1 << 0) | (1 << vfxLayer);

                LayeredFrameSettings testSettings = settings;
                testSettings.EnableBloom = false;
                testSettings.ToneMappingMode = LayeredVFXToneMappingMode.None;

                // 先测量纯背景亮度
                legacyAdditiveQuad.SetActive(false);
                testSettings.CompositeBlendMode = LayeredCompositeBlendMode.Coverage;
                activeFeature.SettingsOverrideHook = _ => testSettings;
                testCamera.Render();
                float bgR = ReadPixels(targetRT)[Center].r;
                Assert.Greater(bgR, 0.8f, "背景参考面应保持明亮");

                // Coverage 模式下未分离 Alpha 会把背景压暗（黑边）
                legacyAdditiveQuad.SetActive(true);
                testSettings.CompositeBlendMode = LayeredCompositeBlendMode.Coverage;
                activeFeature.SettingsOverrideHook = _ => testSettings;
                testCamera.Render();
                float coverageR = ReadPixels(targetRT)[Center].r;
                Assert.Less(coverageR, bgR - 0.25f, "Coverage 模式下未分离 Alpha 的老式加法粒子应压暗背景");

                // AdditiveOnly 模式下彻底消除黑边，只做纯加法叠加
                testSettings.CompositeBlendMode = LayeredCompositeBlendMode.AdditiveOnly;
                activeFeature.SettingsOverrideHook = _ => testSettings;
                testCamera.Render();
                float additiveOnlyR = ReadPixels(targetRT)[Center].r;
                Assert.Greater(additiveOnlyR, bgR + 0.05f, "AdditiveOnly 模式不应压暗背景，应保持纯加法叠加");
            }
            finally
            {
                activeFeature.SettingsOverrideHook = prevHook;
                testCamera.cullingMask = prevMask;
            }
        }

        [Test]
        public void DistortionCapture_UsesSeededDepthForOcclusion()
        {
            Shader distortionShader = Shader.Find(LayeredShaderNames.VFXDistortionTemplateShader);
            Shader urpUnlit = Shader.Find("Universal Render Pipeline/Unlit");
            Assert.IsNotNull(distortionShader);
            Assert.IsNotNull(urpUnlit);

            Texture2D normalTex = new(2, 2, TextureFormat.RGBA32, false, true);
            Color encodedNormal = new(1f, 0.75f, 1f, 0.75f);
            normalTex.SetPixels(new[] { encodedNormal, encodedNormal, encodedNormal, encodedNormal });
            normalTex.Apply();

            Material distortionMat = new(distortionShader) { renderQueue = (int)RenderQueue.Transparent };
            materials.Add(distortionMat);
            distortionMat.SetTexture("_DistortionMap", normalTex);
            distortionMat.SetTexture("_MaskMap", Texture2D.whiteTexture);
            distortionMat.SetFloat("_DistortionStrength", 0.05f);
            distortionMat.SetVector("_UVSpeed", Vector4.zero);
            distortionMat.SetFloat("_SoftParticlesEnabled", 0f);

            GameObject distortionQuad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            distortionQuad.transform.SetParent(testRoot.transform, false);
            distortionQuad.transform.localPosition = new Vector3(0f, 0f, 0.5f);
            distortionQuad.transform.localScale = Vector3.one * 2f;
            distortionQuad.layer = vfxLayer;
            distortionQuad.GetComponent<MeshRenderer>().sharedMaterial = distortionMat;

            Material opaqueMat = new(urpUnlit);
            materials.Add(opaqueMat);
            opaqueMat.SetColor("_BaseColor", Color.black);

            GameObject occluder = GameObject.CreatePrimitive(PrimitiveType.Quad);
            occluder.transform.SetParent(testRoot.transform, false);
            occluder.transform.localPosition = new Vector3(0f, 0f, -0.5f);
            occluder.transform.localScale = Vector3.one * 3f;
            occluder.layer = 0;
            occluder.GetComponent<MeshRenderer>().sharedMaterial = opaqueMat;

            int prevMask = testCamera.cullingMask;
            var prevHook = activeFeature.SettingsOverrideHook;
            try
            {
                testCamera.cullingMask = (1 << 0) | (1 << vfxLayer);

                LayeredFrameSettings distSettings = settings;
                distSettings.EnableDistortion = true;
                distSettings.DistortionScale = 1f;
                distSettings.MaxDistortionUV = 0.1f;
                distSettings.DistortionResolution = LayeredResolutionScale.Half;
                distSettings.DistortionTarget = LayeredDistortionTarget.SceneOnly;
                activeFeature.SettingsOverrideHook = _ => distSettings;

                occluder.SetActive(false);
                testCamera.Render();
                Assert.IsNotNull(activeFeature.RuntimeContext.DistortionRT, "应分配 DistortionRT");
                Assert.IsNotNull(activeFeature.RuntimeContext.DistortionDepthRT, "应分配私有 DistortionDepthRT");
                RenderTexture distRt = activeFeature.RuntimeContext.DistortionRT.rt;
                int distCenter = (distRt.height / 2) * distRt.width + (distRt.width / 2);
                Color visibleOffset = LayeredPixelProbe.ReadRenderTexturePixels(distRt)[distCenter];
                Assert.Greater(Mathf.Abs(visibleOffset.r) + Mathf.Abs(visibleOffset.g), 0.005f, "无遮挡时热扭曲应写入非零偏移向量");

                occluder.SetActive(true);
                testCamera.Render();
                Color occludedOffset = LayeredPixelProbe.ReadRenderTexturePixels(distRt)[distCenter];
                Assert.Less(Mathf.Abs(occludedOffset.r) + Mathf.Abs(occludedOffset.g), 1e-4f, "前景不透明物体应通过 SeedDepth 硬件深度遮挡热扭曲");
            }
            finally
            {
                activeFeature.SettingsOverrideHook = prevHook;
                testCamera.cullingMask = prevMask;
                Object.Destroy(normalTex);
            }
        }

        [Test]
        public void GlobalEnabledFalse_BypassesInPlayMode()
        {
            AddQuad(1f, 4f, true);
            bool prevGlobal = LayeredPostProcessingFeature.GlobalEnabled;
            try
            {
                LayeredPostProcessingFeature.GlobalEnabled = false;
                testCamera.Render();
                LayeredCameraFrameStats stats = activeFeature.LastFrameStats;
                Assert.AreEqual(testCamera.GetInstanceID(), stats.CameraInstanceId);
                Assert.AreEqual(LayeredExecutionPathKind.Bypassed, stats.PathKind, "GlobalEnabled=false 时 PlayMode 应直接跳过全部 Pass");
                Assert.AreEqual(0, stats.FullScreenDrawCount, "跳过时不应产生全屏绘制");
            }
            finally
            {
                LayeredPostProcessingFeature.GlobalEnabled = prevGlobal;
            }
        }

        [Test]
        public void ColorAdjustments_DrivesExposureContrastFilterSaturationAndPreservesZero()
        {
            GameObject quad = AddQuad(1f, 1f, true);
            quad.GetComponent<MeshRenderer>().sharedMaterial.SetColor("_BaseColor", new Color(1f, 0.2f, 0.1f, 1f));

            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            volumes.Add(profile);
            var colorAdjust = profile.Add<LayeredVFXColorAdjustments>(true);
            colorAdjust.PostExposure.Override(0f);
            colorAdjust.Contrast.Override(0f);
            colorAdjust.ColorFilter.Override(Color.white);
            colorAdjust.Saturation.Override(0f);

            var prevHook = activeFeature.SettingsOverrideHook;
            try
            {
                activeFeature.SettingsOverrideHook = null;
                sceneVolume.sharedProfile = profile;

                // 基线（全默认，调色休眠）
                testCamera.Render();
                Color[] basePixels = ReadPixels(targetRT);
                Color baseCenter = basePixels[Center];
                Assert.Greater(baseCenter.r, 0.8f);
                Assert.Less(basePixels[0].maxColorComponent, 1e-4f, "空背景基线应保持纯黑");

                // 1. PostExposure = -1 EV（线性亮度减半）
                colorAdjust.PostExposure.Override(-1f);
                testCamera.Render();
                Color[] expPixels = ReadPixels(targetRT);
                Assert.AreEqual(baseCenter.r * 0.5f, expPixels[Center].r, 0.02f, "-1 EV 应使特效线性亮度减半");
                Assert.Less(expPixels[0].maxColorComponent, 1e-4f, "曝光调节不应抬升空背景");

                // 2. Saturation = -100（去饱和灰度）
                colorAdjust.PostExposure.Override(0f);
                colorAdjust.Saturation.Override(-100f);
                testCamera.Render();
                Color[] desatPixels = ReadPixels(targetRT);
                Assert.AreEqual(desatPixels[Center].r, desatPixels[Center].g, 0.005f, "去饱和后 R/G 应相等");
                Assert.AreEqual(desatPixels[Center].g, desatPixels[Center].b, 0.005f, "去饱和后 G/B 应相等");
                Assert.Less(desatPixels[0].maxColorComponent, 1e-4f, "去饱和不应抬升空背景");

                // 3. ColorFilter = 纯绿
                colorAdjust.Saturation.Override(0f);
                colorAdjust.ColorFilter.Override(new Color(0f, 1f, 0f, 1f));
                testCamera.Render();
                Color[] filterPixels = ReadPixels(targetRT);
                Assert.Less(filterPixels[Center].r, 0.01f, "纯绿滤色应过滤红通道");
                Assert.Greater(filterPixels[Center].g, 0.1f, "纯绿滤色应保留绿通道");
                Assert.Less(filterPixels[Center].b, 0.01f, "纯绿滤色应过滤蓝通道");
                Assert.Less(filterPixels[0].maxColorComponent, 1e-4f, "滤色不应抬升空背景");

                // 4. Contrast = -100 / +100（零点锚定对比度：空背景严格保持 0 -> 0）
                colorAdjust.ColorFilter.Override(Color.white);
                colorAdjust.Contrast.Override(-100f);
                testCamera.Render();
                Color[] lowContrast = ReadPixels(targetRT);
                Assert.Less(lowContrast[0].maxColorComponent, 1e-4f, "负对比度必须严格保持纯黑为 0，不能抬灰背景");
                Assert.Less(lowContrast[Center].r, baseCenter.r - 0.2f, "负对比度应向中灰收敛高光通道");

                colorAdjust.Contrast.Override(100f);
                testCamera.Render();
                Color[] highContrast = ReadPixels(targetRT);
                Assert.Less(highContrast[0].maxColorComponent, 1e-4f, "正对比度必须严格保持纯黑为 0");
                Assert.Greater(highContrast[Center].r, baseCenter.r + 0.5f, "正对比度应拉开高于中灰的通道亮度");
            }
            finally
            {
                activeFeature.SettingsOverrideHook = prevHook;
            }
        }

        [Test]
        public void BloomVariants_KawaseAndQuarterDownscaleProduceVisibleHalo()
        {
            AddQuad(1f, 4f, true);
            settings.EnableBloom = true;
            settings.ToneMappingMode = LayeredVFXToneMappingMode.None;
            settings.BloomMaxIterations = 4;

            // Kawase 快速路径（HighQualityFiltering = false）
            settings.BloomHighQualityFiltering = false;
            settings.BloomDownscale = LayeredBloomDownscaleMode.Half;
            Color[] kawase = RenderContribution();
            Assert.Greater(kawase[Center].r, 4.05f, "Kawase 路径应叠加光晕至本体");
            Assert.Greater(kawase[Center + 34].r, 0.001f, "Kawase 路径应在本体外产生可见光晕");

            // Quarter 起始降采样路径
            settings.BloomHighQualityFiltering = true;
            settings.BloomDownscale = LayeredBloomDownscaleMode.Quarter;
            Color[] quarter = RenderContribution();
            Assert.Greater(quarter[Center].r, 4.05f, "Quarter 降采样路径应叠加光晕至本体");
            Assert.Greater(quarter[Center + 34].r, 0.001f, "Quarter 降采样路径应在本体外产生可见光晕");
        }

        [Test]
        public void ToneMappingModes_PreserveZeroAndCompressHdrMonotonically()
        {
            GameObject quad = AddQuad(1f, 6f, true);
            Material mat = quad.GetComponent<MeshRenderer>().sharedMaterial;
            settings.EnableBloom = false;

            settings.ToneMappingMode = LayeredVFXToneMappingMode.None;
            Color[] raw = RenderContribution();
            Assert.AreEqual(6f, raw[Center].r, 0.02f, "None 模式应线性直出");
            Assert.Less(raw[0].maxColorComponent, 1e-5f, "None 模式应保持 T(0)=0");

            foreach (LayeredVFXToneMappingMode mode in new[]
            {
                LayeredVFXToneMappingMode.Neutral,
                LayeredVFXToneMappingMode.ACES,
                LayeredVFXToneMappingMode.SoftClip
            })
            {
                mat.SetFloat("_EmissionStrength", 6f);
                settings.ToneMappingMode = mode;
                settings.SoftClipKnee = 0.8f;
                Color[] mapped = RenderContribution();
                Assert.Less(mapped[0].maxColorComponent, 1e-5f, $"{mode} 必须严格满足 T(0)=0");
                Assert.Greater(mapped[Center].r, 0.5f, $"{mode} 压缩后应保持足够亮度");
                // URP NeutralTonemap 白点为 5.3 -> 1.0，输入 6.0 时约压缩至 1.064；ACES 与 SoftClip 渐近上限为 1.0
                float upperBound = mode == LayeredVFXToneMappingMode.Neutral ? 1.25f : 1.05f;
                Assert.Less(mapped[Center].r, upperBound, $"{mode} 应有效压缩 HDR 高光");

                // 递增输入单调非递减校验（允许 FP16 饱和区容差）
                float prev = -1f;
                foreach (float e in new[] { 0.25f, 1f, 3f, 6f })
                {
                    mat.SetFloat("_EmissionStrength", e);
                    float current = RenderContribution()[Center].r;
                    Assert.GreaterOrEqual(current + 0.002f, prev, $"{mode} 在输入 {e} 处破坏了单调性");
                    prev = current;
                }
            }

            // 用输入 1.0 比较 SoftClip 拐点（0.5 -> ~0.816，0.9 -> ~0.963），避开输入 6.0 在 FP16 下的饱和舍入
            mat.SetFloat("_EmissionStrength", 1f);
            settings.ToneMappingMode = LayeredVFXToneMappingMode.SoftClip;
            settings.SoftClipKnee = 0.5f;
            float kneeLow = RenderContribution()[Center].r;
            settings.SoftClipKnee = 0.9f;
            float kneeHigh = RenderContribution()[Center].r;
            Assert.Less(kneeLow, kneeHigh - 0.1f, "输入 1.0 时更低的 SoftClipKnee 应产生明显更强的亮部压缩");
        }

        [Test]
        public void DistortionTarget_SceneOnlyKeepsVfxUnwarpedWhileSceneAndVfxWarpsBoth()
        {
            Shader distortionShader = Shader.Find(LayeredShaderNames.VFXDistortionTemplateShader);
            Assert.IsNotNull(distortionShader);

            // 居中放置一条宽度仅 16px（0.25 世界单位）的细红竖条
            GameObject stripe = AddQuad(1f, 2f, true, 0.2f);
            stripe.transform.localScale = new Vector3(0.25f, 3f, 1f);
            stripe.GetComponent<MeshRenderer>().sharedMaterial.SetColor("_BaseColor", new Color(1f, 0f, 0f, 1f));

            // 全屏均匀水平法线（normalTS.xy = (+1, 0)，兼顾 RGBA 与 DXT5nm 解包）
            Texture2D normalTex = new(2, 2, TextureFormat.RGBA32, false, true);
            Color rightNormal = new(1f, 0.5f, 1f, 1f);
            normalTex.SetPixels(new[] { rightNormal, rightNormal, rightNormal, rightNormal });
            normalTex.Apply();

            Material distortionMat = new(distortionShader) { renderQueue = (int)RenderQueue.Transparent };
            materials.Add(distortionMat);
            distortionMat.SetTexture("_DistortionMap", normalTex);
            distortionMat.SetTexture("_MaskMap", Texture2D.whiteTexture);
            distortionMat.SetFloat("_DistortionStrength", 0.08f);
            distortionMat.SetVector("_UVSpeed", Vector4.zero);
            distortionMat.SetFloat("_SoftParticlesEnabled", 0f);

            GameObject wave = GameObject.CreatePrimitive(PrimitiveType.Quad);
            wave.transform.SetParent(testRoot.transform, false);
            wave.transform.localPosition = new Vector3(0f, 0f, 0.1f);
            wave.transform.localScale = new Vector3(4f, 4f, 1f);
            wave.layer = vfxLayer;
            wave.GetComponent<MeshRenderer>().sharedMaterial = distortionMat;

            var prevHook = activeFeature.SettingsOverrideHook;
            try
            {
                LayeredFrameSettings distSettings = settings;
                distSettings.EnableBloom = false;
                distSettings.ToneMappingMode = LayeredVFXToneMappingMode.None;
                distSettings.EnableDistortion = true;
                distSettings.DistortionScale = 1f;
                distSettings.MaxDistortionUV = 0.1f;
                distSettings.DistortionResolution = LayeredResolutionScale.Full;
                distSettings.EnableDepthReject = false;
                distSettings.EnableBilateralUpsample = false;

                // SceneOnly：先扭曲背景，再合成特效 -> 竖条中心保持原地不动
                distSettings.DistortionTarget = LayeredDistortionTarget.SceneOnly;
                activeFeature.SettingsOverrideHook = _ => distSettings;
                testCamera.Render();
                Assert.AreEqual(LayeredExecutionPathKind.ColorAndDistortionSceneOnly, activeFeature.LastFrameStats.PathKind);
                Color[] sceneOnlyPixels = ReadPixels(targetRT);
                Assert.Greater(sceneOnlyPixels[Center].r, 0.8f, "SceneOnly 下特效竖条不应被扭曲移位");

                // SceneAndVFX：先合成特效，再统一扭曲 -> 竖条横向偏移约 20px，中心移出红条
                distSettings.DistortionTarget = LayeredDistortionTarget.SceneAndVFX;
                activeFeature.SettingsOverrideHook = _ => distSettings;
                testCamera.Render();
                Assert.AreEqual(LayeredExecutionPathKind.ColorAndDistortionSceneAndVFX, activeFeature.LastFrameStats.PathKind);
                Color[] sceneAndVfxPixels = ReadPixels(targetRT);
                Assert.Less(sceneAndVfxPixels[Center].r, 0.1f, "SceneAndVFX 下中心红条应被水平扭曲移离中心");
                float shiftedPeak = Mathf.Max(sceneAndVfxPixels[Center - 20].r, sceneAndVfxPixels[Center + 20].r);
                Assert.Greater(shiftedPeak, 0.8f, "SceneAndVFX 下被扭曲的红条应出现在水平偏移后的像素位置");
            }
            finally
            {
                activeFeature.SettingsOverrideHook = prevHook;
                Object.Destroy(normalTex);
            }
        }

        [Test]
        public void MultiCamera_SecondCameraWithoutVfxLayerDoesNotLeakFirstCameraOutput()
        {
            AddQuad(1f, 3f, true);

            GameObject secondCamObj = new("SecondCamera");
            secondCamObj.transform.SetParent(testRoot.transform, false);
            secondCamObj.transform.localPosition = new Vector3(0f, 0f, -5f);
            Camera secondCamera = secondCamObj.AddComponent<Camera>();
            secondCamera.enabled = false;
            secondCamera.cullingMask = 1 << 0;
            secondCamera.clearFlags = CameraClearFlags.SolidColor;
            secondCamera.backgroundColor = Color.black;
            secondCamera.allowHDR = true;
            secondCamera.allowMSAA = false;
            secondCamera.orthographic = true;
            secondCamera.orthographicSize = 2f;
            secondCamera.farClipPlane = 10f;
            UniversalAdditionalCameraData secondData = secondCamObj.AddComponent<UniversalAdditionalCameraData>();
            secondData.renderPostProcessing = true;
            secondData.volumeLayerMask = 1 << 0;

            RenderTexture secondRT = new(Size, Size, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            Assert.IsTrue(secondRT.Create());
            secondCamera.targetTexture = secondRT;

            try
            {
                testCamera.Render();
                Assert.Greater(ReadPixels(targetRT)[Center].r, 1f, "第一台相机应正常渲染特效");
                Assert.AreEqual(LayeredExecutionPathKind.ColorOnlyDirectBlend, activeFeature.LastFrameStats.PathKind);

                secondCamera.Render();
                Assert.AreEqual(secondCamera.GetInstanceID(), activeFeature.LastFrameStats.CameraInstanceId);
                Assert.AreEqual(LayeredExecutionPathKind.Bypassed, activeFeature.LastFrameStats.PathKind, "未包含特效层的第二台相机应完全旁路");
                Assert.AreEqual(0, activeFeature.LastFrameStats.FullScreenDrawCount);
                Assert.Less(ReadPixels(secondRT)[Center].r, 0.01f, "第二台相机不应串读第一台相机的离屏特效 RT");
            }
            finally
            {
                secondCamera.targetTexture = null;
                secondRT.Release();
                Object.Destroy(secondRT);
                Object.Destroy(secondCamObj);
            }
        }

        [Test]
        public void SeedDepth_DownsampledClosest_NeverMissesOnePixelWideForeground()
        {
            Shader urpUnlit = Shader.Find("Universal Render Pipeline/Unlit");
            Shader distortionShader = Shader.Find(LayeredShaderNames.VFXDistortionTemplateShader);
            Assert.IsNotNull(urpUnlit);
            Assert.IsNotNull(distortionShader);

            // 背景全屏发光特效与全屏热扭曲，均位于 z = 0.5
            GameObject bgVfx = AddQuad(1f, 2f, true, 0.5f);
            bgVfx.transform.localScale = new Vector3(4f, 4f, 1f);
            bgVfx.GetComponent<MeshRenderer>().sharedMaterial.SetColor("_BaseColor", new Color(1f, 0f, 0f, 1f));

            Texture2D normalTex = new(2, 2, TextureFormat.RGBA32, false, true);
            Color encodedNormal = new(1f, 0.75f, 1f, 0.75f);
            normalTex.SetPixels(new[] { encodedNormal, encodedNormal, encodedNormal, encodedNormal });
            normalTex.Apply();

            Material distortionMat = new(distortionShader) { renderQueue = (int)RenderQueue.Transparent };
            materials.Add(distortionMat);
            distortionMat.SetTexture("_DistortionMap", normalTex);
            distortionMat.SetTexture("_MaskMap", Texture2D.whiteTexture);
            distortionMat.SetFloat("_DistortionStrength", 0.05f);
            distortionMat.SetVector("_UVSpeed", Vector4.zero);
            distortionMat.SetFloat("_SoftParticlesEnabled", 0f);

            GameObject bgWave = GameObject.CreatePrimitive(PrimitiveType.Quad);
            bgWave.transform.SetParent(testRoot.transform, false);
            bgWave.transform.localPosition = new Vector3(0f, 0f, 0.5f);
            bgWave.transform.localScale = new Vector3(4f, 4f, 1f);
            bgWave.layer = vfxLayer;
            bgWave.GetComponent<MeshRenderer>().sharedMaterial = distortionMat;

            // 1 像素宽的细前景不透明竖条（ortho 宽 4 / 256px）
            float worldPerPixel = 4f / Size;
            Material opaqueMat = new(urpUnlit);
            materials.Add(opaqueMat);
            opaqueMat.SetColor("_BaseColor", Color.black);

            GameObject thinOccluder = GameObject.CreatePrimitive(PrimitiveType.Quad);
            thinOccluder.transform.SetParent(testRoot.transform, false);
            thinOccluder.transform.localScale = new Vector3(worldPerPixel * 1.05f, 4f, 1f);
            thinOccluder.layer = 0;
            thinOccluder.GetComponent<MeshRenderer>().sharedMaterial = opaqueMat;

            int prevMask = testCamera.cullingMask;
            var prevHook = activeFeature.SettingsOverrideHook;
            try
            {
                testCamera.cullingMask = (1 << 0) | (1 << vfxLayer);

                foreach (LayeredResolutionScale scale in new[] { LayeredResolutionScale.Half, LayeredResolutionScale.Quarter })
                {
                    LayeredFrameSettings testSettings = settings;
                    testSettings.VfxColorResolution = scale;
                    testSettings.EnableDistortion = true;
                    testSettings.DistortionScale = 1f;
                    testSettings.MaxDistortionUV = 0.1f;
                    testSettings.DistortionResolution = scale;
                    testSettings.DistortionTarget = LayeredDistortionTarget.SceneOnly;
                    activeFeature.SettingsOverrideHook = _ => testSettings;

                    // 连续扫描 8 个源像素列，确认每个奇偶源列都被精确纳入降分辨率最近深度归约
                    for (int srcCol = 124; srcCol < 132; srcCol++)
                    {
                        float x = (srcCol + 0.5f - Size * 0.5f) * worldPerPixel;
                        thinOccluder.transform.localPosition = new Vector3(x, 0f, -0.5f);
                        testCamera.Render();

                        RenderTexture colorRt = activeFeature.RuntimeContext.VfxColorRT.rt;
                        int cw = colorRt.width;
                        int ch = colorRt.height;
                        int dstCol = Mathf.Clamp(Mathf.FloorToInt(srcCol * (float)cw / Size), 0, cw - 1);
                        Color colorSample = LayeredPixelProbe.ReadRenderTexturePixels(colorRt)[(ch / 2) * cw + dstCol];
                        Assert.Less(colorSample.r, 0.01f, $"{scale} 下源列 {srcCol} 的 1px 细前景漏掉了颜色 SeedDepth 遮挡");

                        RenderTexture distRt = activeFeature.RuntimeContext.DistortionRT.rt;
                        int dw = distRt.width;
                        int dh = distRt.height;
                        int distCol = Mathf.Clamp(Mathf.FloorToInt(srcCol * (float)dw / Size), 0, dw - 1);
                        Color distSample = LayeredPixelProbe.ReadRenderTexturePixels(distRt)[(dh / 2) * dw + distCol];
                        Assert.Less(Mathf.Abs(distSample.r) + Mathf.Abs(distSample.g), 1e-4f, $"{scale} 下源列 {srcCol} 的 1px 细前景漏掉了扭曲 SeedDepth 遮挡");
                    }
                }
            }
            finally
            {
                activeFeature.SettingsOverrideHook = prevHook;
                testCamera.cullingMask = prevMask;
                Object.Destroy(normalTex);
            }
        }

        [Test]
        public void LowResCapture_SyncsNormalizedScreenSpaceUVAndRestoresCameraParams()
        {
            Shader uvShader = Shader.Find("Hidden/Nova/LayeredPostProcessingLab/ScreenUVDebug");
            Assert.IsNotNull(uvShader, "缺少 LabScreenUVDebug 测试着色器");

            Material vfxUvMat = new(uvShader) { renderQueue = (int)RenderQueue.Transparent };
            materials.Add(vfxUvMat);

            GameObject vfxQuad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            vfxQuad.transform.SetParent(testRoot.transform, false);
            vfxQuad.transform.localPosition = new Vector3(0f, 0f, 0f);
            vfxQuad.transform.localScale = new Vector3(4f, 4f, 1f);
            vfxQuad.layer = vfxLayer;
            vfxQuad.GetComponent<MeshRenderer>().sharedMaterial = vfxUvMat;

            GameObject sceneQuad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            sceneQuad.transform.SetParent(testRoot.transform, false);
            sceneQuad.transform.localPosition = new Vector3(0f, 0f, 0.5f);
            sceneQuad.transform.localScale = new Vector3(4f, 4f, 1f);
            sceneQuad.layer = 0;
            sceneQuad.GetComponent<MeshRenderer>().sharedMaterial = vfxUvMat;

            int prevMask = testCamera.cullingMask;
            var prevHook = activeFeature.SettingsOverrideHook;
            try
            {
                testCamera.cullingMask = (1 << 0) | (1 << vfxLayer);

                LayeredFrameSettings halfSettings = settings;
                halfSettings.VfxColorResolution = LayeredResolutionScale.Half;
                halfSettings.EnableBloom = false;
                halfSettings.ToneMappingMode = LayeredVFXToneMappingMode.None;
                activeFeature.SettingsOverrideHook = _ => halfSettings;

                testCamera.Render();

                RenderTexture vfxRt = activeFeature.RuntimeContext.VfxColorRT.rt;
                Assert.AreEqual(Size / 2, vfxRt.width);
                int halfCenter = (vfxRt.height / 2) * vfxRt.width + (vfxRt.width / 2);
                Color vfxUv = LayeredPixelProbe.ReadRenderTexturePixels(vfxRt)[halfCenter];
                Assert.AreEqual(0.5f, vfxUv.r, 0.02f, "Half 分辨率离屏捕获中心 GetNormalizedScreenSpaceUV.x 应为 0.5");
                Assert.AreEqual(0.5f, vfxUv.g, 0.02f, "Half 分辨率离屏捕获中心 GetNormalizedScreenSpaceUV.y 应为 0.5");

                // 再次仅渲染主场景确认相机 _ScaledScreenParams 已完整恢复
                vfxQuad.SetActive(false);
                testCamera.cullingMask = 1 << 0;
                testCamera.Render();
                Color sceneUv = ReadPixels(targetRT)[Center];
                Assert.AreEqual(0.5f, sceneUv.r, 0.02f, "主相机后续渲染的 GetNormalizedScreenSpaceUV.x 应保持 0.5");
                Assert.AreEqual(0.5f, sceneUv.g, 0.02f, "主相机后续渲染的 GetNormalizedScreenSpaceUV.y 应保持 0.5");
            }
            finally
            {
                activeFeature.SettingsOverrideHook = prevHook;
                testCamera.cullingMask = prevMask;
            }
        }

        [Test]
        public void MainSceneSoftParticle_ReceivesValidDepthBeforeTransparents()
        {
            Shader particlesUnlit = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            Shader urpUnlit = Shader.Find("Universal Render Pipeline/Unlit");
            Assert.IsNotNull(particlesUnlit);
            Assert.IsNotNull(urpUnlit);

            Material softMat = new(particlesUnlit) { renderQueue = (int)RenderQueue.Transparent };
            materials.Add(softMat);
            softMat.SetFloat("_Surface", 1f);
            softMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            softMat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            softMat.SetFloat("_ZWrite", 0f);
            softMat.SetColor("_BaseColor", Color.white);
            softMat.SetFloat("_SoftParticlesEnabled", 1f);
            softMat.SetVector("_SoftParticleFadeParams", new Vector4(0f, 0.5f, 0f, 0f));
            softMat.EnableKeyword("_SOFTPARTICLES_ON");

            // 主场景常规层（Layer 0）的真实 ParticleSystemRenderer 软粒子
            GameObject psObj = new("MainSceneSoftParticle") { layer = 0 };
            psObj.transform.SetParent(testRoot.transform, false);
            psObj.transform.localPosition = new Vector3(0f, 0f, 0f);
            ParticleSystem ps = psObj.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.startSpeed = 0f;
            main.startLifetime = 10f;
            main.startSize = 4f;
            main.startColor = Color.white;
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;
            ParticleSystemRenderer psRenderer = psObj.GetComponent<ParticleSystemRenderer>();
            psRenderer.sharedMaterial = softMat;
            ps.Emit(1);

            Material wallMat = new(urpUnlit);
            materials.Add(wallMat);
            wallMat.SetColor("_BaseColor", Color.black);
            GameObject wall = GameObject.CreatePrimitive(PrimitiveType.Quad);
            wall.transform.SetParent(testRoot.transform, false);
            wall.transform.localScale = new Vector3(4f, 4f, 1f);
            wall.layer = 0;
            wall.GetComponent<MeshRenderer>().sharedMaterial = wallMat;

            // 同时挂载一个 LayeredVFX 物体确保 Feature 完整执行 Event 500 捕获
            AddQuad(1f, 0.5f, true, 0f).transform.localPosition = new Vector3(1.5f, 0f, 0f);

            int prevMask = testCamera.cullingMask;
            UniversalAdditionalCameraData camData = testCamera.GetUniversalAdditionalCameraData();
            CameraOverrideOption prevDepthOpt = camData.requiresDepthOption;
            try
            {
                testCamera.cullingMask = (1 << 0) | (1 << vfxLayer);
                camData.requiresDepthOption = CameraOverrideOption.On;

                // 墙壁远离软粒子（gap = 4 > fadeWidth 2）-> 软粒子完全不透明，中心明亮
                wall.transform.localPosition = new Vector3(0f, 0f, 4f);
                testCamera.Render();
                float farR = ReadPixels(targetRT)[Center].r;
                Assert.Greater(farR, 0.7f, "背景远离时主场景软粒子应保持明亮");

                // 墙壁紧贴软粒子后方（gap = 0.05 << fadeWidth 2）-> 软粒子应明显淡出变暗
                wall.transform.localPosition = new Vector3(0f, 0f, 0.05f);
                testCamera.Render();
                float nearR = ReadPixels(targetRT)[Center].r;
                Assert.Less(nearR, 0.2f, "背景紧贴时主场景软粒子必须读到透明前已复制的有效深度并淡出");
            }
            finally
            {
                camData.requiresDepthOption = prevDepthOpt;
                testCamera.cullingMask = prevMask;
            }
        }

        [Test]
        public void VolumeComponents_DriveDistortionAndParticleSystemWithoutOverrideHook()
        {
            Shader particlesUnlit = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            Shader distortionShader = Shader.Find(LayeredShaderNames.VFXDistortionTemplateShader);
            Assert.IsNotNull(particlesUnlit);
            Assert.IsNotNull(distortionShader);

            // 真实 ParticleSystemRenderer（Particles/Unlit）置于 LayeredVFX 层
            Material vfxParticleMat = new(particlesUnlit) { renderQueue = (int)RenderQueue.Transparent };
            materials.Add(vfxParticleMat);
            vfxParticleMat.SetFloat("_Surface", 1f);
            vfxParticleMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            vfxParticleMat.SetFloat("_DstBlend", (float)BlendMode.One);
            vfxParticleMat.SetFloat("_SrcBlendAlpha", (float)BlendMode.Zero);
            vfxParticleMat.SetFloat("_DstBlendAlpha", (float)BlendMode.One);
            vfxParticleMat.SetFloat("_ZWrite", 0f);
            vfxParticleMat.SetColor("_BaseColor", new Color(1f, 0.4f, 0.1f, 1f));

            GameObject psObj = new("OffscreenVfxParticle") { layer = vfxLayer };
            psObj.transform.SetParent(testRoot.transform, false);
            psObj.transform.localPosition = new Vector3(0f, 0f, 0.2f);
            ParticleSystem ps = psObj.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.startSpeed = 0f;
            main.startLifetime = 10f;
            main.startSize = 2f;
            main.startColor = Color.white;
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;
            psObj.GetComponent<ParticleSystemRenderer>().sharedMaterial = vfxParticleMat;
            ps.Emit(1);

            Texture2D normalTex = new(2, 2, TextureFormat.RGBA32, false, true);
            Color encodedNormal = new(1f, 0.75f, 1f, 0.75f);
            normalTex.SetPixels(new[] { encodedNormal, encodedNormal, encodedNormal, encodedNormal });
            normalTex.Apply();

            Material distortionMat = new(distortionShader) { renderQueue = (int)RenderQueue.Transparent };
            materials.Add(distortionMat);
            distortionMat.SetTexture("_DistortionMap", normalTex);
            distortionMat.SetTexture("_MaskMap", Texture2D.whiteTexture);
            distortionMat.SetFloat("_DistortionStrength", 0.05f);
            distortionMat.SetVector("_UVSpeed", Vector4.zero);
            distortionMat.SetFloat("_SoftParticlesEnabled", 0f);

            GameObject wave = GameObject.CreatePrimitive(PrimitiveType.Quad);
            wave.transform.SetParent(testRoot.transform, false);
            wave.transform.localPosition = new Vector3(0f, 0f, 0.1f);
            wave.transform.localScale = new Vector3(4f, 4f, 1f);
            wave.layer = vfxLayer;
            wave.GetComponent<MeshRenderer>().sharedMaterial = distortionMat;

            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            volumes.Add(profile);
            var distComp = profile.Add<LayeredVFXDistortion>(true);
            distComp.Scale.Override(1f);
            distComp.Target.Override(LayeredDistortionTarget.SceneOnly);
            distComp.MaxDistortionUV.Override(0.1f);
            distComp.DepthReject.Override(true);

            var prevHook = activeFeature.SettingsOverrideHook;
            try
            {
                activeFeature.SettingsOverrideHook = null;
                sceneVolume.sharedProfile = profile;

                // 原生 Volume 开启热扭曲 + 真实 ParticleSystem 离屏捕获
                testCamera.Render();
                Assert.IsTrue(activeFeature.LastFrameStats.HasDistortion, "原生 LayeredVFXDistortion Volume 应激活热扭曲");
                Assert.AreEqual(LayeredExecutionPathKind.ColorAndDistortionSceneOnly, activeFeature.LastFrameStats.PathKind);
                Color centerColor = ReadPixels(targetRT)[Center];
                Assert.Greater(centerColor.r, 0.5f, "真实 ParticleSystemRenderer 应成功被离屏捕获并合成");

                // 原生 Volume 将 Scale 设为 0 后自动关闭热扭曲
                distComp.Scale.Override(0f);
                testCamera.Render();
                Assert.IsFalse(activeFeature.LastFrameStats.HasDistortion, "Scale=0 后应停用热扭曲");
                Assert.AreEqual(LayeredExecutionPathKind.ColorOnlyDirectBlend, activeFeature.LastFrameStats.PathKind);
            }
            finally
            {
                activeFeature.SettingsOverrideHook = prevHook;
                Object.Destroy(normalTex);
            }
        }

        // 手动渲染与回读
        Color[] RenderContribution()
        {
            var context = activeFeature.RuntimeContext;
            var originalHook = activeFeature.SettingsOverrideHook;
            bool debug = context.CaptureDebugVfxContribution;
            bool allocatedDebug = context.DebugVfxContributionRT == null;
            float exposure = float.NaN;
            try
            {
                context.CaptureDebugVfxContribution = true;
                activeFeature.SettingsOverrideHook = current =>
                {
                    exposure = VolumeManager.instance.stack.GetComponent<ColorAdjustments>().postExposure.value;
                    return settings;
                };
                testCamera.Render();

                LayeredCameraFrameStats stats = activeFeature.LastFrameStats;
                Assert.AreEqual(testCamera.GetInstanceID(), stats.CameraInstanceId, "诊断来自另一台相机");
                Assert.AreEqual(Time.frameCount, stats.FrameCount);
                Assert.AreEqual(LayeredExecutionPathKind.ColorOnlyDirectBlend, stats.PathKind, stats.DiagnosticMessage);
                Assert.IsFalse(float.IsNaN(exposure), "手动渲染未执行参数钩子");
                if (sceneVolume.sharedProfile != null && sceneVolume.sharedProfile.TryGet(out ColorAdjustments adjustments))
                {
                    Assert.AreEqual(adjustments.postExposure.value, exposure, 0.001f, "场景 Volume 未生效");
                }

                Assert.AreEqual(settings.IsBloomActive, stats.BloomExecuted);
                Assert.AreEqual(settings.IsBloomActive ? settings.BloomMaxIterations : 0, stats.BloomMipCount);
                Assert.IsNotNull(context.DebugVfxContributionRT, "缺少当次渲染的合成前贡献");
                var pixels = ReadPixels(context.DebugVfxContributionRT.rt);
                Assert.Greater(pixels[Center].r, 0.01f, "特效中心为空，不能作为一致性基准");
                return pixels;
            }
            finally
            {
                activeFeature.SettingsOverrideHook = originalHook;
                context.CaptureDebugVfxContribution = debug;
                if (allocatedDebug)
                    context.ReleaseDebugTarget();
            }
        }

        static Color[] ReadPixels(RenderTexture source)
        {
            Assert.IsNotNull(source);
            Assert.IsTrue(source.IsCreated(), source.name);
            Assert.AreEqual(Size, source.width, source.name);
            Assert.AreEqual(Size, source.height, source.name);
            var pixels = LayeredPixelProbe.ReadRenderTexturePixels(source);
            Assert.IsNotNull(pixels);
            Assert.AreEqual(Size * Size, pixels.Length);
            return pixels;
        }

        static void AssertPixelsMatch(Color[] baseline, Color[] candidate, RectInt roi, string label)
        {
            var diff = LayeredPixelProbe.ComparePixels(baseline, candidate, Size, Size, roi);
            Assert.Greater(diff.SampleCount, 0, label);
            Assert.AreEqual(roi.width * roi.height, diff.SampleCount, label);
            Assert.Less(diff.MeanAbsErrorRgb, PixelTolerance, $"{label} 的 RGB 平均绝对误差超标，最大误差为 {diff.MaxAbsErrorRgb}");
            Assert.Less(diff.MeanAbsErrorAlpha, PixelTolerance, label + " 的 Alpha 平均绝对误差超标");
        }

        // 夹具资产
        GameObject AddQuad(float alpha, float emission, bool additive, float z = 0f)
        {
            Shader shader = Shader.Find(LayeredShaderNames.VFXColorTemplateShader);
            Assert.IsNotNull(shader);
            Assert.IsTrue(shader.isSupported);
            Material material = new(shader) { renderQueue = (int)RenderQueue.Transparent };
            materials.Add(material);
            material.SetColor("_BaseColor", new Color(1f, 1f, 1f, alpha));
            material.SetFloat("_EmissionStrength", emission);
            material.SetFloat("_SoftParticlesEnabled", 0f);
            material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (float)(additive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
            material.SetFloat("_SrcAlphaBlend", (float)(additive ? BlendMode.Zero : BlendMode.One));
            material.SetFloat("_DstAlphaBlend", (float)(additive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
            material.SetFloat("_AdditiveMode", additive ? 1f : 0f);

            GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.transform.SetParent(testRoot.transform, false);
            quad.transform.localPosition = new Vector3(0f, 0f, z);
            quad.layer = vfxLayer;
            quad.GetComponent<MeshRenderer>().sharedMaterial = material;
            return quad;
        }

        VolumeProfile CreateSceneVolume(float threshold, float intensity, float exposure, Color filter, TonemappingMode mode)
        {
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            volumes.Add(profile);
            var bloom = profile.Add<Bloom>(true);
            bloom.threshold.value = threshold;
            bloom.intensity.value = intensity;
            var adjustments = profile.Add<ColorAdjustments>(true);
            adjustments.postExposure.value = exposure;
            adjustments.colorFilter.value = filter;
            profile.Add<Tonemapping>(true).mode.value = mode;
            return profile;
        }
    }
}
