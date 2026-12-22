using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using MetroTunes.Core;
using MetroTunes.Services;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace MetroTunes
{
    /// <summary>One queue entry; Marker shows the play arrow on the current track.</summary>
    public sealed class QueueRow : INotifyPropertyChanged
    {
        private bool _current;

        public QueueRow(Track t, int index)
        {
            Track = t;
            Index = index;
        }

        public Track Track { get; }
        public int Index { get; }

        public bool IsCurrent
        {
            get { return _current; }
            set
            {
                if (_current == value) return;
                _current = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Marker)));
            }
        }

        public Visibility Marker => _current ? Visibility.Visible : Visibility.Collapsed;

        public event PropertyChangedEventHandler PropertyChanged;
    }

    /// <summary>Player: art, title/artist, thumbs, seek, transport; swipe for the queue. Parameter "queue" opens the queue.</summary>
    public sealed partial class NowPlayingPage : Page, IContinuumTarget
    {
        private const int QueueIndex = 2;

        // Ratings set in this session (the Data API rating is not read back for every track).
        private static readonly Dictionary<string, string> Ratings = new Dictionary<string, string>();

        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private bool _active;

        private IReadOnlyList<Track> _queueRef;
        private List<QueueRow> _rows = new List<QueueRow>();
        private int _markedIndex = -1;
        private string _shownId;
        private int _shownIndex;                // queue index of _shownId, for the swap direction
        private string _lyricsFor;              // videoId whose lyrics are shown or loading
        private bool _hasLyrics;
        private List<LyricLine> _lines;         // timed lyrics, or null
        private int _line = -1;                 // the one lit up
        private readonly DispatcherTimer _lyricTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        private DateTime _lyricsTouched;        // the user scrolled them: no auto-scroll for a while

        private const string LyricsKey = "lyrics";

        /// <summary>The "show lyrics" setting, on by default.</summary>
        private static bool LyricsOn
        {
            get { return Windows.Storage.ApplicationData.Current.LocalSettings.Values[LyricsKey] as bool? ?? true; }
            set { Windows.Storage.ApplicationData.Current.LocalSettings.Values[LyricsKey] = value; }
        }

        public NowPlayingPage()
        {
            InitializeComponent();
            _timer.Tick += (s, e) => UpdatePosition();
            _lyricTimer.Tick += (s, e) => MarkLyric();
            LyricsScroll.AddHandler(PointerPressedEvent,
                new Windows.UI.Xaml.Input.PointerEventHandler((s, e) => _lyricsTouched = DateTime.UtcNow), true);
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _active = true;
            if (e.Parameter as string == "queue") Hub.SelectedIndex = QueueIndex;
            Player.Instance.Changed += OnPlayerChanged;
            Window.Current.VisibilityChanged += OnWindowVisibilityChanged;
            Application.Current.EnteredBackground += OnEnteredBackground;
            Application.Current.LeavingBackground += OnLeavingBackground;
            Update();
            UpdateTimer();
        }

        /// <summary>In the background the page lets go of its art and queue rows; they come back on return.</summary>
        private void OnEnteredBackground(object sender, Windows.ApplicationModel.EnteredBackgroundEventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.High, () =>
            {
                Art.Source = null;
                BackArt.Source = null;
                BackArt.Tag = null;
                QueueList.ItemsSource = null;
                _queueRef = null;
                _rows = new List<QueueRow>();
            });
        }

        private void OnLeavingBackground(object sender, Windows.ApplicationModel.LeavingBackgroundEventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.High, () =>
            {
                if (!_active) return;
                var t = Player.Instance.Current;
                Art.Source = t == null ? null : Ui.Bitmap(t.ThumbUrl, 440);
                Backdrop.Apply(BackArt, t?.ThumbUrl, 720);
                UpdateQueue();
            });
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _active = false;
            CloseDelaySheet();
            Player.Instance.Changed -= OnPlayerChanged;
            Window.Current.VisibilityChanged -= OnWindowVisibilityChanged;
            Application.Current.EnteredBackground -= OnEnteredBackground;
            Application.Current.LeavingBackground -= OnLeavingBackground;
            UpdateTimer();
        }

        private void OnWindowVisibilityChanged(object sender, VisibilityChangedEventArgs e) => UpdateTimer();

        /// <summary>Continuum landing: art, then the title, then the side toggles rise into place.</summary>
        public void LandContinuum()
        {
            if (Hub.SelectedIndex != 0)
            {
                Motion.RiseIn(Hub, 0);
                return;
            }
            Motion.RiseIn(ArtBox, 0);
            Motion.RiseIn(InfoBox, 0.07);
            Motion.RiseIn(SideBar, 0.14);
        }

        private void UpdateTimer()
        {
            bool run = _active && Window.Current.Visible;
            if (run && !_timer.IsEnabled) { _timer.Start(); UpdatePosition(); }
            else if (!run && _timer.IsEnabled) _timer.Stop();
            UpdateLyricTimer();
        }

        private void OnPlayerChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (_active) Update();
            });
        }

        private void Update()
        {
            var p = Player.Instance;
            var t = p.Current;

            if (t == null)
            {
                SongTitle.Text = "nothing playing";
                SongArtist.Text = "";
                Art.Source = null;
                Backdrop.Apply(BackArt, null, 0);
                _shownId = null;
                UpdateAbout(null);
                ShowLyrics(null);
            }
            else if (t.VideoId != _shownId)
            {
                // Track change while the page is up: art and title slide out and the new ones
                // slide in (to the left for next, to the right for previous). Not on first show.
                bool slide = _shownId != null && _active;
                int dir = p.Index >= _shownIndex ? 1 : -1;
                _shownId = t.VideoId;
                _shownIndex = p.Index;
                Action showArt = () => Art.Source = Ui.Bitmap(t.ThumbUrl, 440);
                Action showInfo = () => { SongTitle.Text = t.Title ?? ""; SongArtist.Text = t.Artist ?? ""; };
                if (slide)
                {
                    Motion.Swap(ArtBox, dir, 0, showArt);
                    Motion.Swap(InfoBox, dir, 0.05, showInfo);
                }
                else
                {
                    showArt();
                    showInfo();
                }
                Backdrop.Apply(BackArt, t.ThumbUrl, 720);
                RateStatus.Visibility = Visibility.Collapsed;
                UpdateAbout(t);
                ShowLyrics(t);
            }

            bool signedIn = false;
            try { signedIn = Google.SignedIn; } catch (Exception ex) { Debug.WriteLine(ex.Message); }
            RatePanel.Visibility = Ui.Show(signedIn && t != null);
            PaintRating();

            PlayIcon.Visibility = Ui.Show(!p.IsPlaying);
            PauseIcon.Visibility = Ui.Show(p.IsPlaying);
            NextButton.IsEnabled = p.Index + 1 < p.Queue.Count || p.Repeat;
            // MixRadio's side toggles fill with the accent when on.
            ShuffleToggle.IsChecked = p.Shuffle;
            RepeatToggle.IsChecked = p.Repeat;
            BlurToggle.IsChecked = Backdrop.Blur;
            PaintScreensaver();
            LockArtToggle.IsChecked = LockScreenArt.Enabled;

            UpdateQueue();
            UpdatePosition();
        }

        private void UpdatePosition()
        {
            var p = Player.Instance;
            var len = p.Length;
            var pos = p.Position;
            if (pos < TimeSpan.Zero) pos = TimeSpan.Zero;
            LenText.Text = Ui.Time(len);
            PaintSleep();
            if (_scrubbing) return;   // the finger sets the time while dragging
            PosText.Text = Ui.Time(pos);
            Progress.Value = len > TimeSpan.Zero ? Math.Min(100, 100 * pos.TotalSeconds / len.TotalSeconds) : 0;
            ScrollLyrics(pos, len);
        }

        // ---------------------------------------------------------------- scrubbing

        private bool _scrubbing;
        private double _scrubFraction;

        private void Scrub_Pressed(object sender, Windows.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if (Player.Instance.Current == null || Player.Instance.Length <= TimeSpan.Zero) return;
            if (!ScrubArea.CapturePointer(e.Pointer)) return;
            _scrubbing = true;
            ScrubThumb.Visibility = Visibility.Visible;
            ScrubTo(e.GetCurrentPoint(ScrubArea).Position.X);
            e.Handled = true;
        }

        private void Scrub_Moved(object sender, Windows.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if (!_scrubbing) return;
            ScrubTo(e.GetCurrentPoint(ScrubArea).Position.X);
            e.Handled = true;
        }

        private void Scrub_Released(object sender, Windows.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if (!_scrubbing) return;
            ScrubTo(e.GetCurrentPoint(ScrubArea).Position.X);
            EndScrub(true);
            ScrubArea.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        }

        private void Scrub_Canceled(object sender, Windows.UI.Xaml.Input.PointerRoutedEventArgs e) => EndScrub(false);

        /// <summary>Preview the time under the finger: bar, dot and left time follow it.</summary>
        private void ScrubTo(double x)
        {
            var w = ScrubArea.ActualWidth;
            if (w <= 0) return;
            _scrubFraction = Math.Max(0, Math.Min(1, x / w));
            Progress.Value = 100 * _scrubFraction;
            Canvas.SetLeft(ScrubThumb, _scrubFraction * w - ScrubThumb.Width / 2);
            PosText.Text = Ui.Time(TimeSpan.FromSeconds(Player.Instance.Length.TotalSeconds * _scrubFraction));
        }

        /// <summary>Letting go seeks to the picked time; a cancelled drag just snaps back.</summary>
        private void EndScrub(bool seek)
        {
            if (!_scrubbing) return;
            _scrubbing = false;
            ScrubThumb.Visibility = Visibility.Collapsed;
            var len = Player.Instance.Length;
            if (seek && len > TimeSpan.Zero) Player.Instance.Seek(TimeSpan.FromSeconds(len.TotalSeconds * _scrubFraction));
            UpdatePosition();
        }

        // ---------------------------------------------------------------- lyrics

        private void Lyrics_Click(object sender, RoutedEventArgs e)
        {
            LyricsOn = !LyricsOn;
            _lyricsFor = null;
            ShowLyrics(Player.Instance.Current);
        }

        /// <summary>Shows (loading if needed) the lyrics for t, or hides the panel.</summary>
        private async void ShowLyrics(Track t)
        {
            LyricsMenu.Label = LyricsOn ? "hide lyrics" : "show lyrics";
            if (t == null || !LyricsOn)
            {
                LyricsPanel.Visibility = Visibility.Collapsed;
                _lyricsFor = null;
                SetLines(null);
                return;
            }
            if (t.VideoId == _lyricsFor) return;
            var id = t.VideoId;
            _lyricsFor = id;
            _hasLyrics = false;
            SetLines(null);
            LyricsText.Text = "";
            LyricsSource.Text = "";
            LyricsScroll.ChangeView(null, 0, null, true);
            LyricsPanel.Visibility = Visibility.Visible;

            Lyrics lyrics = null;
            string error = null;
            try { lyrics = await Music.LyricsForAsync(t); }
            catch (Exception ex) { error = Ui.Message(ex, false); }
            if (_lyricsFor != id) return;   // the song changed while loading

            _hasLyrics = lyrics != null;
            LyricsText.Text = lyrics != null ? lyrics.Text
                : error != null ? "no lyrics right now: " + error
                : "no lyrics for this song.";
            LyricsText.Opacity = _hasLyrics ? 1 : 0.6;
            LyricsSource.Text = lyrics != null && !string.IsNullOrEmpty(lyrics.Source)
                ? Ui.Lower(lyrics.Source) : (_hasLyrics ? "lyrics from youtube music" : "");
            SetLines(lyrics?.Lines);
        }

        /// <summary>Shows timed lyrics line by line, or (null) goes back to the plain text.</summary>
        private void SetLines(List<LyricLine> lines)
        {
            _lines = lines;
            _line = -1;
            LyricsLines.Children.Clear();
            if (lines != null)
                foreach (var l in lines)
                {
                    var start = l.Start;
                    var tb = new TextBlock
                    {
                        Text = l.Text,
                        FontFamily = LyricsText.FontFamily,
                        FontSize = LyricsText.FontSize,
                        LineHeight = LyricsText.LineHeight,
                        LineStackingStrategy = LyricsText.LineStackingStrategy,
                        Foreground = LyricsText.Foreground,
                        TextWrapping = TextWrapping.Wrap,
                        Padding = new Thickness(0, 4, 0, 4),
                        Opacity = 0.45,
                    };
                    tb.Tapped += (s, e) =>
                    {
                        Player.Instance.Seek(start);
                        _lyricsTouched = DateTime.MinValue;   // a tap is not a scroll: keep following
                    };
                    LyricsLines.Children.Add(tb);
                }
            LyricsLines.Visibility = Ui.Show(lines != null);
            LyricsText.Visibility = Ui.Show(lines == null);
            UpdateLyricTimer();
        }

        private void UpdateLyricTimer()
        {
            bool run = _active && Window.Current.Visible && _lines != null;
            if (run && !_lyricTimer.IsEnabled) _lyricTimer.Start();
            else if (!run && _lyricTimer.IsEnabled) _lyricTimer.Stop();
        }

        /// <summary>Lights up the line being sung and keeps it a little above the middle.</summary>
        private void MarkLyric()
        {
            if (_lines == null || _scrubbing) return;
            int i = Lyrics.LineAt(_lines, Player.Instance.Position);
            if (i != _line)
            {
                PaintLine(_line, false);
                _line = i;
                PaintLine(i, true);
                LyricsLines.UpdateLayout();   // the bigger line moves the ones below: scroll to where it is now
            }
            if (DateTime.UtcNow - _lyricsTouched < TimeSpan.FromSeconds(6)) return;
            double y = 0;
            if (i >= 0)
            {
                var tb = (FrameworkElement)LyricsLines.Children[i];
                y = tb.TransformToVisual(LyricsLines).TransformPoint(new Windows.Foundation.Point(0, 0)).Y
                    + tb.ActualHeight / 2 - LyricsScroll.ViewportHeight * 0.4;
            }
            y = Math.Round(Math.Max(0, Math.Min(LyricsScroll.ScrollableHeight, y)));
            if (y == _lyricsY && Math.Abs(LyricsScroll.VerticalOffset - y) < 2) return;
            if (y == _lyricsY && DateTime.UtcNow - _lyricsMoved < TimeSpan.FromSeconds(1)) return;   // still gliding there
            _lyricsY = y;
            _lyricsMoved = DateTime.UtcNow;
            LyricsScroll.ChangeView(null, y, null, false);
        }

        private double _lyricsY = -1;
        private DateTime _lyricsMoved;

        private void PaintLine(int i, bool on)
        {
            if (i < 0 || i >= LyricsLines.Children.Count) return;
            var tb = (TextBlock)LyricsLines.Children[i];
            tb.Opacity = on ? 1 : 0.45;
            tb.FontSize = on ? 22 : LyricsText.FontSize;
            tb.LineHeight = on ? 30 : LyricsText.LineHeight;
            tb.FontWeight = on ? Windows.UI.Text.FontWeights.Bold : LyricsText.FontWeight;
            tb.Foreground = on ? (Windows.UI.Xaml.Media.Brush)Application.Current.Resources["MixAccentBrush"] : LyricsText.Foreground;
        }

        /// <summary>
        /// Lyrics without times move with the song's progress (a little ahead of the
        /// middle of the view), unless the user scrolled them in the last 6 seconds.
        /// </summary>
        private void ScrollLyrics(TimeSpan pos, TimeSpan len)
        {
            if (!_hasLyrics || _lines != null || LyricsPanel.Visibility != Visibility.Visible || len <= TimeSpan.Zero) return;
            if (DateTime.UtcNow - _lyricsTouched < TimeSpan.FromSeconds(6)) return;
            var max = LyricsScroll.ScrollableHeight;
            if (max <= 0) return;
            var frac = Math.Max(0, Math.Min(1, pos.TotalSeconds / len.TotalSeconds));
            var y = Math.Round(max * frac);
            if (Math.Abs(y - LyricsScroll.VerticalOffset) >= 1) LyricsScroll.ChangeView(null, y, null, false);
        }

        // ---------------------------------------------------------------- about

        private void UpdateAbout(Track t)
        {
            AboutArtist.Text = t == null ? "" : Ui.Upper(t.Artist);
            // Without an artist id the artist is looked up by name (MoreFromArtist_Click).
            MoreFromArtist.Visibility = Ui.Show(t != null && (!string.IsNullOrEmpty(t.ArtistId) || !string.IsNullOrWhiteSpace(t.Artist)));
            ArtistMenu.IsEnabled = MoreFromArtist.Visibility == Visibility.Visible;
            RefreshMenu.IsEnabled = t != null;
            PinMenu.IsEnabled = t != null && !string.IsNullOrEmpty(t.VideoId) && !LocalMusic.IsLocal(t);
            AlbumLink.Visibility = Ui.Show(t != null && !string.IsNullOrEmpty(t.AlbumId));
            AlbumName.Text = t == null ? "" : (t.Album ?? "");
            AboutEmpty.Visibility = Ui.Show(MoreFromArtist.Visibility == Visibility.Collapsed
                                            && AlbumLink.Visibility == Visibility.Collapsed);
        }

        private bool _findingArtist;

        /// <summary>
        /// "more from this artist": the song's artist page; when the song carries no artist id
        /// (common on radio), the first artist an artist search for the name finds.
        /// </summary>
        private async void MoreFromArtist_Click(object sender, RoutedEventArgs e)
        {
            var t = Player.Instance.Current;
            if (t == null || _findingArtist) return;
            if (!string.IsNullOrEmpty(t.ArtistId))
            {
                Nav.Go(typeof(ArtistPage), new Item { Kind = ItemKind.Artist, Id = t.ArtistId, Title = t.Artist });
                return;
            }
            if (string.IsNullOrWhiteSpace(t.Artist)) return;
            _findingArtist = true;
            try
            {
                var found = await Music.SearchAsync(t.Artist, SearchFilter.Artists);
                Item artist = null;
                foreach (var it in found)
                    if (it.Kind == ItemKind.Artist && !string.IsNullOrEmpty(it.Id)) { artist = it; break; }
                if (!_active) return;
                if (artist != null)
                {
                    t.ArtistId = artist.Id;   // remember it for the rest of this play
                    Nav.Go(typeof(ArtistPage), artist);
                }
                else ShowRateStatus("could not find " + Ui.Lower(t.Artist) + ".");
            }
            catch (Exception ex)
            {
                if (_active) ShowRateStatus(Ui.Message(ex, false));
            }
            finally { _findingArtist = false; }
        }

        /// <summary>A one-line note under the song (shares the rating status line).</summary>
        private void ShowRateStatus(string text)
        {
            RateStatus.Text = text;
            RateStatus.Visibility = Visibility.Visible;
        }

        private void AudioSettings_Click(object sender, RoutedEventArgs e) => Nav.Go(typeof(SettingsPage), SettingsPage.Audio);
        private void AudioInfo_Click(object sender, RoutedEventArgs e) => Nav.Go(typeof(AudioInfoPage));

        private void Album_Click(object sender, RoutedEventArgs e)
        {
            var t = Player.Instance.Current;
            if (t == null || string.IsNullOrEmpty(t.AlbumId)) return;
            Nav.Go(typeof(CollectionPage),
                new Item { Kind = ItemKind.Album, Id = t.AlbumId, Title = t.Album, Subtitle = t.Artist, ThumbUrl = t.ThumbUrl });
        }

        // ---------------------------------------------------------------- app bar

        /// <summary>"refresh mix": a new radio from the song playing now.</summary>
        private void RefreshMix_Click(object sender, RoutedEventArgs e)
        {
            var t = Player.Instance.Current;
            if (t != null) Player.Instance.PlayRadio(t);
        }

        /// <summary>"pin to start": a Start tile that plays this song's radio (see App.OnLaunched).</summary>
        private async void Pin_Click(object sender, RoutedEventArgs e)
        {
            var t = Player.Instance.Current;
            if (t == null || string.IsNullOrEmpty(t.VideoId)) return;
            try
            {
                var tile = new Windows.UI.StartScreen.SecondaryTile(
                    PinnedMix.TileId(t), Ui.Lower(t.Title), PinnedMix.Arguments(t),
                    new Uri("ms-appx:///Assets/Square150x150Logo.png"), Windows.UI.StartScreen.TileSize.Default);
                tile.VisualElements.ShowNameOnSquare150x150Logo = true;
                await tile.RequestCreateAsync();
            }
            catch (Exception ex) { Debug.WriteLine("pin: " + ex.Message); }
        }

        // ---------------------------------------------------------------- transport

        private void Prev_Click(object sender, RoutedEventArgs e) => Player.Instance.Previous();
        private void Play_Click(object sender, RoutedEventArgs e) => Player.Instance.Toggle();
        private void Next_Click(object sender, RoutedEventArgs e) => Player.Instance.Next();
        private void Shuffle_Click(object sender, RoutedEventArgs e)
        {
            Player.Instance.Shuffle = !Player.Instance.Shuffle;
            ShuffleToggle.IsChecked = Player.Instance.Shuffle;
        }

        private void Repeat_Click(object sender, RoutedEventArgs e)
        {
            Player.Instance.Repeat = !Player.Instance.Repeat;
            RepeatToggle.IsChecked = Player.Instance.Repeat;
        }

        private void Blur_Click(object sender, RoutedEventArgs e)
        {
            Backdrop.Blur = !Backdrop.Blur;
            var t = Player.Instance.Current;
            Backdrop.Apply(BackArt, t?.ThumbUrl, 720);
            BlurToggle.IsChecked = Backdrop.Blur;
        }

        private bool _heldScreensaver; // a hold also ends in a Click; that one must not toggle

        private void Screensaver_Click(object sender, RoutedEventArgs e)
        {
            if (_heldScreensaver) { _heldScreensaver = false; PaintScreensaver(); return; }
            Screensaver.Enabled = !Screensaver.Enabled;
            PaintScreensaver();
        }

        private void Screensaver_Holding(object sender, Windows.UI.Xaml.Input.HoldingRoutedEventArgs e)
        {
            if (e.HoldingState != Windows.UI.Input.HoldingState.Started) return;
            _heldScreensaver = true;
            if (!Screensaver.Enabled) { Screensaver.Enabled = true; PaintScreensaver(); }
            Screensaver.Show();
        }

        private void LockArt_Click(object sender, RoutedEventArgs e)
        {
            LockScreenArt.Enabled = !LockScreenArt.Enabled;
            LockArtToggle.IsChecked = LockScreenArt.Enabled;
        }

        // A ToggleButton flips itself on every click; always put it back to the real setting.
        private void PaintScreensaver()
        {
            ScreensaverToggle.IsChecked = Screensaver.Enabled;
            DelayMenu.Label = "screensaver after: " + Screensaver.DelayText(Screensaver.IdleDelay);
        }

        private Windows.UI.Xaml.Controls.Primitives.Popup _delaySheet;

        /// <summary>
        /// "screensaver after": the choices slide up from the bottom in the app bar's own colour,
        /// the current one in the accent. Tapping outside closes it.
        /// </summary>
        private void Delay_Click(object sender, RoutedEventArgs e)
        {
            var current = (int)Screensaver.IdleDelay.TotalSeconds;
            var choices = new List<Tuple<string, bool, Action>>();
            foreach (var secs in Screensaver.DelayChoices)
            {
                var d = TimeSpan.FromSeconds(secs);
                choices.Add(Tuple.Create(secs < 60 ? secs + " seconds" : (secs / 60) + (secs == 60 ? " minute" : " minutes"),
                    secs == current, (Action)(() => { Screensaver.IdleDelay = d; PaintScreensaver(); })));
            }
            ShowSheet(null, choices);
        }

        // ---------------------------------------------------------------- sleep timer

        private static readonly int[] SleepMinutes = { 15, 30, 45, 60 };
        private int _sleepChoice;   // minutes last picked, for the highlight (-1: end of song)

        private void Sleep_Click(object sender, RoutedEventArgs e)
        {
            var p = Player.Instance;
            var choices = new List<Tuple<string, bool, Action>>
            {
                Tuple.Create("off", !p.SleepSet, (Action)(() => { p.SetSleep(null, false); PaintSleep(); })),
            };
            foreach (var m in SleepMinutes)
            {
                int min = m;
                choices.Add(Tuple.Create(min == 60 ? "1 hour" : min + " minutes", p.SleepAt.HasValue && _sleepChoice == min,
                    (Action)(() => { _sleepChoice = min; p.SetSleep(TimeSpan.FromMinutes(min), false); PaintSleep(); })));
            }
            choices.Add(Tuple.Create("end of this song", p.SleepEndOfSong,
                (Action)(() => { _sleepChoice = -1; p.SetSleep(null, true); PaintSleep(); })));
            ShowSheet("SLEEP TIMER", choices);
        }

        private void SleepText_Tapped(object sender, Windows.UI.Xaml.Input.TappedRoutedEventArgs e) => Sleep_Click(sender, null);

        private void PaintSleep()
        {
            var p = Player.Instance;
            var left = p.SleepLeft;
            SleepText.Visibility = Ui.Show(left.HasValue);
            SleepMenu.Label = left.HasValue ? "sleep timer: on" : "sleep timer";
            if (!left.HasValue) return;
            SleepText.Text = "\u263E " + (p.SleepEndOfSong ? "sleep after this song" : "sleep in " + Ui.Time(left.Value));
        }

        /// <summary>
        /// A bottom sheet of choices in the app bar's own colour, the current one in the accent;
        /// tapping outside closes it.
        /// </summary>
        private void ShowSheet(string header, List<Tuple<string, bool, Action>> choices)
        {
            CloseDelaySheet();
            var bounds = Window.Current.Bounds;
            var list = new StackPanel
            {
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x1F, 0x1F, 0x1F)),
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(0, 14, 0, 18),
            };
            if (header != null)
                list.Children.Add(new TextBlock
                {
                    Text = header,
                    FontSize = 11,
                    FontWeight = Windows.UI.Text.FontWeights.Bold,
                    CharacterSpacing = 120,
                    Padding = new Thickness(18, 0, 18, 4),
                    Foreground = (Brush)Application.Current.Resources["MixAccentBrush"],
                });
            foreach (var c in choices)
            {
                var pick = c.Item3;
                var item = new TextBlock
                {
                    Text = c.Item1,
                    FontSize = 20,
                    Padding = new Thickness(18, 9, 18, 9),
                    Foreground = c.Item2
                        ? (Brush)Application.Current.Resources["MixAccentBrush"]
                        : new SolidColorBrush(Windows.UI.Colors.White),
                };
                item.Tapped += (s, a) =>
                {
                    a.Handled = true;
                    pick();
                    CloseDelaySheet(true);
                };
                list.Children.Add(item);
            }

            // Full-window layer: dims the page a little and closes the sheet when tapped.
            var layer = new Grid
            {
                Width = bounds.Width,
                Height = bounds.Height,
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x66, 0, 0, 0)),
            };
            layer.Tapped += (s, a) => CloseDelaySheet(true);
            list.Tapped += (s, a) => a.Handled = true;
            layer.Children.Add(list);
            list.Transitions = new Windows.UI.Xaml.Media.Animation.TransitionCollection
            {
                new Windows.UI.Xaml.Media.Animation.PaneThemeTransition { Edge = Windows.UI.Xaml.Controls.Primitives.EdgeTransitionLocation.Bottom },
            };

            _delaySheet = new Windows.UI.Xaml.Controls.Primitives.Popup { Child = layer };
            _delaySheet.IsOpen = true;
        }

        /// <summary>Closes the sheet; animated, it slides back down first (leaving the page: at once).</summary>
        private void CloseDelaySheet(bool animate = false)
        {
            var popup = _delaySheet;
            if (popup == null) return;
            _delaySheet = null;
            Action close = () => { popup.IsOpen = false; popup.Child = null; };
            var layer = popup.Child as Panel;
            if (!animate || layer == null || layer.Children.Count == 0) { close(); return; }
            layer.IsHitTestVisible = false;
            var sheet = layer.Children[0];
            // The sheet slides down; then the dimmed layer behind it fades away.
            Motion.SheetDown(sheet, null, () => Motion.Fade(layer, 1, 0, 0.12, close));
        }
        // ---------------------------------------------------------------- queue

        private void UpdateQueue()
        {
            var p = Player.Instance;
            var q = p.Queue;
            if (!ReferenceEquals(q, _queueRef))
            {
                _queueRef = q;
                _rows = new List<QueueRow>(q.Count);
                for (int i = 0; i < q.Count; i++) _rows.Add(new QueueRow(q[i], i));
                _markedIndex = -1;
                QueueList.ItemsSource = _rows;
            }
            int idx = p.Index;
            if (idx == _markedIndex) return;
            if (_markedIndex >= 0 && _markedIndex < _rows.Count) _rows[_markedIndex].IsCurrent = false;
            _markedIndex = idx;
            if (idx >= 0 && idx < _rows.Count)
            {
                _rows[idx].IsCurrent = true;
                if (Hub.SelectedIndex != QueueIndex) QueueList.ScrollIntoView(_rows[idx], ScrollIntoViewAlignment.Leading);
            }
        }

        private void Hub_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (QueueList == null) return;
            if (Hub.SelectedIndex == QueueIndex && _markedIndex >= 0 && _markedIndex < _rows.Count)
                QueueList.ScrollIntoView(_rows[_markedIndex], ScrollIntoViewAlignment.Leading);
        }

        private void Queue_ItemClick(object sender, ItemClickEventArgs e)
        {
            var row = e.ClickedItem as QueueRow;
            if (row != null) Player.Instance.JumpTo(row.Index);
        }

        // ---------------------------------------------------------------- rating

        private void PaintRating()
        {
            var t = Player.Instance.Current;
            string r = null;
            if (t != null) Ratings.TryGetValue(t.VideoId, out r);
            // Thumbs rate the YouTube song; a phone song has none to rate.
            LikeButton.IsEnabled = DislikeButton.IsEnabled = !LocalMusic.IsLocal(t);
            // updowncontrol.xaml states: the chosen thumb's circle fills with the accent at full
            // opacity; otherwise it is black at 0.2.
            var accent = (Brush)Application.Current.Resources["MixAccentBrush"];
            var black = (Brush)Application.Current.Resources["BlackBrush"];
            LikeFill.Fill = r == "like" ? accent : black;
            LikeFill.Opacity = r == "like" ? 1 : 0.2;
            DislikeFill.Fill = r == "dislike" ? accent : black;
            DislikeFill.Opacity = r == "dislike" ? 1 : 0.2;
        }

        private void Like_Click(object sender, RoutedEventArgs e) => Rate("like");
        private void Dislike_Click(object sender, RoutedEventArgs e) => Rate("dislike");

        private async void Rate(string rating)
        {
            var t = Player.Instance.Current;
            if (t == null || LocalMusic.IsLocal(t)) return;
            string cur;
            Ratings.TryGetValue(t.VideoId, out cur);
            var next = cur == rating ? "none" : rating;
            LikeButton.IsEnabled = DislikeButton.IsEnabled = false;
            RateStatus.Visibility = Visibility.Collapsed;
            try
            {
                await Google.RateAsync(t.VideoId, next);
                Ratings[t.VideoId] = next;
                // Thumbs down on the playing track: move on, like the radio player did.
                if (next == "dislike" && Player.Instance.Current == t) Player.Instance.Next();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("rate: " + ex);
                RateStatus.Text = "couldn't save the rating: " + Ui.Message(ex, false);
                RateStatus.Visibility = Visibility.Visible;
            }
            finally
            {
                LikeButton.IsEnabled = DislikeButton.IsEnabled = true;
                PaintRating();
            }
        }
    }
}
