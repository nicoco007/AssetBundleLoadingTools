using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Sets the main light and ambient light that ForwardBase passes use. URP already sets the light probes for each object.
    /// </summary>
    internal class LegacyMainLightPass : ScriptableRenderPass
    {
        private const string LightProbeKeyword = "LIGHTPROBE_SH";

        private static readonly int ambientName = Shader.PropertyToID("glstate_lightmodel_ambient");

        public LegacyMainLightPass()
        {
            renderPassEvent = RenderPassEvent.BeforeRendering;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            UniversalLightData lightData = frameData.Get<UniversalLightData>();
            int mainLight = LegacyLight.FindMain(lightData.visibleLights);

            using IUnsafeRenderGraphBuilder builder = renderGraph.AddUnsafePass("Legacy Main Light", out PassData passData);
            passData.Light = mainLight >= 0 ? new LegacyLight(lightData.visibleLights[mainLight]) : LegacyLight.None;

            // Shaders multiply this by 2
            passData.Ambient = RenderSettings.ambientLight.linear * 0.5f;

            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            builder.SetRenderFunc(static (PassData data, UnsafeGraphContext context) => Execute(data, CommandBufferHelpers.GetNativeCommandBuffer(context.cmd)));
        }

        private static void Execute(PassData data, CommandBuffer cmd)
        {
            // Anything drawn before the shadow map, like mirrors, can't use it
            LegacyShadowPass.Shadows = null;
            LegacyShadowPass.Disable(cmd);

            data.Light.Apply(cmd);
            cmd.EnableShaderKeyword(LightProbeKeyword);
            cmd.SetGlobalVector(ambientName, data.Ambient);
        }

        private class PassData
        {
            public LegacyLight Light;
            public Color Ambient;
        }
    }
}
