using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using MetroTunes.Core;
using Windows.Graphics.Display;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System.UserProfile;

namespace MetroTunes.Services
{
    /// <summary>
    /// Zune-style art on the phone's own lock screen. When a new track starts playing, a picture
    /// is composed from the queue's album art (a dimmed mosaic with the current cover as a big
    /// bright tile) and set as the Windows lock screen image, so the native lock screen (clock,
    /// notifications and the system media controls) sits on top of it.
    ///
    /// Everything here is pixels only (BitmapDecoder/Encoder, no XAML), so it also runs while
    /// the app plays in the background with the phone locked. UWP cannot read the user's own
    /// lock image, so turning the setting off leaves the last picture; pick a new one in Settings.
    /// </summary>
    public static class LockScreenArt
    {
        private const string Key = "lock_art";
        private const int Cols = 4;
        private const int MaxArt = 16;            // distinct covers fetched per picture
        private const double Dim = 0.45;          // brightness of the mosaic tiles
        private const int Gap = 4;                // px between tiles

        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private static int _w = 720, _h = 1280;   // phone pixels, long side capped at 1280
        private static string _lastId;
        private static int _flip;
        private static bool _init;

        /// <summary>The "lock screen art" setting, on by default.</summary>
        public static bool Enabled
        {
            get { return ApplicationData.Current.LocalSettings.Values[Key] as bool? ?? true; }
            set
            {
                ApplicationData.Current.LocalSettings.Values[Key] = value;
                _lastId = null;
                if (value) OnPlayerChanged(null, EventArgs.Empty);
            }
        }

        /// <summary>Call once from the UI thread (reads the screen size).</summary>
        public static void Init()
        {
            if (_init) return;
            _init = true;
            try
            {
                var di = DisplayInformation.GetForCurrentView();
                int w = (int)di.ScreenWidthInRawPixels, h = (int)di.ScreenHeightInRawPixels;
                if (w > h) { var t = w; w = h; h = t; }     // the lock screen is portrait
                if (w > 0 && h > 0)
                {
                    double s = Math.Min(1.0, 1280.0 / h);
                    _w = (int)Math.Round(w * s);
                    _h = (int)Math.Round(h * s);
                }
            }
            catch (Exception ex) { Debug.WriteLine("LockScreenArt size: " + ex.Message); }
            Player.Instance.Changed += OnPlayerChanged;
        }

        private static void OnPlayerChanged(object sender, EventArgs e)
        {
            if (!Enabled) return;
            var p = Player.Instance;
            var t = p.Current;
            if (t == null || !p.IsPlaying || t.VideoId == _lastId) return;
            _lastId = t.VideoId;
            var ignored = UpdateAsync(t, p.Queue, p.Index);
        }

        private static async Task UpdateAsync(Track t, IReadOnlyList<Track> queue, int index)
        {
            await Gate.WaitAsync();
            try
            {
                if (Player.Instance.Current != t) return;   // skipped on while we waited
                var px = await ComposeAsync(t, queue, index);
                if (px == null || Player.Instance.Current != t || !Enabled) return;
                var file = await WriteJpegAsync(px, "lock_" + (_flip ^= 1) + ".jpg");
                await SetAsync(file);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("LockScreenArt failed: " + ex);
                ErrorLog.Append(ex);
                _lastId = null;   // try again on the next change
            }
            finally
            {
                Gate.Release();
            }
        }

        // ---------------------------------------------------------------- picture

        /// <summary>
        /// BGRA pixels: black, a mosaic of dimmed covers (queue from the current track on), and
        /// the current cover as a full-brightness 2×2 tile in the middle. The top third is left
        /// darker for the lock screen clock.
        /// </summary>
        private static async Task<byte[]> ComposeAsync(Track t, IReadOnlyList<Track> queue, int index)
        {
            int w = _w, h = _h;
            var px = new byte[w * h * 4];
            for (int i = 3; i < px.Length; i += 4) px[i] = 255;

            var urls = new List<string>();
            AddUrl(urls, t.ThumbUrl);
            for (int k = 0; k < queue.Count && urls.Count < MaxArt; k++)
                AddUrl(urls, queue[(Math.Max(0, index) + k) % queue.Count].ThumbUrl);
            foreach (var r in Recent.Tracks())
                if (urls.Count < MaxArt) AddUrl(urls, r.ThumbUrl);
            if (urls.Count == 0) return null;

            int size = w / Cols;
            int rows = (h + size - 1) / size;
            int bigRow = Math.Max(1, (int)Math.Round(rows * 0.45));   // the 2×2 current cover
            int bigCol = (Cols - 2) / 2;
            var cache = new Dictionary<string, byte[]>();

            int n = 1;   // urls[0] is the current cover; the mosaic starts with the next one
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < Cols; c++)
                {
                    bool inBig = r >= bigRow && r < bigRow + 2 && c >= bigCol && c < bigCol + 2;
                    if (inBig) continue;
                    var url = urls[urls.Count == 1 ? 0 : 1 + (n++ - 1) % (urls.Count - 1)];
                    var art = await ArtAsync(cache, url, size - Gap);
                    // Clock area at the top: dimmer still.
                    double dim = r * size < h / 3 ? Dim * 0.6 : Dim;
                    Blit(px, w, h, art, size - Gap, c * size + Gap / 2, r * size + Gap / 2, dim);
                }
            }

            int big = size * 2 - Gap;
            var cover = await ArtAsync(cache, urls[0], big);
            Blit(px, w, h, cover, big, bigCol * size + Gap / 2, bigRow * size + Gap / 2, 1.0);
            return px;
        }

        private static void AddUrl(List<string> urls, string url)
        {
            if (Ui.Img(url) != null && !urls.Contains(url)) urls.Add(url);
        }

        /// <summary>Square, centre-cropped BGRA cover at size×size; null if it can't be fetched.</summary>
        private static async Task<byte[]> ArtAsync(Dictionary<string, byte[]> cache, string url, int size)
        {
            var key = size + "|" + url;
            byte[] hit;
            if (cache.TryGetValue(key, out hit)) return hit;
            byte[] px = null;
            try
            {
                var uri = Ui.Img(url);
                // Phone songs keep their art in LocalFolder (ms-appdata), which HttpClient can't read.
                Windows.Storage.Streams.IBuffer buf = null;
                var sharp = size > 180 ? Ui.VideoThumb(url, "hq720") : null;
                if (sharp != null)
                {
                    try { buf = await Http.Client.GetBufferAsync(new Uri(sharp)); }
                    catch (Exception) { }   // not every video has it
                }
                if (buf == null)
                    buf = uri.Scheme == "ms-appdata"
                        ? await Windows.Storage.FileIO.ReadBufferAsync(await Windows.Storage.StorageFile.GetFileFromApplicationUriAsync(uri))
                        : await Http.Client.GetBufferAsync(uri);
                using (var ms = new InMemoryRandomAccessStream())
                {
                    await ms.WriteAsync(buf);
                    ms.Seek(0);
                    var dec = await BitmapDecoder.CreateAsync(ms);
                    // Scale so the short side is "size", then crop the middle square.
                    double s = (double)size / Math.Min(dec.PixelWidth, dec.PixelHeight);
                    uint sw = Math.Max((uint)size, (uint)Math.Round(dec.PixelWidth * s));
                    uint sh = Math.Max((uint)size, (uint)Math.Round(dec.PixelHeight * s));
                    var tf = new BitmapTransform
                    {
                        ScaledWidth = sw,
                        ScaledHeight = sh,
                        InterpolationMode = BitmapInterpolationMode.Fant,
                        Bounds = new BitmapBounds
                        {
                            X = (sw - (uint)size) / 2,
                            Y = (sh - (uint)size) / 2,
                            Width = (uint)size,
                            Height = (uint)size,
                        },
                    };
                    var pd = await dec.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                        tf, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
                    px = pd.DetachPixelData();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("LockScreenArt art " + url + ": " + ex.Message);
            }
            cache[key] = px;
            return px;
        }

        /// <summary>Copies a size×size tile into the picture at (x, y), scaled in brightness; clipped.</summary>
        private static void Blit(byte[] dst, int w, int h, byte[] src, int size, int x, int y, double bright)
        {
            if (src == null || src.Length < size * size * 4) return;
            int k = (int)Math.Round(bright * 256);
            for (int row = 0; row < size; row++)
            {
                int dy = y + row;
                if (dy < 0 || dy >= h) continue;
                int si = row * size * 4;
                int di = (dy * w + x) * 4;
                for (int col = 0; col < size; col++, si += 4, di += 4)
                {
                    int dx = x + col;
                    if (dx < 0 || dx >= w) continue;
                    dst[di] = (byte)(src[si] * k >> 8);
                    dst[di + 1] = (byte)(src[si + 1] * k >> 8);
                    dst[di + 2] = (byte)(src[si + 2] * k >> 8);
                    dst[di + 3] = 255;
                }
            }
        }

        private static async Task<StorageFile> WriteJpegAsync(byte[] px, string name)
        {
            // Alternate names: the shell may cache an image by path.
            var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
            using (var st = await file.OpenAsync(FileAccessMode.ReadWrite))
            {
                var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, st);
                enc.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)_w, (uint)_h, 96, 96, px);
                await enc.FlushAsync();
            }
            return file;
        }

        // ---------------------------------------------------------------- lock screen

        private static async Task SetAsync(StorageFile file)
        {
            if (!UserProfilePersonalizationSettings.IsSupported())
                throw new NotSupportedException("lock screen image is not supported on this device");
            if (!await UserProfilePersonalizationSettings.Current.TrySetLockScreenImageAsync(file))
                throw new InvalidOperationException("TrySetLockScreenImageAsync returned false");
        }
    }
}
