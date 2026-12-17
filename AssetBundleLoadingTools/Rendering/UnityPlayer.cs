using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using MonoMod.RuntimeDetour;
using UnityEngine;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// What's needed to use parts of Unity that don't have an API. All offsets in <see cref="GpuProgramHook"/>, <see cref="GpuProgramParameters"/>, and
    /// <see cref="LightModeTable"/> are only valid for <see cref="SupportedVersion"/>.
    /// </summary>
    /// <remarks>
    /// To update the offsets, look at the functions mentioned in those classes in UnityPlayer.dll with the symbols that come with the Unity editor
    /// (Data/PlaybackEngines/windowsstandalonesupport/Variations/win64_player_nondevelopment_mono).
    /// </remarks>
    internal static class UnityPlayer
    {
        private const string SupportedVersion = "6000.3.19f1";

        /// <summary>Errors from code that Unity calls on any thread, to be logged later.</summary>
        public static ConcurrentQueue<string> Errors { get; } = new();

        /// <summary>
        /// Replaces a native function.
        /// </summary>
        /// <param name="offset">Where the function is in UnityPlayer.dll.</param>
        /// <param name="replacement">What to call instead, with the original function as the first parameter. This is called by native code, so it can't throw.</param>
        public static NativeHook Hook(int offset, Delegate replacement) => new(GetAddress(offset), replacement);

        /// <summary>
        /// Gets the address of a native function.
        /// </summary>
        /// <param name="offset">Where the function is in UnityPlayer.dll.</param>
        public static IntPtr GetAddress(int offset)
        {
            IntPtr baseAddress = GetModuleHandle("UnityPlayer.dll");

            if (Application.unityVersion != SupportedVersion || Debug.isDebugBuild || IntPtr.Size != 8 || baseAddress == IntPtr.Zero)
            {
                throw new NotSupportedException($"Only release builds of Unity {SupportedVersion} are supported, not {Application.unityVersion}");
            }

            return baseAddress + offset;
        }

        [DllImport("kernel32", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);
    }
}
