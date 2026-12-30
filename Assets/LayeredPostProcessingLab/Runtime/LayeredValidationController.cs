using System;
using Nova.LayeredPostProcessing;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Nova.LayeredPostProcessingLab
{
    public sealed class LayeredValidationController : MonoBehaviour
    {
        [Header("场景引用")]
        public Camera TargetCamera;
        public Volume SceneVolume;
        public VolumeProfile ScenarioAProfile;
        public VolumeProfile ScenarioBProfile;
        public VolumeProfile ScenarioCProfile;

        [Header("对照背景与观测物")]
        public GameObject RealBackdropRoot;
        public GameObject BlackBackdropRoot;
        public LayeredValidationStage Stage = new();

        [Header("监控面板")]
        public bool ShowHud = true;

        LayeredPostProcessingFeature feature;
        bool expanded = true;
        Vector2 scroll;
        string error;
        GUIStyle heading;
        GUIStyle hint;
        GUIStyle badge;
        GUIStyle button;
        int scenarioIndex;

        public LayeredValidationCase CurrentCase { get; private set; }
        public int CaseIndex { get; private set; }
        public LayeredCameraFrameStats FrameStats { get; private set; }

        float PanelWidth => Mathf.Min(342f, Screen.width - 16f);
        bool Portrait => Screen.width < 600 || Screen.width < Screen.height;
        float PanelHeight => Mathf.Min(712f, Portrait ? Screen.height * 0.48f : Screen.height - 16f);

        // 生命周期
        void OnEnable()
        {
            RenderPipelineManager.beginCameraRendering += BeginCamera;
            RenderPipelineManager.endCameraRendering += EndCamera;
        }

        void Start()
        {
            if (TargetCamera == null)
            {
                TargetCamera = Camera.main;
            }

            if (CurrentCase == null)
            {
                ApplyCase(LayeredLabGroup.Scene, 0);
            }
        }

        void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= BeginCamera;
            RenderPipelineManager.endCameraRendering -= EndCamera;
            if (feature != null)
            {
                feature.OnCameraOverride -= ConfigureCamera;
                feature = null;
            }
        }

        void OnDestroy()
        {
            Stage?.Release();
        }

        // 对照组切换
        public void ApplyCase(LayeredLabGroup group, int index)
        {
            var rows = LayeredValidationMatrix.Rows;
            if ((uint)group >= rows.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(group));
            }

            if ((uint)index >= rows[(int)group].Cases.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            if (!TargetCamera || !SceneVolume || !ScenarioAProfile || !ScenarioBProfile || !ScenarioCProfile ||
                !RealBackdropRoot || !BlackBackdropRoot || Stage == null || !Stage.IsBound)
            {
                error = "场景引用不完整。请重新打开 LayeredVFXValidation 场景。";
                return;
            }

            error = null;
            CurrentCase = rows[(int)group].Cases[index];
            CaseIndex = index;
            FrameStats = default;
            ApplyScenario(CurrentCase.Scenario);
            ApplyBackdropMode(group == LayeredLabGroup.Scene || group == LayeredLabGroup.Bloom ||
                group == LayeredLabGroup.Tone || group == LayeredLabGroup.ColorAdjust || group == LayeredLabGroup.Occlusion);
            Stage.Prepare(transform);
            Stage.Present(CurrentCase);

            var data = TargetCamera.GetUniversalAdditionalCameraData();
            data.renderPostProcessing = CurrentCase.PostProcessing;
            data.antialiasing = CurrentCase.Fxaa ? AntialiasingMode.FastApproximateAntialiasing : AntialiasingMode.None;
            TargetCamera.orthographic = true;
            TargetCamera.allowMSAA = false;
            TargetCamera.backgroundColor = Color.black;
            FrameSubject();
        }

        public void ApplyScenario(int index)
        {
            scenarioIndex = Mathf.Clamp(index, 0, 2);
            if (SceneVolume != null)
            {
                SceneVolume.sharedProfile = scenarioIndex switch
                {
                    0 => ScenarioAProfile,
                    1 => ScenarioBProfile,
                    _ => ScenarioCProfile
                };
            }
        }

        public void ApplyBackdropMode(bool blackBackdrop)
        {
            if (RealBackdropRoot != null)
            {
                RealBackdropRoot.SetActive(!blackBackdrop);
            }

            if (BlackBackdropRoot != null)
            {
                BlackBackdropRoot.SetActive(blackBackdrop);
            }
        }

        // 保持画面中心落在面板以外，竖屏把面板移到下方。测试用离屏相机使用完整视口。
        void FrameSubject()
        {
            bool panel = ShowHud && expanded && TargetCamera.targetTexture == null;
            float left = panel && !Portrait ? (PanelWidth + 16f) / Screen.width : 0f;
            float bottom = panel && Portrait ? (PanelHeight + 16f) / Screen.height : 0f;
            float aspect = TargetCamera.aspect;
            float halfWidth = CurrentCase.Group == LayeredLabGroup.Scene ? 3.6f : 2.85f;
            float size = Mathf.Max(2.55f / (1f - bottom), halfWidth / (aspect * (1f - left)));
            TargetCamera.orthographicSize = size;
            TargetCamera.transform.SetPositionAndRotation(new Vector3(-left * size * aspect, -bottom * size, -8f), Quaternion.identity);
        }

        void LateUpdate()
        {
            if (CurrentCase != null && TargetCamera)
            {
                FrameSubject();
            }
        }

        void BeginCamera(ScriptableRenderContext context, Camera camera)
        {
            if (camera != TargetCamera || CurrentCase == null)
            {
                return;
            }

            var active = LayeredPixelProbe.FindActiveFeature(camera);
            if (active == feature)
            {
                return;
            }

            if (feature != null)
            {
                feature.OnCameraOverride -= ConfigureCamera;
            }

            feature = active;
            if (feature != null)
            {
                feature.OnCameraOverride += ConfigureCamera;
            }
        }

        void ConfigureCamera(Camera camera, ref LayeredFrameSettings settings, ref bool color, ref bool distortion)
        {
            if (camera == TargetCamera && CurrentCase != null)
            {
                settings = CurrentCase.Configure(settings);
                color = CurrentCase.Color;
                distortion = CurrentCase.Distortion;
            }
        }

        void EndCamera(ScriptableRenderContext context, Camera camera)
        {
            if (camera == TargetCamera && feature && feature.LastFrameStats.CameraInstanceId == camera.GetInstanceID())
            {
                FrameStats = feature.LastFrameStats;
            }
        }

        // 面板
        void OnGUI()
        {
            if (!ShowHud)
            {
                return;
            }

            if (CurrentCase == null || error != null)
            {
                GUI.Box(new Rect(8f, 8f, Screen.width - 16f, 36f), error ?? "正在加载对照场景");
                return;
            }

            heading ??= new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold };
            hint ??= new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true };
            badge ??= new GUIStyle(GUI.skin.box) { fontSize = 13, alignment = TextAnchor.MiddleCenter, wordWrap = true };
            button ??= new GUIStyle(GUI.skin.button) { fontSize = 13 };

            var row = LayeredValidationMatrix.Rows[(int)CurrentCase.Group];
            float width = PanelWidth;
            float height = expanded ? PanelHeight : 42f;
            float y = Portrait ? Screen.height - height - 8f : 8f;
            GUI.BeginGroup(new Rect(8f, y, width, height));
            Color previous = GUI.color;
            GUI.color = new Color(0.055f, 0.08f, 0.13f, 0.97f);
            GUI.DrawTexture(new Rect(0f, 0f, width, height), Texture2D.whiteTexture);
            GUI.color = previous;
            GUI.Label(new Rect(12f, 9f, width - 128f, 25f), $"{row.Title} · {CurrentCase.Label}", heading);
            if (GUI.Button(new Rect(width - 123f, 7f, 63f, 27f), "下一项", button))
            {
                ApplyCase(CurrentCase.Group, (CaseIndex + 1) % row.Cases.Length);
            }

            if (GUI.Button(new Rect(width - 56f, 7f, 48f, 27f), expanded ? "收起" : "展开", button))
            {
                expanded = !expanded;
            }

            if (expanded)
            {
                string diagnostic = !feature ? "当前 Renderer 缺少启用的分层 Feature。" : FrameStats.DiagnosticMessage;
                bool showHint = height >= 164f || !string.IsNullOrEmpty(diagnostic);
                bool showStats = height >= 260f;
                if (showHint)
                {
                    GUI.color = string.IsNullOrEmpty(diagnostic) ? new Color(0.65f, 0.89f, 1f) : new Color(1f, 0.68f, 0.35f);
                    GUI.Label(new Rect(12f, 40f, width - 24f, 51f), string.IsNullOrEmpty(diagnostic) ? row.Hint : diagnostic, hint);
                    GUI.color = previous;
                }

                float listTop = showHint ? 92f : 42f;
                DrawRows(new Rect(10f, listTop, width - 16f, height - listTop - (showStats ? 52f : 4f)));
                if (showStats)
                {
                    string path = FrameStats.CameraInstanceId == 0 ? "等待相机渲染" : FrameStats.PathKind.ToString();
                    GUI.Label(new Rect(12f, height - 48f, width - 24f, 22f), path);
                    GUI.Label(new Rect(12f, height - 27f, width - 24f, 22f),
                        $"场景 {(char)('A' + scenarioIndex)}    Bloom {FrameStats.BloomMipCount} 级    合成/扭曲绘制 {FrameStats.FullScreenDrawCount} 次");
                }
            }

            GUI.EndGroup();

            if (CurrentCase.Group == LayeredLabGroup.Scene)
            {
                Vector3 center = TargetCamera.WorldToScreenPoint(Vector3.zero);
                float offset = TargetCamera.WorldToScreenPoint(Vector3.right * 1.62f).x - center.x;
                float top = Screen.height - center.y + offset * 0.94f;
                float half = Mathf.Min(offset - 2f, 88f);
                GUI.Box(new Rect(center.x - offset - half, top, half * 2f, 32f), "左 · 场景后处理", badge);
                GUI.Box(new Rect(center.x + offset - half, top, half * 2f, 32f), "右 · 独立后处理", badge);
            }
        }

        void DrawRows(Rect area)
        {
            var rows = LayeredValidationMatrix.Rows;
            float inner = area.width - 24f;
            const float rowHeight = 62f;
            scroll = GUI.BeginScrollView(area, scroll, new Rect(0f, 0f, inner, rowHeight * rows.Length));
            Color previous = GUI.backgroundColor;
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                float y = i * rowHeight;
                GUI.Label(new Rect(0f, y, inner, 22f), $"{i + 1:00}  {row.Title}", heading);
                float step = inner / row.Cases.Length;
                for (int j = 0; j < row.Cases.Length; j++)
                {
                    var item = row.Cases[j];
                    GUI.backgroundColor = CurrentCase == item ? new Color(0.25f, 0.88f, 1f) : previous;
                    if (GUI.Button(new Rect(j * step, y + 23f, step - 3f, 30f), item.Label, button))
                    {
                        ApplyCase(item.Group, j);
                    }

                    if (CurrentCase == item)
                    {
                        Color original = GUI.color;
                        GUI.color = new Color(0.22f, 0.87f, 1f);
                        GUI.DrawTexture(new Rect(j * step + 3f, y + 52f, step - 9f, 2f), Texture2D.whiteTexture);
                        GUI.color = original;
                    }
                }
            }

            GUI.backgroundColor = previous;
            GUI.EndScrollView();
        }
    }
}
