using System;
using System.Collections.Generic;
using System.Diagnostics;
using MetroTunes.Core;
using Windows.Graphics.Display;
using Windows.Storage;
using Windows.System.Display;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Shapes;

namespace MetroTunes.Services
{
    /// <summary>
    /// Zune-style now-playing screensaver. After IdleDelay without input while music plays and
    /// the app is in front, a full-screen popup shows a flipping album-art mosaic, the artist
    /// name in huge drifting type and a small now-playing block that moves around (burn-in).
    ///
    /// The phone must not lock while the screensaver waits or runs, so a DisplayRequest is held
    /// whenever the feature is on, the window is visible and music plays (or the screensaver is
    /// up). It is released when playback stops (after PausedGrace with the screensaver up), when
    /// the app goes to the background or when the setting is turned off, so the normal screen
    /// timeout and lock come back. UI thread only.
    /// </summary>
    public static class Screensaver
    {
        private const string Key = "screensaver";
        internal static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(30);
        internal static readonly TimeSpan PausedGrace = TimeSpan.FromMinutes(2);

        private static DisplayRequest _request;
        private static bool _held;
        private static bool _armed;
        private static DispatcherTimer _idle;
        private static CoreDispatcher _dispatcher;
        private static ZuneScreen _screen;

        /// <summary>The "screensaver" setting, on by default.</summary>
        public static bool Enabled
        {
            get { return ApplicationData.Current.LocalSettings.Values[Key] as bool? ?? true; }
            set
            {
                ApplicationData.Current.LocalSettings.Values[Key] = value;
                if (_idle != null) Refresh();
            }
        }

        public static bool IsShowing => _screen != null;

        /// <summary>Starts watching input and playback. Call once, with the window's root element.</summary>
        public static void Init(UIElement root)
        {
            if (_idle != null || root == null) return;
            _dispatcher = Window.Current.Dispatcher;
            _idle = new DispatcherTimer { Interval = IdleDelay };
            _idle.Tick += (s, e) => { _idle.Stop(); TryShow(); };

            // handledEventsToo: buttons, lists and pivots mark their input handled.
            root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPointer), true);
            root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnPointer), true);
            root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnPointer), true);
            root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKey), true);

            Window.Current.VisibilityChanged += (s, e) => Refresh();
            Player.Instance.Changed += (s, e) =>
            {
                var ignored = _dispatcher.RunAsync(CoreDispatcherPriority.Normal, Refresh);
            };
            Refresh();
        }

        /// <summary>Shows the screensaver now (if music plays), without waiting for the idle delay.</summary>
        public static void Show()
        {
            if (_screen != null || _idle == null || !Enabled || !Player.Instance.IsPlaying) return;
            _idle.Stop();
            Hold();
            try
            {
                _screen = new ZuneScreen();
                _screen.Open();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Screensaver failed to open: " + ex);
                ErrorLog.Append(ex);
                _screen = null;
                Refresh();
            }
        }

        /// <summary>Closes the screensaver and starts the idle wait again. False if it was not up.</summary>
        public static bool Dismiss()
        {
            if (!Close()) return false;
            Refresh();
            return true;
        }

        private static void OnPointer(object sender, PointerRoutedEventArgs e) => Activity();

        private static void OnKey(object sender, KeyRoutedEventArgs e) => Activity();

        /// <summary>User input on the page: push the screensaver back by IdleDelay.</summary>
        private static void Activity()
        {
            if (!_armed || _screen != null) return;
            _idle.Stop();
            _idle.Start();
        }

        private static void TryShow()
        {
            if (!Window.Current.Visible) return;
            // Never cover the sign-in code the user is copying to another device.
            if ((Window.Current.Content as Frame)?.Content is SignInPage) { _idle.Start(); return; }
            Show();
        }

        /// <summary>Re-reads setting, window and playback state; holds or releases the display.</summary>
        private static void Refresh()
        {
            if (_idle == null) return;
            bool on = Enabled && Window.Current.Visible;
            if (!on)
            {
                Close();
                _armed = false;
                _idle.Stop();
                Release();
                return;
            }
            if (_screen != null)
            {
                _screen.Update();
                Hold();
                return;
            }
            _armed = Player.Instance.IsPlaying;
            if (_armed)
            {
                Hold();
                if (!_idle.IsEnabled) _idle.Start();
            }
            else
            {
                _idle.Stop();
                Release();
            }
        }

        /// <summary>Called by the screen once playback has stayed stopped for PausedGrace.</summary>
        internal static void Expire()
        {
            Close();
            Refresh();
        }

        private static bool Close()
        {
            var s = _screen;
            if (s == null) return false;
            _screen = null;
            s.Close();
            return true;
        }

        private static void Hold()
        {
            if (_held) return;
            try
            {
                if (_request == null) _request = new DisplayRequest();
                _request.RequestActive();
                _held = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("DisplayRequest.RequestActive failed: " + ex.Message);
            }
        }

        private static void Release()
        {
            if (!_held) return;
            _held = false;
            try { _request.RequestRelease(); }
            catch (Exception ex) { Debug.WriteLine("DisplayRequest.RequestRelease failed: " + ex.Message); }
        }
    }

    /// <summary>The screensaver popup itself. Built in code; owned by Screensaver.</summary>
    internal sealed class ZuneScreen
    {
        private static readonly TimeSpan FlipEvery = TimeSpan.FromSeconds(2.5);
        private const int MoveEverySeconds = 40;   // the now-playing block hops corners (burn-in)
        private const double Gap = 2;
        private const int PoolMax = 40;

        private readonly Random _rnd = new Random();
        private readonly Popup _popup = new Popup { IsLightDismissEnabled = false };
        private readonly Grid _root = new Grid { Background = new SolidColorBrush(Colors.Black) };
        private readonly Canvas _mosaic = new Canvas { Opacity = 0.5, IsHitTestVisible = false };
        private readonly Canvas _type = new Canvas { IsHitTestVisible = false };
        private readonly Grid _info = new Grid { IsHitTestVisible = false };
        private readonly Image _art = new Image { Stretch = Stretch.UniformToFill };
        private readonly TextBlock _title = new TextBlock();
        private readonly TextBlock _artist = new TextBlock();
        private readonly TextBlock _time = new TextBlock();
        private readonly Rectangle _bar = new Rectangle { Height = 3, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly DispatcherTimer _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly DispatcherTimer _flipper = new DispatcherTimer { Interval = FlipEvery };
        private readonly List<Tile> _tiles = new List<Tile>();
        private readonly List<Storyboard> _drifts = new List<Storyboard>();
        private readonly List<string> _pool = new List<string>();

        private double _w, _h, _scale;
        private int _poolNext;
        private Tile _loading;      // tile whose back image is loading for the next flip
        private Tile _lastFlipped;
        private string _shownId;
        private int _seconds;
        private int _stoppedSeconds;
        private const double InfoWidth = 220;

        private sealed class Tile
        {
            public Grid Root;
            public Image Front;
            public Image Back;
            public PlaneProjection Turn;
            public double Size;
            public bool Busy;
        }

        public void Open()
        {
            var b = Window.Current.Bounds;
            _w = b.Width;
            _h = b.Height;
            try { _scale = DisplayInformation.GetForCurrentView().RawPixelsPerViewPixel; }
            catch { _scale = 2; }
            if (_scale <= 0) _scale = 1;

            _root.Width = _w;
            _root.Height = _h;
            _root.Opacity = 0;
            _root.Children.Add(_mosaic);
            _root.Children.Add(Shade());
            _root.Children.Add(_type);
            _root.Children.Add(BuildInfo());
            _root.PointerPressed += (s, e) => { e.Handled = true; Screensaver.Dismiss(); };
            _root.KeyDown += (s, e) => { e.Handled = true; Screensaver.Dismiss(); };

            FillPool(Player.Instance.Current);
            BuildMosaic();
            Update();

            _popup.Child = _root;
            _popup.IsOpen = true;
            Window.Current.SizeChanged += OnSizeChanged;
            Fade(_root, 0, 1, 800);

            _clock.Tick += (s, e) => OnClock();
            _flipper.Tick += (s, e) => FlipNext();
            _clock.Start();
            _flipper.Start();
            PreloadNext();
        }

        public void Close()
        {
            Window.Current.SizeChanged -= OnSizeChanged;
            _clock.Stop();
            _flipper.Stop();
            foreach (var sb in _drifts) sb.Stop();
            _drifts.Clear();
            _popup.IsOpen = false;
            _popup.Child = null;
            _root.Children.Clear();
            _tiles.Clear();
        }

        // Rotation or resize: just get out of the way, the idle wait starts again.
        private void OnSizeChanged(object sender, WindowSizeChangedEventArgs e) => Screensaver.Dismiss();

        /// <summary>New track (or playback state): refresh text, art and the big type.</summary>
        public void Update()
        {
            var t = Player.Instance.Current;
            UpdateTime();
            if (t == null || t.VideoId == _shownId) return;
            _shownId = t.VideoId;

            _title.Text = Ui.Lower(t.Title);
            _artist.Text = Ui.Lower(t.Artist);
            _art.Source = Ui.Bitmap(t.ThumbUrl, (int)(96 * _scale));
            if (!string.IsNullOrEmpty(t.ThumbUrl) && !_pool.Contains(t.ThumbUrl))
            {
                if (_pool.Count >= PoolMax) _pool.RemoveAt(_pool.Count - 1);
                // Next in line for a flip, so the new art shows up in the mosaic soon.
                _pool.Insert(_pool.Count == 0 ? 0 : _poolNext % _pool.Count, t.ThumbUrl);
            }
            BuildType(t);
        }

        // ---------------------------------------------------------------- layout

        /// <summary>Black gradient over the lower part so the now-playing text stays readable.</summary>
        private static UIElement Shade()
        {
            var g = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
            g.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x00, 0, 0, 0), Offset = 0.35 });
            g.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xB0, 0, 0, 0), Offset = 1 });
            return new Rectangle { Fill = g, IsHitTestVisible = false };
        }

        private UIElement BuildInfo()
        {
            var white = new SolidColorBrush(Colors.White);
            _info.Width = InfoWidth;
            _info.HorizontalAlignment = HorizontalAlignment.Left;
            _info.VerticalAlignment = VerticalAlignment.Bottom;
            _info.Margin = new Thickness(18, 0, 18, 36);
            _info.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            _info.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var artBox = new Grid { Width = 72, Height = 72, VerticalAlignment = VerticalAlignment.Top, Background = Accent() };
            artBox.Children.Add(_art);
            _info.Children.Add(artBox);

            var text = new StackPanel { Margin = new Thickness(10, -4, 0, 0) };
            Grid.SetColumn(text, 1);
            _title.FontFamily = Font("FontSemiBold");
            _title.FontSize = 17;
            _title.Foreground = white;
            _title.TextTrimming = TextTrimming.CharacterEllipsis;
            _artist.FontFamily = Font("FontNormal");
            _artist.FontSize = 14;
            _artist.Foreground = (Brush)Application.Current.Resources["SubtleBrush"];
            _artist.TextTrimming = TextTrimming.CharacterEllipsis;
            _time.FontFamily = Font("FontNormal");
            _time.FontSize = 11;
            _time.Foreground = (Brush)Application.Current.Resources["SubtleBrush"];
            _time.Margin = new Thickness(0, 6, 0, 0);
            text.Children.Add(_title);
            text.Children.Add(_artist);
            text.Children.Add(_time);

            var track = new Grid { Height = 3, Margin = new Thickness(0, 4, 0, 0), Background = (Brush)Application.Current.Resources["SemiWhiteBrush"] };
            _bar.Fill = Accent();
            _bar.Width = 0;
            track.Children.Add(_bar);
            text.Children.Add(track);

            _info.Children.Add(text);
            return _info;
        }

        /// <summary>Mosaic of square tiles, a few of them double size, covering the screen.</summary>
        private void BuildMosaic()
        {
            int cols = Math.Max(3, (int)Math.Round(_w / 120));
            double size = _w / cols;
            int rows = (int)Math.Ceiling(_h / size);
            var used = new bool[rows, cols];
            var order = Shuffled(_pool);
            int n = 0;
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    if (used[r, c]) continue;
                    int span = 1;
                    if (r + 1 < rows && c + 1 < cols && !used[r, c + 1] && !used[r + 1, c] && !used[r + 1, c + 1]
                        && _rnd.NextDouble() < 0.2)
                        span = 2;
                    for (int dr = 0; dr < span; dr++)
                        for (int dc = 0; dc < span; dc++)
                            used[r + dr, c + dc] = true;
                    var url = order.Count > 0 ? order[n++ % order.Count] : null;
                    AddTile(c * size, r * size, size * span, url);
                }
            }
        }

        private void AddTile(double x, double y, double size, string url)
        {
            var s = size - Gap;
            var accent = (Color)Application.Current.Resources["MixAccentColor"];
            var t = new Tile
            {
                Size = s,
                Turn = new PlaneProjection(),
                Front = new Image { Stretch = Stretch.UniformToFill },
                Back = new Image { Stretch = Stretch.UniformToFill, Opacity = 0 },
            };
            t.Root = new Grid
            {
                Width = s,
                Height = s,
                // Accent shade shows until (or instead of) the art.
                Background = new SolidColorBrush(accent) { Opacity = 0.25 + 0.6 * _rnd.NextDouble() },
                Projection = t.Turn,
            };
            t.Front.Source = Bitmap(url, s);
            t.Root.Children.Add(t.Front);
            t.Root.Children.Add(t.Back);
            Canvas.SetLeft(t.Root, x);
            Canvas.SetTop(t.Root, y);
            _mosaic.Children.Add(t.Root);
            _tiles.Add(t);
        }

        /// <summary>
        /// Big Zune type: the artist name in huge light lowercase drifting left, the title in the
        /// accent colour drifting right underneath. Both start already on screen.
        /// </summary>
        private void BuildType(Track t)
        {
            foreach (var sb in _drifts) sb.Stop();
            _drifts.Clear();
            _type.Children.Clear();

            double big = Math.Round(_h / 3.2);
            double mid = Math.Round(_h / 10);
            double top = _h * 0.06;

            var artist = Ui.Lower(string.IsNullOrEmpty(t.Artist) ? t.Title : t.Artist);
            var a = TypeLine(artist, big, "FontLight", new SolidColorBrush(Colors.White), 0.6);
            Canvas.SetTop(a, top);
            _drifts.Add(Drift(a, _w, -Width(a), 28, 0.08));

            var title = Ui.Lower(t.Title);
            if (!string.IsNullOrEmpty(title) && title != artist)
            {
                var b = TypeLine(title, mid, "FontSemiLight", Accent(), 0.9);
                Canvas.SetTop(b, top + big * 1.1);
                _drifts.Add(Drift(b, -Width(b), _w, 18, 0.9));
            }

            var album = Ui.Lower(t.Album);
            if (!string.IsNullOrEmpty(album))
            {
                var c = TypeLine(album, Math.Round(mid * 0.6), "FontLight", new SolidColorBrush(Colors.White), 0.4);
                Canvas.SetTop(c, top + big * 1.1 + mid * 1.3);
                _drifts.Add(Drift(c, _w, -Width(c), 12, 0.15));
            }
        }

        private static TextBlock TypeLine(string text, double size, string font, Brush fg, double opacity)
        {
            return new TextBlock
            {
                Text = text ?? "",
                FontFamily = Font(font),
                FontSize = size,
                Foreground = fg,
                Opacity = opacity,
                TextWrapping = TextWrapping.NoWrap,
                IsHitTestVisible = false,
            };
        }

        private static double Width(FrameworkElement el)
        {
            el.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            return el.DesiredSize.Width;
        }

        /// <summary>
        /// Endless slide of el along X from "from" to "to" at pxPerSec, entered on screen so that
        /// its left edge (moving left) or right edge (moving right) sits at lead x screen width (render transform: runs on the compositor).
        /// </summary>
        private Storyboard Drift(FrameworkElement el, double from, double to, double pxPerSec, double lead)
        {
            _type.Children.Add(el);
            var tt = new TranslateTransform { X = from };
            el.RenderTransform = tt;
            var dist = Math.Abs(to - from);
            var secs = Math.Max(1, dist / pxPerSec);
            var anim = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = new Duration(TimeSpan.FromSeconds(secs)),
                RepeatBehavior = RepeatBehavior.Forever,
            };
            Storyboard.SetTarget(anim, tt);
            Storyboard.SetTargetProperty(anim, "X");
            var sb = new Storyboard();
            sb.Children.Add(anim);
            sb.Begin();

            // Skip ahead so the line is already partly on screen.
            double start = to < from ? _w * lead : _w * lead + from;
            double frac = to < from ? (from - start) / dist : (start - from) / dist;
            if (frac > 0 && frac < 1) sb.Seek(TimeSpan.FromSeconds(secs * frac));
            return sb;
        }

        // ---------------------------------------------------------------- motion

        private void OnClock()
        {
            _seconds++;
            UpdateTime();

            if (Player.Instance.IsPlaying) _stoppedSeconds = 0;
            else if (++_stoppedSeconds >= (int)Screensaver.PausedGrace.TotalSeconds)
            {
                // Stopped for a while: let the phone time out and lock as usual.
                Screensaver.Expire();
                return;
            }

            if (_seconds % MoveEverySeconds == 0) MoveInfo();
        }

        private void UpdateTime()
        {
            var p = Player.Instance;
            var len = p.Length;
            var pos = p.Position;
            _time.Text = len > TimeSpan.Zero ? Ui.Time(pos) + " / " + Ui.Time(len) : Ui.Time(pos);
            double frac = len > TimeSpan.Zero ? Math.Max(0, Math.Min(1, pos.TotalSeconds / len.TotalSeconds)) : 0;
            _bar.Width = (InfoWidth - 82) * frac;
        }

        /// <summary>Fades the now-playing block out, moves it to another corner, fades it back in.</summary>
        private void MoveInfo()
        {
            var sb = Fade(_info, 1, 0, 400);
            sb.Completed += (s, e) =>
            {
                bool right = _rnd.Next(2) == 0;
                bool topSide = _rnd.Next(3) == 0;   // mostly at the bottom, under the shade
                double dx = 12 + _rnd.Next(18), dy = 24 + _rnd.Next(30);
                _info.HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                _info.VerticalAlignment = topSide ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                _info.Margin = new Thickness(dx, topSide ? dy : 0, dx, topSide ? 0 : dy);
                Fade(_info, 0, 1, 600);
            };
        }

        /// <summary>Flips the tile whose next art was preloaded, then picks the next one to load.</summary>
        private void FlipNext()
        {
            var t = _loading;
            _loading = null;
            if (t != null && !t.Busy) Flip(t);
            PreloadNext();
        }

        private void PreloadNext()
        {
            if (_tiles.Count == 0 || _pool.Count == 0) return;
            Tile t = null;
            for (int i = 0; i < 6 && (t == null || t == _lastFlipped || t.Busy); i++)
                t = _tiles[_rnd.Next(_tiles.Count)];
            if (t == null || t.Busy) return;
            var url = _pool[_poolNext++ % _pool.Count];
            t.Back.Source = Bitmap(url, t.Size);   // in the tree at opacity 0, so it loads now
            _loading = t;
        }

        /// <summary>Live-tile style flip about the horizontal axis, swapping in the back image half way.</summary>
        private void Flip(Tile t)
        {
            t.Busy = true;
            _lastFlipped = t;
            var down = Rotate(t.Turn, 0, 90, 260, EasingMode.EaseIn);
            down.Completed += (s, e) =>
            {
                var old = t.Front;
                t.Front = t.Back;
                t.Back = old;
                t.Front.Opacity = 1;
                t.Back.Opacity = 0;
                t.Back.Source = null;
                var up = Rotate(t.Turn, -90, 0, 320, EasingMode.EaseOut);
                up.Completed += (s2, e2) => t.Busy = false;
            };
        }

        private static Storyboard Rotate(PlaneProjection p, double from, double to, int ms, EasingMode mode)
        {
            var a = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
                EasingFunction = new QuadraticEase { EasingMode = mode },
            };
            Storyboard.SetTarget(a, p);
            Storyboard.SetTargetProperty(a, "RotationX");
            var sb = new Storyboard();
            sb.Children.Add(a);
            sb.Begin();
            return sb;
        }

        private static Storyboard Fade(UIElement el, double from, double to, int ms)
        {
            var a = new DoubleAnimation { From = from, To = to, Duration = new Duration(TimeSpan.FromMilliseconds(ms)) };
            Storyboard.SetTarget(a, el);
            Storyboard.SetTargetProperty(a, "Opacity");
            var sb = new Storyboard();
            sb.Children.Add(a);
            sb.Begin();
            return sb;
        }

        // ---------------------------------------------------------------- art

        /// <summary>Art for the mosaic: the current queue first, then recently played.</summary>
        private void FillPool(Track current)
        {
            _pool.Clear();
            if (current != null) AddToPool(current.ThumbUrl);
            foreach (var t in Player.Instance.Queue)
            {
                if (_pool.Count >= PoolMax) break;
                AddToPool(t.ThumbUrl);
            }
            foreach (var t in Recent.Tracks()) AddToPool(t.ThumbUrl);
        }

        private void AddToPool(string url)
        {
            if (_pool.Count < PoolMax && Ui.Img(url) != null && !_pool.Contains(url)) _pool.Add(url);
        }

        private List<string> Shuffled(List<string> src)
        {
            var l = new List<string>(src);
            for (int i = l.Count - 1; i > 0; i--)
            {
                int j = _rnd.Next(i + 1);
                var tmp = l[i]; l[i] = l[j]; l[j] = tmp;
            }
            return l;
        }

        private ImageSource Bitmap(string url, double size) => Ui.Bitmap(url, (int)Math.Ceiling(size * _scale));

        private static Brush Accent() => (Brush)Application.Current.Resources["MixAccentBrush"];

        private static FontFamily Font(string key) => (FontFamily)Application.Current.Resources[key];
    }
}
