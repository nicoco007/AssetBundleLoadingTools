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
                NotifyPropertyChanged(nameof(RequiresRestart));
            }
        }

        // Multi pass rendering isn't included since it applies immediately.
        internal bool RequiresRestart => Plugin.Config.GetLegacyShaderFeatures() != Plugin.StartupLegacyShaderFeatures;

        private void NotifyPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}