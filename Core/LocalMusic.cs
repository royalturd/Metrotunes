using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Networking.Connectivity;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.Storage.Search;
using Windows.Storage.Streams;
using Windows.System.Threading;

namespace MetroTunes.Core
{
    /// <summary>A music file on the phone, with what its tags say and what a YouTube Music match added.</summary>
    public sealed class LocalSong
    {
        public string Path;
        public long Size;
        public long Ticks;              // last write, UTC ticks
        public string Mime;
        public int Kbps;

        // from the file
        public string TagTitle, TagArtist, TagAlbum;
        public int Duration;            // seconds, estimated for mp3
        public string TagArt;           // file name in LocalFolder\art, or null
        internal byte[] ArtBytes;       // while reading only

        // from YouTube Music
        public MatchState Match;
        public string MatchId, MatchTitle, MatchArtist, MatchAlbum, MatchArt;

        public string FileName => System.IO.Path.GetFileNameWithoutExtension(Path);
        public string Folder => System.IO.Path.GetDirectoryName(Path);

        // Tags in the file always win; a match fills only what is missing.
        public string Title => First(TagTitle, Matched ? MatchTitle : null, FileName);
        public string Artist => First(TagArtist, Matched ? MatchArtist : null, "unknown artist");
        public string Album => First(TagAlbum, Matched ? MatchAlbum : null, "");
        public string Art => First(TagArt, Matched ? MatchArt : null, null);
        public bool Matched => Match == MatchState.Matched;
        /// <summary>The match filled in a name or art the file did not have.</summary>
        public bool MatchShown => Matched && (string.IsNullOrEmpty(TagTitle) || string.IsNullOrEmpty(TagArtist) || TagArt == null);

        public Track ToTrack() => new Track
        {
            VideoId = LocalMusic.Prefix + Path,
            Title = Title,
            Artist = Artist,
            Album = Album,
            Duration = Duration,
            ThumbUrl = Art == null ? null : "ms-appdata:///local/art/" + Art,
            MatchId = Matched ? MatchId : null,
        };

        private static string First(string a, string b, string c)
            => !string.IsNullOrWhiteSpace(a) ? a.Trim() : !string.IsNullOrWhiteSpace(b) ? b.Trim() : c;
    }

    public enum MatchState { Pending = 0, Matched = 1, NotFound = 2, Undone = 3 }

    /// <summary>
    /// Music files on the phone. The whole of public storage (C:\Data\Users\Public) and the SD card
    /// (D:\) are walked with System.IO, which an interop-unlocked phone allows; where the sandbox
    /// refuses, the Music library is read through the StorageFile broker instead. The index is kept
    /// in LocalFolder\phone_music.json and refreshed every 45 seconds while the app is in front, so
    /// new files (downloads, Bluetooth) show up on their own. Songs are then matched one by one on
    /// YouTube Music for missing names, album art and a video id for lyrics.
    /// Changed is raised on a background thread.
    /// </summary>
    public static class LocalMusic
    {
        public const string Prefix = "local:";
        private const string IndexFile = "phone_music.json";
        private static readonly string[] Exts = { ".mp3", ".m4a", ".aac", ".wma", ".wav", ".flac" };
        private static readonly string[] Roots = { @"C:\Data\Users\Public", @"D:\" };
        private static readonly HashSet<string> SkipDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "System Volume Information", "WPSystem", "$Recycle.Bin", "Pictures", "Videos", "Camera Roll", "Saved Pictures" };

        private static readonly object Gate = new object();
        private static Dictionary<string, LocalSong> _songs = new Dictionary<string, LocalSong>(StringComparer.OrdinalIgnoreCase);
        private static readonly SemaphoreSlim ScanLock = new SemaphoreSlim(1, 1);
        private static bool _loaded, _started, _foreground = true, _matching;
        private static ThreadPoolTimer _timer;

        public static event EventHandler Changed;

        /// <summary>True while the first scan has not finished yet.</summary>
        public static bool Scanning { get; private set; }
        /// <summary>"whole phone" when System.IO could walk public storage, "music library" otherwise.</summary>
        public static string Reach { get; private set; } = "";
        public static int Matching { get; private set; }

        public static bool IsLocal(Track t) => t != null && t.VideoId != null && t.VideoId.StartsWith(Prefix, StringComparison.Ordinal);
        public static string PathOf(Track t) => IsLocal(t) ? t.VideoId.Substring(Prefix.Length) : null;

        public static List<LocalSong> Songs()
        {
            lock (Gate) return _songs.Values.OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static LocalSong Find(string path)
        {
            if (path == null) return null;
            lock (Gate) { LocalSong s; return _songs.TryGetValue(path, out s) ? s : null; }
        }

        private const string AllowedKey = "phone_music_allowed";

        /// <summary>
        /// The user said yes to looking for music on the phone (welcome screen, the local music
        /// section or settings). Until then nothing is scanned; "open file" still works.
        /// </summary>
        public static bool Allowed
        {
            get { return ApplicationData.Current.LocalSettings.Values[AllowedKey] as bool? ?? false; }
            set
            {
                ApplicationData.Current.LocalSettings.Values[AllowedKey] = value;
                if (value && _started) Rescan();
                Raise();
            }
        }

        /// <summary>Loads the saved index and starts scanning and watching. Safe to call more than once.</summary>
        public static void Start()
        {
            lock (Gate) { if (_started) return; _started = true; }
            try
            {
                Windows.UI.Xaml.Application.Current.EnteredBackground += (s, e) => _foreground = false;
                Windows.UI.Xaml.Application.Current.LeavingBackground += (s, e) => { _foreground = true; Rescan(); };
            }
            catch (Exception) { }
            Task.Run(async () =>
            {
                await LoadAsync();
                Raise();
                if (Allowed) await ScanAsync();
                _timer = ThreadPoolTimer.CreatePeriodicTimer(t => { if (_foreground) Rescan(); }, TimeSpan.FromSeconds(45));
            });
        }

        public static void Rescan() { if (Allowed) { var ignored = Task.Run(() => ScanAsync()); } }

        // ------------------------------------------------------------------ scan

        private static async Task ScanAsync()
        {
            if (!await ScanLock.WaitAsync(0)) return;
            bool first = !_loaded || _songs.Count == 0;
            if (first) { Scanning = true; Raise(); }
            try
            {
                var found = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
                int reached = 0;
                foreach (var root in Roots)
                    if (Walk(root, 0, found)) reached++;
                Reach = reached > 0 ? "whole phone" : "music library";
                if (reached == 0) await LibraryAsync(found);
                foreach (var p in OpenedPaths()) if (!found.ContainsKey(p)) found[p] = await StampAsync(p);

                // drop gone files, read new or changed ones
                bool changed = false;
                List<string> gone;
                lock (Gate) gone = _songs.Keys.Where(k => !found.ContainsKey(k) || found[k] == null).ToList();
                foreach (var g in gone) { lock (Gate) _songs.Remove(g); changed = true; }

                int n = 0;
                foreach (var kv in found)
                {
                    if (kv.Value == null) continue;
                    var old = Find(kv.Key);
                    if (old != null && old.Size == kv.Value.Size && old.Ticks == kv.Value.Ticks) continue;
                    var s = await ReadAsync(kv.Key, kv.Value);
                    if (s == null) continue;
                    if (old != null && old.Match != MatchState.Pending && old.Match != MatchState.NotFound)
                    {
                        s.Match = old.Match; s.MatchId = old.MatchId; s.MatchTitle = old.MatchTitle;
                        s.MatchArtist = old.MatchArtist; s.MatchAlbum = old.MatchAlbum; s.MatchArt = old.MatchArt;
                    }
                    lock (Gate) _songs[kv.Key] = s;
                    changed = true;
                    if (++n % 25 == 0) Raise();   // first scan: show songs as they come
                }
                MetroTunes.ErrorLog.Step("phone music: scan " + Reach + ", " + found.Count + " files, " + gone.Count + " gone, " + n + " read");
                if (changed || first) { await SaveAsync(); Raise(); }
            }
            catch (Exception ex)
            {
                MetroTunes.ErrorLog.Note("phone music: scan failed: " + ex.Message);
            }
            finally
            {
                if (Scanning) { Scanning = false; Raise(); }
                ScanLock.Release();
            }
            var ignored = MatchAllAsync();
        }

        private sealed class FileStamp { public long Size, Ticks; }

        /// <summary>Walks a folder tree with System.IO. False when the root itself cannot be read.</summary>
        private static bool Walk(string dir, int depth, Dictionary<string, FileStamp> found)
        {
            DirectoryInfo di;
            try
            {
                di = new DirectoryInfo(dir);
                foreach (var f in di.EnumerateFiles())
                {
                    if (!IsMusic(f.Name)) continue;
                    found[f.FullName] = new FileStamp { Size = f.Length, Ticks = f.LastWriteTimeUtc.Ticks };
                }
            }
            catch (Exception ex)
            {
                if (depth == 0) MetroTunes.ErrorLog.Step("phone music: " + dir + " not readable: " + ex.GetType().Name);
                return false;
            }
            if (depth >= 10) return true;
            try
            {
                foreach (var sub in di.EnumerateDirectories())
                {
                    if (SkipDirs.Contains(sub.Name) || sub.Name.StartsWith(".", StringComparison.Ordinal)) continue;
                    if ((sub.Attributes & (System.IO.FileAttributes.System | System.IO.FileAttributes.Hidden)) != 0 && depth > 0) continue;
                    Walk(sub.FullName, depth + 1, found);
                }
            }
            catch (Exception) { }
            return true;
        }

        /// <summary>Sandbox fallback: the Music library (phone and SD card) through the broker.</summary>
        private static async Task LibraryAsync(Dictionary<string, FileStamp> found)
        {
            try
            {
                var q = KnownFolders.MusicLibrary.CreateFileQueryWithOptions(
                    new QueryOptions(CommonFileQuery.DefaultQuery, Exts) { FolderDepth = FolderDepth.Deep });
                foreach (var f in await q.GetFilesAsync())
                {
                    if (string.IsNullOrEmpty(f.Path)) continue;
                    var bp = await f.GetBasicPropertiesAsync();
                    found[f.Path] = new FileStamp { Size = (long)bp.Size, Ticks = bp.DateModified.UtcTicks };
                }
            }
            catch (Exception ex) { MetroTunes.ErrorLog.Note("phone music: library query failed: " + ex.Message); }
        }

        private static async Task<FileStamp> StampAsync(string path)
        {
            try
            {
                var f = await FileAsync(path);
                if (f == null) return null;
                var bp = await f.GetBasicPropertiesAsync();
                return new FileStamp { Size = (long)bp.Size, Ticks = bp.DateModified.UtcTicks };
            }
            catch (Exception) { return null; }
        }

        private static bool IsMusic(string name)
        {
            var e = System.IO.Path.GetExtension(name);
            foreach (var x in Exts) if (string.Equals(e, x, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // ------------------------------------------------------------------ files

        /// <summary>The file through the broker: an opened file's token, else by path (library and SD card).</summary>
        private static async Task<StorageFile> FileAsync(string path)
        {
            var token = OpenedToken(path);
            if (token != null)
            {
                try { return await StorageApplicationPermissions.FutureAccessList.GetFileAsync(token); }
                catch (Exception) { }
            }
            try { return await StorageFile.GetFileFromPathAsync(path); }
            catch (Exception) { return null; }
        }

        /// <summary>Opens a song for reading: System.IO first (interop unlock), else the broker.</summary>
        public static async Task<IRandomAccessStream> OpenAsync(string path)
        {
            try { return File.OpenRead(path).AsRandomAccessStream(); }
            catch (Exception) { }
            var f = await FileAsync(path);
            if (f == null) throw new FileNotFoundException("this song can't be opened any more.", path);
            return await f.OpenReadAsync();
        }

        public static string MimeOf(string path)
        {
            switch (System.IO.Path.GetExtension(path).ToLowerInvariant())
            {
                case ".mp3": return "audio/mpeg";
                case ".m4a": return "audio/mp4";
                case ".aac": return "audio/aac";
                case ".wma": return "audio/x-ms-wma";
                case ".wav": return "audio/wav";
                case ".flac": return "audio/flac";
                default: return "";
            }
        }

        // ------------------------------------------------------------------ "open file"

        private const string OpenedKey = "phone_music_opened";   // path -> FutureAccessList token

        /// <summary>Adds a picked file (from anywhere) to phone music and returns it as a track.</summary>
        public static async Task<Track> AddOpenedAsync(StorageFile file)
        {
            var path = string.IsNullOrEmpty(file.Path) ? file.Name : file.Path;
            var token = StorageApplicationPermissions.FutureAccessList.Add(file);
            var opened = Opened();
            opened[path] = JsonValue.CreateStringValue(token);
            ApplicationData.Current.LocalSettings.Values[OpenedKey] = opened.Stringify();
            var bp = await file.GetBasicPropertiesAsync();
            var s = await ReadAsync(path, new FileStamp { Size = (long)bp.Size, Ticks = bp.DateModified.UtcTicks });
            if (s == null) return null;
            lock (Gate) _songs[path] = s;
            await SaveAsync();
            Raise();
            var ignored = MatchAllAsync();
            return s.ToTrack();
        }

        private static JsonObject Opened()
        {
            JsonObject o;
            var raw = ApplicationData.Current.LocalSettings.Values[OpenedKey] as string;
            return raw != null && JsonObject.TryParse(raw, out o) ? o : new JsonObject();
        }

        private static IEnumerable<string> OpenedPaths() => Opened().Keys.ToList();

        private static string OpenedToken(string path)
        {
            IJsonValue v;
            return Opened().TryGetValue(path, out v) && v.ValueType == JsonValueType.String ? v.GetString() : null;
        }

        // ------------------------------------------------------------------ tags

        private static async Task<LocalSong> ReadAsync(string path, FileStamp stamp)
        {
            var s = new LocalSong { Path = path, Size = stamp.Size, Ticks = stamp.Ticks, Mime = MimeOf(path) };
            try
            {
                using (var ras = await OpenAsync(path))
                using (var st = ras.AsStreamForRead())
                {
                    if (s.Mime == "audio/mpeg") Id3.Read(st, s);
                }
            }
            catch (Exception ex) { Debug.WriteLine("tags " + path + ": " + ex.Message); }

            // Other formats (and mp3s without ID3) through the Windows property system, where reachable.
            if (string.IsNullOrEmpty(s.TagTitle) || s.Duration == 0)
            {
                try
                {
                    var f = await FileAsync(path);
                    if (f != null)
                    {
                        var mp = await f.Properties.GetMusicPropertiesAsync();
                        if (string.IsNullOrEmpty(s.TagTitle)) s.TagTitle = mp.Title;
                        if (string.IsNullOrEmpty(s.TagArtist)) s.TagArtist = mp.Artist;
                        if (string.IsNullOrEmpty(s.TagAlbum)) s.TagAlbum = mp.Album;
                        if (s.Duration == 0) s.Duration = (int)mp.Duration.TotalSeconds;
                        if (s.Kbps == 0) s.Kbps = (int)(mp.Bitrate / 1000);
                    }
                }
                catch (Exception) { }
            }

            // Art: embedded, else cover.jpg / folder.jpg beside the file.
            if (s.TagArt == null && s.ArtBytes == null) s.ArtBytes = FolderArt(s.Folder);
            if (s.ArtBytes != null)
            {
                s.TagArt = await SaveArtAsync(path, s.ArtBytes);
                s.ArtBytes = null;
            }
            return s;
        }

        private static byte[] FolderArt(string dir)
        {
            foreach (var n in new[] { "cover.jpg", "folder.jpg", "Folder.jpg", "AlbumArt.jpg", "cover.png" })
            {
                try
                {
                    var p = System.IO.Path.Combine(dir, n);
                    if (File.Exists(p)) return File.ReadAllBytes(p);
                }
                catch (Exception) { return null; }
            }
            return null;
        }

        private static async Task<string> SaveArtAsync(string key, byte[] bytes)
        {
            try
            {
                var folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync("art", CreationCollisionOption.OpenIfExists);
                var name = Hash(key) + ".jpg";
                var f = await folder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteBytesAsync(f, await ShrinkAsync(bytes, ArtMax));
                return name;
            }
            catch (Exception) { return null; }
        }

        private const uint ArtMax = 500;   // px; the largest art on screen is about 440 px wide

        /// <summary>
        /// Embedded covers can be 3000 px scans; every list and the lock screen would decode those.
        /// Anything wider than max is saved as a max px JPEG instead. On failure: the bytes as they were.
        /// </summary>
        private static async Task<byte[]> ShrinkAsync(byte[] bytes, uint max)
        {
            try
            {
                using (var src = new InMemoryRandomAccessStream())
                {
                    await src.WriteAsync(bytes.AsBuffer());
                    src.Seek(0);
                    var dec = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(src);
                    uint w = dec.PixelWidth, h = dec.PixelHeight;
                    if (Math.Max(w, h) <= max) return bytes;
                    double k = (double)max / Math.Max(w, h);
                    var tf = new Windows.Graphics.Imaging.BitmapTransform
                    {
                        ScaledWidth = Math.Max(1u, (uint)Math.Round(w * k)),
                        ScaledHeight = Math.Max(1u, (uint)Math.Round(h * k)),
                        InterpolationMode = Windows.Graphics.Imaging.BitmapInterpolationMode.Fant,
                    };
                    var px = await dec.GetPixelDataAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                        Windows.Graphics.Imaging.BitmapAlphaMode.Ignore, tf,
                        Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation,
                        Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
                    using (var dst = new InMemoryRandomAccessStream())
                    {
                        var enc = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.JpegEncoderId, dst);
                        enc.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
                            tf.ScaledWidth, tf.ScaledHeight, 96, 96, px.DetachPixelData());
                        await enc.FlushAsync();
                        var outBytes = new byte[dst.Size];
                        dst.Seek(0);
                        await dst.ReadAsync(outBytes.AsBuffer(), (uint)dst.Size, InputStreamOptions.None);
                        return outBytes;
                    }
                }
            }
            catch (Exception) { return bytes; }
        }

        private static string Hash(string s)
        {
            ulong h = 14695981039346656037UL;
            foreach (var c in s.ToLowerInvariant()) { h ^= c; h *= 1099511628211UL; }
            return h.ToString("x16");
        }

        // ------------------------------------------------------------------ matching

        /// <summary>Clears the match and stops it coming back ("undo match").</summary>
        public static async Task UndoMatchAsync(string path)
        {
            var s = Find(path);
            if (s == null) return;
            s.Match = MatchState.Undone;
            await SaveAsync();
            Raise();
        }

        /// <summary>Looks the song up again ("match again").</summary>
        public static async Task MatchAgainAsync(string path)
        {
            var s = Find(path);
            if (s == null) return;
            s.Match = MatchState.Pending;
            s.MatchId = s.MatchTitle = s.MatchArtist = s.MatchAlbum = s.MatchArt = null;
            await SaveAsync();
            Raise();
            await MatchAllAsync();
        }

        private static async Task MatchAllAsync()
        {
            lock (Gate) { if (_matching) return; _matching = true; }
            try
            {
                while (true)
                {
                    if (!Online()) break;
                    List<LocalSong> todo;
                    lock (Gate) todo = _songs.Values.Where(x => x.Match == MatchState.Pending).ToList();
                    Matching = todo.Count;
                    if (todo.Count == 0) break;
                    int done = 0, settled = 0;
                    foreach (var s in todo)
                    {
                        if (!Online()) break;
                        await MatchAsync(s);
                        if (s.Match != MatchState.Pending) settled++;
                        Matching = todo.Count - ++done;
                        if (done % 5 == 0) { await SaveAsync(); Raise(); }
                        await Task.Delay(400);
                    }
                    await SaveAsync();
                    Raise();
                    if (settled == 0) break;   // search failing: try again after the next scan
                }
            }
            finally
            {
                Matching = 0;
                lock (Gate) _matching = false;
            }
        }

        private static bool Online()
        {
            try
            {
                var p = NetworkInformation.GetInternetConnectionProfile();
                return p != null && p.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
            }
            catch (Exception) { return false; }
        }

        private static async Task MatchAsync(LocalSong s)
        {
            bool tagged = !string.IsNullOrWhiteSpace(s.TagTitle);
            var query = tagged ? s.TagTitle + " " + (s.TagArtist ?? "") : Clean(s.FileName);
            if (string.IsNullOrWhiteSpace(query)) { s.Match = MatchState.NotFound; return; }
            List<Item> hits;
            try { hits = await Music.SearchAsync(query, SearchFilter.Songs); }
            catch (Exception ex) { Debug.WriteLine("match: " + ex.Message); return; }   // try again on the next pass

            Track best = null;
            foreach (var h in hits.Take(3))
            {
                var t = h.Track ?? Ui.ToTrack(h);
                if (t == null || !MusicParser.IsVideoId(t.VideoId)) continue;
                if (Accept(s, tagged, t)) { best = t; break; }
            }
            if (best == null) { s.Match = MatchState.NotFound; return; }

            s.MatchId = best.VideoId;
            s.MatchTitle = best.Title;
            s.MatchArtist = best.Artist;
            s.MatchAlbum = best.Album;
            if (s.TagArt == null && !string.IsNullOrEmpty(best.ThumbUrl))
            {
                try
                {
                    var buf = await Http.Client.GetBufferAsync(Ui.Img(best.ThumbUrl));
                    s.MatchArt = await SaveArtAsync("match:" + s.Path, buf.ToArray());
                }
                catch (Exception) { }
            }
            s.Match = MatchState.Matched;
        }

        /// <summary>
        /// Tagged files: the result title must share most of its words with the tag title (and an
        /// artist word, when the tag has an artist). File names: the result's title words must all
        /// be in the name, or most of title + artist.
        /// </summary>
        private static bool Accept(LocalSong s, bool tagged, Track t)
        {
            var title = Words(t.Title);
            if (title.Count == 0) return false;
            if (tagged)
            {
                var want = Words(s.TagTitle);
                if (Overlap(title, want) < 0.6) return false;
                if (string.IsNullOrWhiteSpace(s.TagArtist)) return true;
                return Words(s.TagArtist).Overlaps(Words(t.Artist));
            }
            var name = Words(Clean(s.FileName));
            if (title.IsSubsetOf(name)) return true;
            var both = new HashSet<string>(title); both.UnionWith(Words(t.Artist));
            return Overlap(both, name) >= 0.6;
        }

        private static double Overlap(HashSet<string> a, HashSet<string> b)
        {
            if (a.Count == 0 || b.Count == 0) return 0;
            int common = a.Count(b.Contains);
            return (double)common / Math.Max(a.Count, b.Count);
        }

        private static HashSet<string> Words(string s)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(s)) return set;
            var sb = new StringBuilder();
            foreach (var c in s.ToLowerInvariant()) sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
            foreach (var w in sb.ToString().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                if (w != "the" && w != "feat" && w != "ft" && w != "official" && w != "audio" && w != "video" && w != "lyrics") set.Add(w);
            return set;
        }

        /// <summary>"07 - Daft_Punk-Get Lucky (Official Audio) [320]" -> "Daft Punk Get Lucky".</summary>
        private static string Clean(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            var sb = new StringBuilder();
            int depth = 0;
            foreach (var c in name)
            {
                if (c == '(' || c == '[' || c == '{') { depth++; continue; }
                if (c == ')' || c == ']' || c == '}') { if (depth > 0) depth--; continue; }
                if (depth > 0) continue;
                sb.Append(c == '_' || c == '-' || c == '.' ? ' ' : c);
            }
            var s = sb.ToString().Trim();
            // leading track number
            int i = 0;
            while (i < s.Length && char.IsDigit(s[i])) i++;
            if (i > 0 && i <= 3 && i < s.Length && s[i] == ' ') s = s.Substring(i);
            return string.Join(" ", s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
        }

        // ------------------------------------------------------------------ index file

        private static async Task LoadAsync()
        {
            try
            {
                var item = await ApplicationData.Current.LocalFolder.TryGetItemAsync(IndexFile) as StorageFile;
                if (item == null) { _loaded = true; return; }
                JsonArray arr;
                if (!JsonArray.TryParse(await FileIO.ReadTextAsync(item), out arr)) { _loaded = true; return; }
                var d = new Dictionary<string, LocalSong>(StringComparer.OrdinalIgnoreCase);
                foreach (var v in arr)
                {
                    if (v.ValueType != JsonValueType.Object) continue;
                    var o = v.GetObject();
                    var s = new LocalSong
                    {
                        Path = o.Str("p"), Size = (long)o.Num("s"), Ticks = (long)o.Num("m"), Mime = o.Str("mi"), Kbps = (int)o.Num("k"),
                        TagTitle = o.Str("t"), TagArtist = o.Str("a"), TagAlbum = o.Str("l"), Duration = (int)o.Num("d"), TagArt = o.Str("i"),
                        Match = (MatchState)(int)o.Num("ms"), MatchId = o.Str("mv"), MatchTitle = o.Str("mt"),
                        MatchArtist = o.Str("ma"), MatchAlbum = o.Str("ml"), MatchArt = o.Str("mi2"),
                    };
                    if (!string.IsNullOrEmpty(s.Path)) d[s.Path] = s;
                }
                // Tag reading changed (index version 2: artist lists): read every file again once,
                // keeping the matches.
                var settings = ApplicationData.Current.LocalSettings.Values;
                if (!(settings["phone_music_v"] is int) || (int)settings["phone_music_v"] < 2)
                {
                    foreach (var s in d.Values) s.Ticks = 0;
                    settings["phone_music_v"] = 2;
                }
                lock (Gate) _songs = d;
            }
            catch (Exception ex) { Debug.WriteLine("phone music load: " + ex.Message); }
            _loaded = true;
        }

        private static readonly SemaphoreSlim SaveLock = new SemaphoreSlim(1, 1);

        private static async Task SaveAsync()
        {
            var arr = new JsonArray();
            lock (Gate)
            {
                foreach (var s in _songs.Values)
                {
                    var o = new JsonObject();
                    Put(o, "p", s.Path); o["s"] = JsonValue.CreateNumberValue(s.Size); o["m"] = JsonValue.CreateNumberValue(s.Ticks);
                    Put(o, "mi", s.Mime); o["k"] = JsonValue.CreateNumberValue(s.Kbps);
                    Put(o, "t", s.TagTitle); Put(o, "a", s.TagArtist); Put(o, "l", s.TagAlbum);
                    o["d"] = JsonValue.CreateNumberValue(s.Duration); Put(o, "i", s.TagArt);
                    o["ms"] = JsonValue.CreateNumberValue((int)s.Match); Put(o, "mv", s.MatchId); Put(o, "mt", s.MatchTitle);
                    Put(o, "ma", s.MatchArtist); Put(o, "ml", s.MatchAlbum); Put(o, "mi2", s.MatchArt);
                    arr.Add(o);
                }
            }
            await SaveLock.WaitAsync();
            try
            {
                var f = await ApplicationData.Current.LocalFolder.CreateFileAsync(IndexFile, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(f, arr.Stringify());
            }
            catch (Exception ex) { Debug.WriteLine("phone music save: " + ex.Message); }
            finally { SaveLock.Release(); }
        }

        private static void Put(JsonObject o, string k, string v) { if (!string.IsNullOrEmpty(v)) o[k] = JsonValue.CreateStringValue(v); }

        private static double Num(this JsonObject o, string k)
        {
            IJsonValue v;
            return o.TryGetValue(k, out v) && v.ValueType == JsonValueType.Number ? v.GetNumber() : 0;
        }

        private static void Raise()
        {
            try { Changed?.Invoke(null, EventArgs.Empty); }
            catch (Exception ex) { Debug.WriteLine("LocalMusic.Changed handler threw: " + ex); }
        }
    }

    /// <summary>ID3v2.2-2.4 and ID3v1 reader for title, artist, album, length and the front cover,
    /// plus the duration and bitrate from the first MPEG frame (Xing/Info for VBR).</summary>
    internal static class Id3
    {
        public static void Read(Stream st, LocalSong s)
        {
            long audioStart = 0;
            var head = new byte[10];
            if (st.Read(head, 0, 10) == 10 && head[0] == 'I' && head[1] == 'D' && head[2] == '3')
            {
                int ver = head[3];
                int flags = head[5];
                int size = Synch(head, 6);
                audioStart = 10 + size + ((flags & 0x10) != 0 ? 10 : 0);
                if (size > 0 && size < 32 * 1024 * 1024)
                {
                    var tag = new byte[size];
                    int got = ReadFull(st, tag);
                    if ((flags & 0x80) != 0 && ver < 4) tag = Unsync(tag, got);
                    Frames(tag, Math.Min(got, tag.Length), ver, (flags & 0x40) != 0, s);
                }
            }
            Mpeg(st, audioStart, s);
            if (string.IsNullOrEmpty(s.TagTitle)) V1(st, s);
        }

        private static void Frames(byte[] b, int len, int ver, bool ext, LocalSong s)
        {
            int p = 0;
            if (ext && len >= 4) p += ver == 4 ? Synch(b, 0) : 4 + BE(b, 0);
            int idLen = ver == 2 ? 3 : 4, hdr = ver == 2 ? 6 : 10;
            while (p + hdr <= len)
            {
                if (b[p] == 0) break;
                var id = Encoding.UTF8.GetString(b, p, idLen);
                int fs = ver == 2 ? (b[p + 3] << 16) | (b[p + 4] << 8) | b[p + 5]
                       : ver == 4 ? Synch(b, p + 4) : BE(b, p + 4);
                int d = p + hdr;
                if (fs <= 0 || d + fs > len) break;
                switch (id)
                {
                    case "TIT2": case "TT2": s.TagTitle = Text(b, d, fs); break;
                    case "TPE1": case "TP1": s.TagArtist = Artists(Text(b, d, fs)); break;
                    case "TPE2": case "TP2": if (string.IsNullOrEmpty(s.TagArtist)) s.TagArtist = Artists(Text(b, d, fs)); break;
                    case "TALB": case "TAL": s.TagAlbum = Text(b, d, fs); break;
                    case "TLEN": case "TLE":
                        int ms; if (int.TryParse(Text(b, d, fs), out ms) && ms > 0) s.Duration = ms / 1000; break;
                    case "APIC": case "PIC": if (s.ArtBytes == null) s.ArtBytes = Picture(b, d, fs, ver == 2); break;
                }
                p = d + fs;
            }
        }

        /// <summary>ID3v2.3 joins several artists with '/': show them as "A, B" (keeps short names like AC/DC).</summary>
        private static string Artists(string a)
        {
            if (string.IsNullOrEmpty(a) || a.IndexOf('/') < 0 || (a.Length <= 6 && a.IndexOf(' ') < 0)) return a;
            var parts = a.Split('/');
            for (int i = 0; i < parts.Length; i++) parts[i] = parts[i].Trim();
            return string.Join(", ", parts);
        }

        private static string Text(byte[] b, int p, int n)
        {
            if (n < 2) return null;
            int enc = b[p];
            string t = Decode(b, p + 1, n - 1, enc);
            int z = t.IndexOf('\0');
            if (z >= 0) t = t.Substring(0, z);   // multiple values: the first
            return t.Trim();
        }

        private static string Decode(byte[] b, int p, int n, int enc)
        {
            if (n <= 0) return "";
            switch (enc)
            {
                case 1:
                    if (n >= 2 && b[p] == 0xFE && b[p + 1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, p + 2, (n - 2) & ~1);
                    if (n >= 2 && b[p] == 0xFF && b[p + 1] == 0xFE) return Encoding.Unicode.GetString(b, p + 2, (n - 2) & ~1);
                    return Encoding.Unicode.GetString(b, p, n & ~1);
                case 2: return Encoding.BigEndianUnicode.GetString(b, p, n & ~1);
                case 3: return Encoding.UTF8.GetString(b, p, n);
                default:
                    var c = new char[n];
                    for (int i = 0; i < n; i++) c[i] = (char)b[p + i];   // ISO-8859-1
                    return new string(c);
            }
        }

        private static byte[] Picture(byte[] b, int p, int n, bool v22)
        {
            int end = p + n, i = p;
            int enc = b[i++];
            if (v22) i += 3;                                       // image format "JPG"
            else { while (i < end && b[i] != 0) i++; i++; }        // mime type
            i++;                                                   // picture type
            if (enc == 1 || enc == 2) { while (i + 1 < end && !(b[i] == 0 && b[i + 1] == 0)) i += 2; i += 2; }
            else { while (i < end && b[i] != 0) i++; i++; }        // description
            if (i >= end) return null;
            var img = new byte[end - i];
            Array.Copy(b, i, img, 0, img.Length);
            return img;
        }

        private static void V1(Stream st, LocalSong s)
        {
            try
            {
                if (st.Length < 128) return;
                st.Seek(-128, SeekOrigin.End);
                var b = new byte[128];
                if (ReadFull(st, b) != 128 || b[0] != 'T' || b[1] != 'A' || b[2] != 'G') return;
                s.TagTitle = Latin(b, 3, 30);
                if (string.IsNullOrEmpty(s.TagArtist)) s.TagArtist = Latin(b, 33, 30);
                if (string.IsNullOrEmpty(s.TagAlbum)) s.TagAlbum = Latin(b, 63, 30);
            }
            catch (Exception) { }
        }

        private static string Latin(byte[] b, int p, int n)
        {
            var t = Decode(b, p, n, 0);
            int z = t.IndexOf('\0');
            return (z >= 0 ? t.Substring(0, z) : t).Trim();
        }

        private static readonly int[] Br1 = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0 };
        private static readonly int[] Br2 = { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0 };
        private static readonly int[] Sr1 = { 44100, 48000, 32000, 0 };

        private static void Mpeg(Stream st, long start, LocalSong s)
        {
            try
            {
                st.Seek(start, SeekOrigin.Begin);
                var b = new byte[8192];
                int n = ReadFull(st, b);
                for (int i = 0; i + 4 < n; i++)
                {
                    if (b[i] != 0xFF || (b[i + 1] & 0xE0) != 0xE0) continue;
                    int verBits = (b[i + 1] >> 3) & 3, layer = (b[i + 1] >> 1) & 3;
                    int bri = b[i + 2] >> 4, sri = (b[i + 2] >> 2) & 3, mode = b[i + 3] >> 6;
                    if (verBits == 1 || layer != 1 || bri == 0 || bri == 15 || sri == 3) continue;   // Layer III only
                    bool v1 = verBits == 3;
                    int kbps = v1 ? Br1[bri] : Br2[bri];
                    int rate = Sr1[sri] / (v1 ? 1 : verBits == 2 ? 2 : 4);
                    int spf = v1 ? 1152 : 576;
                    int xing = i + 4 + (v1 ? (mode == 3 ? 17 : 32) : (mode == 3 ? 9 : 17));
                    if (xing + 12 <= n && ((b[xing] == 'X' && b[xing + 1] == 'i') || (b[xing] == 'I' && b[xing + 1] == 'n'))
                        && (b[xing + 7] & 1) != 0)
                    {
                        int frames = BE(b, xing + 8);
                        double secs = (double)frames * spf / rate;
                        if (s.Duration == 0) s.Duration = (int)secs;
                        if (secs > 0) s.Kbps = (int)((st.Length - start) * 8 / secs / 1000);
                    }
                    else
                    {
                        s.Kbps = kbps;
                        if (s.Duration == 0) s.Duration = (int)((st.Length - start) * 8 / (kbps * 1000L));
                    }
                    return;
                }
            }
            catch (Exception) { }
        }

        private static int ReadFull(Stream st, byte[] b)
        {
            int got = 0, r;
            while (got < b.Length && (r = st.Read(b, got, b.Length - got)) > 0) got += r;
            return got;
        }

        private static byte[] Unsync(byte[] b, int len)
        {
            var o = new List<byte>(len);
            for (int i = 0; i < len; i++)
            {
                o.Add(b[i]);
                if (b[i] == 0xFF && i + 1 < len && b[i + 1] == 0) i++;
            }
            return o.ToArray();
        }

        private static int Synch(byte[] b, int p) => (b[p] & 0x7F) << 21 | (b[p + 1] & 0x7F) << 14 | (b[p + 2] & 0x7F) << 7 | (b[p + 3] & 0x7F);
        private static int BE(byte[] b, int p) => b[p] << 24 | b[p + 1] << 16 | b[p + 2] << 8 | b[p + 3];
    }
}
