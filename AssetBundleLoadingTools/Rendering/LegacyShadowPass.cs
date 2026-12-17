using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Lets opaque objects receive the main light's shadows. Like in the built-in render pipeline, transparent ones don't.
    /// </summary>
    internal class LegacyShadowPass : ScriptableRenderPass
    {
        private const string Keyword = "SHADOWS_SCREEN";

        private static readonly int textureName = Shader.PropertyToID("_ShadowMapTexture");

        public LegacyShadowPass()
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingOpaques;
        }

        /// <summary>
        /// Gets or sets the shadows that URP made for the current camera. This is only known once the shadow map is being drawn.
        /// </summary>
        public static MainLightShadows? Shadows { get; set; }

        /// <summary>
        /// Stops objects from receiving shadows.
        /// </summary>
        public static void Disable(CommandBuffer cmd) => cmd.DisableShaderKeyword(Keyword);

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();
            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
            UniversalLightData lightData = frameData.Get<UniversalLightData>();

            // URP can choose a different light than the built-in render pipeline would
            if (!resourceData.mainShadowsTexture.IsValid() || cameraData.camera.orthographic || lightData.mainLightIndex < 0 || lightData.mainLightIndex != LegacyLight.FindMain(lightData.visibleLights)) return;

            using IUnsafeRenderGraphBuilder builder = renderGraph.AddUnsafePass("Legacy Shadows", out PassData passData);
            passData.Texture = resourceData.mainShadowsTexture;
            passData.CameraPosition = cameraData.worldSpaceCameraPos;

            for (int eye = 0; eye < 2; eye++)
            {
                int view = cameraData.xr.singlePassEnabled ? eye : 0;
                passData.ScreenToWorld[eye] = ShadowConstants.GetScreenToWorld(cameraData.GetViewMatrix(view), cameraData.GetProjectionMatrix(view));
            }

            builder.UseTexture(passData.Texture);
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            builder.SetRenderFunc(static (PassData data, UnsafeGraphContext context) => Execute(data, CommandBufferHelpers.GetNativeCommandBuffer(context.cmd)));
        }

        private static void Execute(PassData data, CommandBuffer cmd)
        {
            if (Shadows is not { } shadows) return;

            IntPtr constants = ShadowConstants.Write(shadows, data.CameraPosition, data.ScreenToWorld);
            cmd.IssuePluginEventAndData(D3D11ConstantBuffers.RenderEvent, D3D11ConstantBuffers.SetShadowsEvent, constants);
            cmd.SetGlobalTexture(textureName, data.Texture);
            cmd.EnableShaderKeyword(Keyword);
        }

        private class PassData
        {
            public readonly Matrix4x4[] ScreenToWorld = new Matrix4x4[2];
            public TextureHandle Texture;
            public Vector3 CameraPosition;
        }
    }
}
