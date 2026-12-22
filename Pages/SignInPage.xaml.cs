using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using MetroTunes.Core;
using Windows.Graphics.Display;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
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
            // Nothing to fill in: go straight to the QR code.
            if (e.NavigationMode != NavigationMode.Back && SignedOutPanel.Visibility == Visibility.Visible) StartSignIn();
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
            // With a built-in client there is nothing to change, unless an own client is in use.
            ChangeClientOut.Visibility = ChangeClientIn.Visibility =
                Ui.Show(!Google.HasBuiltInClient || Google.HasCustomClient);
            Heading.Text = showClient ? "google client" : (signedIn ? "account" : "sign in");

            if (showClient)
            {
                // Only what the user typed in; the built-in client is never shown.
                bool custom = Google.HasCustomClient;
                ClientIdBox.Text = custom ? SafeGet(() => Google.ClientId) : "";
                ClientSecretBox.Password = custom ? SafeGet(() => Google.ClientSecret) : "";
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
            // Both empty goes back to the built-in client, when there is one.
            bool useBuiltIn = id.Length == 0 && secret.Length == 0 && Google.HasBuiltInClient;
            if (!useBuiltIn && (id.Length == 0 || secret.Length == 0))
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

        private void SignIn_Click(object sender, RoutedEventArgs e) => StartSignIn();

        /// <summary>Gets a device code, shows it with the QR code, and waits for the user to approve.</summary>
        private async void StartSignIn()
        {
            if (_cts != null) return;
            ShowError(null);
            var cts = new CancellationTokenSource();
            _cts = cts;
            Busy.Visibility = Visibility.Visible;
            SignedOutPanel.Visibility = Visibility.Collapsed;
            try
            {
                var dc = await Google.StartSignInAsync();
                if (cts.IsCancellationRequested) return;
                CodeText.Text = dc.UserCode ?? "";
                var url = string.IsNullOrEmpty(dc.VerificationUrl) ? "google.com/device"
                    : dc.VerificationUrl.Replace("https://", "").Replace("http://", "").TrimEnd('/');
                CodeHint.Text = "no camera? go to " + url + " on any device and enter the code there.";
                ShowQr(string.IsNullOrEmpty(dc.VerificationUrl) ? "https://www.google.com/device" : dc.VerificationUrl);
                Refresh();
                Busy.Visibility = Visibility.Collapsed;

                await Google.FinishSignInAsync(dc, cts.Token);
                if (cts.IsCancellationRequested) return;
                _cts = null;
                if (!Nav.Back()) Refresh();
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
                    ErrorLog.Append(ex);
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

        /// <summary>
        /// Draws text as a QR code (black on white, 4-module quiet zone) at whole raw pixels per
        /// module, so it stays sharp for a camera. Hidden if the text can't be encoded.
        /// </summary>
        private void ShowQr(string text)
        {
            try
            {
                var qr = QrCode.EncodeText(text);
                double raw = 1;
                try { raw = DisplayInformation.GetForCurrentView().RawPixelsPerViewPixel; } catch { }
                if (raw <= 0) raw = 1;
                int modules = qr.Size + 8;
                int px = Math.Max(2, (int)(200 * raw / modules));   // about 200 view px wide
                int side = modules * px;

                var buf = new byte[side * side * 4];
                for (int y = 0; y < side; y++)
                    for (int x = 0; x < side; x++)
                    {
                        byte v = qr[x / px - 4, y / px - 4] ? (byte)0 : (byte)255;
                        int i = (y * side + x) * 4;
                        buf[i] = buf[i + 1] = buf[i + 2] = v;
                        buf[i + 3] = 255;
                    }
                var wb = new WriteableBitmap(side, side);
                using (var s = wb.PixelBuffer.AsStream()) s.Write(buf, 0, buf.Length);
                wb.Invalidate();

                QrImage.Source = wb;
                QrImage.Width = side / raw;   // one bitmap pixel per screen pixel
                QrImage.Height = side / raw;
                QrPanel.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("QR: " + ex);
                ErrorLog.Append(ex);
                QrPanel.Visibility = Visibility.Collapsed;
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
