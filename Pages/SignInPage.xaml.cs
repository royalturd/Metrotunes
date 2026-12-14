using System;
using System.Diagnostics;
using System.Threading;
using MetroTunes.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace MetroTunes
{
    /// <summary>Google device-flow sign-in, OAuth client entry, sign-out.</summary>
    public sealed partial class SignInPage : Page
    {
        private CancellationTokenSource _cts;
        private bool _editingClient;

        public SignInPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            Refresh();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            CancelPolling();
        }

        private void CancelPolling()
        {
            var c = _cts;
            _cts = null;
            if (c != null)
            {
                try { c.Cancel(); } catch (ObjectDisposedException) { }
            }
        }

        private void Refresh()
        {
            bool configured = false, signedIn = false;
            try
            {
                configured = Google.IsConfigured;
                signedIn = Google.SignedIn;
            }
            catch (Exception ex) { Debug.WriteLine("SignInPage: " + ex.Message); }

            bool showClient = !configured || _editingClient;
            ClientPanel.Visibility = Ui.Show(showClient);
            CancelClientButton.Visibility = Ui.Show(configured);
            SignedOutPanel.Visibility = Ui.Show(!showClient && !signedIn && _cts == null);
            CodePanel.Visibility = Ui.Show(!showClient && _cts != null);
            SignedInPanel.Visibility = Ui.Show(!showClient && signedIn && _cts == null);
            Heading.Text = showClient ? "google client" : (signedIn ? "account" : "sign in");

            if (showClient)
            {
                ClientIdBox.Text = SafeGet(() => Google.ClientId);
                ClientSecretBox.Password = SafeGet(() => Google.ClientSecret);
            }
        }

        private static string SafeGet(Func<string> f)
        {
            try { return f() ?? ""; } catch { return ""; }
        }

        private void ShowError(string message)
        {
            ErrorText.Text = message ?? "";
            ErrorText.Visibility = Ui.Show(!string.IsNullOrEmpty(message));
        }

        private async void SaveClient_Click(object sender, RoutedEventArgs e)
        {
            var id = (ClientIdBox.Text ?? "").Trim();
            var secret = (ClientSecretBox.Password ?? "").Trim();
            if (id.Length == 0 || secret.Length == 0)
            {
                ShowError("enter both the client id and the client secret.");
                return;
            }
            ShowError(null);
            try
            {
                // Tokens belong to a client: switching clients signs out of the old one.
                if (Google.SignedIn && id != SafeGet(() => Google.ClientId))
                {
                    Busy.Visibility = Visibility.Visible;
                    try { await Google.SignOutAsync(); }
                    catch (Exception ex) { Debug.WriteLine("sign out on client change: " + ex.Message); }
                }
                Google.ClientId = id;
                Google.ClientSecret = secret;
                _editingClient = false;
            }
            catch (Exception ex)
            {
                ShowError("couldn't save. " + ex.Message);
            }
            finally
            {
                Busy.Visibility = Visibility.Collapsed;
            }
            Refresh();
        }

        private void CancelClient_Click(object sender, RoutedEventArgs e)
        {
            _editingClient = false;
            ShowError(null);
            Refresh();
        }

        private void ChangeClient_Click(object sender, RoutedEventArgs e)
        {
            _editingClient = true;
            ShowError(null);
            Refresh();
        }

        private async void SignIn_Click(object sender, RoutedEventArgs e)
        {
            if (_cts != null) return;
            ShowError(null);
            var cts = new CancellationTokenSource();
            _cts = cts;
            Busy.Visibility = Visibility.Visible;
            try
            {
                var dc = await Google.StartSignInAsync();
                if (cts.IsCancellationRequested) return;
                CodeText.Text = dc.UserCode ?? "";
                var url = string.IsNullOrEmpty(dc.VerificationUrl) ? "google.com/device"
                    : dc.VerificationUrl.Replace("https://", "").Replace("http://", "").TrimEnd('/');
                CodeHint.Text = "go to " + url + " on another device and enter this code:";
                Refresh();
                Busy.Visibility = Visibility.Collapsed;

                await Google.FinishSignInAsync(dc, cts.Token);
                if (cts.IsCancellationRequested) return;
                _cts = null;
                if (Frame.CanGoBack) Frame.GoBack();
                else Refresh();
            }
            catch (OperationCanceledException)
            {
                // Our own cancel (navigated away / cancel button) needs nothing; any other is a timeout.
                if (!cts.IsCancellationRequested)
                {
                    if (_cts == cts) _cts = null;
                    Refresh();
                    ShowError("sign in timed out. try again.");
                }
            }
            catch (Exception ex)
            {
                if (!cts.IsCancellationRequested)
                {
                    Debug.WriteLine("sign in: " + ex);
                    if (_cts == cts) _cts = null;
                    Refresh();
                    ShowError("sign in failed. " + ex.Message);
                }
            }
            finally
            {
                if (_cts == cts && cts.IsCancellationRequested) _cts = null;
                Busy.Visibility = Visibility.Collapsed;
                cts.Dispose();
            }
        }

        private void CancelSignIn_Click(object sender, RoutedEventArgs e)
        {
            CancelPolling();
            Refresh();
        }

        private async void SignOut_Click(object sender, RoutedEventArgs e)
        {
            ShowError(null);
            Busy.Visibility = Visibility.Visible;
            try { await Google.SignOutAsync(); }
            catch (Exception ex) { ShowError("sign out failed. " + ex.Message); }
            finally { Busy.Visibility = Visibility.Collapsed; }
            Refresh();
        }
    }
}
