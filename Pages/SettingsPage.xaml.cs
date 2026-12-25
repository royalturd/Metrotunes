using System;
using MetroTunes.Core;
using MetroTunes.Services;
using Windows.ApplicationModel;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace MetroTunes
{
    /// <summary>
    /// All settings on one page. Parameter SignIn starts signing in at once; Audio scrolls to the
    /// audio section.
    /// </summary>
    public sealed partial class SettingsPage : Page
    {
        public const string SignIn = "signin", Audio = "audio";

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
            SaverLyricsSwitch.IsOn = Screensaver.ShowLyrics;
            SaverLyricsSwitch.IsEnabled = Screensaver.Enabled;
            LockArtSwitch.IsOn = LockScreenArt.Enabled;
            BlurSwitch.IsOn = Backdrop.Blur;
            LocalSwitch.IsOn = LocalMusic.Allowed;
            MusicOnlySwitch.IsOn = Google.LikedMusicOnly;
            WifiSwitch.IsOn = AudioQuality.HighOnWifi;
            CellSwitch.IsOn = AudioQuality.HighOnCellular;
            GaplessSwitch.IsOn = PlaybackSettings.Gapless;
            CrossfadeSlider.Value = PlaybackSettings.CrossfadeSeconds;
            PaintCrossfade();
            _loading = false;

            bool fresh = e.NavigationMode != NavigationMode.Back;
            Account.Open(fresh && e.Parameter as string == SignIn);
            if (fresh && e.Parameter as string == Audio) Loaded += ScrollToAudio;
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            Account.Close();
        }

        private void ScrollToAudio(object sender, RoutedEventArgs e)
        {
            Loaded -= ScrollToAudio;
            UpdateLayout();
            var y = AudioHeader.TransformToVisual(Sections).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            Scroller.ChangeView(null, y, null, true);
        }

        // My music loads the liked songs again when home is shown.
        private void MusicOnly_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_loading) Google.LikedMusicOnly = MusicOnlySwitch.IsOn;
        }

        private void Wifi_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_loading) AudioQuality.HighOnWifi = WifiSwitch.IsOn;
        }

        private void Cell_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_loading) AudioQuality.HighOnCellular = CellSwitch.IsOn;
        }

        private void Gapless_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_loading) PlaybackSettings.Gapless = GaplessSwitch.IsOn;
        }

        private void Crossfade_Changed(object sender, Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (!_loading) PlaybackSettings.CrossfadeSeconds = (int)Math.Round(e.NewValue);
            PaintCrossfade();
        }

        private void PaintCrossfade()
        {
            if (CrossfadeText == null) return;   // the slider fires while the page builds
            var s = (int)Math.Round(CrossfadeSlider.Value);
            CrossfadeText.Text = s == 0 ? "off" : s + " s";
        }

        private void SaverLyrics_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_loading) Screensaver.ShowLyrics = SaverLyricsSwitch.IsOn;
        }

        private void Screensaver_Toggled(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            Screensaver.Enabled = ScreensaverSwitch.IsOn;
            DelayBox.IsEnabled = ScreensaverSwitch.IsOn;
            SaverLyricsSwitch.IsEnabled = ScreensaverSwitch.IsOn;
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
