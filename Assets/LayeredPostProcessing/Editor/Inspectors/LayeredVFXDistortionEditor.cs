using UnityEditor;
using UnityEditor.Rendering;

namespace Nova.LayeredPostProcessing.Editor
{
    /// <summary>
    /// LayeredVFXDistortion 自定义 Volume 检视器：仅展示 4 项精简参数，并在激活时提示 Shader 接入约定。
    /// </summary>
    [CustomEditor(typeof(LayeredVFXDistortion))]
    internal sealed class LayeredVFXDistortionEditor : VolumeComponentEditor
    {
        private SerializedDataParameter scale;
        private SerializedDataParameter targetMode;
        private SerializedDataParameter maxDistortionUV;
        private SerializedDataParameter depthReject;

        public override void OnEnable()
        {
            PropertyFetcher<LayeredVFXDistortion> o = new PropertyFetcher<LayeredVFXDistortion>(serializedObject);
            scale = Unpack(o.Find(x => x.Scale));
            targetMode = Unpack(o.Find(x => x.Target));
            maxDistortionUV = Unpack(o.Find(x => x.MaxDistortionUV));
            depthReject = Unpack(o.Find(x => x.DepthReject));
        }

        public override void OnInspectorGUI()
        {
            PropertyField(scale);
            PropertyField(targetMode);
            PropertyField(maxDistortionUV);
            PropertyField(depthReject);

            if (scale.overrideState.boolValue && scale.value.floatValue > 1e-5f)
            {
                EditorGUILayout.HelpBox(
                    "热扭曲材质须位于 LayeredVFX 图层并声明 Tags { \"LightMode\" = \"VFXDistortion\" }、Blend One One，片元输出有符号 UV 偏移 (du, dv)；深度遮挡已由私有 SeedDepth 自动处理。",
                    MessageType.Info);
            }
        }
    }
}
