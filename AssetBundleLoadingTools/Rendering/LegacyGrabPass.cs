using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RendererUtils;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.Universal.Internal;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Replaces GrabPass, which URP doesn't have, by copying what the camera has drawn so far. There's one copy before opaque objects that need it, which are
    /// drawn after all others, and another before transparent objects. In stereo, the copy has both eyes side by side, see <see cref="LegacyGrabLookup"/>.
    /// </summary>
    internal class LegacyGrabPass : ScriptableRenderPass
    {
        private static readonly List<RendererList> preparedLists = [];

        private static RTHandle? monoTexture;
        private static RTHandle? stereoTexture;

        private readonly bool opaque;
        private readonly List<ShaderTagId> lightModes = [.. LightModeTable.Forward.GrabPass];

        public LegacyGrabPass(bool opaque)
        {
            this.opaque = opaque;
            renderPassEvent = opaque ? RenderPassEvent.AfterRenderingOpaques : RenderPassEvent.BeforeRenderingTransparents;
            requiresIntermediateTexture = true; // The screen can't be copied
        }

        /// <summary>Whether URP's opaque pass is being used to draw only the shaders that use GrabPass.</summary>
        public static bool IsDrawing { get; private set; }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();
            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
            UniversalRenderer renderer = (UniversalRenderer)cameraData.renderer;
            DrawObjectsPass drawPass = opaque ? renderer.m_RenderOpaqueForwardPass : renderer.m_RenderTransparentForwardPass;

            if (!resourceData.isActiveTargetBackBuffer) Copy(renderGraph, frameData, resourceData.activeColorTexture, drawPass.m_FilteringSettings, cameraData.xr.singlePassEnabled ? 2 : 1);

            if (!opaque) return;

            IsDrawing = true;

            try
            {
                drawPass.Render(renderGraph, frameData, resourceData.activeColorTexture, resourceData.activeDepthTexture, resourceData.mainShadowsTexture, resourceData.additionalShadowsTexture);
            }
            finally
            {
                IsDrawing = false;
            }
        }

        private void Copy(RenderGraph renderGraph, ContextContainer frameData, TextureHandle color, FilteringSettings filteringSettings, int eyes)
        {
            TextureDesc source = renderGraph.GetTextureDesc(color);
            RenderTextureDescriptor descriptor = new(source.width * eyes, source.height, source.colorFormat, 0) { dimension = TextureDimension.Tex2D, volumeDepth = 1, msaaSamples = 1 };
            ref RTHandle? texture = ref (eyes == 2 ? ref stereoTexture : ref monoTexture);
            RenderingUtils.ReAllocateHandleIfNeeded(ref texture, descriptor, FilterMode.Bilinear, TextureWrapMode.Clamp, name: "_LegacyGrabTexture");

            UniversalRenderingData renderingData = frameData.Get<UniversalRenderingData>();
            filteringSettings.renderQueueRange = LegacyShaderSupport.GetRenderQueueRange(filteringSettings);
            DrawingSettings drawingSettings = RenderingUtils.CreateDrawingSettings(lightModes, renderingData, frameData.Get<UniversalCameraData>(), frameData.Get<UniversalLightData>(), SortingCriteria.None);

            using IUnsafeRenderGraphBuilder builder = renderGraph.AddUnsafePass("Legacy GrabPass", out PassData passData);
            passData.Source = color;
            passData.Destination = renderGraph.ImportTexture(texture);
            passData.Width = source.width;
            passData.Height = source.height;
            passData.Eyes = eyes;
            passData.Objects = renderGraph.CreateRendererList(new RendererListParams(renderingData.cullResults, drawingSettings, filteringSettings));

            builder.UseTexture(passData.Source);
            builder.UseTexture(passData.Destination, AccessFlags.Write);
            builder.UseRendererList(passData.Objects);
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            builder.SetRenderFunc(static (PassData data, UnsafeGraphContext context) => Execute(data, context));
        }

        private static void Execute(PassData data, UnsafeGraphContext context)
        {
            // This list is only to know whether there's anything to draw. URP doesn't prepare it by itself
            ScriptableRenderContext renderContext = context.wrappedContext.renderContext;
            preparedLists.Clear();
            preparedLists.Add(data.Objects);
            renderContext.PrepareRendererListsAsync(preparedLists);
            if (renderContext.QueryRendererListStatus(data.Objects) == RendererListStatus.kRendererListEmpty) return;

            CommandBuffer cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);

            for (int eye = 0; eye < data.Eyes; eye++)
            {
                cmd.CopyTexture(data.Source, eye, 0, 0, 0, data.Width, data.Height, data.Destination, 0, 0, data.Width * eye, 0);
            }

            // GrabPass textures have a negative height, and shaders use that to know which way is up. Shaders see one eye
            Vector4 size = new(1f / data.Width, -1f / data.Height, data.Width, data.Height);

            foreach ((int name, int sizeName) in LightModeTable.TextureNames)
            {
                cmd.SetGlobalTexture(name, data.Destination);
                cmd.SetGlobalVector(sizeName, size); // This has to be after the texture, which sets it too
            }
        }

        private class PassData
        {
            public TextureHandle Source;
            public TextureHandle Destination;
            public RendererListHandle Objects;
            public int Width;
            public int Height;
            public int Eyes;
        }
    }
}
