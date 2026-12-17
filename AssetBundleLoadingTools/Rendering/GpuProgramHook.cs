using System;
using System.Runtime.InteropServices;
using System.Threading;
using MonoMod.RuntimeDetour;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Changes shaders when Unity is about to give them to Direct3D 11, which is the last time that the names of their constants are available.
    /// </summary>
    /// <remarks>
    /// See ShaderLab::SubProgram::Compile, CreateGpuProgram, and DecodeShader.
    /// </remarks>
    internal static unsafe class GpuProgramHook
    {
        // In UnityPlayer.dll
        private static readonly int CreateGpuProgramOffset = UnityPlayer.Select(0x6F0730, 0xFEF1D0);

        // CreateGpuProgramOutput
        private const int ParametersOffset = 0x30;

        // GpuProgram
        private const int FailedOffset = 0x14;

        private const uint DxbcMagic = 0x43425844;
        private const int DxbcSizeOffset = 24;
        private const int DxbcHeaderSize = 32;

        private static NativeHook? hook;
        private static int patchedCount;
        private static int failedCount;

        private delegate byte* CreateGpuProgramDelegate(int type, ByteVector* source, byte* output);

        private delegate byte* CreateGpuProgramHook(CreateGpuProgramDelegate original, int type, ByteVector* source, byte* output);

        public static int PatchedCount => patchedCount;

        public static int FailedCount => failedCount;

        public static void Install() => hook = UnityPlayer.Hook(CreateGpuProgramOffset, (CreateGpuProgramHook)CreateGpuProgram);

        public static void Uninstall() => hook?.Dispose();

        private static byte* CreateGpuProgram(CreateGpuProgramDelegate original, int type, ByteVector* source, byte* output)
        {
            byte[]? patched = null;

            // This is called by native code, so nothing can be thrown from here
            try
            {
                patched = Patch(source, new GpuProgramParameters(output + ParametersOffset));
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref failedCount);
                UnityPlayer.Errors.Enqueue($"Shader left unchanged: {ex}");
            }

            if (patched != null)
            {
                fixed (byte* pointer = patched)
                {
                    // Unity makes its own copy
                    ByteVector patchedSource = *source;
                    patchedSource.Data = pointer;
                    patchedSource.Size = patched.Length;

                    byte* program = original(type, &patchedSource, output);

                    if (program != null && program[FailedOffset] == 0)
                    {
                        Interlocked.Increment(ref patchedCount);
                        return program;
                    }

                    // The program that failed is never freed, but this shouldn't happen
                    Interlocked.Increment(ref failedCount);
                    UnityPlayer.Errors.Enqueue("Shader left unchanged: Direct3D rejected the new code");
                }
            }

            return original(type, source, output);
        }

        private static byte[]? Patch(ByteVector* source, GpuProgramParameters parameters)
        {
            if (source->Size < 1) return null;

            // Unity puts a header before the code, and its size depends on the version
            int headerSize = source->Data[0] switch { 0 => 1, 1 => 6, 2 => 38, _ => throw new NotSupportedException("Unknown shader header") };
            byte* code = source->Data + headerSize;
            long available = source->Size - headerSize;
            if (available < DxbcHeaderSize || *(uint*)code != DxbcMagic) return null;

            uint size = *(uint*)(code + DxbcSizeOffset);
            if (size > available) return null;

            byte[] bytes = new byte[size];
            Marshal.Copy((IntPtr)code, bytes, 0, bytes.Length);
            if (LegacyShaderPatcher.Patch(bytes, parameters) is not { } patched) return null;

            byte[] result = new byte[headerSize + patched.Length];
            Marshal.Copy((IntPtr)source->Data, result, 0, headerSize);
            patched.CopyTo(result, headerSize);

            return result;
        }

        /// <summary>
        /// core::vector.
        /// </summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct ByteVector
        {
            public byte* Data;
            public long Label;
            public long Size;
            public long Capacity;
        }
    }
}
