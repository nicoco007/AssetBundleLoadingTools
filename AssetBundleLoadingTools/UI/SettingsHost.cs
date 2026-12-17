using BeatSaberMarkupLanguage.Settings;
using System;
using System.ComponentModel;
using Zenject;

namespace AssetBundleLoadingTools.UI
{
    internal class SettingsHost : IInitializable, IDisposable, INotifyPropertyChanged
    {
        private readonly BSMLSettings bsmlSettings;

        private SettingsHost(BSMLSettings bsmlSettings)
        {
            this.bsmlSettings = bsmlSettings;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public void Initialize()
        {
            bsmlSettings.AddSettingsMenu("Asset Bundles", "AssetBundleLoadingTools.UI.Settings.bsml", this);
        }

        public void Dispose()
        {
            bsmlSettings.RemoveSettingsMenu(this);
        }

        internal bool EnableMultiPassRendering
        {
            get => Plugin.Config.EnableMultiPassRendering;
            set => Plugin.Config.EnableMultiPassRendering = value;
        }

        internal bool EnableLegacyShaderSupport
        {
            get => Plugin.Config.EnableLegacyShaderSupport;
            set
            {
                Plugin.Config.EnableLegacyShaderSupport = value;
                NotifyPropertyChanged(nameof(LegacyFeaturesInteractable));
                NotifyPropertyChanged(nameof(LegacyShadowsInteractable));
                NotifyPropertyChanged(nameof(EnableLegacyGrabPass));
                NotifyPropertyChanged(nameof(EnableLegacyLighting));
                NotifyPropertyChanged(nameof(EnableLegacyShadows));
                NotifyPropertyChanged(nameof(RequiresRestart));
            }
        }

        // The toggles below show as off while they don't apply, but the saved settings are kept so they come back when they apply again.
        internal bool EnableLegacyGrabPass
        {
            get => LegacyFeaturesInteractable && Plugin.Config.EnableLegacyGrabPass;
            set
            {
                if (!LegacyFeaturesInteractable) return;

                Plugin.Config.EnableLegacyGrabPass = value;
                NotifyPropertyChanged(nameof(RequiresRestart));
            }
        }

        internal bool EnableLegacyLighting
        {
            get => LegacyFeaturesInteractable && Plugin.Config.EnableLegacyLighting;
            set
            {
                if (!LegacyFeaturesInteractable) return;

                Plugin.Config.EnableLegacyLighting = value;
                NotifyPropertyChanged(nameof(LegacyShadowsInteractable));
                NotifyPropertyChanged(nameof(EnableLegacyShadows));
                NotifyPropertyChanged(nameof(RequiresRestart));
            }
        }

        internal bool EnableLegacyShadows
        {
            get => LegacyShadowsInteractable && Plugin.Config.EnableLegacyShadows;
            set
            {
                if (!LegacyShadowsInteractable) return;

                Plugin.Config.EnableLegacyShadows = value;
                NotifyPropertyChanged(nameof(RequiresRestart));
            }
        }

        internal bool LegacyFeaturesInteractable => Plugin.Config.EnableLegacyShaderSupport;

        internal bool LegacyShadowsInteractable => LegacyFeaturesInteractable && Plugin.Config.EnableLegacyLighting;

        // Multi pass rendering isn't included since it applies immediately.
        internal bool RequiresRestart => Plugin.Config.GetLegacyShaderFeatures() != Plugin.StartupLegacyShaderFeatures;

        private void NotifyPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}