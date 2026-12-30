using UnityEditor;
using UnityEditor.Rendering;

namespace Nova.LayeredPostProcessing.Editor
{
    /// <summary>
    /// LayeredVFXBloom 自定义 Volume 检视器，对齐 URP 原生 Bloom 面板结构。
    /// </summary>
    [CustomEditor(typeof(LayeredVFXBloom))]
    internal sealed class LayeredVFXBloomEditor : VolumeComponentEditor
    {
        private SerializedDataParameter intensity;
        private SerializedDataParameter threshold;
        private SerializedDataParameter scatter;
        private SerializedDataParameter tint;
        private SerializedDataParameter clampMax;
        private SerializedDataParameter highQualityFiltering;
        private SerializedDataParameter downscale;
        private SerializedDataParameter maxIterations;

        public override void OnEnable()
        {
            PropertyFetcher<LayeredVFXBloom> o = new PropertyFetcher<LayeredVFXBloom>(serializedObject);
            intensity = Unpack(o.Find(x => x.Intensity));
            threshold = Unpack(o.Find(x => x.Threshold));
            scatter = Unpack(o.Find(x => x.Scatter));
            tint = Unpack(o.Find(x => x.Tint));
            clampMax = Unpack(o.Find(x => x.ClampMax));
            highQualityFiltering = Unpack(o.Find(x => x.HighQualityFiltering));
            downscale = Unpack(o.Find(x => x.Downscale));
            maxIterations = Unpack(o.Find(x => x.MaxIterations));
        }

        public override void OnInspectorGUI()
        {
            PropertyField(threshold);
            PropertyField(intensity);
            PropertyField(scatter);
            PropertyField(tint);
            PropertyField(clampMax);
            PropertyField(highQualityFiltering);
            PropertyField(downscale);
            PropertyField(maxIterations);
        }
    }
}
