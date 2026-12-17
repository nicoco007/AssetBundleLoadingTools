using System.Collections.Generic;
using System.Text;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Reads the native class of the same name, a shader as it was loaded from the file. Unity only keeps it until the shader is created from it.
    /// </summary>
    /// <remarks>
    /// The offsets are from the Transfer functions of each class, for GenerateTypeTreeTransfer, and from the destructors of their vectors.
    /// </remarks>
    internal readonly unsafe struct SerializedShader
    {
        // Shader
        private static readonly int SerializedShaderOffset = UnityPlayer.Select(0x378, 0x398);

        // ShaderLab::SerializedShader
        private const int SubshadersOffset = 0x20;
        private const int SubshaderCountOffset = 0x30;
        private const int SubshaderStride = 0x50;

        // ShaderLab::SerializedSubShader
        private const int PassesOffset = 0x0;
        private const int PassCountOffset = 0x10;
        private const int PassStride = 0x418;

        // ShaderLab::SerializedPass
        private const int TypeOffset = 0x0;
        private const int GrabPassType = 2;
        private const int TextureNameOffset = 0x3A0;

        // core::string: short ones are in it, with the space left in the last byte
        private const int StringLastByte = 0x1F;
        private const int StringOnHeap = 0x40;
        private const int StringSizeOffset = 0x10;

        private readonly byte* pointer;

        /// <param name="shader">The native Shader.</param>
        public SerializedShader(byte* shader)
        {
            pointer = *(byte**)(shader + SerializedShaderOffset);
        }

        /// <summary>
        /// Gets the textures that the GrabPasses of each subshader write to. Those without a name are empty.
        /// </summary>
        /// <returns>The textures of each subshader, or null if the shader isn't there anymore.</returns>
        public List<string>[]? GetGrabPassTextures()
        {
            if (pointer == null) return null;

            byte* subshaders = *(byte**)(pointer + SubshadersOffset);
            long subshaderCount = *(long*)(pointer + SubshaderCountOffset);
            List<string>[] result = new List<string>[subshaderCount];

            for (long i = 0; i < subshaderCount; i++)
            {
                byte* subshader = subshaders + (i * SubshaderStride);
                byte* passes = *(byte**)(subshader + PassesOffset);
                long passCount = *(long*)(subshader + PassCountOffset);
                result[i] = [];

                for (long j = 0; j < passCount; j++)
                {
                    byte* pass = passes + (j * PassStride);
                    if (*(int*)(pass + TypeOffset) != GrabPassType) continue;
                    result[i].Add(ReadString(pass + TextureNameOffset));
                }
            }

            return result;
        }

        private static string ReadString(byte* value)
        {
            byte last = value[StringLastByte];
            return last >= StringOnHeap
                ? Encoding.ASCII.GetString(*(byte**)value, (int)*(long*)(value + StringSizeOffset))
                : Encoding.ASCII.GetString(value, StringLastByte - last);
        }
    }
}
