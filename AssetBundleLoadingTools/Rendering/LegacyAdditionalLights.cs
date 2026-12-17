using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Draws ForwardAdd passes once for each light other than the main one, up to the limit in URP's settings.
    /// </summary>
    internal class LegacyAdditionalLights
    {
        private readonly List<(int Index, float Brightness)> brightestLights = [];

        /// <summary>
        /// Adds a pass that draws the same objects, with the same settings, as the URP pass that was just added.
        /// </summary>
        public void Render(RenderGraph renderGraph, ContextContainer frameData, TextureHandle colorTarget, TextureHandle depthTarget, FilteringSettings filteringSettings, RenderStateBlock renderStateBlock, bool opaque, List<ShaderTagId> lightModes)
        {
            if (!colorTarget.IsValid() || !depthTarget.IsValid()) return;

            UniversalRenderingData renderingData = frameData.Get<UniversalRenderingData>();
            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
            UniversalLightData lightData = frameData.Get<UniversalLightData>();

            // This is 0 when additional lights are disabled
            int maxLights = lightData.maxPerObjectAdditionalLightsCount;
            if (maxLights == 0) return;

            NativeArray<VisibleLight> lights = lightData.visibleLights;

            int mainLight = LegacyLight.FindMain(lights);
            FindBrightestLights(lights, mainLight, cameraData.worldSpaceCameraPos, maxLights);
            if (brightestLights.Count == 0) return;

            DrawingSettings drawingSettings = RenderingUtils.CreateDrawingSettings(lightModes, renderingData, cameraData, lightData, opaque ? cameraData.defaultOpaqueSortFlags : SortingCriteria.CommonTransparent);

            using IRasterRenderGraphBuilder builder = renderGraph.AddRasterRenderPass("Legacy Additional Lights", out PassData passData);
            passData.MainLight = mainLight >= 0 ? new LegacyLight(lights[mainLight]) : LegacyLight.None;
            passData.Lights.Clear();

            foreach ((int index, _) in brightestLights)
            {
                VisibleLight light = lights[index];

                FilteringSettings lightFilteringSettings = filteringSettings;
                lightFilteringSettings.layerMask &= light.light.cullingMask;

                // A renderer list can only be drawn once per frame, so each light needs its own
                RendererListHandle rendererList = default;
                RenderingUtils.CreateRendererListWithRenderStateBlock(renderGraph, ref renderingData.cullResults, drawingSettings, lightFilteringSettings, renderStateBlock, ref rendererList);
                builder.UseRendererList(rendererList);
                passData.Lights.Add((new LegacyLight(light), rendererList));
            }

            builder.UseAllGlobalTextures(true);
            builder.SetRenderAttachment(colorTarget, 0, AccessFlags.ReadWrite);
            builder.SetRenderAttachmentDepth(depthTarget, AccessFlags.ReadWrite);
            builder.AllowGlobalStateModification(true);

            if (cameraData.xr.enabled)
            {
                // This has to be the same as what URP does or the two passes won't line up
                bool passSupportsFoveation = cameraData.xrUniversal.canFoveateIntermediatePasses || frameData.Get<UniversalResourceData>().isActiveTargetBackBuffer;
                builder.EnableFoveatedRasterization(cameraData.xr.supportsFoveatedRendering && passSupportsFoveation);
                builder.SetExtendedFeatureFlags(ExtendedFeatureFlags.MultiviewRenderRegionsCompatible);
            }

            builder.SetRenderFunc(static (PassData data, RasterGraphContext context) => Execute(data, context.cmd));
        }

        private static void Execute(PassData data, RasterCommandBuffer cmd)
        {
            // These are the main light's shadows
            LegacyShadowPass.Disable(cmd.m_WrappedCommandBuffer);

            foreach ((LegacyLight light, RendererListHandle rendererList) in data.Lights)
            {
                light.Apply(cmd.m_WrappedCommandBuffer);
                cmd.DrawRendererList(rendererList);
            }

            data.MainLight.Apply(cmd.m_WrappedCommandBuffer);
        }

        private void FindBrightestLights(NativeArray<VisibleLight> lights, int mainLight, Vector3 position, int maxLights)
        {
            brightestLights.Clear();

            for (int i = 0; i < lights.Length; i++)
            {
                VisibleLight light = lights[i];
                if (i == mainLight || light.light == null || light.lightType is not (LightType.Directional or LightType.Point or LightType.Spot)) continue;

                float brightness = LegacyLight.GetBrightness(light, position);
                if (brightness > 0) brightestLights.Add((i, brightness));
            }

            brightestLights.Sort(static (a, b) => b.Brightness.CompareTo(a.Brightness));
            if (brightestLights.Count > maxLights) brightestLights.RemoveRange(maxLights, brightestLights.Count - maxLights);
        }

        private class PassData
        {
            public readonly List<(LegacyLight Light, RendererListHandle RendererList)> Lights = [];
            public LegacyLight MainLight;
        }
    }
}
