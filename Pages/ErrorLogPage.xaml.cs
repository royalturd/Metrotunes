using System;
using System.Collections.Generic;
using MetroTunes.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Security.ExchangeActiveSyncProvisioning;
using Windows.Storage;
using Windows.System;
using Windows.System.Profile;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace MetroTunes
{
    /// <summary>
    /// Shows the cleaned error log and hands it on: through Windows' share screen, or copied for a new
    /// issue on GitHub. What is sent is what the page shows; the app itself sends nothing.
    /// </summary>
    public sealed partial class ErrorLogPage : Page
    {
        private const string IssueUrl = "https://github.com/royalturd/Metrotunes/issues/new?body=";
        private const string IssueBody = "**What went wrong?**\n\n\n**Error log** (it is copied: paste it below)\n\n";
        private const int MaxChars = 20000;     // an issue holds about 65,000

        private string _report;
        private StorageFile _file;

        public ErrorLogPage()
        {
            InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            DataTransferManager.GetForCurrentView().DataRequested += OnDataRequested;
            PhoneText.Text = Phone();
            var entries = LogReport.Entries(await ErrorLog.ReadAsync(), MaxChars);
            EntryList.ItemsSource = entries;
            EmptyText.Visibility = Ui.Show(entries.Count == 0);
            _report = LogReport.Compose(PhoneText.Text, entries);
            ShareButton.IsEnabled = ReportButton.IsEnabled = true;
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            DataTransferManager.GetForCurrentView().DataRequested -= OnDataRequested;
        }

        // Not the phone's own name (FriendlyName): people put theirs in it.
        private static string Phone()
        {
            var d = new EasClientDeviceInformation();
            ulong v = 0;
            ulong.TryParse(AnalyticsInfo.VersionInfo.DeviceFamilyVersion, out v);
            return "metrotunes " + Updates.Installed.ToString(3) + ", " + d.SystemManufacturer + " " + d.SystemProductName
                + ", windows " + (v >> 48 & 0xFFFF) + "." + (v >> 32 & 0xFFFF) + "." + (v >> 16 & 0xFFFF) + "." + (v & 0xFFFF);
        }

        private async void Share_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _file = await ApplicationData.Current.TemporaryFolder.CreateFileAsync("metrotunes-log.txt", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(_file, _report);
                DataTransferManager.ShowShareUI();
            }
            catch (Exception ex)
            {
                ErrorLog.Append(ex);
                Status("couldn't open the share screen.");
            }
        }

        private void OnDataRequested(DataTransferManager sender, DataRequestedEventArgs e)
        {
            if (_file == null) return;
            e.Request.Data.Properties.Title = "metrotunes error log";
            // A list of the interface itself: .NET Native can't pass a StorageFile[] here.
            e.Request.Data.SetStorageItems(new List<IStorageItem> { _file });
        }

        private async void Report_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var data = new DataPackage();
                data.SetText(_report);
                Clipboard.SetContent(data);
                Status("copied. paste it into the issue on github. issues are public.");
                if (!await Launcher.LaunchUriAsync(new Uri(IssueUrl + Uri.EscapeDataString(IssueBody))))
                    Status("copied, but the browser didn't open.");
            }
            catch (Exception ex)
            {
                ErrorLog.Append(ex);
                Status("couldn't copy the log.");
            }
        }

        private void Status(string text)
        {
            StatusText.Text = text;
            StatusText.Visibility = Visibility.Visible;
        }
    }
}
