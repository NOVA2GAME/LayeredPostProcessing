using System.Collections.Generic;
using System.IO;
using Nova.LayeredPostProcessing;
using Nova.LayeredPostProcessing.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Nova.LayeredPostProcessingLab.Editor
{
    /// <summary>
    /// 验证场景与测试资产一键生成器：
    /// 自动准备 LayeredVFX 图层、配置三档 Renderer 资产、生成对照 Volume/材质并构建 LayeredVFXValidation 场景。
    /// </summary>
    public static class LayeredLabSceneGenerator
    {
        private const string ProfilesDir = "Assets/LayeredPostProcessingLab/Content/Profiles";
        private const string MaterialsDir = "Assets/LayeredPostProcessingLab/Content/Materials";
        private const string ScenesDir = "Assets/LayeredPostProcessingLab/Scenes";
        private const string ScenePath = ScenesDir + "/LayeredVFXValidation.unity";

        private static readonly string[] s_RendererAssetPaths =
        {
            "Assets/Settings/URP-HighFidelity-Renderer.asset",
            "Assets/Settings/URP-Balanced-Renderer.asset",
            "Assets/Settings/URP-Performant-Renderer.asset"
        };

        [MenuItem("Tools/Nova/LayeredPostProcessing/生成并配置验证场景", false, 210)]
        public static void GenerateValidationScene()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                return;
            }

            EnsureDirectory(ProfilesDir);
            EnsureDirectory(MaterialsDir);
            EnsureDirectory(ScenesDir);

            int vfxLayer = LayeredPostProcessingConfigurationCheck.EnsureVFXLayerExists();
            if (vfxLayer < 0)
            {
                Debug.LogError("[Nova.LayeredPostProcessingLab] 无法创建 LayeredVFX 图层，场景生成中止。");
                return;
            }

            ConfigureProjectRenderers(1 << vfxLayer);

            VolumeProfile scenarioA = CreateScenarioAProfile();
            VolumeProfile scenarioB = CreateScenarioBProfile();
            VolumeProfile scenarioC = CreateScenarioCProfile();
            VolumeProfile vfxVolumeProfile = CreateLabVFXVolumeProfile();

            Texture2D softCircleTex = CreateOrLoadSoftCircleTexture();
            Texture2D waveNormalTex = CreateOrLoadWaveNormalTexture();
            Texture2D checkerTex = CreateOrLoadCheckerTexture();

            Material matAlphaWhite = CreateVFXColorMaterial("Mat_Lab_AlphaWhite50", softCircleTex, new Color(1f, 1f, 1f, 0.5f), 1f, LayeredColorBlendPreset.AlphaBlend);
            Material matAdditiveSpark = CreateVFXColorMaterial("Mat_Lab_AdditiveSparkHDR", softCircleTex, new Color(3.5f, 1.2f, 0.3f, 1f), 1.5f, LayeredColorBlendPreset.AdditiveAlpha);
            Material matDualFireball = CreateDualPassFireballMaterial("Mat_Lab_DualPassFireball", softCircleTex, waveNormalTex);
            Material matDistortionShockwave = CreateDistortionOnlyMaterial("Mat_Lab_DistortionShockwave", waveNormalTex, softCircleTex);
            Material matChecker = CreateUnlitBackdropMaterial("Mat_Lab_CheckerBackdrop", checkerTex, new Color(1.8f, 1.8f, 1.8f, 1f));
            Material matBlack = CreateUnlitBackdropMaterial("Mat_Lab_BlackBackdrop", null, Color.black);
            Material matPillar = CreateLitSolidMaterial("Mat_Lab_OccluderPillar", new Color(0.28f, 0.32f, 0.38f, 1f));
            Material matGround = CreateLitSolidMaterial("Mat_Lab_Ground", new Color(0.22f, 0.24f, 0.28f, 1f));

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // 1. 灯光与相机
            GameObject lightGo = new GameObject("Directional Light");
            Light light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.1f;
            lightGo.transform.rotation = Quaternion.Euler(45f, -35f, 0f);

            GameObject camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.position = new Vector3(0f, 1.8f, -8f);
            camGo.transform.LookAt(new Vector3(0f, 1.2f, 0f));
            Camera camera = camGo.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.allowHDR = true;
            camera.cullingMask = ~0;

            UniversalAdditionalCameraData camData = camGo.AddComponent<UniversalAdditionalCameraData>();
            camData.renderPostProcessing = true;

            // 2. 场景全局 Volume（负责美术场景自身的 Bloom/Exposure/Tonemapping）与独立特效 Volume
            GameObject volumeGo = new GameObject("Scene Global Volume");
            Volume volume = volumeGo.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 0f;
            volume.sharedProfile = scenarioC;

            GameObject vfxVolumeGo = new GameObject("LayeredVFX Global Volume");
            Volume vfxVolume = vfxVolumeGo.AddComponent<Volume>();
            vfxVolume.isGlobal = true;
            vfxVolume.priority = 10f;
            vfxVolume.sharedProfile = vfxVolumeProfile;

            // 3. 对照背景（真实高对比棋盘背景 vs 定量纯黑底）
            GameObject realBackdrop = new GameObject("RealBackdropRoot");
            GameObject checkerQuad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            checkerQuad.name = "HighContrastCheckerWall";
            checkerQuad.transform.SetParent(realBackdrop.transform, false);
            checkerQuad.transform.position = new Vector3(0f, 2.2f, 4.5f);
            checkerQuad.transform.localScale = new Vector3(12f, 7f, 1f);
            checkerQuad.GetComponent<MeshRenderer>().sharedMaterial = matChecker;

            GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "Ground";
            ground.transform.SetParent(realBackdrop.transform, false);
            ground.transform.position = Vector3.zero;
            ground.transform.localScale = new Vector3(2f, 1f, 2f);
            ground.GetComponent<MeshRenderer>().sharedMaterial = matGround;

            GameObject blackBackdrop = new GameObject("BlackBackdropRoot");
            GameObject blackQuad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            blackQuad.name = "ZeroBlackBackdrop";
            blackQuad.transform.SetParent(blackBackdrop.transform, false);
            blackQuad.transform.position = new Vector3(0f, 2.0f, 4.2f);
            blackQuad.transform.localScale = new Vector3(16f, 10f, 1f);
            blackQuad.GetComponent<MeshRenderer>().sharedMaterial = matBlack;
            blackBackdrop.SetActive(false);

            // 4. 3D 遮挡立柱（测试前后遮挡与 Depth Reject）
            GameObject pillar = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            pillar.name = "OccluderPillar";
            pillar.transform.position = new Vector3(-0.35f, 1.5f, -0.8f);
            pillar.transform.localScale = new Vector3(0.45f, 1.5f, 0.45f);
            pillar.GetComponent<MeshRenderer>().sharedMaterial = matPillar;

            // 5. 通道 2 验证：双 0.5 覆盖率粒子 + 加法 HDR 火星（覆盖率应保持 0.75）
            GameObject alphaBack = CreateVFXQuad("Ch2_AlphaWhite_Back", new Vector3(-2.4f, 1.4f, 0.2f), 1.4f, matAlphaWhite, vfxLayer, true, false);
            GameObject alphaFront = CreateVFXQuad("Ch2_AlphaWhite_Front", new Vector3(-2.1f, 1.4f, 0.0f), 1.4f, matAlphaWhite, vfxLayer, true, false);
            GameObject spark = CreateVFXQuad("Ch2_AdditiveSparkHDR", new Vector3(-2.25f, 1.4f, -0.2f), 1.0f, matAdditiveSpark, vfxLayer, true, false);

            // 6. 通道 2 + 通道 3 双 Pass 火球（部分被立柱遮挡）
            GameObject fireball = CreateVFXQuad("Ch2_Ch3_DualPassFireball", new Vector3(0.2f, 1.5f, 0.4f), 2.0f, matDualFireball, vfxLayer, true, true);

            // 7. 通道 3 纯热扭曲冲击波（覆盖另一颗纯发光火星，用于切换 SceneAndVFX / SceneOnly 对照）
            GameObject beam = CreateVFXQuad("Ch2_TargetSparkBehindWave", new Vector3(2.3f, 1.5f, 0.6f), 1.3f, matAdditiveSpark, vfxLayer, true, false);
            GameObject shockwave = CreateVFXQuad("Ch3_ShockwaveDistortion", new Vector3(2.1f, 1.5f, -0.4f), 2.2f, matDistortionShockwave, vfxLayer, false, true);

            // 8. 控制器
            GameObject ctrlGo = new GameObject("LayeredValidationController");
            LayeredValidationController controller = ctrlGo.AddComponent<LayeredValidationController>();
            controller.TargetCamera = camera;
            controller.SceneVolume = volume;
            controller.ScenarioAProfile = scenarioA;
            controller.ScenarioBProfile = scenarioB;
            controller.ScenarioCProfile = scenarioC;
            controller.RealBackdropRoot = realBackdrop;
            controller.BlackBackdropRoot = blackBackdrop;
            controller.Stage = new LayeredValidationStage
            {
                Fireball = fireball,
                Shockwave = shockwave,
                Beam = beam,
                AlphaBack = alphaBack,
                AlphaFront = alphaFront,
                Spark = spark,
                Pillar = pillar,
                Wall = checkerQuad,
                Ground = ground
            };

            bool saved = EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            if (!saved)
            {
                Debug.LogError($"[Nova.LayeredPostProcessingLab] 验证场景保存失败：{ScenePath}");
                return;
            }

            List<LayeredDiagnosticIssue> auditIssues = new List<LayeredDiagnosticIssue>();
            LayeredPostProcessingConfigurationCheck.AuditAllProjectRenderers(auditIssues);
            Debug.Log($"[Nova.LayeredPostProcessingLab] 验证场景已生成：{ScenePath}（当前工程配置审计问题数：{auditIssues.Count}）。");
        }

        private static GameObject CreateVFXQuad(
            string name,
            Vector3 position,
            float scale,
            Material material,
            int layer,
            bool contributesColor,
            bool contributesDistortion)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = name;
            go.layer = layer;
            go.transform.position = position;
            go.transform.localScale = Vector3.one * scale;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            go.GetComponent<MeshRenderer>().sharedMaterial = material;
            return go;
        }

        private static VolumeProfile CreateLabVFXVolumeProfile()
        {
            string path = ProfilesDir + "/Lab_VFXVolumeProfile.asset";
            VolumeProfile profile = CreateOrLoadVolumeProfile(path);

            LayeredVFXBloom bloom = AddVolumeComponent<LayeredVFXBloom>(profile);
            bloom.Intensity.overrideState = true;
            bloom.Intensity.value = 0.85f;
            bloom.Threshold.overrideState = true;
            bloom.Threshold.value = 1.0f;
            bloom.Scatter.overrideState = true;
            bloom.Scatter.value = 0.7f;

            LayeredVFXToneMapping tone = AddVolumeComponent<LayeredVFXToneMapping>(profile);
            tone.Mode.overrideState = true;
            tone.Mode.value = LayeredVFXToneMappingMode.Neutral;

            LayeredVFXDistortion distortion = AddVolumeComponent<LayeredVFXDistortion>(profile);
            distortion.Scale.overrideState = true;
            distortion.Scale.value = 1.0f;

            EditorUtility.SetDirty(profile);
            return profile;
        }

        [MenuItem("Tools/Nova/LayeredPostProcessing/恢复验证场景的 Feature", false, 211)]
        public static void RestoreValidationChannels()
        {
            int restored = 0;
            foreach (string path in s_RendererAssetPaths)
            {
                var renderer = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(path);
                var feature = renderer ? LayeredPostProcessingConfigurationCheck.FindFeatureInRenderer(renderer) : null;
                if (!feature)
                {
                    Debug.LogWarning($"[Nova] {path} 未找到分层 Feature，请检查 Renderer 配置。");
                    continue;
                }

                if (feature.isActive)
                {
                    continue;
                }

                Undo.RecordObject(feature, "恢复分层 Feature");
                feature.SetActive(true);
                renderer.SetDirty();
                EditorUtility.SetDirty(feature);
                restored++;
                Debug.Log($"[Nova] 已恢复 {renderer.name} 的分层 Feature。", renderer);
            }

            Debug.Log($"[Nova] 本次恢复了 {restored} 个 Renderer。");
        }

        private static void ConfigureProjectRenderers(int vfxLayerMask)
        {
            for (int i = 0; i < s_RendererAssetPaths.Length; i++)
            {
                UniversalRendererData rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(s_RendererAssetPaths[i]);
                if (rendererData == null)
                {
                    continue;
                }

                LayeredPostProcessingFeature feature = LayeredPostProcessingConfigurationCheck.FindFeatureInRenderer(rendererData);
                if (feature == null)
                {
                    feature = ScriptableObject.CreateInstance<LayeredPostProcessingFeature>();
                    feature.name = "LayeredPostProcessingFeature";
                    AssetDatabase.AddObjectToAsset(feature, rendererData);
                    rendererData.rendererFeatures.Add(feature);
                }

                feature.VfxLayerMask = vfxLayerMask;
                feature.SetActive(true);

                // 从主透明层掩码剔除 LayeredVFX 并确保热扭曲可读中间颜色
                rendererData.transparentLayerMask = rendererData.transparentLayerMask.value & ~vfxLayerMask;
                rendererData.intermediateTextureMode = IntermediateTextureMode.Always;
                SyncRendererFeatureMap(rendererData);
                rendererData.SetDirty();

                EditorUtility.SetDirty(feature);
                EditorUtility.SetDirty(rendererData);
            }

            AssetDatabase.SaveAssets();
        }

        private static void SyncRendererFeatureMap(UniversalRendererData rendererData)
        {
            SerializedObject so = new SerializedObject(rendererData);
            SerializedProperty featuresProp = so.FindProperty("m_RendererFeatures");
            SerializedProperty mapProp = so.FindProperty("m_RendererFeatureMap");
            if (featuresProp == null || mapProp == null || !featuresProp.isArray || !mapProp.isArray)
            {
                return;
            }

            mapProp.arraySize = featuresProp.arraySize;
            for (int i = 0; i < featuresProp.arraySize; i++)
            {
                Object featureObj = featuresProp.GetArrayElementAtIndex(i).objectReferenceValue;
                long localId = 0;
                if (featureObj != null)
                {
                    AssetDatabase.TryGetGUIDAndLocalFileIdentifier(featureObj, out string _, out localId);
                }

                mapProp.GetArrayElementAtIndex(i).longValue = localId;
            }

            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static VolumeProfile CreateScenarioAProfile()
        {
            string path = ProfilesDir + "/ScenarioA_DarkCyberHighBloom.asset";
            VolumeProfile profile = CreateOrLoadVolumeProfile(path);

            Bloom bloom = AddVolumeComponent<Bloom>(profile);
            bloom.threshold.overrideState = true;
            bloom.threshold.value = 0.2f;
            bloom.intensity.overrideState = true;
            bloom.intensity.value = 3.0f;
            bloom.scatter.overrideState = true;
            bloom.scatter.value = 0.85f;
            bloom.tint.overrideState = true;
            bloom.tint.value = new Color(0.35f, 0.65f, 1.0f, 1f);

            ColorAdjustments ca = AddVolumeComponent<ColorAdjustments>(profile);
            ca.postExposure.overrideState = true;
            ca.postExposure.value = -0.5f;
            ca.colorFilter.overrideState = true;
            ca.colorFilter.value = new Color(0.65f, 0.85f, 1.0f, 1f);

            Tonemapping tm = AddVolumeComponent<Tonemapping>(profile);
            tm.mode.overrideState = true;
            tm.mode.value = TonemappingMode.ACES;

            EditorUtility.SetDirty(profile);
            return profile;
        }

        private static VolumeProfile CreateScenarioBProfile()
        {
            string path = ProfilesDir + "/ScenarioB_BrightDesertNoBloom.asset";
            VolumeProfile profile = CreateOrLoadVolumeProfile(path);

            Bloom bloom = AddVolumeComponent<Bloom>(profile);
            bloom.intensity.overrideState = true;
            bloom.intensity.value = 0f;

            ColorAdjustments ca = AddVolumeComponent<ColorAdjustments>(profile);
            ca.postExposure.overrideState = true;
            ca.postExposure.value = 1.5f;
            ca.colorFilter.overrideState = true;
            ca.colorFilter.value = new Color(1.0f, 0.88f, 0.65f, 1f);

            Tonemapping tm = AddVolumeComponent<Tonemapping>(profile);
            tm.mode.overrideState = true;
            tm.mode.value = TonemappingMode.Neutral;

            EditorUtility.SetDirty(profile);
            return profile;
        }

        private static VolumeProfile CreateScenarioCProfile()
        {
            string path = ProfilesDir + "/ScenarioC_NeutralDefault.asset";
            VolumeProfile profile = CreateOrLoadVolumeProfile(path);

            Bloom bloom = AddVolumeComponent<Bloom>(profile);
            bloom.threshold.overrideState = true;
            bloom.threshold.value = 1.0f;
            bloom.intensity.overrideState = true;
            bloom.intensity.value = 0.4f;

            Tonemapping tm = AddVolumeComponent<Tonemapping>(profile);
            tm.mode.overrideState = true;
            tm.mode.value = TonemappingMode.Neutral;

            EditorUtility.SetDirty(profile);
            return profile;
        }

        private static T AddVolumeComponent<T>(VolumeProfile profile) where T : VolumeComponent
        {
            if (profile.TryGet(out T existing))
            {
                EditorUtility.SetDirty(existing);
                return existing;
            }

            T component = profile.Add<T>(true);
            component.hideFlags = HideFlags.HideInInspector | HideFlags.HideInHierarchy;
            AssetDatabase.AddObjectToAsset(component, profile);
            EditorUtility.SetDirty(component);
            return component;
        }

        private static VolumeProfile CreateOrLoadVolumeProfile(string path)
        {
            VolumeProfile existing = AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
            if (existing != null)
            {
                return existing;
            }

            VolumeProfile profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, path);
            return profile;
        }

        private static Material CreateVFXColorMaterial(
            string name,
            Texture2D tex,
            Color hdrColor,
            float emission,
            LayeredColorBlendPreset preset)
        {
            string path = $"{MaterialsDir}/{name}.mat";
            Material mat = CreateOrLoadMaterial(path, LayeredShaderNames.VFXColorTemplateShader);
            mat.SetTexture("_BaseMap", tex);
            mat.SetColor("_BaseColor", hdrColor);
            mat.SetFloat("_EmissionStrength", emission);
            LayeredMaterialBlendUtility.ApplyColorBlendPreset(mat, preset);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateDualPassFireballMaterial(string name, Texture2D colorTex, Texture2D normalTex)
        {
            string path = $"{MaterialsDir}/{name}.mat";
            Material mat = CreateOrLoadMaterial(path, LayeredShaderNames.VFXDualPassTemplateShader);
            mat.SetTexture("_BaseMap", colorTex);
            mat.SetColor("_BaseColor", new Color(3.0f, 1.05f, 0.25f, 1f));
            mat.SetFloat("_EmissionStrength", 1.3f);
            mat.SetTexture("_DistortionMap", normalTex);
            mat.SetTexture("_MaskMap", colorTex);
            mat.SetFloat("_DistortionStrength", 0.03f);
            mat.renderQueue = (int)RenderQueue.Transparent;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateDistortionOnlyMaterial(string name, Texture2D normalTex, Texture2D maskTex)
        {
            string path = $"{MaterialsDir}/{name}.mat";
            Material mat = CreateOrLoadMaterial(path, LayeredShaderNames.VFXDistortionTemplateShader);
            mat.SetTexture("_DistortionMap", normalTex);
            mat.SetTexture("_MaskMap", maskTex);
            mat.SetFloat("_DistortionStrength", 0.035f);
            mat.renderQueue = (int)RenderQueue.Transparent;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateUnlitBackdropMaterial(string name, Texture2D tex, Color color)
        {
            string path = $"{MaterialsDir}/{name}.mat";
            Material mat = CreateOrLoadMaterial(path, "Universal Render Pipeline/Unlit");
            mat.SetTexture("_BaseMap", tex);
            mat.SetColor("_BaseColor", color);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateLitSolidMaterial(string name, Color color)
        {
            string path = $"{MaterialsDir}/{name}.mat";
            Material mat = CreateOrLoadMaterial(path, "Universal Render Pipeline/Lit");
            mat.SetColor("_BaseColor", color);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateOrLoadMaterial(string path, string shaderName)
        {
            Shader shader = Shader.Find(shaderName);
            if (shader == null)
            {
                Debug.LogError($"[Nova.LayeredPostProcessingLab] 未找到着色器：{shaderName}");
                shader = Shader.Find("Universal Render Pipeline/Unlit");
            }

            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }
            else if (shader != null && mat.shader != shader)
            {
                mat.shader = shader;
            }

            return mat;
        }

        private static Texture2D CreateOrLoadSoftCircleTexture()
        {
            string path = MaterialsDir + "/Tex_Lab_SoftCircle.png";
            if (!File.Exists(path))
            {
                const int size = 128;
                Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        float u = (x + 0.5f) / size * 2f - 1f;
                        float v = (y + 0.5f) / size * 2f - 1f;
                        float r = Mathf.Sqrt(u * u + v * v);
                        float a = Mathf.SmoothStep(1f, 0f, r);
                        tex.SetPixel(x, y, new Color(a, a, a, a));
                    }
                }

                tex.Apply();
                File.WriteAllBytes(path, tex.EncodeToPNG());
                Object.DestroyImmediate(tex);
                AssetDatabase.ImportAsset(path);
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        private static Texture2D CreateOrLoadWaveNormalTexture()
        {
            string path = MaterialsDir + "/Tex_Lab_WaveNormal.png";
            if (!File.Exists(path))
            {
                const int size = 128;
                Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        float u = (x + 0.5f) / size * 2f - 1f;
                        float v = (y + 0.5f) / size * 2f - 1f;
                        float dist = Mathf.Sqrt(u * u + v * v);
                        float wave = Mathf.Sin(dist * Mathf.PI * 4f);
                        Vector2 dir = dist > 1e-4f ? new Vector2(u, v) / dist : Vector2.zero;
                        Vector3 n = new Vector3(dir.x * wave * 0.7f, dir.y * wave * 0.7f, 1f).normalized;
                        tex.SetPixel(x, y, new Color(n.x * 0.5f + 0.5f, n.y * 0.5f + 0.5f, n.z * 0.5f + 0.5f, 1f));
                    }
                }

                tex.Apply();
                File.WriteAllBytes(path, tex.EncodeToPNG());
                Object.DestroyImmediate(tex);
                AssetDatabase.ImportAsset(path);

                TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
                if (importer != null)
                {
                    importer.textureType = TextureImporterType.NormalMap;
                    importer.SaveAndReimport();
                }
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        private static Texture2D CreateOrLoadCheckerTexture()
        {
            string path = MaterialsDir + "/Tex_Lab_Checker.png";
            if (!File.Exists(path))
            {
                const int size = 256;
                const int cells = 8;
                Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
                int cellSize = size / cells;
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        bool white = (((x / cellSize) + (y / cellSize)) & 1) == 0;
                        tex.SetPixel(x, y, white ? Color.white : new Color(0.12f, 0.14f, 0.18f, 1f));
                    }
                }

                tex.Apply();
                File.WriteAllBytes(path, tex.EncodeToPNG());
                Object.DestroyImmediate(tex);
                AssetDatabase.ImportAsset(path);
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        private static void EnsureDirectory(string assetDir)
        {
            if (!Directory.Exists(assetDir))
            {
                Directory.CreateDirectory(assetDir);
            }
        }
    }
}
