using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using MetroTunes.Core;
using MetroTunes.Services;
using Windows.Devices.Enumeration;
using Windows.Media.Audio;
using Windows.Media.Devices;
using Windows.Media.Render;
using Windows.Networking.Connectivity;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;
using Panel = Windows.UI.Xaml.Controls.Panel;

namespace MetroTunes
{
    /// <summary>
    /// Audio info: the signal path of the song playing now and a "play music on" device switch.
    ///
    /// Sources: the stream details come from the YouTube player reply (Streams.InfoFor); the mixer
    /// format and device from an AudioGraph made (and not started) on the chosen device, which
    /// takes the device's shared-mode mix format; buffering from the MediaPlaybackSession; the
    /// network from NetworkInformation. Nothing here is guessed except the device type (speaker,
    /// wired, Bluetooth), which comes from the device name.
    /// </summary>
    public sealed partial class AudioInfoPage : Page
    {
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private bool _active;
        private Storyboard _pulse;
        private int _refreshGen;

        // Last mixer reading: rate, bits, float or not, channels; 0 rate = unknown.
        private uint _mixRate, _mixBits, _mixChannels;
        private bool _mixFloat;
        private DeviceInformation _device;   // the device the AudioGraph opened (actual output)

        public AudioInfoPage()
        {
            InitializeComponent();
            _timer.Tick += (s, e) => UpdateLive();
            Loaded += (s, e) => PlayPathEntrance();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _active = true;
            Player.Instance.Changed += OnPlayerChanged;
            Window.Current.VisibilityChanged += OnVisibilityChanged;
            Refresh();
            UpdateTimers();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _active = false;
            CloseSheet(false);
            Player.Instance.Changed -= OnPlayerChanged;
            Window.Current.VisibilityChanged -= OnVisibilityChanged;
            UpdateTimers();
        }

        private void OnVisibilityChanged(object sender, VisibilityChangedEventArgs e) => UpdateTimers();

        private string _shownId;

        private void OnPlayerChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (!_active) return;
                var id = Player.Instance.Current?.VideoId;
                if (id != _shownId) Refresh();
                else UpdateLive();
                UpdateTimers();
            });
        }

        // ------------------------------------------------------------ data

        private async void Refresh()
        {
            int gen = ++_refreshGen;
            _shownId = Player.Instance.Current?.VideoId;
            await ReadMixerAsync();
            if (gen != _refreshGen || !_active) return;
            Paint();
        }

        /// <summary>
        /// Opens (and disposes, without starting) an AudioGraph on the chosen device: the graph
        /// takes that device's shared-mode format, which is what the Windows mixer runs at.
        /// </summary>
        private async Task ReadMixerAsync()
        {
            _mixRate = 0;
            _device = null;
            try
            {
                var settings = new AudioGraphSettings(AudioRenderCategory.Media);
                var chosen = Player.Instance.AudioDevice;
                if (chosen != null) settings.PrimaryRenderDevice = chosen;
                var result = await AudioGraph.CreateAsync(settings);
                if (result.Status != AudioGraphCreationStatus.Success) return;
                using (var g = result.Graph)
                {
                    var p = g.EncodingProperties;
                    _mixRate = p.SampleRate;
                    _mixBits = p.BitsPerSample;
                    _mixChannels = p.ChannelCount;
                    _mixFloat = string.Equals(p.Subtype, "Float", StringComparison.OrdinalIgnoreCase);
                    _device = g.PrimaryRenderDevice;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("audio info mixer: " + ex.Message);
            }
        }

        private void Paint()
        {
            var t = Player.Instance.Current;
            var info = Streams.InfoFor(t?.VideoId);

            // playing through
            string devName = _device?.Name ?? "system default";
            string devType = DeviceType(_device);
            HeroName.Text = devName;
            HeroSub.Text = devType + (t != null ? " · " + (t.Title ?? "") : "");
            HeroGlyph.Glyph = devType == "phone speaker" ? "" : "";

            // signal path
            SourceText.Text = info == null ? "starts with the next song"
                : Codec(info.MimeType) + " · " + Khz(info.SampleRate) + " · " + Kbps(info) + " kbps";
            MixerText.Text = _mixRate == 0 ? "unknown"
                : Khz((int)_mixRate) + " · " + _mixBits + "-bit " + (_mixFloat ? "float" : "pcm");
            DeviceText.Text = devType;

            // output
            var chosen = Player.Instance.AudioDevice;
            OutputChoice.Text = chosen == null ? "system default" : chosen.Name;
            OutputNow.Text = "now: " + devName;
            OutputRows.Children.Clear();
            if (_mixRate != 0)
            {
                AddRow(OutputRows, "mixer rate", Khz((int)_mixRate), true);
                AddRow(OutputRows, "bit depth · channels",
                    _mixBits + "-bit " + (_mixFloat ? "float" : "pcm") + " · " + _mixChannels + " ch", true);
            }
            else AddRow(OutputRows, "mixer", "could not be read", false);

            // stream
            StreamRows.Children.Clear();
            if (info == null)
            {
                AddRow(StreamRows, "stream", t == null ? "nothing playing" : "not opened yet", false);
            }
            else
            {
                AddRow(StreamRows, "format", "itag " + info.Itag + " · " + CodecId(info.MimeType), true);
                AddRow(StreamRows, "sample rate", Khz(info.SampleRate) + " · " + info.Channels + " ch", true);
                AddRow(StreamRows, "bitrate", Kbps(info) + " kbps" + (info.AverageBitrate > 0 ? " avg" : " peak"), true);
                var len = Player.Instance.Length;
                AddRow(StreamRows, "size · length",
                    (info.ContentLength > 0 ? Mb(info.ContentLength) + " · " : "") + Ui.Time(len), false);
                if (info.LoudnessDb.HasValue)
                    AddRow(StreamRows, "loudness", info.LoudnessDb.Value.ToString("+0.0;−0.0;0.0", CultureInfo.InvariantCulture) + " dB", false);
                AddRow(StreamRows, "client", info.Client.ToLowerInvariant(), false);
                _expiresRow = AddRow(StreamRows, "link expires", "", false);
            }

            // resampling
            ResampleRows.Children.Clear();
            if (info != null && info.SampleRate > 0 && _mixRate != 0)
            {
                if (info.SampleRate == _mixRate)
                    AddRow(ResampleRows, Khz(info.SampleRate) + " = " + Khz((int)_mixRate), "none", true);
                else
                    AddRow(ResampleRows, Khz(info.SampleRate) + " → " + Khz((int)_mixRate), "windows mixer", true);
            }
            else AddRow(ResampleRows, "resampling", "unknown", false);
            ResampleNote.Text = devType == "bluetooth"
                ? "the headset link re-encodes the mix (sbc or aac) after this point."
                : "the mix goes to the device as it is after this point.";
            ResampleNote.Visibility = Ui.Show(_mixRate != 0);

            UpdateLive();
        }

        private TextBlock _expiresRow;
        private TextBlock _bufferRow, _netRow, _qualityRow;

        /// <summary>The values that change while the page is open: network, buffering, link expiry.</summary>
        private void UpdateLive()
        {
            if (ConnRows.Children.Count == 0)
            {
                _netRow = AddRow(ConnRows, "network", "", false);
                _qualityRow = AddRow(ConnRows, "quality", "", false);
                _bufferRow = AddRow(ConnRows, "buffered", "", true);
            }
            _netRow.Text = Network();
            bool high = AudioQuality.HighNow;
            _qualityRow.Text = (high ? "high" : "low") + " (" + (IsCellular() ? "mobile data" : "wi-fi") + " setting)";

            var s = Player.Instance.Session;
            var info = Streams.InfoFor(Player.Instance.Current?.VideoId);
            double down = 0, buf = 0;
            try { down = s.DownloadProgress; buf = s.BufferingProgress; } catch (Exception) { }
            string got = info != null && info.ContentLength > 0 ? " · " + Mb((long)(info.ContentLength * down)) : "";
            _bufferRow.Text = Player.Instance.Current == null ? "-" : Math.Round(down * 100) + "%" + got;

            if (_expiresRow != null && info?.Expires != null)
            {
                var left = info.Expires.Value - DateTime.UtcNow;
                _expiresRow.Text = left <= TimeSpan.Zero ? "expired, renewed on next play"
                    : "in " + (left.TotalHours >= 1 ? (int)left.TotalHours + " h " : "") + left.Minutes + " min";
            }
            UpdatePulse();
        }

        // ------------------------------------------------------------ rows

        /// <summary>A label / value row with a thin divider; returns the value text block.</summary>
        private static TextBlock AddRow(Panel panel, string label, string value, bool verified)
        {
            var grid = new Grid
            {
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x1E, 0x1E, 0x1E)),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 7, 0, 7),
            };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(new TextBlock { Text = label, FontSize = 14, Foreground = Gray(0x99), Margin = new Thickness(0, 0, 12, 0) });
            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetColumn(right, 1);
            var val = new TextBlock { Text = value, FontSize = 14, Foreground = new SolidColorBrush(Windows.UI.Colors.White), TextTrimming = TextTrimming.CharacterEllipsis };
            right.Children.Add(val);
            if (verified)
                right.Children.Add(new TextBlock
                {
                    Text = "VERIFIED",
                    FontFamily = (FontFamily)Application.Current.Resources["FontBold"],
                    FontSize = 9,
                    CharacterSpacing = 80,
                    Foreground = (Brush)Application.Current.Resources["MixAccentBrush"],
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            grid.Children.Add(right);
            panel.Children.Add(grid);
            return val;
        }

        private static SolidColorBrush Gray(byte v) => new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, v, v, v));

        // ------------------------------------------------------------ formatting

        private static string Khz(int hz) => (hz / 1000.0).ToString(hz % 1000 == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " kHz";

        private static string Kbps(Streams.StreamInfo i) =>
            Math.Round((i.AverageBitrate > 0 ? i.AverageBitrate : i.Bitrate) / 1000.0).ToString(CultureInfo.InvariantCulture);

        private static string Mb(long bytes) => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

        /// <summary>mp4a.40.2 from 'audio/mp4; codecs="mp4a.40.2"'.</summary>
        private static string CodecId(string mime)
        {
            if (mime == null) return "?";
            int i = mime.IndexOf("codecs=\"", StringComparison.Ordinal);
            if (i < 0) return mime;
            int j = mime.IndexOf('"', i + 8);
            return j > i ? mime.Substring(i + 8, j - i - 8) : mime;
        }

        private static string Codec(string mime)
        {
            var c = CodecId(mime);
            if (c == "mp4a.40.2") return "aac-lc";
            if (c == "mp4a.40.5") return "he-aac";
            if (c.StartsWith("opus", StringComparison.Ordinal)) return "opus";
            return c;
        }

        /// <summary>Speaker, wired or Bluetooth, from the endpoint name (Windows gives no type).</summary>
        private static string DeviceType(DeviceInformation d)
        {
            if (d == null) return "system default";
            var n = (d.Name ?? "").ToLowerInvariant();
            if (n.Contains("speaker")) return "phone speaker";
            if (n.Contains("headphone") || n.Contains("headset") || n.Contains("earpiece") || n.Contains("line out"))
                return "wired headset";
            if (n.Contains("hdmi") || n.Contains("display")) return "display";
            return "bluetooth";
        }

        private static bool IsCellular()
        {
            try { var p = NetworkInformation.GetInternetConnectionProfile(); return p != null && p.IsWwanConnectionProfile; }
            catch (Exception) { return false; }
        }

        private static string Network()
        {
            try
            {
                var p = NetworkInformation.GetInternetConnectionProfile();
                if (p == null) return "offline";
                if (p.IsWlanConnectionProfile) return "wi-fi";
                if (p.IsWwanConnectionProfile) return "mobile data";
                return "other";
            }
            catch (Exception) { return "unknown"; }
        }

        // ------------------------------------------------------------ output switch

        private Popup _sheet;

        private async void Output_Click(object sender, RoutedEventArgs e)
        {
            CloseSheet(false);
            DeviceInformationCollection all = null;
            try { all = await DeviceInformation.FindAllAsync(MediaDevice.GetAudioRenderSelector()); }
            catch (Exception ex) { Debug.WriteLine("audio devices: " + ex.Message); }
            if (!_active) return;

            var chosenId = Player.Instance.AudioDevice?.Id;
            var list = new StackPanel
            {
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x1F, 0x1F, 0x1F)),
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(0, 14, 0, 18),
            };
            list.Children.Add(new TextBlock
            {
                Text = "PLAY MUSIC ON",
                FontFamily = (FontFamily)Application.Current.Resources["FontSemiBold"],
                FontSize = 12,
                CharacterSpacing = 120,
                Foreground = Gray(0xCC),
                Margin = new Thickness(18, 0, 18, 6),
            });
            list.Children.Add(Choice("system default", "follows windows: headset when connected, else speaker", chosenId == null, null));
            if (all != null)
                foreach (var d in all)
                    if (d.IsEnabled)
                        list.Children.Add(Choice(d.Name, DeviceType(d), d.Id == chosenId, d));

            var bounds = Window.Current.Bounds;
            var layer = new Grid
            {
                Width = bounds.Width,
                Height = bounds.Height,
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x66, 0, 0, 0)),
            };
            layer.Tapped += (s, a) => CloseSheet(true);
            list.Tapped += (s, a) => a.Handled = true;
            list.Transitions = new TransitionCollection { new PaneThemeTransition { Edge = EdgeTransitionLocation.Bottom } };
            layer.Children.Add(list);
            _sheet = new Popup { Child = layer };
            _sheet.IsOpen = true;
        }

        /// <summary>One choice: radio ring, name, and a grey line under it; the chosen one in the accent.</summary>
        private UIElement Choice(string name, string sub, bool on, DeviceInformation d)
        {
            var accent = (Brush)Application.Current.Resources["MixAccentBrush"];
            var row = new Grid { Padding = new Thickness(18, 8, 18, 8), Background = new SolidColorBrush(Windows.UI.Colors.Transparent) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var ring = new Grid { Width = 18, Height = 18, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            ring.Children.Add(new Windows.UI.Xaml.Shapes.Ellipse { Stroke = on ? accent : new SolidColorBrush(Windows.UI.Colors.White), StrokeThickness = 2 });
            if (on) ring.Children.Add(new Windows.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = accent });
            row.Children.Add(ring);
            var text = new StackPanel();
            Grid.SetColumn(text, 1);
            text.Children.Add(new TextBlock
            {
                Text = name ?? "",
                FontFamily = (FontFamily)Application.Current.Resources["FontSemiLight"],
                FontSize = 19,
                Foreground = on ? accent : new SolidColorBrush(Windows.UI.Colors.White),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            text.Children.Add(new TextBlock { Text = sub ?? "", FontSize = 12, Foreground = Gray(0x99), TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(text);
            row.Tapped += (s, a) =>
            {
                a.Handled = true;
                try { Player.Instance.AudioDevice = d; }
                catch (Exception ex) { Debug.WriteLine("set audio device: " + ex.Message); }
                CloseSheet(true);
                Refresh();
            };
            return row;
        }

        private void CloseSheet(bool animate)
        {
            var popup = _sheet;
            if (popup == null) return;
            _sheet = null;
            Action close = () => { popup.IsOpen = false; popup.Child = null; };
            var layer = popup.Child as Panel;
            if (!animate || layer == null || layer.Children.Count == 0) { close(); return; }
            layer.IsHitTestVisible = false;
            Motion.SheetDown(layer.Children[0], null, () => Motion.Fade(layer, 1, 0, 0.12, close));
        }

        // ------------------------------------------------------------ motion

        /// <summary>
        /// The rail draws down, the app's part fills pink, and the dots pop in one by one
        /// (the step texts feather in by themselves through their ChildrenTransitions).
        /// </summary>
        private void PlayPathEntrance()
        {
            var sb = new Storyboard();
            sb.Children.Add(Anim(RailScale, "ScaleY", 0, 1, 0.15, 0.7, new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6 }));
            sb.Children.Add(Anim(LitScale, "ScaleY", 0, 1, 0.2, 0.5, new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6 }));
            var dots = new[] { Dot0, Dot1, Dot2, Dot3 };
            for (int i = 0; i < dots.Length; i++)
            {
                var st = (ScaleTransform)dots[i].RenderTransform;
                var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 };
                sb.Children.Add(Anim(st, "ScaleX", 0, 1, 0.25 + 0.15 * i, 0.35, ease));
                sb.Children.Add(Anim(st, "ScaleY", 0, 1, 0.25 + 0.15 * i, 0.35, ease));
            }
            sb.Begin();

            _pulse = new Storyboard { RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(1.2) };
            var move = Anim(PulseMove, "Y", -18, 48, 0, 1.8, new SineEase { EasingMode = EasingMode.EaseInOut });
            _pulse.Children.Add(move);
            var fade = new DoubleAnimationUsingKeyFrames();
            fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 0 });
            fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(0.3), Value = 0.9 });
            fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(1.5), Value = 0.9 });
            fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(1.8), Value = 0 });
            Storyboard.SetTarget(fade, Pulse);
            Storyboard.SetTargetProperty(fade, "Opacity");
            _pulse.Children.Add(fade);
            _pulseRunning = false;
            UpdatePulse();
        }

        private bool _pulseRunning, _pulseStarted;

        /// <summary>The pulse runs only while music plays and the page is on screen.</summary>
        private void UpdatePulse()
        {
            if (_pulse == null) return;
            bool run = _active && Window.Current.Visible && Player.Instance.IsPlaying;
            if (run == _pulseRunning) return;
            _pulseRunning = run;
            if (run)
            {
                if (_pulseStarted) _pulse.Resume();
                else { _pulse.Begin(); _pulseStarted = true; }
            }
            else if (_pulseStarted) _pulse.Pause();
        }

        private void UpdateTimers()
        {
            bool run = _active && Window.Current.Visible;
            if (run && !_timer.IsEnabled) { _timer.Start(); UpdateLive(); }
            else if (!run && _timer.IsEnabled) _timer.Stop();
            UpdatePulse();
        }

        private static DoubleAnimation Anim(DependencyObject target, string path, double from, double to,
            double delay, double secs, EasingFunctionBase ease)
        {
            var a = new DoubleAnimation
            {
                From = from,
                To = to,
                BeginTime = TimeSpan.FromSeconds(delay),
                Duration = TimeSpan.FromSeconds(secs),
                EasingFunction = ease,
            };
            Storyboard.SetTarget(a, target);
            Storyboard.SetTargetProperty(a, path);
            return a;
        }
    }
}
