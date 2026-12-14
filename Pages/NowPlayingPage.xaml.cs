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
    public sealed partial class NowPlayingPage : Page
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

        public NowPlayingPage()
        {
            InitializeComponent();
            _timer.Tick += (s, e) => UpdatePosition();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _active = true;
            if (e.Parameter as string == "queue") Hub.SelectedIndex = QueueIndex;
            Player.Instance.Changed += OnPlayerChanged;
            Window.Current.VisibilityChanged += OnWindowVisibilityChanged;
            Update();
            UpdateTimer();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _active = false;
            Player.Instance.Changed -= OnPlayerChanged;
            Window.Current.VisibilityChanged -= OnWindowVisibilityChanged;
            UpdateTimer();
        }

        private void OnWindowVisibilityChanged(object sender, VisibilityChangedEventArgs e) => UpdateTimer();

        private void UpdateTimer()
        {
            bool run = _active && Window.Current.Visible;
            if (run && !_timer.IsEnabled) { _timer.Start(); UpdatePosition(); }
            else if (!run && _timer.IsEnabled) _timer.Stop();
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
            }
            else if (t.VideoId != _shownId)
            {
                _shownId = t.VideoId;
                SongTitle.Text = t.Title ?? "";
                SongArtist.Text = t.Artist ?? "";
                Art.Source = Ui.Bitmap(t.ThumbUrl, 440);
                Backdrop.Apply(BackArt, t.ThumbUrl, 720);
                RateStatus.Visibility = Visibility.Collapsed;
                UpdateAbout(t);
            }

            bool signedIn = false;
            try { signedIn = Google.SignedIn; } catch (Exception ex) { Debug.WriteLine(ex.Message); }
            RatePanel.Visibility = Ui.Show(signedIn && t != null);
            PaintRating();

            PlayButton.Content = p.IsPlaying ? "" : "";
            NextButton.IsEnabled = p.Index + 1 < p.Queue.Count || p.Repeat;
            var accent = (Brush)Application.Current.Resources["MixAccentBrush"];
            var white = (Brush)Application.Current.Resources["WhiteBrush"];
            ShuffleToggle.Foreground = p.Shuffle ? accent : white;
            RepeatToggle.Foreground = p.Repeat ? accent : white;
            BlurToggle.Foreground = Backdrop.Blur ? accent : white;
            ScreensaverToggle.Foreground = Screensaver.Enabled ? accent : white;
            LockArtToggle.Foreground = LockScreenArt.Enabled ? accent : white;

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
            PosText.Text = Ui.Time(pos);
            Progress.Value = len > TimeSpan.Zero ? Math.Min(100, 100 * pos.TotalSeconds / len.TotalSeconds) : 0;
        }

        // ---------------------------------------------------------------- about

        private void UpdateAbout(Track t)
        {
            AboutArtist.Text = t == null ? "" : Ui.Upper(t.Artist);
            MoreFromArtist.Visibility = Ui.Show(t != null && !string.IsNullOrEmpty(t.ArtistId));
            AlbumLink.Visibility = Ui.Show(t != null && !string.IsNullOrEmpty(t.AlbumId));
            AlbumName.Text = t == null ? "" : (t.Album ?? "");
            AboutEmpty.Visibility = Ui.Show(MoreFromArtist.Visibility == Visibility.Collapsed
                                            && AlbumLink.Visibility == Visibility.Collapsed);
        }

        private void MoreFromArtist_Click(object sender, RoutedEventArgs e)
        {
            var t = Player.Instance.Current;
            if (t == null || string.IsNullOrEmpty(t.ArtistId)) return;
            Nav.Go(typeof(ArtistPage), new Item { Kind = ItemKind.Artist, Id = t.ArtistId, Title = t.Artist });
        }

        private void Album_Click(object sender, RoutedEventArgs e)
        {
            var t = Player.Instance.Current;
            if (t == null || string.IsNullOrEmpty(t.AlbumId)) return;
            Nav.Go(typeof(CollectionPage),
                new Item { Kind = ItemKind.Album, Id = t.AlbumId, Title = t.Album, Subtitle = t.Artist, ThumbUrl = t.ThumbUrl });
        }

        // ---------------------------------------------------------------- transport

        private void Prev_Click(object sender, RoutedEventArgs e) => Player.Instance.Previous();
        private void Play_Click(object sender, RoutedEventArgs e) => Player.Instance.Toggle();
        private void Next_Click(object sender, RoutedEventArgs e) => Player.Instance.Next();
        private void Shuffle_Click(object sender, RoutedEventArgs e) => Player.Instance.Shuffle = !Player.Instance.Shuffle;
        private void Repeat_Click(object sender, RoutedEventArgs e) => Player.Instance.Repeat = !Player.Instance.Repeat;

        private void Blur_Click(object sender, RoutedEventArgs e)
        {
            Backdrop.Blur = !Backdrop.Blur;
            var t = Player.Instance.Current;
            Backdrop.Apply(BackArt, t?.ThumbUrl, 720);
            BlurToggle.Foreground = (Brush)Application.Current.Resources[Backdrop.Blur ? "MixAccentBrush" : "WhiteBrush"];
        }

        private bool _heldScreensaver; // a hold also ends in a Click; that one must not toggle

        private void Screensaver_Click(object sender, RoutedEventArgs e)
        {
            if (_heldScreensaver) { _heldScreensaver = false; return; }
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
            LockArtToggle.Foreground =
                (Brush)Application.Current.Resources[LockScreenArt.Enabled ? "MixAccentBrush" : "WhiteBrush"];
        }

        private void PaintScreensaver()
        {
            ScreensaverToggle.Foreground =
                (Brush)Application.Current.Resources[Screensaver.Enabled ? "MixAccentBrush" : "WhiteBrush"];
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
            var accent = (Brush)Application.Current.Resources["MixAccentBrush"];
            var white = (Brush)Application.Current.Resources["WhiteBrush"];
            LikeButton.Foreground = r == "like" ? accent : white;
            DislikeButton.Foreground = r == "dislike" ? accent : white;
        }

        private void Like_Click(object sender, RoutedEventArgs e) => Rate("like");
        private void Dislike_Click(object sender, RoutedEventArgs e) => Rate("dislike");

        private async void Rate(string rating)
        {
            var t = Player.Instance.Current;
            if (t == null) return;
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
                RateStatus.Text = "couldn't save the rating. " + ex.Message;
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
