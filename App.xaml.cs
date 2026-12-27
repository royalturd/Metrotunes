using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using MetroTunes.Core;
using MetroTunes.Services;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Data.Json;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace MetroTunes
{
    sealed partial class App : Application
    {
        public App()
        {
            InitializeComponent();
            UnhandledException += OnUnhandledException;
            // In the background only the music should hold memory: pages drop their art (they listen
            // for EnteredBackground themselves), the blur cache goes, and the rest is collected.
            EnteredBackground += (s, e) => Trim();
            try
            {
                Windows.System.MemoryManager.AppMemoryUsageLimitChanging += (s, e) =>
                {
                    if (Windows.System.MemoryManager.AppMemoryUsage >= e.NewLimit) Trim();
                };
            }
            catch (Exception) { }
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                Debug.WriteLine("Unobserved task exception: " + e.Exception);
                e.SetObserved();
                ErrorLog.Append(e.Exception);
            };
        }

        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            var frame = Window.Current.Content as Frame;
            if (frame == null)
            {
                frame = new Frame { ContentTransitions = null }; // Nav plays MixRadio's transitions
                frame.NavigationFailed += (s, a) => Debug.WriteLine("Navigation failed: " + a.Exception);
                Window.Current.Content = frame;
                SystemNavigationManager.GetForCurrentView().BackRequested += OnBackRequested;
                Screensaver.Init(frame);
                LockScreenArt.Init();
            }
            Welcome.Init();
            if (frame.Content == null)
                frame.Navigate(typeof(MainPage));
            Window.Current.Activate();
            var pinned = PinnedMix.Parse(e.Arguments);
            if (pinned != null) Player.Instance.PlayRadio(pinned);
        }

        private static void Trim()
        {
            Backdrop.Clear();
            try
            {
                var d = Windows.ApplicationModel.Core.CoreApplication.MainView.CoreWindow.Dispatcher;
                var ignored = d.RunIdleAsync(a => { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); });
            }
            catch (Exception) { GC.Collect(); }
        }

        private static void OnBackRequested(object sender, BackRequestedEventArgs e)
        {
            // Back closes the screensaver first; it never navigates from under it.
            if (Screensaver.Dismiss() || Nav.Back()) e.Handled = true;
        }

        private static void OnUnhandledException(object sender, Windows.UI.Xaml.UnhandledExceptionEventArgs e)
        {
            Debug.WriteLine("Unhandled exception: " + e.Exception);
            // Network and parse errors must never kill the app; only let truly fatal ones through.
            var ex = e.Exception;
            ErrorLog.Append(ex);
            if (ex is OutOfMemoryException)
                return;
            e.Handled = true;
            Ui.Toast("something went wrong. details are in errors.log.");
        }

        private static Popup _statusPopup;

        /// <summary>Short non-blocking banner at the top of the window (UI thread; see Ui.Toast).</summary>
        internal static void ShowStatus(string text)
        {
            try
            {
                if (!Window.Current.Visible) return;
                if (_statusPopup != null) _statusPopup.IsOpen = false;
                var width = Window.Current.Bounds.Width;
                var banner = new Border
                {
                    Width = width,
                    Background = (Windows.UI.Xaml.Media.Brush)Current.Resources["MixAccentBrush"],
                    Padding = new Thickness(18, 10, 18, 10),
                    Child = new TextBlock
                    {
                        Text = text,
                        FontSize = 15,
                        Foreground = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Colors.White),
                        TextWrapping = TextWrapping.Wrap,
                    },
                };
                var popup = new Popup { Child = banner, IsLightDismissEnabled = false };
                banner.Tapped += (s, a) => popup.IsOpen = false;
                _statusPopup = popup;
                popup.IsOpen = true;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                timer.Tick += (s, a) =>
                {
                    timer.Stop();
                    popup.IsOpen = false;
                    if (_statusPopup == popup) _statusPopup = null;
                };
                timer.Start();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ShowStatus failed: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// Page background art, optionally blurred. The blur is done in code, without Win2D:
    /// the art is decoded at 96 px, box-blurred three times (close to a Gaussian), and shown
    /// stretched. It costs very little on the phone and works on build 15063.
    /// Call from the UI thread only.
    /// </summary>
    public static class Backdrop
    {
        private const string Key = "blur_bg";
        private const int Size = 96;      // decode size of the long side
        private const int Radius = 5;     // per box pass, in pixels at Size
        private const int CacheMax = 4;

        private static readonly List<KeyValuePair<string, WriteableBitmap>> Cache =
            new List<KeyValuePair<string, WriteableBitmap>>();

        /// <summary>The "blur background" setting, off by default.</summary>
        public static bool Blur
        {
            get { return ApplicationData.Current.LocalSettings.Values[Key] as bool? ?? false; }
            set { ApplicationData.Current.LocalSettings.Values[Key] = value; }
        }

        /// <summary>Drops the blurred art kept for reuse (the app went to the background).</summary>
        public static void Clear() => Cache.Clear();

        /// <summary>Shows url's art in target: blurred when the setting is on, else sharp at sharpWidth.</summary>
        public static async void Apply(Image target, string url, int sharpWidth)
        {
            target.Tag = url; // newest request wins when loads overlap
            var u = Ui.Img(url);
            if (u == null || !Blur)
            {
                target.Source = Ui.Bitmap(url, sharpWidth);
                return;
            }
            foreach (var c in Cache)
                if (c.Key == url) { target.Source = c.Value; return; }

            try
            {
                var wb = await MakeAsync(u);
                Cache.Add(new KeyValuePair<string, WriteableBitmap>(url, wb));
                if (Cache.Count > CacheMax) Cache.RemoveAt(0);
                if (target.Tag as string == url && Blur) target.Source = wb;
            }
            catch (Exception e)
            {
                Debug.WriteLine("blur failed: " + e.Message);
                if (target.Tag as string == url) target.Source = Ui.Bitmap(url, sharpWidth);
            }
        }

        private static async Task<WriteableBitmap> MakeAsync(Uri u)
        {
            var buf = await Http.Client.GetBufferAsync(u);
            using (var ms = new InMemoryRandomAccessStream())
            {
                await ms.WriteAsync(buf);
                ms.Seek(0);
                var dec = await BitmapDecoder.CreateAsync(ms);
                double s = (double)Size / Math.Max(dec.PixelWidth, dec.PixelHeight);
                uint w = Math.Max(1u, (uint)Math.Round(dec.PixelWidth * s));
                uint h = Math.Max(1u, (uint)Math.Round(dec.PixelHeight * s));
                var tf = new BitmapTransform
                {
                    ScaledWidth = w,
                    ScaledHeight = h,
                    InterpolationMode = BitmapInterpolationMode.Fant,
                };
                var pd = await dec.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                    tf, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
                var px = pd.DetachPixelData();
                for (int i = 0; i < 3; i++) BoxBlur(px, (int)w, (int)h, Radius);

                var wb = new WriteableBitmap((int)w, (int)h);
                using (var st = wb.PixelBuffer.AsStream()) st.Write(px, 0, px.Length);
                wb.Invalidate();
                return wb;
            }
        }

        /// <summary>One separable box blur (horizontal then vertical) over BGRA pixels, edges clamped.</summary>
        private static void BoxBlur(byte[] p, int w, int h, int r)
        {
            var tmp = new byte[p.Length];
            Pass(p, tmp, w, h, r, true);
            Pass(tmp, p, w, h, r, false);
        }

        private static void Pass(byte[] src, byte[] dst, int w, int h, int r, bool horizontal)
        {
            int lines = horizontal ? h : w;
            int len = horizontal ? w : h;
            int step = horizontal ? 4 : w * 4;
            int div = 2 * r + 1;
            for (int line = 0; line < lines; line++)
            {
                int start = horizontal ? line * w * 4 : line * 4;
                for (int c = 0; c < 4; c++)
                {
                    int sum = 0;
                    for (int k = -r; k <= r; k++) sum += src[start + Clamp(k, len) * step + c];
                    for (int i = 0; i < len; i++)
                    {
                        dst[start + i * step + c] = (byte)(sum / div);
                        sum += src[start + Clamp(i + r + 1, len) * step + c]
                             - src[start + Clamp(i - r, len) * step + c];
                    }
                }
            }
        }

        private static int Clamp(int i, int len) => i < 0 ? 0 : (i >= len ? len - 1 : i);
    }

    /// <summary>Small UI helpers shared by the pages (also used from x:Bind function bindings).</summary>
    public static class Ui
    {
        public static Uri Img(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            if (url.StartsWith("//")) url = "https:" + url;
            Uri u;
            return Uri.TryCreate(VideoThumb(url, "mqdefault") ?? url, UriKind.Absolute, out u) ? u : null;
        }

        /// <summary>
        /// A video's thumbnail without black bars. YouTube's 4:3 sizes (hqdefault, sddefault, default) have them
        /// built in above and below the wide picture; the 16:9 ones don't: mqdefault (320x180, always there)
        /// and hq720 (1280x720, not for every video). Null for anything else, also for the signed links
        /// (?sqp=), which are cut to size already.
        /// </summary>
        public static string VideoThumb(string url, string size)
        {
            if (url == null || url.IndexOf("ytimg.com/vi/", StringComparison.OrdinalIgnoreCase) < 0 || url.IndexOf('?') >= 0) return null;
            int slash = url.LastIndexOf('/');
            switch (url.Substring(slash + 1))
            {
                case "default.jpg":
                case "0.jpg":
                case "mqdefault.jpg":
                case "hqdefault.jpg":
                case "sddefault.jpg":
                    return url.Substring(0, slash + 1) + size + ".jpg";
                default: return null;
            }
        }

        /// <summary>
        /// Square art decoded at a fixed physical size (at most MaxDecode) to keep memory low. Of a wide
        /// video thumbnail that is the height, as the square shows its middle.
        /// </summary>
        public static BitmapImage Bitmap(string url, int decodeWidth)
        {
            var u = Img(url);
            if (u == null) return null;
            int size = Math.Max(1, Math.Min(decodeWidth, MaxDecode));
            if (u.Host.EndsWith("ytimg.com", StringComparison.OrdinalIgnoreCase))
            {
                var sharp = size > 180 ? VideoThumb(url, "hq720") : null;
                Uri big;
                if (sharp != null && Uri.TryCreate(sharp, UriKind.Absolute, out big))
                {
                    var bmp = new BitmapImage { DecodePixelHeight = size };
                    ExceptionRoutedEventHandler missing = null;
                    missing = (s, e) => { bmp.ImageFailed -= missing; bmp.UriSource = u; };
                    bmp.ImageFailed += missing;
                    bmp.UriSource = big;
                    return bmp;
                }
                return new BitmapImage { DecodePixelHeight = size, UriSource = u };
            }
            return new BitmapImage { DecodePixelWidth = size, UriSource = u };
        }

        private static int _maxDecode;

        /// <summary>
        /// Widest art decode: 400 px on phones that give an app under 600 MB (the 1 GB phones),
        /// else 720. A 720 px square is 2 MB of pixels; on a 1 GB phone a few of those add up.
        /// </summary>
        public static int MaxDecode
        {
            get
            {
                if (_maxDecode == 0)
                {
                    ulong limit = 0;
                    try { limit = Windows.System.MemoryManager.AppMemoryUsageLimit; } catch (Exception) { }
                    _maxDecode = limit > 0 && limit < 600UL * 1024 * 1024 ? 400 : 720;
                }
                return _maxDecode;
            }
        }

        public static string Lower(string s) => s == null ? "" : s.ToLowerInvariant();
        public static string Upper(string s) => s == null ? "" : s.ToUpperInvariant();

        public static Visibility Show(bool b) => b ? Visibility.Visible : Visibility.Collapsed;
        public static Visibility ShowText(string s) => string.IsNullOrEmpty(s) ? Visibility.Collapsed : Visibility.Visible;

        public static string Time(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            return t.TotalHours >= 1
                ? ((int)t.TotalHours) + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00")
                : ((int)t.TotalMinutes) + ":" + t.Seconds.ToString("00");
        }

        public static Track ToTrack(Item it)
        {
            if (it.Track != null) return it.Track;
            return new Track { VideoId = it.Id, Title = it.Title, Artist = it.Subtitle, ThumbUrl = it.ThumbUrl };
        }

        /// <summary>Song: play it with a radio queue behind it. Album/playlist/artist: open the page.</summary>
        public static void Open(Frame frame, Item it)
        {
            if (it == null) return;
            switch (it.Kind)
            {
                case ItemKind.Song:
                    Player.Instance.PlayRadio(ToTrack(it));
                    break;
                case ItemKind.Album:
                case ItemKind.Playlist:
                    Nav.Go(typeof(CollectionPage), it);
                    break;
                case ItemKind.Artist:
                    Nav.Go(typeof(ArtistPage), it);
                    break;
            }
        }

        /// <summary>
        /// One plain message for any load failure, MixRadio style: no raw exception text (that goes
        /// to errors.log). retry: the page has a retry link under the message.
        /// </summary>
        public static string Message(Exception ex, bool retry = true)
        {
            if (ex != null) ErrorLog.Append(ex);
            string m;
            if (Offline() || IsNetwork(ex)) m = "you're offline. check your connection";
            else if (ex is TaskCanceledException || ex is TimeoutException) m = "youtube music is taking too long to answer";
            else if (ex is HttpStatusException && ((HttpStatusException)ex).StatusCode == 404) m = "this isn't available any more";
            else m = "couldn't load this right now";
            return m + (retry ? ", then tap retry." : ".");
        }

        /// <summary>No internet connection right now (false when it can't tell).</summary>
        public static bool Offline()
        {
            try
            {
                var p = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
                return p == null || p.GetNetworkConnectivityLevel() != Windows.Networking.Connectivity.NetworkConnectivityLevel.InternetAccess;
            }
            catch (Exception) { return false; }
        }

        /// <summary>WinINet errors (0x80072EE0-0x80072F8F): no route, name not resolved, connection reset.</summary>
        public static bool IsNetwork(Exception ex)
        {
            for (; ex != null; ex = ex.InnerException)
            {
                uint h = (uint)ex.HResult;
                if (h >= 0x80072EE0 && h <= 0x80072F8F) return true;
            }
            return false;
        }

        /// <summary>The banner at the top of the window, from any thread. Shown only while the app is on screen.</summary>
        public static void Toast(string text)
        {
            try
            {
                var d = Windows.ApplicationModel.Core.CoreApplication.MainView.CoreWindow.Dispatcher;
                if (d.HasThreadAccess) App.ShowStatus(text);
                else { var ignored = d.RunAsync(CoreDispatcherPriority.Normal, () => App.ShowStatus(text)); }
            }
            catch (Exception ex) { Debug.WriteLine("toast: " + ex.Message); }
        }
    }

    /// <summary>Whether the first-run welcome (MainPage) still has to be shown.</summary>
    public static class Welcome
    {
        private const string Key = "welcomed";

        public static bool Needed => !(ApplicationData.Current.LocalSettings.Values[Key] as bool? ?? false);

        public static void Done() => ApplicationData.Current.LocalSettings.Values[Key] = true;

        /// <summary>
        /// Someone updating from an older version has seen the app already: no welcome, and their
        /// phone music keeps being scanned as before. Call before the first page loads.
        /// </summary>
        public static void Init()
        {
            if (!Needed) return;
            var v = ApplicationData.Current.LocalSettings.Values;
            if (!v.ContainsKey("phone_music_v") && !v.ContainsKey("recent_tracks")) return;
            LocalMusic.Allowed = true;
            Done();
        }
    }

    /// <summary>
    /// Start tiles pinned from the player ("pin to start"): the tile's launch arguments carry the
    /// song, and launching from it plays that song's radio.
    /// </summary>
    public static class PinnedMix
    {
        private const string Prefix = "radio:";

        public static string TileId(Track t)
        {
            // Tile ids allow letters, digits, '.' and '_' only, at most 64 characters.
            var sb = new System.Text.StringBuilder("mix_");
            foreach (var c in t.VideoId ?? "")
                sb.Append(char.IsLetterOrDigit(c) && c < 128 ? c : '_');
            var id = sb.ToString();
            return id.Length > 64 ? id.Substring(0, 64) : id;
        }

        public static string Arguments(Track t)
        {
            var o = new JsonObject();
            o["v"] = JsonValue.CreateStringValue(t.VideoId ?? "");
            o["t"] = JsonValue.CreateStringValue(t.Title ?? "");
            o["a"] = JsonValue.CreateStringValue(t.Artist ?? "");
            o["i"] = JsonValue.CreateStringValue(t.ThumbUrl ?? "");
            return Prefix + o.Stringify();
        }

        /// <summary>The song a tile's arguments name, or null when they are not ours.</summary>
        public static Track Parse(string args)
        {
            if (string.IsNullOrEmpty(args) || !args.StartsWith(Prefix, StringComparison.Ordinal)) return null;
            JsonObject o;
            if (!JsonObject.TryParse(args.Substring(Prefix.Length), out o)) return null;
            var t = new Track { VideoId = o.Str("v"), Title = o.Str("t"), Artist = o.Str("a"), ThumbUrl = o.Str("i") };
            return string.IsNullOrEmpty(t.VideoId) ? null : t;
        }
    }

    /// <summary>
    /// Recently played tracks and recent searches, kept in LocalSettings as JSON. A setting holds at
    /// most 8 KB, too little for the whole track list, so each track has its own.
    /// </summary>
    public static class Recent
    {
        private const string TracksKey = "recent_tracks";     // up to 1.2: the last 3 in one setting
        private const string TracksContainer = "recently_played";
        private const int MaxTracks = 20;
        private const string SearchesKey = "recent_searches";
        private static readonly object Gate = new object();

        /// <summary>Goes up with every track added, so a page can tell whether its list is old.</summary>
        public static int Version { get { return _version; } }
        private static volatile int _version;

        /// <summary>Newest first.</summary>
        public static List<Track> Tracks()
        {
            var list = new List<Track>();
            var arr = new JsonArray();
            lock (Gate)
            {
                try
                {
                    ApplicationDataContainer c;
                    if (ApplicationData.Current.LocalSettings.Containers.TryGetValue(TracksContainer, out c))
                        for (int i = 0; i < MaxTracks; i++)
                        {
                            JsonObject saved;
                            if (JsonObject.TryParse(c.Values[i.ToString()] as string ?? "", out saved)) arr.Add(saved);
                        }
                }
                catch (Exception ex) { Debug.WriteLine("Recent.Tracks: " + ex.Message); }
                if (arr.Count == 0) arr = Load(TracksKey);
            }
            foreach (var v in arr)
            {
                if (v.ValueType != JsonValueType.Object) continue;
                var o = v.GetObject();
                var t = new Track
                {
                    VideoId = o.Str("v"),
                    Title = o.Str("t"),
                    Artist = o.Str("a"),
                    ThumbUrl = o.Str("i"),
                };
                if (!string.IsNullOrEmpty(t.VideoId)) list.Add(t);
            }
            return list;
        }

        public static void AddTrack(Track t)
        {
            if (t == null || string.IsNullOrEmpty(t.VideoId)) return;
            lock (Gate)
            {
                var old = Tracks();
                old.RemoveAll(o => o.VideoId == t.VideoId);
                old.Insert(0, t);
                try
                {
                    var c = ApplicationData.Current.LocalSettings.CreateContainer(TracksContainer, ApplicationDataCreateDisposition.Always);
                    for (int i = 0; i < old.Count && i < MaxTracks; i++) c.Values[i.ToString()] = TrackJson(old[i]).Stringify();
                }
                catch (Exception ex) { Debug.WriteLine("Recent.AddTrack: " + ex.Message); }
                _version++;
            }
        }

        public static List<string> Searches()
        {
            var list = new List<string>();
            foreach (var v in Load(SearchesKey))
                if (v.ValueType == JsonValueType.String) list.Add(v.GetString());
            return list;
        }

        public static void AddSearch(string q)
        {
            if (string.IsNullOrWhiteSpace(q)) return;
            q = q.Trim();
            if (q.Length > 100) q = q.Substring(0, 100);
            lock (Gate)
            {
                var arr = new JsonArray();
                arr.Add(JsonValue.CreateStringValue(q));
                foreach (var s in Searches())
                {
                    if (arr.Count >= 5) break;
                    if (!string.Equals(s, q, StringComparison.OrdinalIgnoreCase)) arr.Add(JsonValue.CreateStringValue(s));
                }
                Save(SearchesKey, arr);
            }
        }

        private static JsonObject TrackJson(Track t)
        {
            var o = new JsonObject();
            o["v"] = JsonValue.CreateStringValue(t.VideoId ?? "");
            o["t"] = JsonValue.CreateStringValue(t.Title ?? "");
            o["a"] = JsonValue.CreateStringValue(t.Artist ?? "");
            o["i"] = JsonValue.CreateStringValue(t.ThumbUrl ?? "");
            return o;
        }

        private static JsonArray Load(string key)
        {
            try
            {
                var s = ApplicationData.Current.LocalSettings.Values[key] as string;
                JsonArray a;
                if (s != null && JsonArray.TryParse(s, out a)) return a;
            }
            catch (Exception ex) { Debug.WriteLine("Recent.Load: " + ex.Message); }
            return new JsonArray();
        }

        private static void Save(string key, JsonArray a)
        {
            try { ApplicationData.Current.LocalSettings.Values[key] = a.Stringify(); }
            catch (Exception ex) { Debug.WriteLine("Recent.Save: " + ex.Message); }
        }
    }

    /// <summary>
    /// Appends exceptions to LocalFolder\errors.log (time, type, message, stack), keeping the
    /// newest ~64 KB. Fire-and-forget; never throws.
    /// </summary>
    public static class ErrorLog
    {
        private const string FileName = "errors.log";
        private const int MaxChars = 64 * 1024;
        private static readonly SemaphoreSlim Lock = new SemaphoreSlim(1, 1);

        public static void Append(Exception ex)
        {
            if (ex == null) return;
            string entry;
            try
            {
                entry = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz") + "  " + ex.GetType().FullName + ": "
                    + ex.Message + "\r\n" + ex.StackTrace + "\r\n\r\n";
            }
            catch { return; }
            var ignored = WriteAsync(entry);
        }

        /// <summary>
        /// Writes a step marker to LocalFolder\trace.log at once (synchronously), so the last line
        /// survives a native crash that kills the app before errors.log could be written.
        /// </summary>
        public static void Step(string text)
        {
            try
            {
                var path = System.IO.Path.Combine(ApplicationData.Current.LocalFolder.Path, "trace.log");
                System.IO.File.AppendAllText(path, DateTimeOffset.Now.ToString("HH:mm:ss.fff") + "  " + text + "\r\n");
            }
            catch (Exception) { }
        }

        /// <summary>Appends a one-line note (playback failures and the like).</summary>
        public static void Note(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            var ignored = WriteAsync(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz") + "  " + text + "\r\n\r\n");
        }

        /// <summary>The whole log as it is on the phone; "" when there is none.</summary>
        public static async Task<string> ReadAsync()
        {
            await Lock.WaitAsync();
            try
            {
                var file = await ApplicationData.Current.LocalFolder.TryGetItemAsync(FileName) as StorageFile;
                return file == null ? "" : await FileIO.ReadTextAsync(file);
            }
            catch (Exception e)
            {
                Debug.WriteLine("ErrorLog read failed: " + e.Message);
                return "";
            }
            finally
            {
                Lock.Release();
            }
        }

        private static async Task WriteAsync(string entry)
        {
            try
            {
                await Lock.WaitAsync();
                try
                {
                    var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(
                        FileName, CreationCollisionOption.OpenIfExists);
                    var text = (await FileIO.ReadTextAsync(file)) + entry;
                    if (text.Length > MaxChars)
                    {
                        // Trim oldest entries, cutting at an entry boundary.
                        text = text.Substring(text.Length - MaxChars);
                        int cut = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        if (cut >= 0 && cut + 4 < text.Length) text = text.Substring(cut + 4);
                    }
                    await FileIO.WriteTextAsync(file, text);
                }
                finally
                {
                    Lock.Release();
                }
            }
            catch (Exception e)
            {
                Debug.WriteLine("ErrorLog write failed: " + e.Message);
            }
        }
    }
}
