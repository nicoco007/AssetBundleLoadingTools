using System;

namespace AssetBundleLoadingTools.Models.Shaders
{
    /// <summary>
    /// The parts of legacy shader support, which makes shaders made for the built-in render pipeline work. Each matches a setting of AssetBundleLoadingTools.
    /// </summary>
    [Flags]
    public enum LegacyShaderFeatures
    {
        /// <summary>
        /// Nothing.
        /// </summary>
        None = 0,

        /// <summary>
        /// Legacy shader support itself, which the others need. It draws all the passes of shaders made for the built-in render pipeline, in both eyes.
        /// </summary>
        LegacyShaderSupport = 1 << 0,

        /// <summary>
        /// GrabPass, which gives shaders what's behind them on the screen.
        /// </summary>
        GrabPass = 1 << 1,

        /// <summary>
        /// Lighting from Unity's lights, like in the built-in render pipeline.
        /// </summary>
        Lighting = 1 << 2,
    }
}
