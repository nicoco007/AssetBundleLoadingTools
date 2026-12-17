using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Undoes <see cref="LegacyShadowPass"/> after opaque objects are drawn.
    /// </summary>
    internal class LegacyShadowEndPass : ScriptableRenderPass
    {
        public LegacyShadowEndPass()
        {
            renderPassEvent = RenderPassEvent.AfterRenderingOpaques;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            using IUnsafeRenderGraphBuilder builder = renderGraph.AddUnsafePass<PassData>("Legacy Shadows End", out _);
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            builder.SetRenderFunc(static (PassData _, UnsafeGraphContext context) => LegacyShadowPass.Disable(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd)));
        }

        private class PassData
        {
        }
    }
}
