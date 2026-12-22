using System;
using MetroTunes.Core;
using MetroTunes.Services;
using Windows.ApplicationModel;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace MetroTunes
{
    /// <summary>All settings in one place; audio and account open their own pages.</summary>
    public sealed partial class SettingsPage : Page
    {
        private bool _loading = true;   // controls fire changes while the page fills

        public SettingsPage()
        {
            InitializeComponent();
            foreach (var secs in Screensaver.DelayChoices)
                DelayBox.Items.Add(Screensaver.DelayText(TimeSpan.FromSeconds(secs)));
            var v = Package.Current.Id.Version;
            VersionText.Text = "metrotunes " + v.Major + "." + v.Minor + "." + v.Build;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _loading = true;
            ScreensaverSwitch.IsOn = Screensaver.Enabled;
            DelayBox.IsEnabled = Screensaver.Enabled;
            DelayBox.SelectedIndex = Array.IndexOf(Screensaver.DelayChoices, (int)Screensaver.IdleDelay.TotalSeconds);
            LockArtSwitch.IsOn = LockScreenArt.Enabled;
            BlurSwitch.IsOn = Backdrop.Blur;
            LocalSwitch.IsOn = LocalMusic.Allowed;
            AccountButton.Content = Google.SignedIn ? "signed in" : "sign in";
            _loading = false;
        }

        private void Audio_Click(object sender, RoutedEventArgs e) => Nav.Go(typeof(AudioSettingsPage));
        private void Account_Click(object sender, RoutedEventArgs e) => Nav.Go(typeof(SignInPage));

        private void Screensaver_Toggled(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            Screensaver.Enabled = ScreensaverSwitch.IsOn;
            DelayBox.IsEnabled = ScreensaverSwitch.IsOn;
        }

        private void Delay_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || DelayBox.SelectedIndex < 0) return;
            Screensaver.IdleDelay = TimeSpan.FromSeconds(Screensaver.DelayChoices[DelayBox.SelectedIndex]);
        }

        private void LockArt_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_loading) LockScreenArt.Enabled = LockArtSwitch.IsOn;
        }

        // Home and the player re-apply their backdrop when they are shown again.
        private void Blur_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_loading) Backdrop.Blur = BlurSwitch.IsOn;
        }

        private void Local_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_loading) LocalMusic.Allowed = LocalSwitch.IsOn;
        }
    }
}
