using System;
using MetroTunes.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace MetroTunes
{
    /// <summary>The version, looking for updates, and the way to the error log.</summary>
    public sealed partial class AboutPage : Page
    {
        private bool _loading = true;   // the switch fires while the page fills

        public AboutPage()
        {
            InitializeComponent();
            VersionText.Text = "metrotunes " + Updates.Installed.ToString(3);
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _loading = true;
            UpdatesSwitch.IsOn = Updates.Enabled;
            _loading = false;
        }

        private void Updates_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_loading) Updates.Enabled = UpdatesSwitch.IsOn;
        }

        private async void CheckNow_Click(object sender, RoutedEventArgs e)
        {
            CheckButton.IsEnabled = false;
            Status("checking...");
            try
            {
                var r = await Updates.CheckAsync();
                Status(r.IsNewer ? r.Name + " is out." : "up to date.");
                if (r.IsNewer && Frame?.Content == this) Nav.Go(typeof(UpdatePage), r);
            }
            catch (Exception ex)
            {
                ErrorLog.Append(ex);
                Status(Ui.Offline() || Ui.IsNetwork(ex) ? "you're offline, so it couldn't check." : "couldn't check right now.");
            }
            CheckButton.IsEnabled = true;
        }

        private void Status(string text)
        {
            CheckText.Text = text;
            CheckText.Visibility = Visibility.Visible;
        }

        private void ErrorLog_Click(object sender, RoutedEventArgs e) => Nav.Go(typeof(ErrorLogPage));
    }
}
