using System.Runtime.CompilerServices;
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

        public virtual void Changed()
        {
            if (OpenXRSettings.Instance != null && OpenXRLoaderBase.Instance != null)
            {
                OpenXRSettings.Instance.renderMode = EnableMultiPassRendering ? OpenXRSettings.RenderMode.MultiPass : OpenXRSettings.RenderMode.SinglePassInstanced;
            }
        }
    }
}
