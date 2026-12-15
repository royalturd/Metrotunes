using MetroTunes.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace MetroTunes
{
    /// <summary>Stream quality per connection (AudioQuality), as MixRadio's audio settings page.</summary>
    public sealed partial class AudioSettingsPage : Page
    {
        private bool _loading;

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
            _loading = false;
        }

        private void Wifi_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_loading) AudioQuality.HighOnWifi = WifiSwitch.IsOn;
        }

        private void Cell_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_loading) AudioQuality.HighOnCellular = CellSwitch.IsOn;
        }
    }
}
