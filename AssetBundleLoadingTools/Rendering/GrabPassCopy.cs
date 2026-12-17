namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// A GrabPass whose copy is made before the pass after it, see <see cref="LegacyGrabCopy"/>.
    /// </summary>
    internal readonly struct GrabPassCopy
    {
        public GrabPassCopy(int name, bool isNamed)
        {
            Name = name;
            IsNamed = isNamed;
        }

        /// <summary>The name of the texture.</summary>
        public int Name { get; }

        /// <summary>Whether the shader gave it a name, so it's only copied for the first object that uses it.</summary>
        public bool IsNamed { get; }
    }
}
