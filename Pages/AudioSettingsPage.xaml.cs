using System;
using MetroTunes.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace MetroTunes
{
    /// <summary>Stream quality per connection (AudioQuality), as MixRadio's audio settings page.</summary>
    public sealed partial class AudioSettingsPage : Page
    {
        private bool _loading = true;   // controls fire changes while the page builds

        public AudioSettingsPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _loading = true;
            WifiSwitch.IsOn = AudioQuality.HighOnWifi;
            CellSwitch.IsOn = AudioQuality.HighOnCellular;
            GaplessSwitch.IsOn = MetroTunes.Services.PlaybackSettings.Gapless;
            CrossfadeSlider.Value = MetroTunes.Services.PlaybackSettings.CrossfadeSeconds;
            PaintCrossfade();
            _loading = false;
        }

        private void Wifi_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_loading) AudioQuality.HighOnWifi = WifiSwitch.IsOn;
        }

        private void Gapless_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_loading) MetroTunes.Services.PlaybackSettings.Gapless = GaplessSwitch.IsOn;
        }

        private void Crossfade_Changed(object sender, Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (!_loading) MetroTunes.Services.PlaybackSettings.CrossfadeSeconds = (int)Math.Round(e.NewValue);
            PaintCrossfade();
        }

        private void PaintCrossfade()
        {
            if (CrossfadeText == null) return;
            var s = (int)Math.Round(CrossfadeSlider.Value);
            CrossfadeText.Text = s == 0 ? "off" : s + " s";
        }

        private void Cell_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_loading) AudioQuality.HighOnCellular = CellSwitch.IsOn;
        }
    }
}
