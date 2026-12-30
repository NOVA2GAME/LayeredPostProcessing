using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Nova.LayeredPostProcessing
{
    /// <summary>
    /// 轻量零绘制深度需求前置 Pass（Event 450：BeforeRenderingTransparents）。
    /// 避免仅在 Event 500 声明 Depth 输入时触发 URP 将 CopyDepth 推迟至 Event 499，
    /// 导致留在主场景透明队列（Event 450）中的常规软粒子读取到未更新的 _CameraDepthTexture。
    /// </summary>
    internal sealed class LayeredVFXDepthRequestPass : ScriptableRenderPass
    {
        public LayeredVFXDepthRequestPass()
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
        {
        }
    }
}
