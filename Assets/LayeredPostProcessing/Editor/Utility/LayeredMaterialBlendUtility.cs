using UnityEngine;
using UnityEngine.Rendering;

namespace Nova.LayeredPostProcessing.Editor
{
    /// <summary>
    /// 为使用 VFXColorTemplate 的材质快速配置符合覆盖率语义的标准混合状态。
    /// </summary>
    public static class LayeredMaterialBlendUtility
    {
        public static void ApplyColorBlendPreset(Material material, LayeredColorBlendPreset preset)
        {
            if (material == null)
            {
                return;
            }

            switch (preset)
            {
                case LayeredColorBlendPreset.AlphaBlend:
                    SetBlend(material, BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha, BlendMode.One, BlendMode.OneMinusSrcAlpha);
                    material.SetFloat("_PremultiplyInput", 0f);
                    material.SetFloat("_AdditiveMode", 0f);
                    material.SetFloat("_AlphaClip", 0f);
                    break;

                case LayeredColorBlendPreset.PremultipliedAlpha:
                    SetBlend(material, BlendMode.One, BlendMode.OneMinusSrcAlpha, BlendMode.One, BlendMode.OneMinusSrcAlpha);
                    material.SetFloat("_PremultiplyInput", 1f);
                    material.SetFloat("_AdditiveMode", 0f);
                    material.SetFloat("_AlphaClip", 0f);
                    break;

                case LayeredColorBlendPreset.AdditiveAlpha:
                    SetBlend(material, BlendMode.SrcAlpha, BlendMode.One, BlendMode.Zero, BlendMode.One);
                    material.SetFloat("_PremultiplyInput", 0f);
                    material.SetFloat("_AdditiveMode", 1f);
                    material.SetFloat("_AlphaClip", 0f);
                    break;

                case LayeredColorBlendPreset.Additive:
                    SetBlend(material, BlendMode.One, BlendMode.One, BlendMode.Zero, BlendMode.One);
                    material.SetFloat("_PremultiplyInput", 0f);
                    material.SetFloat("_AdditiveMode", 1f);
                    material.SetFloat("_AlphaClip", 0f);
                    break;

                case LayeredColorBlendPreset.OpaqueCutout:
                    SetBlend(material, BlendMode.One, BlendMode.Zero, BlendMode.One, BlendMode.Zero);
                    material.SetFloat("_PremultiplyInput", 0f);
                    material.SetFloat("_AdditiveMode", 0f);
                    material.SetFloat("_AlphaClip", 1f);
                    break;
            }

            material.renderQueue = (int)RenderQueue.Transparent;
        }

        private static void SetBlend(Material mat, BlendMode srcColor, BlendMode dstColor, BlendMode srcAlpha, BlendMode dstAlpha)
        {
            mat.SetFloat("_SrcBlend", (float)srcColor);
            mat.SetFloat("_DstBlend", (float)dstColor);
            mat.SetFloat("_SrcAlphaBlend", (float)srcAlpha);
            mat.SetFloat("_DstAlphaBlend", (float)dstAlpha);
        }
    }
}
