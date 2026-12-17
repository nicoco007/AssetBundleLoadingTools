using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Replaces GrabPass, which URP doesn't have, by giving each camera a texture for each name that <see cref="LegacyGrabCopy"/> copies the screen to
    /// when a shader is about to read it. The textures are arrays with one eye in each slice, see <see cref="LegacyGrabLookup"/>.
    /// </summary>
    internal class LegacyGrabPass : ScriptableRenderPass
    {
        // An index for each kind of screen, then a texture for each name
        private static readonly Dictionary<(int Width, int Height, int Eyes, GraphicsFormat Format), int> indices = [];
        private static readonly Dictionary<(int Index, int Name), RTHandle?> textures = [];

        public LegacyGrabPass()
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingOpaques;
            requiresIntermediateTexture = true; // The screen can't be copied
        }

        /// <summary>The index of the textures of the camera being recorded, or -1 if it doesn't have any.</summary>
        public static int CurrentIndex { get; private set; } = -1;

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();
            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
            if (resourceData.isActiveTargetBackBuffer) return;

            TextureDesc source = renderGraph.GetTextureDesc(resourceData.activeColorTexture);
            int eyes = cameraData.xr.singlePassEnabled ? 2 : 1;
            (int, int, int, GraphicsFormat) key = (source.width, source.height, eyes, source.colorFormat);
            if (!indices.TryGetValue(key, out int index)) indices[key] = index = indices.Count;
            CurrentIndex = index;

            using IUnsafeRenderGraphBuilder builder = renderGraph.AddUnsafePass("Legacy GrabPass Setup", out PassData passData);
            passData.Index = index;
            passData.Width = source.width;
            passData.Height = source.height;
            passData.Textures.Clear();

            RenderTextureDescriptor descriptor = new(source.width, source.height, source.colorFormat, 0) { dimension = TextureDimension.Tex2DArray, volumeDepth = eyes, msaaSamples = 1 };

            foreach ((int name, int sizeName) in LightModeTable.TextureNames)
            {
                textures.TryGetValue((index, name), out RTHandle? texture);
                RenderingUtils.ReAllocateHandleIfNeeded(ref texture, descriptor, FilterMode.Bilinear, TextureWrapMode.Clamp, name: "_LegacyGrabTexture");
                textures[(index, name)] = texture;

                if (!texture!.rt.IsCreated()) texture.rt.Create();
                LegacyGrabCopy.SetTarget(index, name, texture.rt);

                TextureHandle handle = renderGraph.ImportTexture(texture);
                builder.UseTexture(handle, AccessFlags.Write);
                passData.Textures.Add((name, sizeName, handle));
            }

            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            builder.SetRenderFunc(static (PassData data, UnsafeGraphContext context) => Execute(data, context));
        }

        /// <summary>
        /// Stops copies for cameras that don't have textures.
        /// </summary>
        public static void Reset()
        {
            CurrentIndex = -1;
            Shader.SetGlobalVector(LegacyGrabCopy.TargetName, Vector4.zero);
        }

        private static void Execute(PassData data, UnsafeGraphContext context)
        {
            CommandBuffer cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
            cmd.SetGlobalVector(LegacyGrabCopy.TargetName, new Vector4(data.Index + 1, LegacyGrabCopy.NextGeneration(), 0, 0));

            // GrabPass textures have a negative height, and shaders use that to know which way is up. Shaders see one eye
            Vector4 size = new(1f / data.Width, -1f / data.Height, data.Width, data.Height);

            foreach ((int name, int sizeName, TextureHandle texture) in data.Textures)
            {
                cmd.SetGlobalTexture(name, texture);
                cmd.SetGlobalVector(sizeName, size); // This has to be after the texture, which sets it too
            }
        }

        private class PassData
        {
            public List<(int Name, int SizeName, TextureHandle Texture)> Textures { get; } = [];
            public int Index;
            public int Width;
            public int Height;
        }
    }
}
