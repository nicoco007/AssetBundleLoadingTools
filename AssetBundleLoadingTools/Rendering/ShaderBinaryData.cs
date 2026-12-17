using System;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Reads the native class of the same name, which has the compiled programs of a shader, compressed. Unity can free it once the shader is created
    /// from them.
    /// </summary>
    /// <remarks>
    /// See TryLoadVariantFromBlob, ShaderBinaryData::GetBlobData, ShaderBinaryData::FinishedLoading, and Shader::CreateFromParsedForm.
    /// </remarks>
    internal readonly unsafe struct ShaderBinaryData
    {
        // In UnityPlayer.dll
        private static readonly int GetBlobDataOffset = UnityPlayer.Select(0x5F5810, 0xC9ED00);
        private static readonly int FinishedLoadingOffset = UnityPlayer.Select(0x5F5AA0, 0xC9E370);

        // Shader
        private static readonly int BinaryDataOffset = UnityPlayer.Select(0x68, 0x78);

        // ShaderBinaryData: the decompressed parts, of which the first starts with the number of programs
        private const int PartsOffset = 0x0;
        private const int PartCountOffset = 0x10;

        private static delegate* unmanaged[Cdecl]<byte*, uint, byte**, uint*, byte> getBlobData;
        private static delegate* unmanaged[Cdecl]<byte*, uint, void> finishedLoading;

        private readonly byte* pointer;

        public delegate void ProgramVisitor(ReadOnlySpan<byte> program);

        /// <param name="shader">The native Shader.</param>
        public ShaderBinaryData(byte* shader)
        {
            pointer = *(byte**)(shader + BinaryDataOffset);
        }

        public static void Install()
        {
            getBlobData = (delegate* unmanaged[Cdecl]<byte*, uint, byte**, uint*, byte>)UnityPlayer.GetAddress(GetBlobDataOffset);
            finishedLoading = (delegate* unmanaged[Cdecl]<byte*, uint, void>)UnityPlayer.GetAddress(FinishedLoadingOffset);
        }

        /// <summary>
        /// Calls a function with each compiled program, with what it uses. Each has one program in a DXBC container.
        /// </summary>
        /// <returns>Whether all the programs could be read.</returns>
        public bool ForEach(ProgramVisitor visitor)
        {
            if (pointer == null || *(long*)(pointer + PartCountOffset) == 0) return false;

            uint count = **(uint**)*(byte**)(pointer + PartsOffset);

            for (uint i = 0; i < count; i++)
            {
                byte* data;
                uint size;
                if (getBlobData(pointer, i, &data, &size) == 0) return false;

                try
                {
                    visitor(new ReadOnlySpan<byte>(data, (int)size));
                }
                finally
                {
                    finishedLoading(pointer, i);
                }
            }

            return true;
        }
    }
}
