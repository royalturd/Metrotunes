using System;
using System.Collections.Generic;
using MetroTunes.Services;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Animation;

namespace MetroTunes
{
    /// <summary>
    /// MixRadio's title bar for every page except the hub and the player: home button, divider,
    /// page title and, while a song plays, the elapsed time (tap it to open the player). The title
    /// then takes turns with the song and artist name.
    /// </summary>
    public sealed partial class TopBar : UserControl
    {
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
            nameof(Text), typeof(string), typeof(TopBar),
            new PropertyMetadata("", (d, e) => ((TopBar)d).UpdateTitle(false)));

        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private bool _loaded;
        private int _mode = -1;

        private const string AppName = "metrotunes";
        private const int SecondsPerName = 4;
        private Storyboard _slide;
        private string _song;      // the song the names belong to, null when nothing plays
        private int _name;         // which of Names() shows
        private int _seconds;      // how long it has been showing

        public TopBar()
        {
            InitializeComponent();
            _timer.Tick += (s, e) =>
            {
                UpdateCounter();
                NextName();
            };
            Loaded += (s, e) =>
            {
                _loaded = true;
                _song = SongKey();
                _name = _seconds = 0;
                UpdateTitle(false);
                Player.Instance.Changed += OnPlayerChanged;
                Window.Current.VisibilityChanged += OnVisibilityChanged;
                UpdateCounter();
                UpdateTimer();
            };
            Unloaded += (s, e) =>
            {
                _loaded = false;
                Player.Instance.Changed -= OnPlayerChanged;
                Window.Current.VisibilityChanged -= OnVisibilityChanged;
                UpdateTimer();
            };
        }

        /// <summary>Home hub: the bar shows only while a song plays, and its home button is dimmed.</summary>
        public bool IsHome
        {
            get { return _isHome; }
            set
            {
                _isHome = value;
                HomeButton.IsEnabled = !value;
                HomeButton.Opacity = value ? 0.35 : 1;
                UpdateCounter();
            }
        }
        private bool _isHome;

        public string Text
        {
            get { return (string)GetValue(TextProperty); }
            set { SetValue(TextProperty, value); }
        }

        private void OnVisibilityChanged(object sender, VisibilityChangedEventArgs e) => UpdateTimer();

        private void OnPlayerChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                UpdateCounter();
                UpdateTimer();
                UpdateSong();
            });
        }

        private void UpdateTimer()
        {
            bool run = _loaded && Window.Current.Visible && Player.Instance.Current != null;
            if (run && !_timer.IsEnabled) _timer.Start();
            else if (!run && _timer.IsEnabled) _timer.Stop();
        }

        private static string SongKey()
        {
            var t = Player.Instance.Current;
            return t == null ? null : t.VideoId + "|" + t.Title + "|" + t.Artist;
        }

        /// <summary>What the title goes through: the page's own name (not just the app's), song, artist.</summary>
        private List<string> Names()
        {
            var names = new List<string>();
            var t = Player.Instance.Current;
            if (t == null || Text != AppName) Add(names, Ui.Upper(Text));
            if (t != null)
            {
                Add(names, t.Title);
                Add(names, t.Artist);
            }
            if (names.Count == 0) names.Add(Ui.Upper(Text));
            return names;
        }

        // An artist's page while that artist plays: the name comes once.
        private static void Add(List<string> names, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            if (!names.Exists(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase))) names.Add(name);
        }

        /// <summary>Another song: its name shows right away. Nothing plays: back to the page's name.</summary>
        private void UpdateSong()
        {
            var song = SongKey();
            if (song == _song) return;
            _song = song;
            _seconds = 0;
            var names = Names();
            _name = song == null ? 0 : Math.Max(0, names.IndexOf(Player.Instance.Current.Title));
            UpdateTitle(song != null);
        }

        private void NextName()
        {
            if (++_seconds < SecondsPerName) return;
            _seconds = 0;
            _name++;
            UpdateTitle(true);
        }

        private void UpdateTitle(bool slide)
        {
            var names = Names();
            if (_name >= names.Count) _name = 0;
            var text = names[_name];
            if (text == TitleText.Text) return;
            _slide?.Stop();
            OldText.Text = TitleText.Text;
            TitleText.Text = text;
            if (!slide || Visibility == Visibility.Collapsed) return;
            _slide = new Storyboard();
            Move(TitleText, 18, 0, 0, 1);
            Move(OldText, 0, -18, 1, 0);
            _slide.Begin();
        }

        private void Move(TextBlock text, double fromY, double toY, double fromOpacity, double toOpacity)
        {
            var time = new Duration(TimeSpan.FromMilliseconds(350));
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var y = new DoubleAnimation { From = fromY, To = toY, Duration = time, EasingFunction = ease };
            Storyboard.SetTarget(y, text.RenderTransform);
            Storyboard.SetTargetProperty(y, "Y");
            var o = new DoubleAnimation { From = fromOpacity, To = toOpacity, Duration = time, EasingFunction = ease };
            Storyboard.SetTarget(o, text);
            Storyboard.SetTargetProperty(o, "Opacity");
            _slide.Children.Add(y);
            _slide.Children.Add(o);
        }

        private void UpdateCounter()
        {
            if (Player.Instance.Current == null)
            {
                // HideCounter: no counter, title runs to the edge.
                CounterButton.Visibility = Visibility.Collapsed;
                if (_isHome) Visibility = Visibility.Collapsed;
                Titles.Margin = new Thickness(9, 0, 9, 0);
                return;
            }
            var pos = Player.Instance.Position;
            if (pos < TimeSpan.Zero) pos = TimeSpan.Zero;
            Mins.Text = pos.TotalHours >= 1
                ? (int)pos.TotalHours + ":" + pos.Minutes.ToString("00") + ":"
                : (int)pos.TotalMinutes + ":";
            Secs.Text = pos.Seconds.ToString("00");
            CounterButton.Visibility = Visibility.Visible;
            Visibility = Visibility.Visible;
            // MixRadio let the title run 60 px under the counter; song names are long, so they end before it.
            Titles.Margin = new Thickness(9, 0, 6, 0);

            // TrackProgressTemplateSelector: hours -> long, up to 9 minutes -> short, else medium.
            int mode = pos.TotalHours >= 1 ? 2 : (pos.Minutes <= 9 ? 0 : 1);
            if (mode == _mode) return;
            _mode = mode;
            double size, secs, right;
            switch (mode)
            {
                case 0: size = 68.25; secs = 130.5; right = -37.5; break; // ShortTimeDisplay: 91, 174, margin right -50
                case 1: size = 68.25; secs = 99; right = -6; break;      // MediumTimeDisplay: 91, 132, -8
                default: size = 58.5; secs = 81; right = 0; break;       // LongTimeDisplay: 78, 108, 0
            }
            Mins.FontSize = size;
            Secs.FontSize = size;
            SecsColumn.Width = new GridLength(secs);
            Counter.Margin = new Thickness(0, -31.5, right, -25.5); // WP8 0,-42,x,-34
        }

        private void Counter_Click(object sender, RoutedEventArgs e)
        {
            if (Player.Instance.Current != null) Nav.Go(typeof(NowPlayingPage), null, Counter);
        }

        private void Home_Click(object sender, RoutedEventArgs e) => Nav.Home();
    }
}
