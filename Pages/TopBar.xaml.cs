using System;
using MetroTunes.Services;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace MetroTunes
{
    /// <summary>
    /// MixRadio's title bar for every page except the hub and the player: home button, divider,
    /// page title and, while a song plays, the elapsed time (tap it to open the player).
    /// </summary>
    public sealed partial class TopBar : UserControl
    {
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
            nameof(Text), typeof(string), typeof(TopBar),
            new PropertyMetadata("", (d, e) => ((TopBar)d).TitleText.Text = Ui.Upper(e.NewValue as string)));

        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private bool _loaded;
        private int _mode = -1;

        public TopBar()
        {
            InitializeComponent();
            _timer.Tick += (s, e) => UpdateCounter();
            Loaded += (s, e) =>
            {
                _loaded = true;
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
            });
        }

        private void UpdateTimer()
        {
            bool run = _loaded && Window.Current.Visible && Player.Instance.Current != null;
            if (run && !_timer.IsEnabled) _timer.Start();
            else if (!run && _timer.IsEnabled) _timer.Stop();
        }

        private void UpdateCounter()
        {
            if (Player.Instance.Current == null)
            {
                // HideCounter: no counter, title runs to the edge.
                CounterButton.Visibility = Visibility.Collapsed;
                if (_isHome) Visibility = Visibility.Collapsed;
                TitleText.Margin = new Thickness(9, 0, 9, 0);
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
            // UpdatePlayPosition: the title may run 60 px under the counter.
            TitleText.Margin = new Thickness(9, 0, -45, 0);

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
