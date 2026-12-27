using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using MetroTunes.Core;
using Windows.Storage;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace MetroTunes
{
    /// <summary>What a newer version brings, and a button that saves its files. Parameter: the Release.</summary>
    public sealed partial class UpdatePage : Page
    {
        private Release _release;
        private CancellationTokenSource _cts;
        private StorageFolder _folder;      // where the files are, once saved: the button opens it then

        public UpdatePage()
        {
            InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _release = (Release)e.Parameter;
            VersionText.Text = _release.Name;
            DateText.Text = (_release.Date.HasValue
                ? _release.Date.Value.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.InvariantCulture) + ". " : "")
                + "you have " + Updates.Installed.ToString(3);
            ChangesList.ItemsSource = _release.Changes;
            double mb = _release.Files.Sum(f => (double)f.Size) / (1024 * 1024);
            StatusText.Text = "saves " + _release.Files.Count + " files (" + mb.ToString("0.0", CultureInfo.InvariantCulture)
                + " MB) to your downloads folder. you install them from there.";
            var saved = await Updates.SavedAsync(_release);
            if (saved != null && _cts == null) ShowSaved(saved);
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _cts?.Cancel();
        }

        private void ShowSaved(StorageFolder folder)
        {
            _folder = folder;
            StatusText.Text = "saved to " + folder.Path + ". tap the metrotunes file there to install it.";
            DownloadButton.Content = "open folder";
        }

        private async void OpenFolder()
        {
            bool opened = false;
            try { opened = await Launcher.LaunchFolderAsync(_folder); }
            catch (Exception ex) { ErrorLog.Append(ex); }
            if (!opened) StatusText.Text = "couldn't open the folder. open file explorer and go to " + _folder.Path + ".";
        }

        private async void Download_Click(object sender, RoutedEventArgs e)
        {
            if (_folder != null) { OpenFolder(); return; }
            if (_cts != null) return;
            var cts = _cts = new CancellationTokenSource();
            DownloadButton.IsEnabled = SkipButton.IsEnabled = false;
            Progress.Maximum = _release.Files.Count;
            Progress.Value = 0;
            Progress.Visibility = Visibility.Visible;
            try
            {
                var folder = await Updates.DownloadAsync(_release, i =>
                {
                    Progress.Value = i;
                    StatusText.Text = "downloading " + (i + 1) + " of " + _release.Files.Count + "...";
                }, cts.Token);
                ShowSaved(folder);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { }   // left the page
            catch (Exception ex)
            {
                ErrorLog.Append(ex);
                StatusText.Text = Ui.Offline() || Ui.IsNetwork(ex)
                    ? "you're offline. check your connection, then try again."
                    : "couldn't download the update. try again later.";
            }
            _cts = null;
            Progress.Visibility = Visibility.Collapsed;
            DownloadButton.IsEnabled = SkipButton.IsEnabled = true;
        }

        private void Skip_Click(object sender, RoutedEventArgs e)
        {
            Updates.Skip(_release);
            Nav.Back();
        }
    }
}
