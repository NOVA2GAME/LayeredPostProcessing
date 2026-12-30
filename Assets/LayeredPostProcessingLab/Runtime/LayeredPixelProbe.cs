using System.Collections.Generic;
using System.Reflection;
using Nova.LayeredPostProcessing;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Nova.LayeredPostProcessingLab
{
    public struct LayeredPixelDiffMetrics
    {
        public float MeanAbsErrorRgb;
        public float MaxAbsErrorRgb;
        public float MeanAbsErrorAlpha;
        public int SampleCount;
    }

    /// <summary>
    /// Lab 验证像素回读与特征定位工具，仅位于 LayeredPostProcessingLab 中，不随纯净包分发。
    /// </summary>
    public static class LayeredPixelProbe
    {
        static readonly FieldInfo rendererFeaturesField = typeof(ScriptableRenderer).GetField(
            "m_RendererFeatures",
            BindingFlags.Instance | BindingFlags.NonPublic);

        /// <summary>
        /// 查找指定相机当前激活的 ScriptableRenderer 上的 LayeredPostProcessingFeature 实例。
        /// </summary>
        public static LayeredPostProcessingFeature FindActiveFeature(Camera camera)
        {
            if (camera == null)
            {
                return null;
            }

            UniversalAdditionalCameraData additionalData = camera.GetUniversalAdditionalCameraData();
            ScriptableRenderer renderer = additionalData != null ? additionalData.scriptableRenderer : null;
            if (renderer == null || rendererFeaturesField == null)
            {
                return null;
            }

            List<ScriptableRendererFeature> features = rendererFeaturesField.GetValue(renderer) as List<ScriptableRendererFeature>;
            if (features == null)
            {
                return null;
            }

            for (int i = 0; i < features.Count; i++)
            {
                if (features[i] is LayeredPostProcessingFeature feature && feature.isActive)
                {
                    return feature;
                }
            }

            return null;
        }

        /// <summary>
        /// 同步回读 RenderTexture 线性浮点像素数据，供自动化对比与定量验收使用。
        /// </summary>
        public static Color[] ReadRenderTexturePixels(RenderTexture source)
        {
            if (source == null)
            {
                return null;
            }

            RenderTexture prev = RenderTexture.active;
            Texture2D tex = new Texture2D(source.width, source.height, TextureFormat.RGBAFloat, false, true);
            try
            {
                RenderTexture.active = source;
                tex.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0, false);
                tex.Apply(false, false);
                return tex.GetPixels();
            }
            finally
            {
                RenderTexture.active = prev;
                Object.Destroy(tex);
            }
        }

        /// <summary>
        /// 计算两帧回读数据在指定 ROI 区域的 RGB 平均绝对误差与最大绝对误差。
        /// </summary>
        public static LayeredPixelDiffMetrics ComparePixels(Color[] a, Color[] b, int width, int height, RectInt roi)
        {
            LayeredPixelDiffMetrics metrics = default;
            if (a == null || b == null || a.Length != b.Length || width <= 0 || height <= 0 ||
                a.LongLength != (long)width * height)
            {
                throw new System.ArgumentException("像素数组长度必须与宽高乘积一致。");
            }

            int xMin = Mathf.Clamp(roi.xMin, 0, width);
            int xMax = Mathf.Clamp(roi.xMax, 0, width);
            int yMin = Mathf.Clamp(roi.yMin, 0, height);
            int yMax = Mathf.Clamp(roi.yMax, 0, height);
            if (xMax <= xMin || yMax <= yMin)
            {
                throw new System.ArgumentOutOfRangeException(nameof(roi), "取样区域没有覆盖任何像素。");
            }

            double sumRgb = 0.0;
            double sumAlpha = 0.0;
            float maxRgb = 0f;
            int count = 0;

            for (int y = yMin; y < yMax; y++)
            {
                int rowOffset = y * width;
                for (int x = xMin; x < xMax; x++)
                {
                    Color ca = a[rowOffset + x];
                    Color cb = b[rowOffset + x];

                    float dr = Mathf.Abs(ca.r - cb.r);
                    float dg = Mathf.Abs(ca.g - cb.g);
                    float db = Mathf.Abs(ca.b - cb.b);
                    float da = Mathf.Abs(ca.a - cb.a);

                    float channelAvg = (dr + dg + db) / 3f;
                    float channelMax = Mathf.Max(dr, Mathf.Max(dg, db));

                    sumRgb += channelAvg;
                    sumAlpha += da;
                    if (channelMax > maxRgb)
                    {
                        maxRgb = channelMax;
                    }

                    count++;
                }
            }

            metrics.SampleCount = count;
            if (count > 0)
            {
                metrics.MeanAbsErrorRgb = (float)(sumRgb / count);
                metrics.MeanAbsErrorAlpha = (float)(sumAlpha / count);
                metrics.MaxAbsErrorRgb = maxRgb;
            }

            return metrics;
        }
    }
}
