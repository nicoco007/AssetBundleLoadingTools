namespace AssetBundleLoadingTools.Models.Shaders
{
    /// <summary>
    /// What a shader, or all the shaders of a <see cref="UnityEngine.GameObject"/>, need from legacy shader support. This is found when shaders are loaded.
    /// </summary>
    /// <remarks>
    /// The default value is for shaders that don't need legacy shader support.
    /// </remarks>
    public record struct LegacyShaderInfo
    {
        internal LegacyShaderInfo(LegacyShaderFeatures requiredFeatures, LegacyShaderFeatures enabledFeatures, bool isPatched)
        {
            RequiredFeatures = requiredFeatures;
            MissingFeatures = requiredFeatures & ~enabledFeatures;
            IsPatched = isPatched;
        }

        /// <summary>
        /// Gets whether a shader was made for the built-in render pipeline and needs legacy shader support to be drawn correctly.
        /// </summary>
        public bool IsLegacy => RequiredFeatures != LegacyShaderFeatures.None;

        /// <summary>
        /// Gets what the shaders need to look like they did in the built-in render pipeline. <see cref="LegacyShaderFeatures.None"/> if none are legacy.
        /// </summary>
        public LegacyShaderFeatures RequiredFeatures { get; }

        /// <summary>
        /// Gets what the shaders need that is turned off. Changes to the settings only apply after restarting the game.
        /// </summary>
        public LegacyShaderFeatures MissingFeatures { get; }

        /// <summary>
        /// Gets whether AssetBundleLoadingTools changed the legacy shaders so they can be drawn, which it does to all of them while legacy shader support
        /// is turned on. Their programs are changed when Unity first uses them.
        /// </summary>
        public bool IsPatched { get; }

        /// <summary>
        /// Gets whether the shaders work as intended: none are legacy, or they were changed and everything they need is turned on.
        /// </summary>
        public bool IsSupported => !IsLegacy || (IsPatched && MissingFeatures == LegacyShaderFeatures.None);
    }
}
