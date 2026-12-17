using System;
using System.Collections.Generic;
using MonoMod.RuntimeDetour;
using UnityEngine;
using UnityEngine.Rendering;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Makes it possible to draw all the passes of a shader in scriptable render pipelines. By default, Unity only draws the first pass with each
    /// LightMode. This gives the other passes their own LightModes, see <see cref="LightModeGroup"/>.
    /// </summary>
    /// <remarks>
    /// Each subshader has a table with the pass to draw for each LightMode, which is only filled when the shader is loaded. There's no API for it so this
    /// changes it in memory right after. See Shader::AwakeFromLoad and ShaderLab::SubShader::UpdateLightModeToPassIndexTable.
    /// </remarks>
    internal static unsafe class LightModeTable
    {
        // In UnityPlayer.dll
        private static readonly int AwakeFromLoadOffset = UnityPlayer.Select(0x137CDE0, 0x2261610);
        private static readonly int GrowOffset = UnityPlayer.Select(0x2019B0, 0x349A30); // core::vector<short>::grow

        // Shader
        private static readonly int ShaderDataOffset = UnityPlayer.Select(0x28, 0x38);

        // ShaderLab::IntShader
        private const int SubshadersOffset = 0x0;
        private const int SubshaderCountOffset = 0x10;

        // ShaderLab::SubShader
        private const int PassesOffset = 0x80;
        private const int PassStride = 0x10 / 8;
        private const int TableLightModesOffset = 0xA0;
        private const int TablePassesOffset = 0xC0;
        private const int PassCountOffset = 0xE0;

        // ShaderLab::Pass
        private const int TagsOffset = 0x520;
        private const int TagCountOffset = 0x530;

        // core::vector
        private const int VectorSizeOffset = 0x10;
        private const int VectorCapacityOffset = 0x18; // Times 2, the lowest bit is a flag

        private static readonly int lightModeTag = new ShaderTagId("LightMode").m_Id;
        private static readonly int defaultLightMode = new ShaderTagId("SRPDefaultUnlit").m_Id; // Of passes that don't have one

        private static NativeHook? hook;
        private static delegate* unmanaged[Cdecl]<byte*, void> grow;

        private delegate void AwakeFromLoadDelegate(byte* shader, int mode);

        private delegate void AwakeFromLoadHook(AwakeFromLoadDelegate original, byte* shader, int mode);

        /// <summary>The LightModes of passes that URP has to draw. Those that don't have one are SRPDefaultUnlit.</summary>
        public static LightModeGroup Forward { get; } = new("Legacy Forward", 4, "SRPDefaultUnlit", "Always", "ForwardBase", "Vertex");

        public static void Install()
        {
            grow = (delegate* unmanaged[Cdecl]<byte*, void>)UnityPlayer.GetAddress(GrowOffset);
            hook = UnityPlayer.Hook(AwakeFromLoadOffset, (AwakeFromLoadHook)AwakeFromLoad);
        }

        public static void Uninstall() => hook?.Dispose();

        private static void AwakeFromLoad(AwakeFromLoadDelegate original, byte* shader, int mode)
        {
            original(shader, mode);

            // This is called by native code, so nothing can be thrown from here
            try
            {
                UpdateShader(shader);
            }
            catch (Exception ex)
            {
                UnityPlayer.Errors.Enqueue($"Failed to update the LightModes of a shader: {ex}");
            }
        }

        private static void UpdateShader(byte* shader)
        {
            byte* data = *(byte**)(shader + ShaderDataOffset);
            if (data == null) return;

            byte** subshaders = *(byte***)(data + SubshadersOffset);
            long subshaderCount = *(long*)(data + SubshaderCountOffset);
            for (long i = 0; i < subshaderCount; i++) UpdateSubshader(subshaders[i]);
        }

        private static void UpdateSubshader(byte* subshader)
        {
            byte** passes = *(byte***)(subshader + PassesOffset);
            int passCount = *(int*)(subshader + PassCountOffset);

            AddLightModes(subshader, passes, passCount, Forward);
        }

        private static void AddLightModes(byte* subshader, byte** passes, int passCount, LightModeGroup group)
        {
            IReadOnlyList<ShaderTagId> lightModes = group.Repeated;
            int count = 0;

            for (int i = 0; i < passCount && count < lightModes.Count; i++)
            {
                int lightMode = GetLightMode(passes, i);
                if (!group.Contains(lightMode) || !IsRepeated(passes, i, lightMode)) continue;

                Add(subshader + TableLightModesOffset, lightModes[count++].m_Id);
                Add(subshader + TablePassesOffset, i);
            }
        }

        private static bool IsRepeated(byte** passes, int pass, int lightMode)
        {
            for (int i = 0; i < pass; i++)
            {
                if (GetLightMode(passes, i) == lightMode) return true;
            }

            return false;
        }

        private static void Add(byte* vector, int value)
        {
            long size = *(long*)(vector + VectorSizeOffset);
            if (size + 1 > *(long*)(vector + VectorCapacityOffset) >> 1) grow(vector);

            (*(short**)vector)[size] = (short)value;
            *(long*)(vector + VectorSizeOffset) = size + 1;
        }

        private static int GetLightMode(byte** passes, int pass)
        {
            // Pairs of names and values
            int* tags = *(int**)(GetPass(passes, pass) + TagsOffset);
            long count = *(long*)(GetPass(passes, pass) + TagCountOffset);

            for (long i = 0; i < count; i++)
            {
                if (tags[i * 2] == lightModeTag) return tags[(i * 2) + 1];
            }

            return defaultLightMode;
        }

        private static byte* GetPass(byte** passes, int pass) => passes[pass * PassStride];
    }
}
