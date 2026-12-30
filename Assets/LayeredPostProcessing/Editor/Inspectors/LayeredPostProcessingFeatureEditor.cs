using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Nova.LayeredPostProcessing.Editor
{
    /// <summary>
    /// LayeredPostProcessingFeature 自定义检视器：仅展示必要配置与可一键修复的配置异常提示。
    /// </summary>
    [CustomEditor(typeof(LayeredPostProcessingFeature))]
    public sealed class LayeredPostProcessingFeatureEditor : UnityEditor.Editor
    {
        private readonly List<LayeredDiagnosticIssue> issues = new List<LayeredDiagnosticIssue>();

        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();

            LayeredPostProcessingFeature feature = target as LayeredPostProcessingFeature;
            if (feature == null)
            {
                return;
            }

            EditorGUILayout.Space(8f);
            DrawDiagnosticsSection(feature);
        }

        private void DrawDiagnosticsSection(LayeredPostProcessingFeature feature)
        {
            issues.Clear();
            UniversalRendererData ownerRenderer = LayeredPostProcessingConfigurationCheck.FindOwnerRenderer(feature);
            LayeredPostProcessingConfigurationCheck.AuditRenderer(ownerRenderer, feature, issues);

            if (issues.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    "配置正常。特效后处理参数请在场景或全局 Volume 中添加：Nova → Layered VFX → Bloom / Color Adjustments / Tone Mapping / Distortion。",
                    MessageType.Info);
                return;
            }

            for (int i = 0; i < issues.Count; i++)
            {
                LayeredDiagnosticIssue issue = issues[i];
                MessageType messageType = issue.Severity == LayeredDiagnosticSeverity.Error
                    ? MessageType.Error
                    : issue.Severity == LayeredDiagnosticSeverity.Warning
                        ? MessageType.Warning
                        : MessageType.Info;

                EditorGUILayout.HelpBox(issue.Message, messageType);
                if (issue.FixAction != null && !string.IsNullOrEmpty(issue.FixLabel))
                {
                    if (GUILayout.Button(issue.FixLabel))
                    {
                        issue.FixAction.Invoke();
                        Repaint();
                    }
                }
            }
        }
    }
}
