using System;
using System.Collections.Concurrent;
using AssetBundleLoadingTools.Models.Shaders;
using UnityEngine;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// What <see cref="LightModeTable"/> found about each shader that was loaded, by its native object. A new shader at the same address replaces the old one.
    /// </summary>
    internal static class LoadedShaders
    {
        private static readonly ConcurrentDictionary<IntPtr, (LegacyShaderFeatures Required, bool Patched)> shaders = new();

        public static void Set(IntPtr shader, LegacyShaderFeatures required, bool patched) => shaders[shader] = (required, patched);

        public static bool TryGet(Shader shader, out LegacyShaderFeatures required, out bool patched)
        {
            required = LegacyShaderFeatures.None;
            patched = false;

            IntPtr pointer = shader.m_CachedPtr;
            if (pointer == IntPtr.Zero || !shaders.TryGetValue(pointer, out (LegacyShaderFeatures Required, bool Patched) info)) return false;

            (required, patched) = info;
            return true;
        }
    }
}
