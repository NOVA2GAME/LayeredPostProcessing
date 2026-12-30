using UnityEditor;
using UnityEditor.Rendering;

namespace Nova.LayeredPostProcessing.Editor
{
    /// <summary>
    /// LayeredVFXToneMapping 自定义 Volume 检视器：仅在选中 SoftClip 模式时展示 SoftClipKnee 参数。
    /// </summary>
    [CustomEditor(typeof(LayeredVFXToneMapping))]
    internal sealed class LayeredVFXToneMappingEditor : VolumeComponentEditor
    {
        private SerializedDataParameter mode;
        private SerializedDataParameter softClipKnee;

        public override void OnEnable()
        {
            PropertyFetcher<LayeredVFXToneMapping> o = new PropertyFetcher<LayeredVFXToneMapping>(serializedObject);
            mode = Unpack(o.Find(x => x.Mode));
            softClipKnee = Unpack(o.Find(x => x.SoftClipKnee));
        }

        public override void OnInspectorGUI()
        {
            PropertyField(mode);

            if (mode.value.intValue == (int)LayeredVFXToneMappingMode.SoftClip)
            {
                PropertyField(softClipKnee);
            }
        }
    }
}
