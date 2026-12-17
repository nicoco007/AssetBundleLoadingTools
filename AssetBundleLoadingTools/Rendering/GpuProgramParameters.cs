namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Reads the native class of the same name, which has the names of what a compiled shader uses and where the shader expects it.
    /// </summary>
    /// <remarks>
    /// See D3D11CommonShader::ApplyGpuProgram, GpuProgramParameters::AddTextureParam, and the constructor of GpuProgramParameters::ConstantBuffer.
    /// </remarks>
    internal readonly unsafe struct GpuProgramParameters(byte* pointer)
    {
        private const int TexturesOffset = 0x30;
        private const int ConstantBuffersOffset = 0xB0;

        // core::vector
        private const int VectorSizeOffset = 0x10;

        // Everything starts with the name
        private const int TextureSize = 0x14;
        private const int TextureSlotOffset = 0x4;
        private const int ConstantBufferSize = 0x68;
        private const int ConstantBufferValuesOffset = 0x8;
        private const int ConstantBufferSlotOffset = 0x4C;
        private const int ValueSize = 0x14;
        private const int ValuePositionOffset = 0x4;

        private const int RowSize = 16;

        /// <param name="name">The name from <see cref="UnityEngine.Shader.PropertyToID"/>.</param>
        public uint? GetTextureSlot(int name) => GetSlot(Find(pointer + TexturesOffset, TextureSize, name), TextureSlotOffset);

        /// <param name="name">The name from <see cref="UnityEngine.Shader.PropertyToID"/>.</param>
        public uint? GetConstantBufferSlot(int name) => GetSlot(Find(pointer + ConstantBuffersOffset, ConstantBufferSize, name), ConstantBufferSlotOffset);

        /// <summary>
        /// Gets the first row of a value in a constant buffer.
        /// </summary>
        /// <param name="constantBuffer">The name of the constant buffer from <see cref="UnityEngine.Shader.PropertyToID"/>.</param>
        /// <param name="name">The name of the value from <see cref="UnityEngine.Shader.PropertyToID"/>.</param>
        public uint? GetRow(int constantBuffer, int name)
        {
            byte* buffer = Find(pointer + ConstantBuffersOffset, ConstantBufferSize, constantBuffer);
            byte* value = buffer != null ? Find(buffer + ConstantBufferValuesOffset, ValueSize, name) : null;
            if (value == null) return null;

            int position = *(int*)(value + ValuePositionOffset);
            return position >= 0 && position % RowSize == 0 ? (uint)(position / RowSize) : null;
        }

        private static uint? GetSlot(byte* item, int offset) => item != null && *(int*)(item + offset) >= 0 ? *(uint*)(item + offset) : null;

        private static byte* Find(byte* vector, int itemSize, int name)
        {
            byte* items = *(byte**)vector;
            long count = *(long*)(vector + VectorSizeOffset);

            for (long i = 0; i < count; i++)
            {
                byte* item = items + (i * itemSize);
                if (*(int*)item == name) return item;
            }

            return null;
        }
    }
}
