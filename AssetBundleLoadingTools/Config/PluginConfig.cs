using System.Runtime.CompilerServices;
using AssetBundleLoadingTools.Models.Shaders;
using UnityEngine.XR.OpenXR;

[assembly: InternalsVisibleTo(IPA.Config.Stores.GeneratedStore.AssemblyVisibilityTarget)]

namespace AssetBundleLoadingTools.Config
{
    internal class PluginConfig
    {
        public virtual bool EnableMultiPassRendering { get; set; } = false;

        public virtual bool EnableLegacyShaderSupport { get; set; } = true;

        public virtual bool EnableLegacyGrabPass { get; set; } = false;

        public virtual bool EnableLegacyLighting { get; set; } = false;

        public virtual bool EnableLegacyShadows { get; set; } = false;

        /// <summary>
        /// Gets the features that the current settings enable, leaving out those that don't apply because something they need is off.
        /// </summary>
        public LegacyShaderFeatures GetLegacyShaderFeatures()
        {
            if (!EnableLegacyShaderSupport) return LegacyShaderFeatures.None;

            return LegacyShaderFeatures.LegacyShaderSupport
                | (EnableLegacyGrabPass ? LegacyShaderFeatures.GrabPass : 0)
                | (EnableLegacyLighting ? LegacyShaderFeatures.Lighting : 0)
                | (EnableLegacyLighting && EnableLegacyShadows ? LegacyShaderFeatures.Shadows : 0);
        }

        public virtual void Changed()
        {
            if (OpenXRSettings.Instance != null && OpenXRLoaderBase.Instance != null)
            {
                OpenXRSettings.Instance.renderMode = EnableMultiPassRendering ? OpenXRSettings.RenderMode.MultiPass : OpenXRSettings.RenderMode.SinglePassInstanced;
            }
        }
    }
}
