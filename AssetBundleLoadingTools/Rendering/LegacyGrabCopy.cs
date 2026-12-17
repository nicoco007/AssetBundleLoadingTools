using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using MonoMod.RuntimeDetour;
using UnityEngine;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Copies the screen right before the passes that read a GrabPass texture, like the built-in render pipeline does. Unity still has the code that does
    /// it, but scriptable render pipelines never ask for it. Each camera has its own copy of each texture, see <see cref="LegacyGrabPass"/>, and the hook
    /// finds which from a global value, since it's called on the threads that record draws.
    /// </summary>
    /// <remarks>
    /// Like in the built-in render pipeline, a GrabPass without a name copies the screen for every object, and one with a name only for the first
    /// object that uses it among opaque objects, then again among transparent ones, see <see cref="LegacyGrabRestartPass"/>.
    /// </remarks>
    /// <remarks>
    /// See ShaderLab::Pass::ApplyPass, which does the grab when it's given a ShaderLab::GrabPasses, RenderTarget::GrabPixels, and
    /// GfxDeviceD3D11Base::GrabIntoRenderTexture, which copies whatever is being drawn to when the command runs, one slice at a time.
    /// </remarks>
    internal static unsafe class LegacyGrabCopy
    {
        // In UnityPlayer.dll
        private static readonly int ApplyPassOffset = UnityPlayer.Select(0x64C200, 0xD40EB0); // ShaderLab::Pass::ApplyPass
        private static readonly int GetGfxDeviceOffset = UnityPlayer.Select(0x6FA860, 0x100D510);
        private static readonly int FindPropertyIndexOffset = UnityPlayer.Select(0x55650, 0x224160); // ShaderPropertySheet::FindPropertyIndex

        // GfxDevice
        private static readonly int GrabIntoRenderTextureSlot = UnityPlayer.Select(0x760, 0x770) / 8;

        // ShaderPropertySheet, which ShaderPassContext starts with. Where a value is, as in ShaderPropertySheet::FindVectorOffset and FindTextureOffset,
        // which the development player doesn't have: an entry for each property, then where the values of the property's type start
        private static readonly int ValuesOffset = UnityPlayer.Select(0x50, 0x58);
        private static readonly int PropertiesOffset = UnityPlayer.Select(0x30, 0x38);
        private static readonly int VectorsOffset = UnityPlayer.Select(0xC0, 0xC8);
        private static readonly int TexturesOffset = UnityPlayer.Select(0xD0, 0xD8);
        private const int PropertySize = 8;
        private const int PropertyOffsetMask = 0x0FFFFFFF;
        private const int VectorType = 2;
        private const int TextureType = 4;

        // ShaderLab::TexEnv. Unity only gives a texture to programs that expect its kind, see PrepareTextureParameters
        private const int TextureDimensionOffset = 0x4;
        private const int Texture2D = 2;
        private const int Texture2DArray = 5;

        // The copy is clamped to the size of what's being drawn to
        private const int WholeSize = 1 << 16;
        private const int RenderBufferPointerOffset = 8; // RenderBuffer.m_BufferPtr

        // Generations wrap before floats stop being exact
        private const int GenerationCount = 1 << 20;

        private static readonly ConcurrentDictionary<IntPtr, GrabPassCopy[]> passes = new();

        // The generation in which each named texture of each camera was last copied
        private static readonly Dictionary<(int Index, int Name), int> namedCopies = [];

        // Replaced rather than changed, since it's read on other threads
        private static volatile Dictionary<int, IntPtr>[] targets = [];

        private static int generation;

        private static NativeHook? hook;
        private static delegate* unmanaged[Cdecl]<IntPtr> getGfxDevice;
        private static delegate* unmanaged[Cdecl]<byte*, int, int, int> findPropertyIndex;

        private delegate uint* ApplyPassDelegate(byte* pass, uint* result, uint flags, byte* properties, byte* branches, byte* context, byte* keywords, byte* shader, int subshader, int passIndex, byte* grabPasses, byte* subPrograms, byte* stateBlock, byte* pass1, byte* pass2, byte flag);

        private delegate uint* ApplyPassHook(ApplyPassDelegate original, byte* pass, uint* result, uint flags, byte* properties, byte* branches, byte* context, byte* keywords, byte* shader, int subshader, int passIndex, byte* grabPasses, byte* subPrograms, byte* stateBlock, byte* pass1, byte* pass2, byte flag);

        /// <summary>The global value with the index of the camera's copies plus one, then a number that changes each time a camera is drawn.</summary>
        public static int TargetName { get; } = Shader.PropertyToID("_LegacyGrabTarget");

        private static int copyCount;

        /// <summary>How many times the screen was copied.</summary>
        public static int CopyCount => copyCount;

        public static void Install()
        {
            getGfxDevice = (delegate* unmanaged[Cdecl]<IntPtr>)UnityPlayer.GetAddress(GetGfxDeviceOffset);
            findPropertyIndex = (delegate* unmanaged[Cdecl]<byte*, int, int, int>)UnityPlayer.GetAddress(FindPropertyIndexOffset);
            hook = UnityPlayer.Hook(ApplyPassOffset, (ApplyPassHook)ApplyPass);
        }

        public static void Uninstall()
        {
            hook?.Dispose();
            hook = null;
        }

        /// <summary>
        /// Remembers a pass of a shader that uses GrabPass.
        /// </summary>
        /// <param name="pass">The native ShaderLab::Pass.</param>
        /// <param name="copies">The GrabPasses right before it, whose copies are made before it's drawn.</param>
        public static void AddPass(IntPtr pass, GrabPassCopy[] copies) => passes[pass] = copies;

        /// <summary>
        /// Gets the number that tells copies made for a camera apart from those made the last time it was drawn.
        /// </summary>
        public static int NextGeneration() => (System.Threading.Interlocked.Increment(ref generation) & (GenerationCount - 1)) + 1;

        /// <summary>
        /// Sets where a camera's copy of a texture goes.
        /// </summary>
        /// <param name="index">The index from <see cref="TargetName"/>, minus one.</param>
        /// <param name="name">The name of the texture.</param>
        /// <param name="texture">The texture, with as many slices as there are eyes.</param>
        public static void SetTarget(int index, int name, RenderTexture texture)
        {
            // The surface the recorded commands refer to. GetNativeRenderBufferPtr gives the one the render thread made from it when graphics jobs are on
            RenderBuffer buffer = texture.colorBuffer;
            IntPtr surface = *(IntPtr*)((byte*)&buffer + RenderBufferPointerOffset);

            Dictionary<int, IntPtr>[] current = targets;
            if (index < current.Length && current[index].TryGetValue(name, out IntPtr existing) && existing == surface) return;

            Dictionary<int, IntPtr>[] updated = new Dictionary<int, IntPtr>[Math.Max(current.Length, index + 1)];
            for (int i = 0; i < updated.Length; i++) updated[i] = i < current.Length ? new Dictionary<int, IntPtr>(current[i]) : [];
            updated[index][name] = surface;
            targets = updated;
        }

        private static uint* ApplyPass(ApplyPassDelegate original, byte* pass, uint* result, uint flags, byte* properties, byte* branches, byte* context, byte* keywords, byte* shader, int subshader, int passIndex, byte* grabPasses, byte* subPrograms, byte* stateBlock, byte* pass1, byte* pass2, byte flag)
        {
            // This is called by native code, so nothing can be thrown from here
            try
            {
                // Unity copies the screen itself when it's given somewhere to keep the copies, which is only outside of scriptable render pipelines
                if (context != null && grabPasses == null && passes.TryGetValue((IntPtr)pass, out GrabPassCopy[] copies))
                {
                    if (copies.Length > 0) Grab(context, copies);
                    ShowAsTexture2D(context);
                }
            }
            catch (Exception ex)
            {
                UnityPlayer.Errors.Enqueue($"Failed to copy the screen for a GrabPass: {ex}");
            }

            return original(pass, result, flags, properties, branches, context, keywords, shader, subshader, passIndex, grabPasses, subPrograms, stateBlock, pass1, pass2, flag);
        }

        /// <summary>
        /// Lets the patched programs get the copy. They read it as an array, but Unity checks the kind of texture against parameters that were made before
        /// the programs were patched. The context is the recording thread's own copy of the global values.
        /// </summary>
        private static void ShowAsTexture2D(byte* context)
        {
            byte* values = *(byte**)(context + ValuesOffset);

            foreach (int name in LightModeTable.TextureNames.Keys)
            {
                int offset = FindOffset(context, name, TextureType, TexturesOffset);
                if (offset < 0) continue;

                int* dimension = (int*)(values + offset + TextureDimensionOffset);
                if (*dimension == Texture2DArray) *dimension = Texture2D;
            }
        }

        /// <summary>
        /// Finds where a property's value is in a sheet's values.
        /// </summary>
        /// <returns>The offset, or -1 if the sheet doesn't have it.</returns>
        private static int FindOffset(byte* sheet, int name, int type, int typeOffset)
        {
            int index = findPropertyIndex(sheet, name, type);
            if (index < 0) return -1;

            int property = *(int*)(*(byte**)(sheet + PropertiesOffset) + index * PropertySize);
            return (property & PropertyOffsetMask) + *(int*)(sheet + typeOffset);
        }

        private static void Grab(byte* context, GrabPassCopy[] copies)
        {
            int offset = FindOffset(context, TargetName, VectorType, VectorsOffset);
            if (offset < 0) return;

            float* target = (float*)(*(byte**)(context + ValuesOffset) + offset);
            int index = (int)target[0] - 1;
            int currentGeneration = (int)target[1];
            Dictionary<int, IntPtr>[] current = targets;
            if (index < 0 || index >= current.Length) return;

            foreach (GrabPassCopy copy in copies)
            {
                if (!current[index].TryGetValue(copy.Name, out IntPtr surface)) continue;

                if (copy.IsNamed)
                {
                    lock (namedCopies)
                    {
                        if (namedCopies.TryGetValue((index, copy.Name), out int copied) && copied == currentGeneration) continue;
                        namedCopies[(index, copy.Name)] = currentGeneration;
                    }
                }

                // The device of the thread that's recording, so the copy happens in order with the draws
                IntPtr device = getGfxDevice();
                IntPtr function = (*(IntPtr**)device)[GrabIntoRenderTextureSlot];
                ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int, int, int, int, void>)function)(device, surface, IntPtr.Zero, 0, 0, WholeSize, WholeSize);
                System.Threading.Interlocked.Increment(ref copyCount);
            }
        }
    }
}
