#if UNITY_EDITOR
using System.Collections;
using System.Linq;
using Nova.LayeredPostProcessingLab;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Nova.LayeredPostProcessing.Tests.PlayMode
{
    // 直接加载交付给美术的场景，防止用例夹具通过但实际按钮无效。
    public sealed class LayeredValidationSceneTests
    {
        const string ScenePath = "Assets/LayeredPostProcessingLab/Scenes/LayeredVFXValidation.unity";
        const int Width = 480;
        const int Height = 270;
        const int Center = Width * (Height / 2) + Width / 2;
        static readonly RectInt fullFrame = new(0, 0, Width, Height);
        Scene scene;
        LayeredValidationController controller;
        LayeredPostProcessingFeature feature;
        Camera camera;
        RenderTexture target;

        [UnitySetUp]
        public IEnumerator LoadScene()
        {
            yield return EditorSceneManager.LoadSceneAsyncInPlayMode(ScenePath, new LoadSceneParameters(LoadSceneMode.Additive));
            scene = SceneManager.GetSceneByPath(ScenePath);
            Assert.IsTrue(scene.isLoaded);
            controller = scene.GetRootGameObjects().Select(o => o.GetComponent<LayeredValidationController>()).Single(c => c);
            controller.ShowHud = false;
            Assert.IsTrue(controller.Stage.IsBound, "场景缺少观测物");
            camera = controller.TargetCamera;
            camera.enabled = false;
            target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            Assert.IsTrue(target.Create());
            camera.targetTexture = target;
            yield return null;
            feature = LayeredPixelProbe.FindActiveFeature(camera);
            Assert.IsNotNull(feature);
        }

        [UnityTearDown]
        public IEnumerator UnloadScene()
        {
            if (camera)
                camera.targetTexture = null;
            if (target)
            {
                target.Release();
                Object.Destroy(target);
            }

            if (scene.isLoaded)
                yield return SceneManager.UnloadSceneAsync(scene);
        }

        [Test]
        public void AllPresets_RenderAndRestoreSharedSettings()
        {
            var colorRes = feature.VfxColorResolution;
            var initial = Render(LayeredLabGroup.Scene, 0);
            int count = 0;
            foreach (var row in LayeredValidationMatrix.Rows)
            {
                for (int i = 0; i < row.Cases.Length; i++)
                {
                    var item = row.Cases[i];
                    var pixels = Render(item.Group, i);
                    Assert.AreSame(item, controller.CurrentCase);
                    var stats = controller.FrameStats;
                    string label = $"{row.Title} / {item.Label}";
                    Assert.AreEqual(item.Color, stats.HasColor, label);
                    Assert.AreEqual(item.Distortion, stats.HasDistortion, label);
                    Assert.AreEqual(item.Intensity > 0f, stats.BloomExecuted, label);
                    Assert.IsTrue(pixels.Any(c => c.maxColorComponent > 0.08f), label + " 整帧过暗");
                    Assert.IsFalse(pixels.Any(c => !float.IsFinite(c.r + c.g + c.b)), label + " 出现非有限值");
                    Assert.AreEqual(colorRes, feature.VfxColorResolution, label);
                    count++;
                }
            }

            Assert.AreEqual(35, count);
            Assert.Less(Difference(initial, Render(LayeredLabGroup.Scene, 0), fullFrame), 1f / 255f);
            Assert.AreEqual(AntialiasingMode.None, camera.GetUniversalAdditionalCameraData().antialiasing);
        }

        [Test]
        public void SceneReference_MatchesRawVfxInputWithoutPostProcessing()
        {
            controller.ApplyCase(LayeredLabGroup.Scene, 0);
            camera.GetUniversalAdditionalCameraData().renderPostProcessing = false;
            controller.Stage.Fireball.SetActive(false);
            camera.Render();
            Color left = Read(target)[Center - 86];
            controller.Stage.Fireball.SetActive(true);
            camera.Render();
            Color right = Read(feature.RuntimeContext.VfxColorRT.rt)[Center + 85];
            TestContext.WriteLine($"左右输入 {left} / {right}");
            Assert.Greater(left.r, 1f);
            Assert.AreEqual(right.r, left.r, 0.03f);
            Assert.AreEqual(right.g, left.g, 0.03f);
            Assert.AreEqual(right.b, left.b, 0.03f);
        }

        [Test]
        public void SceneVolume_ChangesLeftReferenceAndPreservesIsolatedContribution()
        {
            var cold = Render(LayeredLabGroup.Scene, 0);
            var capture = Read(feature.RuntimeContext.VfxColorRT.rt);
            var bloom = Read(feature.RuntimeContext.ActiveBloomOutputRT.rt);
            var left = new RectInt(100, 76, 115, 118);
            var right = new RectInt(265, 76, 115, 118);
            Assert.Greater(cold[Center - 85].r, 0.1f, "左侧普通物体不可见");
            Assert.Greater(cold[Center + 85].r, 0.1f, "右侧独立物体不可见");
            Assert.Less(capture[Center - 85].r, 0.001f, "左侧普通物体误入特效通道");
            Assert.Greater(capture[Center + 85].r, 2f, "右侧 HDR 没有捕获");
            for (int i = 1; i <= 2; i++)
            {
                var other = Render(LayeredLabGroup.Scene, i);
                float sceneDelta = Difference(cold, other, left);
                float layeredDelta = Difference(cold, other, right);
                TestContext.WriteLine($"A / {(char)('A' + i)} 左侧 MAE {sceneDelta:F6}，右侧 MAE {layeredDelta:F6}");
                Assert.Greater(sceneDelta, 0.02f);
                // 同屏时左侧场景光晕可溢入右侧。严格误差在隔离的 HDR 捕获、Bloom 和独立黑底夹具中验证。
                Assert.Less(layeredDelta, sceneDelta * 0.2f);
                Assert.AreEqual(capture, Read(feature.RuntimeContext.VfxColorRT.rt));
                Assert.AreEqual(bloom, Read(feature.RuntimeContext.ActiveBloomOutputRT.rt));
            }
        }

        [Test]
        public void Bloom_SpillsOutsideSourceAndClearsAfterSwitching()
        {
            var off = Render(LayeredLabGroup.Bloom, 0);
            var normal = Render(LayeredLabGroup.Bloom, 1);
            var strong = Render(LayeredLabGroup.Bloom, 2);
            var fast = Render(LayeredLabGroup.Bloom, 3);
            int halo = Center - 90;
            Assert.Greater(off[Center].r, 0.25f);
            Assert.Less(off[halo].r, 0.001f);
            Assert.Greater(normal[halo].r, 0.001f);
            Assert.Greater(strong[halo].r, normal[halo].r);
            Assert.Greater(fast[halo].r, 0.001f);
            Assert.Less(Difference(off, Render(LayeredLabGroup.Bloom, 0), fullFrame), 0.001f);
        }

        [Test]
        public void Distortion_TargetMovesBeamOnlyWhenComposedFirst()
        {
            var straight = Render(LayeredLabGroup.Distortion, 0);
            var sceneOnly = Render(LayeredLabGroup.Distortion, 1);
            Assert.AreEqual(LayeredExecutionPathKind.ColorAndDistortionSceneOnly, controller.FrameStats.PathKind);
            var capture = Read(feature.RuntimeContext.VfxColorRT.rt);
            var bloom = Read(feature.RuntimeContext.ActiveBloomOutputRT.rt);
            var together = Render(LayeredLabGroup.Distortion, 2);
            Assert.AreEqual(LayeredExecutionPathKind.ColorAndDistortionSceneAndVFX, controller.FrameStats.PathKind);
            Assert.AreEqual(capture, Read(feature.RuntimeContext.VfxColorRT.rt));
            Assert.AreEqual(bloom, Read(feature.RuntimeContext.ActiveBloomOutputRT.rt));

            // 在远离光束的区域测棋盘移动，再在光束附近测两种合成顺序的差异。
            Assert.Greater(Difference(straight, sceneOnly, new RectInt(177, 75, 126, 40)), 0.01f);
            Assert.Greater(Difference(sceneOnly, together, new RectInt(170, 135, 140, 35)), 0.01f);
            controller.Stage.Shockwave.SetActive(false);
            camera.Render();
            Assert.AreEqual(LayeredExecutionPathKind.ColorAndDistortionSceneAndVFX, controller.FrameStats.PathKind);
            Assert.Less(Difference(straight, Read(target), fullFrame), 1f / 255f, "空偏移图应透传原画面");
        }

        [Test]
        public void ChannelsAndCamera_KeepReadableBackgroundWithoutStalePixels()
        {
            var empty = Render(LayeredLabGroup.Channels, 0);
            Assert.AreEqual(LayeredExecutionPathKind.Bypassed, controller.FrameStats.PathKind);
            Assert.AreEqual(0, controller.FrameStats.FullScreenDrawCount);
            var color = Render(LayeredLabGroup.Channels, 1);
            Assert.AreEqual(LayeredExecutionPathKind.ColorOnlyDirectBlend, controller.FrameStats.PathKind);
            var wave = Render(LayeredLabGroup.Channels, 2);
            var both = Render(LayeredLabGroup.Channels, 3);
            Assert.Greater(Difference(empty, color, fullFrame), 0.002f);
            Assert.Greater(Difference(empty, wave, fullFrame), 0.002f);
            Assert.Greater(Difference(color, both, fullFrame), 0.002f);
            for (int i = 0; i < 3; i++)
            {
                var warped = Render(LayeredLabGroup.Camera, i);
                var data = camera.GetUniversalAdditionalCameraData();
                Assert.AreEqual(i != 0, data.renderPostProcessing);
                Assert.AreEqual(i == 2, data.antialiasing == AntialiasingMode.FastApproximateAntialiasing);
                Assert.AreEqual(LayeredExecutionPathKind.DistortionOnly, controller.FrameStats.PathKind);
                controller.Stage.Shockwave.SetActive(false);
                camera.Render();
                Assert.Greater(Difference(warped, Read(target), fullFrame), 0.002f);
            }

            Assert.Less(Difference(empty, Render(LayeredLabGroup.Channels, 0), fullFrame), 0.001f);
        }

        [Test]
        public void ResizedTargets_KeepTheBeamAndBackgroundAcrossSampleCounts()
        {
            var baseline = Render(LayeredLabGroup.Distortion, 2);
            var urpAsset = (QualitySettings.renderPipeline ?? GraphicsSettings.defaultRenderPipeline) as UniversalRenderPipelineAsset;
            int pipelineMsaa = urpAsset != null ? urpAsset.msaaSampleCount : 1;

            foreach (int samples in new[] { 1, 2, 4 })
            {
                if (samples > 1 && pipelineMsaa < samples)
                {
                    TestContext.WriteLine($"当前 URP 管线资产 msaaSampleCount = {pipelineMsaa}，跳过 {samples}× MSAA 校验（避免静默退化为 1×）");
                    continue;
                }

                var desc = target.descriptor;
                desc.width = 321;
                desc.height = 181;
                desc.msaaSamples = samples;
                int supported = SystemInfo.GetRenderTextureSupportedMSAASampleCount(desc);
                if (supported != samples)
                {
                    TestContext.WriteLine($"设备不支持目标格式的 {samples}× MSAA，实际可用 {supported}×");
                    continue;
                }

                RenderTexture resized = new(desc);
                try
                {
                    Assert.IsTrue(resized.Create());
                    camera.targetTexture = resized;
                    foreach (int option in new[] { 1, 2 })
                    {
                        controller.ApplyCase(LayeredLabGroup.Distortion, option);
                        camera.allowMSAA = samples > 1;
                        camera.Render();
                        var stats = controller.FrameStats;
                        TestContext.WriteLine($"目标 {resized.antiAliasing}×（管线 {pipelineMsaa}×），路径 {stats.PathKind}，额外解析 {stats.UsedMsaaResolve}");
                        Assert.AreEqual(new Vector2Int(desc.width, desc.height), stats.VfxColorSize);
                        Assert.IsTrue(stats.HasColor && stats.HasDistortion && stats.BloomExecuted);
                        Assert.AreEqual(1, feature.RuntimeContext.SourceColorRT.rt.antiAliasing);
                        if (samples > 1 && camera.GetUniversalAdditionalCameraData().antialiasing == AntialiasingMode.None)
                        {
                            Assert.IsTrue(stats.UsedMsaaResolve, $"{samples}× MSAA 无 FinalPost 路径下应触发单采样 Resolve");
                        }

                        var pixels = Read(resized);
                        Assert.IsTrue(pixels.Any(c => c.r > 0.7f), "光束丢失");
                        Assert.IsTrue(pixels.Any(c => c.b > c.r + 0.08f), "棋盘丢失");
                    }
                }
                finally
                {
                    camera.targetTexture = target;
                    resized.Release();
                    Object.Destroy(resized);
                }
            }

            Assert.Less(Difference(baseline, Render(LayeredLabGroup.Distortion, 2), fullFrame), 0.001f);
        }

        [Test]
        public void AnotherCamera_DoesNotInheritTheLabBypass()
        {
            Render(LayeredLabGroup.Channels, 0);
            Assert.AreEqual(LayeredExecutionPathKind.Bypassed, controller.FrameStats.PathKind);
            var other = new GameObject("普通相机");
            try
            {
                var secondCamera = other.AddComponent<Camera>();
                secondCamera.enabled = false;
                secondCamera.CopyFrom(camera);
                secondCamera.GetUniversalAdditionalCameraData().renderPostProcessing = true;
                secondCamera.Render();
                Assert.AreEqual(secondCamera.GetInstanceID(), feature.LastFrameStats.CameraInstanceId);
                Assert.IsTrue(feature.LastFrameStats.HasColor);
                Assert.AreEqual(camera.GetInstanceID(), controller.FrameStats.CameraInstanceId);
                Assert.AreEqual(LayeredExecutionPathKind.Bypassed, controller.FrameStats.PathKind);
                secondCamera.targetTexture = null;
            }
            finally
            {
                Object.Destroy(other);
            }
        }

        [Test]
        public void Depth_PillarOccludesAndSoftensTheSameFireball()
        {
            Render(LayeredLabGroup.Occlusion, 0);
            int sample = Center - 17;
            float exposed = Read(feature.RuntimeContext.VfxColorRT.rt)[sample].r;
            Render(LayeredLabGroup.Occlusion, 1);
            float hidden = Read(feature.RuntimeContext.VfxColorRT.rt)[sample].r;
            Render(LayeredLabGroup.Occlusion, 2);
            float soft = Read(feature.RuntimeContext.VfxColorRT.rt)[sample].r;
            Assert.Greater(exposed, 1f);
            Assert.Less(hidden, 0.001f);
            Assert.That(soft, Is.InRange(0.01f, exposed * 0.5f));
            var unprotected = Render(LayeredLabGroup.Protection, 0);
            var protectedFrame = Render(LayeredLabGroup.Protection, 3);
            Assert.Greater(Difference(unprotected, protectedFrame, new RectInt(185, 75, 80, 120)), 0.001f);
        }

        Color[] Render(LayeredLabGroup group, int index)
        {
            controller.ApplyCase(group, index);
            camera.Render();
            Assert.AreEqual(camera.GetInstanceID(), controller.FrameStats.CameraInstanceId);
            Assert.IsTrue(string.IsNullOrEmpty(controller.FrameStats.DiagnosticMessage), controller.FrameStats.DiagnosticMessage);
            return Read(target);
        }

        static Color[] Read(RenderTexture texture)
        {
            Assert.IsTrue(texture && texture.IsCreated());
            return LayeredPixelProbe.ReadRenderTexturePixels(texture);
        }

        static float Difference(Color[] a, Color[] b, RectInt roi)
        {
            var diff = LayeredPixelProbe.ComparePixels(a, b, Width, Height, roi);
            Assert.AreEqual(roi.width * roi.height, diff.SampleCount);
            return diff.MeanAbsErrorRgb;
        }
    }
}
#endif
