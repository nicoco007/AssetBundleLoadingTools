using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using MonoMod.RuntimeDetour;
using UnityEngine;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// What's needed to use parts of Unity that don't have an API. All offsets in <see cref="GpuProgramHook"/>, <see cref="GpuProgramParameters"/>, and
    /// <see cref="LightModeTable"/> are only valid for Unity 6000.3.19f1.
    /// </summary>
    /// <remarks>
    /// To update the offsets, look at the functions mentioned in those classes in UnityPlayer.dll with the symbols that come with the Unity editor
    /// (Data/PlaybackEngines/windowsstandalonesupport/Variations/win64_player_nondevelopment_mono, and win64_player_development_mono for development
    /// builds, where functions are elsewhere and some classes have more fields).
    /// </remarks>
    internal static class UnityPlayer
    {
        private static readonly bool isDevelopment = Debug.isDebugBuild;

        /// <summary>Errors from code that Unity calls on any thread, to be logged later.</summary>
        public static ConcurrentQueue<string> Errors { get; } = new();

        /// <summary>
        /// Picks an offset for the kind of player that's running.
        /// </summary>
        /// <param name="release">The offset in the release player.</param>
        /// <param name="development">The offset in the development player.</param>
        public static int Select(int release, int development) => isDevelopment ? development : release;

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
            if (IntPtr.Size != 8)
            {
                throw new NotSupportedException("System not supported");
            }

            IntPtr baseAddress = GetModuleHandle("UnityPlayer.dll");

            if (baseAddress == IntPtr.Zero)
            {
                throw new NotSupportedException("Base address is invalid");
            }

            return baseAddress + offset;
        }

        [DllImport("kernel32", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);
    }
}
