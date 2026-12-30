using UnityEditor;
using UnityEditor.Rendering;

namespace Nova.LayeredPostProcessing.Editor
{
    /// <summary>
    /// LayeredVFXColorAdjustments 自定义 Volume 检视器，对齐 URP 原生 ColorAdjustments 面板排布。
    /// </summary>
    [CustomEditor(typeof(LayeredVFXColorAdjustments))]
    internal sealed class LayeredVFXColorAdjustmentsEditor : VolumeComponentEditor
    {
        private SerializedDataParameter postExposure;
        private SerializedDataParameter contrast;
        private SerializedDataParameter colorFilter;
        private SerializedDataParameter saturation;

        public override void OnEnable()
        {
            PropertyFetcher<LayeredVFXColorAdjustments> o = new PropertyFetcher<LayeredVFXColorAdjustments>(serializedObject);
            postExposure = Unpack(o.Find(x => x.PostExposure));
            contrast = Unpack(o.Find(x => x.Contrast));
            colorFilter = Unpack(o.Find(x => x.ColorFilter));
            saturation = Unpack(o.Find(x => x.Saturation));
        }

        public override void OnInspectorGUI()
        {
            PropertyField(postExposure);
            PropertyField(contrast);
            PropertyField(colorFilter);
            PropertyField(saturation);
        }
    }
}
