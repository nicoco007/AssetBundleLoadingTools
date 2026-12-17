using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Lets GrabPasses with a name copy the screen again for transparent objects. The built-in render pipeline remembers which it copied separately
    /// for opaque and transparent objects, see ForwardShaderRenderLoop, so transparent objects see what opaque ones drew after the first copy.
    /// </summary>
    internal class LegacyGrabRestartPass : ScriptableRenderPass
    {
        public LegacyGrabRestartPass()
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            if (LegacyGrabPass.CurrentIndex < 0) return;

            using IUnsafeRenderGraphBuilder builder = renderGraph.AddUnsafePass("Legacy GrabPass Restart", out PassData passData);
            passData.Index = LegacyGrabPass.CurrentIndex;
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            builder.SetRenderFunc(static (PassData data, UnsafeGraphContext context) =>
                CommandBufferHelpers.GetNativeCommandBuffer(context.cmd).SetGlobalVector(LegacyGrabCopy.TargetName, new Vector4(data.Index + 1, LegacyGrabCopy.NextGeneration(), 0, 0)));
        }

        private class PassData
        {
            public int Index;
        }
    }
}
