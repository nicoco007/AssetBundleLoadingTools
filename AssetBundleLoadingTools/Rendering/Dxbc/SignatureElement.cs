namespace AssetBundleLoadingTools.Rendering.Dxbc
{
    /// <summary>
    /// A value that goes in or out of a shader.
    /// </summary>
    internal class SignatureElement(string name, uint index, uint systemValue, uint componentType, uint register, uint mask)
    {
        public string Name { get; } = name;

        public uint Index { get; } = index;

        public uint SystemValue { get; } = systemValue;

        public uint ComponentType { get; } = componentType;

        public uint Register { get; } = register;

        public uint Mask { get; } = mask;
    }
}
