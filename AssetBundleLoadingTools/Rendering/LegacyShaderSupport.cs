using System;
using System.Collections.Generic;
using System.Reflection;
using AssetBundleLoadingTools.Models.Shaders;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.Universal.Internal;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Makes URP draw shaders that were made for the built-in render pipeline, in both eyes when using single pass instanced rendering.
    /// </summary>
    /// <remarks>
    /// These patches are applied separately from the others so that a problem here can't prevent those from being applied.
    /// </remarks>
    internal static class LegacyShaderSupport
    {
        // Selects the variant for the old single pass stereo if there is one
        private const string StereoKeyword = "UNITY_SINGLE_PASS_STEREO";

        private static readonly int stereoScaleOffsetName = Shader.PropertyToID("unity_StereoScaleOffset");

        // Shaders made for the old single pass stereo would otherwise use half of the screen for each eye. URP doesn't set this
        private static readonly Vector4[] stereoScaleOffset = [new(1, 1, 0, 0), new(1, 1, 0, 0)];

        private static readonly Harmony harmony = new("com.legoandmars.assetbundleloadingtools.legacyshaders");
        private static readonly List<ShaderTagId> lightModes = [];
        private static readonly List<ShaderTagId> additionalLightModes = [];

        private static LegacyGrabPass? opaqueGrabPass;
        private static LegacyGrabPass? transparentGrabPass;
        private static Camera? grabPassCamera;
        private static LegacyMainLightPass? mainLightPass;
        private static LegacyAdditionalLights? additionalLights;
        private static LegacyShadowPass? shadowPass;
        private static LegacyShadowEndPass? shadowEndPass;
        private static Vector4 shadowBias;
        private static bool usedSinglePass;

        /// <summary>
        /// Gets the parts that are working.
        /// </summary>
        public static LegacyShaderFeatures EnabledFeatures { get; private set; }

        /// <summary>
        /// Starts patching shaders. Those that are already loaded don't change, so this should be called as early as possible.
        /// </summary>
        /// <param name="enableGrabPass">Whether to support shaders that use GrabPass.</param>
        /// <param name="enableLighting">Whether to light shaders with Unity's lights.</param>
        /// <param name="enableShadows">Whether lit shaders cast shadows and receive those of the main light, if URP has shadows enabled.</param>
        /// <param name="logInfo">Logs information.</param>
        /// <param name="logError">Logs an error.</param>
        public static void Install(bool enableGrabPass, bool enableLighting, bool enableShadows, Action<string> logInfo, Action<string> logError)
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11) throw new NotSupportedException($"{SystemInfo.graphicsDeviceType} isn't supported");

            LegacyShaderPatcher.PatchShadows = enableLighting && enableShadows;
            D3D11ConstantBuffers.Create(Texture2D.whiteTexture.GetNativeTexturePtr());
            GpuProgramHook.Install();
            LightModeTable.Install(true);

            Type[] commandBuffer = [typeof(CommandBuffer)];
            harmony.Patch(GetMethod(typeof(XRBuiltinShaderConstants), "SetBuiltinShaderConstants", commandBuffer), postfix: GetPatch(nameof(SetConstantsPostfix)));
            harmony.Patch(GetMethod(typeof(XRPass), "StartSinglePass", commandBuffer), postfix: GetPatch(nameof(StartSinglePassPostfix)));
            harmony.Patch(GetMethod(typeof(XRPass), "StopSinglePass", commandBuffer), postfix: GetPatch(nameof(StopSinglePassPostfix)));
            harmony.Patch(GetMethod(typeof(DrawObjectsPass), "InitRendererLists"), prefix: GetPatch(nameof(InitRendererListsPrefix)), finalizer: GetPatch(nameof(InitRendererListsFinalizer)));

            if (enableGrabPass)
            {
                opaqueGrabPass = new LegacyGrabPass(true);
                transparentGrabPass = new LegacyGrabPass(false);
                RenderPipelineManager.beginCameraRendering += EnqueueGrabPass;
            }

            if (enableLighting)
            {
                mainLightPass = new LegacyMainLightPass();
                RenderPipelineManager.beginCameraRendering += EnqueueMainLightPass;

                additionalLights = new LegacyAdditionalLights();
                harmony.Patch(GetMethod(typeof(DrawObjectsPass), "Render"), postfix: GetPatch(nameof(RenderPostfix)));

                if (enableShadows)
                {
                    shadowPass = new LegacyShadowPass();
                    shadowEndPass = new LegacyShadowEndPass();
                    harmony.Patch(GetMethod(typeof(ShadowUtils), "SetShadowBias"), prefix: GetPatch(nameof(SetShadowBiasPrefix)));
                    harmony.Patch(GetMethod(typeof(ShadowUtils), "RenderShadowSlice", [typeof(RasterCommandBuffer), typeof(ShadowSliceData).MakeByRefType(), typeof(RendererList).MakeByRefType(), typeof(Matrix4x4), typeof(Matrix4x4)]), prefix: GetPatch(nameof(RenderShadowSlicePrefix)), postfix: GetPatch(nameof(RenderShadowSlicePostfix)));
                    harmony.Patch(GetMethod(typeof(MainLightShadowCasterPass), "SetupMainLightShadowReceiverConstants"), postfix: GetPatch(nameof(SetupShadowReceiverPostfix)));
                }
            }

            GameObject gameObject = new("AssetBundleLoadingTools " + nameof(StatusLogger));
            UnityEngine.Object.DontDestroyOnLoad(gameObject);
            StatusLogger logger = gameObject.AddComponent<StatusLogger>();
            logger.LogInfo = logInfo;
            logger.LogError = logError;

            EnabledFeatures = LegacyShaderFeatures.LegacyShaderSupport
                | (enableGrabPass ? LegacyShaderFeatures.GrabPass : 0)
                | (enableLighting ? LegacyShaderFeatures.Lighting : 0)
                | (enableLighting && enableShadows ? LegacyShaderFeatures.Shadows : 0);
        }

        /// <summary>
        /// Only finds what shaders need, for <see cref="Utilities.LegacyShaders"/>, without changing them.
        /// </summary>
        public static void InstallAnalysis()
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11) throw new NotSupportedException($"{SystemInfo.graphicsDeviceType} isn't supported");
            LightModeTable.Install(false);
        }

        public static void Uninstall()
        {
            EnabledFeatures = LegacyShaderFeatures.None;
            RenderPipelineManager.beginCameraRendering -= EnqueueGrabPass;
            RenderPipelineManager.beginCameraRendering -= EnqueueMainLightPass;
            harmony.UnpatchSelf();
            GpuProgramHook.Uninstall();
            LightModeTable.Uninstall();
        }

        /// <summary>
        /// Gets the render queues that a pass should draw. Materials can have a higher one than what Unity says is the maximum, and the built-in render pipeline draws them.
        /// </summary>
        public static RenderQueueRange GetRenderQueueRange(FilteringSettings filteringSettings)
        {
            RenderQueueRange range = filteringSettings.renderQueueRange;
            if (range.upperBound == RenderQueueRange.maximumBound) range.m_UpperBound = int.MaxValue;
            return range;
        }

        private static MethodInfo GetMethod(Type type, string name, Type[]? parameters = null) => AccessTools.DeclaredMethod(type, name, parameters) ?? throw new MissingMethodException(type.FullName, name);

        private static HarmonyMethod GetPatch(string name) => new(GetMethod(typeof(LegacyShaderSupport), name));

        private static void SetConstantsPostfix(CommandBuffer cmd)
        {
            IntPtr data = StereoConstants.Write(
                XRBuiltinShaderConstants.s_projMatrix,
                XRBuiltinShaderConstants.s_viewMatrix,
                XRBuiltinShaderConstants.s_invViewMatrix,
                XRBuiltinShaderConstants.s_viewProjMatrix,
                XRBuiltinShaderConstants.s_worldSpaceCameraPos);

            cmd.IssuePluginEventAndData(D3D11ConstantBuffers.RenderEvent, D3D11ConstantBuffers.UpdateEvent, data);
        }

        private static void StartSinglePassPostfix(XRPass __instance, CommandBuffer cmd)
        {
            if (!__instance.enabled || !__instance.singlePassEnabled) return;

            usedSinglePass = true;
            cmd.EnableShaderKeyword(StereoKeyword);
            cmd.SetGlobalVectorArray(stereoScaleOffsetName, stereoScaleOffset);
            cmd.IssuePluginEventAndData(D3D11ConstantBuffers.RenderEvent, D3D11ConstantBuffers.BindEvent, IntPtr.Zero);
        }

        private static void StopSinglePassPostfix(XRPass __instance, CommandBuffer cmd)
        {
            if (!__instance.enabled || !__instance.singlePassEnabled) return;

            cmd.DisableShaderKeyword(StereoKeyword);
            cmd.IssuePluginEventAndData(D3D11ConstantBuffers.RenderEvent, D3D11ConstantBuffers.UnbindEvent, IntPtr.Zero);
        }

        private static void InitRendererListsPrefix(ref List<ShaderTagId> ___m_ShaderTagIdList, ref FilteringSettings ___m_FilteringSettings, UniversalCameraData cameraData, bool ___m_IsOpaque, out List<ShaderTagId> __state)
        {
            ___m_FilteringSettings.renderQueueRange = GetRenderQueueRange(___m_FilteringSettings);

            __state = ___m_ShaderTagIdList;
            lightModes.Clear();

            if (!LegacyGrabPass.IsDrawing)
            {
                lightModes.AddRange(___m_ShaderTagIdList);
                AddMissing(LightModeTable.Forward.Original);
                AddMissing(LightModeTable.Forward.Repeated);
            }

            if (DrawsGrabPassShaders(cameraData, ___m_IsOpaque)) AddMissing(LightModeTable.Forward.GrabPass);

            ___m_ShaderTagIdList = lightModes;
        }

        private static void InitRendererListsFinalizer(ref List<ShaderTagId> ___m_ShaderTagIdList, List<ShaderTagId> __state) => ___m_ShaderTagIdList = __state;

        private static void AddMissing(IReadOnlyList<ShaderTagId> legacyLightModes)
        {
            foreach (ShaderTagId lightMode in legacyLightModes)
            {
                if (!lightModes.Contains(lightMode)) lightModes.Add(lightMode);
            }
        }

        /// <summary>
        /// Whether a URP pass should draw the shaders that use GrabPass. Opaque ones are drawn separately by <see cref="LegacyGrabPass"/>.
        /// </summary>
        private static bool DrawsGrabPassShaders(UniversalCameraData cameraData, bool opaque) => !opaque || LegacyGrabPass.IsDrawing || cameraData.camera != grabPassCamera;

        private static void RenderPostfix(RenderGraph renderGraph, ContextContainer frameData, TextureHandle colorTarget, TextureHandle depthTarget, uint batchLayerMask, FilteringSettings ___m_FilteringSettings, RenderStateBlock ___m_RenderStateBlock, bool ___m_IsOpaque)
        {
            ___m_FilteringSettings.batchLayerMask = batchLayerMask;

            additionalLightModes.Clear();

            if (!LegacyGrabPass.IsDrawing)
            {
                additionalLightModes.AddRange(LightModeTable.ForwardAdd.Original);
                additionalLightModes.AddRange(LightModeTable.ForwardAdd.Repeated);
            }

            if (DrawsGrabPassShaders(frameData.Get<UniversalCameraData>(), ___m_IsOpaque)) additionalLightModes.AddRange(LightModeTable.ForwardAdd.GrabPass);

            additionalLights!.Render(renderGraph, frameData, colorTarget, depthTarget, ___m_FilteringSettings, ___m_RenderStateBlock, ___m_IsOpaque, additionalLightModes);
        }

        private static void SetShadowBiasPrefix(Vector4 shadowBias) => LegacyShaderSupport.shadowBias = shadowBias;

        private static void RenderShadowSlicePrefix(RasterCommandBuffer cmd, Matrix4x4 proj) => LegacyShadowCasting.Begin(cmd.m_WrappedCommandBuffer, shadowBias, proj);

        private static void RenderShadowSlicePostfix(RasterCommandBuffer cmd) => LegacyShadowCasting.End(cmd.m_WrappedCommandBuffer);

        private static void SetupShadowReceiverPostfix(MainLightShadowCasterPass __instance, VisibleLight shadowLight)
        {
            ShadowUtils.GetScaleAndBiasForLinearDistanceFade(__instance.m_MaxShadowDistanceSq, __instance.m_CascadeBorder, out float fadeScale, out float fadeOffset);

            LegacyShadowPass.Shadows = new MainLightShadows
            {
                Width = __instance.m_RenderTargetWidth,
                Height = __instance.m_RenderTargetHeight,
                Strength = shadowLight.light.shadowStrength,
                FadeScale = fadeScale,
                FadeOffset = fadeOffset,
                CascadeCount = __instance.m_ShadowCasterCascadesCount,
                CascadeSpheres = __instance.m_CascadeSplitDistances,
                WorldToShadow = __instance.m_MainLightShadowMatrices,
            };
        }

        private static void EnqueueMainLightPass(ScriptableRenderContext context, Camera camera)
        {
            if (camera.cameraType != CameraType.Game || !camera.TryGetComponent(out UniversalAdditionalCameraData cameraData)) return;
            cameraData.scriptableRenderer.EnqueuePass(mainLightPass);

            if (shadowPass == null) return;
            cameraData.scriptableRenderer.EnqueuePass(shadowPass);
            cameraData.scriptableRenderer.EnqueuePass(shadowEndPass);
        }

        private static void EnqueueGrabPass(ScriptableRenderContext context, Camera camera)
        {
            grabPassCamera = null;
            if (camera.cameraType != CameraType.Game || !camera.TryGetComponent(out UniversalAdditionalCameraData cameraData) || cameraData.renderType != CameraRenderType.Base || cameraData.scriptableRenderer is not UniversalRenderer) return;

            grabPassCamera = camera;
            cameraData.scriptableRenderer.EnqueuePass(opaqueGrabPass);
            cameraData.scriptableRenderer.EnqueuePass(transparentGrabPass);
        }

        /// <summary>
        /// Logs what happened on other threads.
        /// </summary>
        private class StatusLogger : MonoBehaviour
        {
            private const float Interval = 10;

            private string lastStatus = string.Empty;
            private float nextTime;

            public Action<string>? LogInfo { get; set; }

            public Action<string>? LogError { get; set; }

            private void Update()
            {
                while (UnityPlayer.Errors.TryDequeue(out string error)) LogError?.Invoke(error);

                if (Time.unscaledTime < nextTime) return;
                nextTime = Time.unscaledTime + Interval;

                string status = $"Legacy shaders: {GpuProgramHook.PatchedCount} patched, {GpuProgramHook.FailedCount} failed, single pass instanced {(usedSinglePass ? "used" : "not used yet")}";
                if (status == lastStatus) return;
                lastStatus = status;
                LogInfo?.Invoke(status);
            }
        }
    }
}
