using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Nova.LayeredPostProcessing.Editor
{
    public enum LayeredDiagnosticSeverity
    {
        Info = 0,
        Warning = 1,
        Error = 2
    }

    public sealed class LayeredDiagnosticIssue
    {
        public LayeredDiagnosticSeverity Severity;
        public UnityEngine.Object Target;
        public string Message;
        public string FixLabel;
        public Action FixAction;
    }

    /// <summary>
    /// 编辑器配置防呆审计器：检查 Layer、TransparentLayerMask 冲突（防双画）、
    /// IntermediateTextureMode、Hidden Shader 完整性、硬件格式支持及特效材质混合规范。
    /// </summary>
    public static class LayeredPostProcessingConfigurationCheck
    {
        private static readonly ShaderTagId s_LightModeTag = new ShaderTagId("LightMode");

        [MenuItem("Tools/Nova/LayeredPostProcessing/检查工程配置", false, 200)]
        public static void RunProjectAuditMenu()
        {
            List<LayeredDiagnosticIssue> issues = new List<LayeredDiagnosticIssue>();
            AuditAllProjectRenderers(issues);

            if (issues.Count == 0)
            {
                Debug.Log("[Nova.LayeredPostProcessing] 配置检查通过：未发现配置冲突或缺失项。");
                return;
            }

            foreach (LayeredDiagnosticIssue issue in issues)
            {
                string prefix = "[Nova.LayeredPostProcessing] ";
                if (issue.Severity == LayeredDiagnosticSeverity.Error)
                {
                    Debug.LogError(prefix + issue.Message, issue.Target);
                }
                else if (issue.Severity == LayeredDiagnosticSeverity.Warning)
                {
                    Debug.LogWarning(prefix + issue.Message, issue.Target);
                }
                else
                {
                    Debug.Log(prefix + issue.Message, issue.Target);
                }
            }
        }

        /// <summary>
        /// 审计内置 Shader 与当前图形设备的浮点格式能力。
        /// </summary>
        public static void AuditCoreEnvironment(List<LayeredDiagnosticIssue> issues)
        {
            CheckHiddenShader(LayeredShaderNames.BloomShader, issues);
            CheckHiddenShader(LayeredShaderNames.CompositeShader, issues);
            CheckHiddenShader(LayeredShaderNames.DistortionShader, issues);
            CheckHiddenShader(LayeredShaderNames.SeedDepthShader, issues);

            if (!LayeredRTUtility.TryGetColorCaptureFormat(out GraphicsFormat _))
            {
                issues.Add(new LayeredDiagnosticIssue
                {
                    Severity = LayeredDiagnosticSeverity.Error,
                    Message = "当前图形设备不支持带 Alpha 的浮点渲染/混合/采样格式（RGBA16F/RGBA32F），离屏颜色捕获不可用。"
                });
            }

            if (!LayeredRTUtility.TryGetDistortionFormat(out GraphicsFormat _))
            {
                issues.Add(new LayeredDiagnosticIssue
                {
                    Severity = LayeredDiagnosticSeverity.Warning,
                    Message = "当前图形设备不支持有符号浮点纹理（RG16F/RGBA16F），屏幕空间热扭曲将在运行时停用。"
                });
            }

            if (LayerMask.NameToLayer(LayeredShaderNames.DefaultVFXLayerName) < 0)
            {
                issues.Add(new LayeredDiagnosticIssue
                {
                    Severity = LayeredDiagnosticSeverity.Warning,
                    Message = $"TagManager 尚未定义专用图层 '{LayeredShaderNames.DefaultVFXLayerName}'。",
                    FixLabel = $"创建 {LayeredShaderNames.DefaultVFXLayerName} 图层",
                    FixAction = () => EnsureVFXLayerExists()
                });
            }
        }

        /// <summary>
        /// 审计单个 UniversalRendererData 与其挂载的 LayeredPostProcessingFeature。
        /// </summary>
        public static void AuditRenderer(
            UniversalRendererData rendererData,
            LayeredPostProcessingFeature feature,
            List<LayeredDiagnosticIssue> issues)
        {
            AuditCoreEnvironment(issues);

            if (feature == null)
            {
                return;
            }

            if (!feature.isActive)
            {
                issues.Add(new LayeredDiagnosticIssue
                {
                    Severity = LayeredDiagnosticSeverity.Error,
                    Target = feature,
                    Message = $"Feature '{feature.name}' 当前已禁用；若主 Renderer 已从 Transparent Layer Mask 剔除特效层，特效将完全不可见！",
                    FixLabel = "启用 Feature",
                    FixAction = () =>
                    {
                        Undo.RecordObject(feature, "Enable LayeredPostProcessingFeature");
                        feature.SetActive(true);
                        EditorUtility.SetDirty(feature);
                        AssetDatabase.SaveAssets();
                    }
                });
            }

            if (feature.VfxLayerMask.value == 0)
            {
                issues.Add(new LayeredDiagnosticIssue
                {
                    Severity = LayeredDiagnosticSeverity.Error,
                    Target = feature,
                    Message = $"Feature '{feature.name}' 的 VfxLayerMask 为空（Nothing），不会捕获任何通道 2/3 特效。",
                    FixLabel = $"设为 {LayeredShaderNames.DefaultVFXLayerName}",
                    FixAction = () =>
                    {
                        int layer = EnsureVFXLayerExists();
                        if (layer >= 0)
                        {
                            Undo.RecordObject(feature, "Set LayeredVFX LayerMask");
                            feature.VfxLayerMask = 1 << layer;
                            EditorUtility.SetDirty(feature);
                        }
                    }
                });
            }

            if (feature.CaptureEvent > feature.CompositeEvent)
            {
                issues.Add(new LayeredDiagnosticIssue
                {
                    Severity = LayeredDiagnosticSeverity.Error,
                    Target = feature,
                    Message = $"Feature '{feature.name}' 的 CaptureEvent ({feature.CaptureEvent}) 晚于 CompositeEvent ({feature.CompositeEvent})，捕获必须在合成之前执行。",
                    FixLabel = "恢复默认注入时机 (500 / 600)",
                    FixAction = () =>
                    {
                        Undo.RecordObject(feature, "Reset Layered Injection Events");
                        feature.CaptureEvent = RenderPassEvent.AfterRenderingTransparents;
                        feature.CompositeEvent = RenderPassEvent.AfterRenderingPostProcessing;
                        EditorUtility.SetDirty(feature);
                    }
                });
            }
            else if (feature.CompositeEvent > RenderPassEvent.AfterRenderingPostProcessing)
            {
                issues.Add(new LayeredDiagnosticIssue
                {
                    Severity = LayeredDiagnosticSeverity.Error,
                    Target = feature,
                    Message = $"Feature '{feature.name}' 的 CompositeEvent ({feature.CompositeEvent}) 晚于 AfterRenderingPostProcessing (600)，开启 FXAA / FinalPost 时可能错过最终输出，运行时将回退为 600。",
                    FixLabel = "设为 AfterRenderingPostProcessing (600)",
                    FixAction = () =>
                    {
                        Undo.RecordObject(feature, "Reset Layered CompositeEvent");
                        feature.CompositeEvent = RenderPassEvent.AfterRenderingPostProcessing;
                        EditorUtility.SetDirty(feature);
                    }
                });
            }
            else if (feature.CompositeEvent != RenderPassEvent.AfterRenderingPostProcessing)
            {
                issues.Add(new LayeredDiagnosticIssue
                {
                    Severity = LayeredDiagnosticSeverity.Warning,
                    Target = feature,
                    Message = $"Feature '{feature.name}' 的 CompositeEvent ({feature.CompositeEvent}) 偏离推荐值 AfterRenderingPostProcessing (600)；若早于 550，场景主后处理会再次影响特效。",
                    FixLabel = "恢复为 AfterRenderingPostProcessing (600)",
                    FixAction = () =>
                    {
                        Undo.RecordObject(feature, "Reset Layered CompositeEvent");
                        feature.CompositeEvent = RenderPassEvent.AfterRenderingPostProcessing;
                        EditorUtility.SetDirty(feature);
                    }
                });
            }

            if (rendererData == null)
            {
                return;
            }

            // 防双画检查：主 Renderer 的 Transparent Layer Mask 不应再包含 VfxLayerMask
            int overlap = rendererData.transparentLayerMask.value & feature.VfxLayerMask.value;
            if (overlap != 0)
            {
                issues.Add(new LayeredDiagnosticIssue
                {
                    Severity = LayeredDiagnosticSeverity.Error,
                    Target = rendererData,
                    Message = $"Renderer '{rendererData.name}' 的 Transparent Layer Mask 仍包含 VfxLayerMask，会导致特效在主场景与离屏 RT 双画过曝！",
                    FixLabel = "从 Transparent Mask 剔除冲突层",
                    FixAction = () => RemoveLayerFromTransparentMask(rendererData, feature.VfxLayerMask)
                });
            }

            if (rendererData.intermediateTextureMode != IntermediateTextureMode.Always)
            {
                issues.Add(new LayeredDiagnosticIssue
                {
                    Severity = LayeredDiagnosticSeverity.Info,
                    Target = rendererData,
                    Message = $"Renderer '{rendererData.name}' 的 Intermediate Texture 为 Auto。仅使用独立 Bloom 时无需修改；若在 Volume 中启用 LayeredVFXDistortion 且相机关闭后处理，建议设为 Always。",
                    FixLabel = "设为 Intermediate Texture = Always",
                    FixAction = () => SetIntermediateTextureAlways(rendererData)
                });
            }
        }

        /// <summary>
        /// 扫描图形设置与全部 Quality 档位引用的 URP Pipeline 与 RendererData。
        /// </summary>
        public static void AuditAllProjectRenderers(List<LayeredDiagnosticIssue> issues)
        {
            HashSet<UniversalRendererData> visitedRenderers = new HashSet<UniversalRendererData>();
            CollectRenderersFromAsset(GraphicsSettings.defaultRenderPipeline as UniversalRenderPipelineAsset, visitedRenderers);

            int qualityCount = QualitySettings.names != null ? QualitySettings.names.Length : 0;
            for (int i = 0; i < qualityCount; i++)
            {
                UniversalRenderPipelineAsset asset = QualitySettings.GetRenderPipelineAssetAt(i) as UniversalRenderPipelineAsset;
                CollectRenderersFromAsset(asset, visitedRenderers);
            }

            if (visitedRenderers.Count == 0)
            {
                AuditCoreEnvironment(issues);
                issues.Add(new LayeredDiagnosticIssue
                {
                    Severity = LayeredDiagnosticSeverity.Warning,
                    Message = "未在 GraphicsSettings 或 QualitySettings 中发现 UniversalRenderPipelineAsset。"
                });
                return;
            }

            int mountedCount = 0;
            foreach (UniversalRendererData rendererData in visitedRenderers)
            {
                LayeredPostProcessingFeature feature = FindFeatureInRenderer(rendererData);
                if (feature != null)
                {
                    mountedCount++;
                    AuditRenderer(rendererData, feature, issues);
                }
            }

            if (mountedCount == 0)
            {
                AuditCoreEnvironment(issues);
                issues.Add(new LayeredDiagnosticIssue
                {
                    Severity = LayeredDiagnosticSeverity.Info,
                    Message = "当前工程各画质 Renderer 尚未挂载 LayeredPostProcessingFeature。"
                });
            }
            else if (mountedCount < visitedRenderers.Count)
            {
                issues.Add(new LayeredDiagnosticIssue
                {
                    Severity = LayeredDiagnosticSeverity.Warning,
                    Message = $"仅 {mountedCount}/{visitedRenderers.Count} 个画质档位 Renderer 挂载了 LayeredPostProcessingFeature，切换画质时可能导致离屏特效漏画或双画。"
                });
            }
        }

        /// <summary>
        /// 审计单个特效材质是否符合通道 2/3 的队列、LightMode 与覆盖率混合规范。
        /// </summary>
        public static void AuditMaterial(
            Material material,
            List<LayeredDiagnosticIssue> issues,
            LayeredCompositeBlendMode compositeBlendMode = LayeredCompositeBlendMode.Coverage)
        {
            if (material == null || material.shader == null)
            {
                return;
            }

            Shader shader = material.shader;
            bool hasColorPass = false;
            bool hasDistortionPass = false;

            for (int i = 0; i < shader.passCount; i++)
            {
                ShaderTagId lightMode = shader.FindPassTagValue(i, s_LightModeTag);
                if (lightMode == LayeredShaderNames.VFXColorTagId || IsStandardColorLightMode(lightMode))
                {
                    hasColorPass = true;
                }
                else if (lightMode == LayeredShaderNames.VFXDistortionTagId)
                {
                    hasDistortionPass = true;
                }
            }

            if (!hasColorPass && !hasDistortionPass)
            {
                issues.Add(new LayeredDiagnosticIssue
                {
                    Severity = LayeredDiagnosticSeverity.Warning,
                    Target = material,
                    Message = $"材质 '{material.name}'（Shader: {shader.name}）不包含可捕获的透明 Pass（VFXColor / UniversalForward / UniversalForwardOnly / SRPDefaultUnlit / VFXDistortion）。"
                });
                return;
            }

            // 与两个捕获通道的过滤范围保持一致，避免漏报不透明队列或误报高排序透明材质。
            RenderQueueRange range = RenderQueueRange.transparent;
            if (material.renderQueue < range.lowerBound || material.renderQueue > range.upperBound)
            {
                issues.Add(new LayeredDiagnosticIssue
                {
                    Severity = LayeredDiagnosticSeverity.Error,
                    Target = material,
                    Message = $"材质 '{material.name}' 当前 RenderQueue = {material.renderQueue}，不在透明队列区间 [{range.lowerBound}, {range.upperBound}]，通道 2/3 捕获 Pass 将跳过它。"
                });
            }

            if (hasColorPass
                && compositeBlendMode == LayeredCompositeBlendMode.Coverage
                && material.HasProperty("_DstBlend")
                && TryResolveAlphaBlendProperties(material, out string srcAlphaProp, out string dstAlphaProp))
            {
                BlendMode dstColor = (BlendMode)Mathf.RoundToInt(material.GetFloat("_DstBlend"));
                BlendMode srcAlpha = (BlendMode)Mathf.RoundToInt(material.GetFloat(srcAlphaProp));
                BlendMode dstAlpha = (BlendMode)Mathf.RoundToInt(material.GetFloat(dstAlphaProp));

                // 纯加法发光严禁提高目标覆盖率 Alpha，否则合成时会压黑背景
                if (dstColor == BlendMode.One && (srcAlpha != BlendMode.Zero || dstAlpha != BlendMode.One))
                {
                    issues.Add(new LayeredDiagnosticIssue
                    {
                        Severity = LayeredDiagnosticSeverity.Error,
                        Target = material,
                        Message = $"材质 '{material.name}' 为加法混合（DstColor = One），但 Alpha 混合（{srcAlphaProp}/{dstAlphaProp}）为 ({srcAlpha}, {dstAlpha})，未设为 (Zero, One)，在 Coverage 模式下会导致背景被压黑产生黑边！",
                        FixLabel = "修复加法 Alpha 混合为 Zero One",
                        FixAction = () =>
                        {
                            Undo.RecordObject(material, "Fix Additive Alpha Blend");
                            material.SetFloat(srcAlphaProp, (float)BlendMode.Zero);
                            material.SetFloat(dstAlphaProp, (float)BlendMode.One);
                            EditorUtility.SetDirty(material);
                        }
                    });
                }
            }
        }

        /// <summary>
        /// 确保 TagManager 中存在 LayeredVFX 图层；若不存在则自动写入第一个空闲用户图层位（8..31）。
        /// </summary>
        public static int EnsureVFXLayerExists(string layerName = LayeredShaderNames.DefaultVFXLayerName)
        {
            int existing = LayerMask.NameToLayer(layerName);
            if (existing >= 0)
            {
                return existing;
            }

            UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset");
            if (assets == null || assets.Length == 0)
            {
                return -1;
            }

            SerializedObject tagManager = new SerializedObject(assets[0]);
            SerializedProperty layersProp = tagManager.FindProperty("layers");
            if (layersProp == null || !layersProp.isArray)
            {
                return -1;
            }

            for (int i = 8; i < layersProp.arraySize; i++)
            {
                SerializedProperty element = layersProp.GetArrayElementAtIndex(i);
                if (string.IsNullOrEmpty(element.stringValue))
                {
                    element.stringValue = layerName;
                    tagManager.ApplyModifiedProperties();
                    AssetDatabase.SaveAssets();
                    return i;
                }
            }

            Debug.LogError($"[Nova.LayeredPostProcessing] TagManager 无空闲用户图层位，无法自动创建 '{layerName}'。");
            return -1;
        }

        public static void RemoveLayerFromTransparentMask(UniversalRendererData rendererData, LayerMask vfxMask)
        {
            if (rendererData == null || vfxMask.value == 0)
            {
                return;
            }

            Undo.RecordObject(rendererData, "Exclude LayeredVFX from Transparent Layer Mask");
            rendererData.transparentLayerMask = rendererData.transparentLayerMask.value & ~vfxMask.value;
            EditorUtility.SetDirty(rendererData);
            AssetDatabase.SaveAssets();
        }

        public static void SetIntermediateTextureAlways(UniversalRendererData rendererData)
        {
            if (rendererData == null)
            {
                return;
            }

            Undo.RecordObject(rendererData, "Set IntermediateTextureMode Always");
            rendererData.intermediateTextureMode = IntermediateTextureMode.Always;
            EditorUtility.SetDirty(rendererData);
            AssetDatabase.SaveAssets();
        }

        /// <summary>
        /// 反查持有指定 Feature 的 UniversalRendererData 资产。
        /// </summary>
        public static UniversalRendererData FindOwnerRenderer(LayeredPostProcessingFeature feature)
        {
            if (feature == null)
            {
                return null;
            }

            string assetPath = AssetDatabase.GetAssetPath(feature);
            if (string.IsNullOrEmpty(assetPath))
            {
                return null;
            }

            return AssetDatabase.LoadMainAssetAtPath(assetPath) as UniversalRendererData;
        }

        public static LayeredPostProcessingFeature FindFeatureInRenderer(UniversalRendererData rendererData)
        {
            if (rendererData == null || rendererData.rendererFeatures == null)
            {
                return null;
            }

            for (int i = 0; i < rendererData.rendererFeatures.Count; i++)
            {
                if (rendererData.rendererFeatures[i] is LayeredPostProcessingFeature feature)
                {
                    return feature;
                }
            }

            return null;
        }

        private static bool TryResolveAlphaBlendProperties(Material material, out string srcProp, out string dstProp)
        {
            if (material.HasProperty("_SrcAlphaBlend") && material.HasProperty("_DstAlphaBlend"))
            {
                srcProp = "_SrcAlphaBlend";
                dstProp = "_DstAlphaBlend";
                return true;
            }

            if (material.HasProperty("_SrcBlendAlpha") && material.HasProperty("_DstBlendAlpha"))
            {
                srcProp = "_SrcBlendAlpha";
                dstProp = "_DstBlendAlpha";
                return true;
            }

            srcProp = null;
            dstProp = null;
            return false;
        }

        private static bool IsStandardColorLightMode(ShaderTagId lightMode)
        {
            return lightMode == ShaderTagId.none
                || lightMode == LayeredShaderNames.UniversalForwardTagId
                || lightMode == LayeredShaderNames.UniversalForwardOnlyTagId
                || lightMode == LayeredShaderNames.SRPDefaultUnlitTagId;
        }

        private static void CheckHiddenShader(string shaderName, List<LayeredDiagnosticIssue> issues)
        {
            if (Shader.Find(shaderName) == null)
            {
                issues.Add(new LayeredDiagnosticIssue
                {
                    Severity = LayeredDiagnosticSeverity.Error,
                    Message = $"无法找到内置着色器：{shaderName}（请确认位于 Resources/Shaders/ 目录下且编译无报错）。"
                });
            }
        }

        private static void CollectRenderersFromAsset(
            UniversalRenderPipelineAsset asset,
            HashSet<UniversalRendererData> results)
        {
            if (asset == null)
            {
                return;
            }

            SerializedObject so = new SerializedObject(asset);
            SerializedProperty listProp = so.FindProperty("m_RendererDataList");
            if (listProp == null || !listProp.isArray)
            {
                return;
            }

            for (int i = 0; i < listProp.arraySize; i++)
            {
                UniversalRendererData data = listProp.GetArrayElementAtIndex(i).objectReferenceValue as UniversalRendererData;
                if (data != null)
                {
                    results.Add(data);
                }
            }
        }
    }
}
