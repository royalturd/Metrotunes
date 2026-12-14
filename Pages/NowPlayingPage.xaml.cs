using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using MetroTunes.Core;
using MetroTunes.Services;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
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
        // Ratings set in this session (the Data API rating is not read back for every track).
        private static readonly Dictionary<string, string> Ratings = new Dictionary<string, string>();

        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private bool _active;
        private bool _dragging;
        private bool _settingSeek;

        private IReadOnlyList<Track> _queueRef;
        private List<QueueRow> _rows = new List<QueueRow>();
        private int _markedIndex = -1;
        private string _shownId;

        public NowPlayingPage()
        {
            InitializeComponent();
            _timer.Tick += (s, e) => UpdatePosition();
            SeekBar.AddHandler(PointerPressedEvent, new PointerEventHandler(Seek_PointerPressed), true);
            SeekBar.AddHandler(PointerReleasedEvent, new PointerEventHandler(Seek_PointerReleased), true);
            SeekBar.AddHandler(PointerCanceledEvent, new PointerEventHandler(Seek_PointerReleased), true);
            SeekBar.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(Seek_PointerReleased), true);
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _active = true;
            if (e.Parameter as string == "queue") Hub.SelectedIndex = 1;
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
                BackArt.Source = null;
                _shownId = null;
            }
            else if (t.VideoId != _shownId)
            {
                _shownId = t.VideoId;
                SongTitle.Text = t.Title ?? "";
                SongArtist.Text = t.Artist ?? "";
                Art.Source = Ui.Bitmap(t.ThumbUrl, 440);
                BackArt.Source = Ui.Bitmap(t.ThumbUrl, 720);
                RateStatus.Visibility = Visibility.Collapsed;
            }

            bool signedIn = false;
            try { signedIn = Google.SignedIn; } catch (Exception ex) { Debug.WriteLine(ex.Message); }
            RatePanel.Visibility = Ui.Show(signedIn && t != null);
            PaintRating();

            PlayButton.Content = p.IsPlaying ? "" : "";
            NextButton.IsEnabled = p.Index + 1 < p.Queue.Count;

            UpdateQueue();
            UpdatePosition();
        }

        private void UpdatePosition()
        {
            var p = Player.Instance;
            var len = p.Length;
            var pos = p.Position;
            LenText.Text = Ui.Time(len);
            if (_dragging) return;
            PosText.Text = Ui.Time(pos);
            _settingSeek = true;
            SeekBar.Maximum = Math.Max(1, len.TotalSeconds);
            SeekBar.Value = Math.Min(SeekBar.Maximum, Math.Max(0, pos.TotalSeconds));
            _settingSeek = false;
        }

        // ---------------------------------------------------------------- seek

        private void Seek_PointerPressed(object sender, PointerRoutedEventArgs e) => _dragging = true;

        private void Seek_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            if (_settingSeek) return;
            Player.Instance.Seek(TimeSpan.FromSeconds(SeekBar.Value));
            PosText.Text = Ui.Time(TimeSpan.FromSeconds(SeekBar.Value));
        }

        // ---------------------------------------------------------------- transport

        private void Prev_Click(object sender, RoutedEventArgs e) => Player.Instance.Previous();
        private void Play_Click(object sender, RoutedEventArgs e) => Player.Instance.Toggle();
        private void Next_Click(object sender, RoutedEventArgs e) => Player.Instance.Next();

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
                if (Hub.SelectedIndex != 1) QueueList.ScrollIntoView(_rows[idx], ScrollIntoViewAlignment.Leading);
            }
        }

        private void Hub_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (QueueList == null) return;
            if (Hub.SelectedIndex == 1 && _markedIndex >= 0 && _markedIndex < _rows.Count)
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
