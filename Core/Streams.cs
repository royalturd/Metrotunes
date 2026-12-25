using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Web.Http;

namespace MetroTunes.Core
{
    /// <summary>
    /// Resolves a video id to a direct audio URL through InnerTube "player" clients that
    /// return plain (non-ciphered) stream URLs, so no JavaScript deciphering is needed.
    /// Client values are copied from yt-dlp extractor/youtube/_base.py INNERTUBE_CLIENTS.
    ///
    /// Tested 2026-12-14 against live YouTube: VISIONOS and ANDROID_VR both return itag 140
    /// URLs, but only when visitorData is sent; without it the reply is LOGIN_REQUIRED
    /// ("Sign in to confirm you're not a bot"). The URLs served HTTP 200/206 to any
    /// User-Agent (phone browser, NSPlayer, none), so Windows.Media can fetch them directly
    /// (MediaBinder -> args.SetUri). If that ever starts failing with HTTP 403, the fallback
    /// is to download through Http.Client and use MediaSource.CreateFromStream.
    /// </summary>
    public static class Streams
    {
        private const string PlayerUrl = "https://www.youtube.com/youtubei/v1/player?prettyPrint=false";
        private static readonly TimeSpan ExpiryMargin = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(1);

        private sealed class PlayerClient
        {
            public string Name;          // context.client.clientName
            public string Version;       // context.client.clientVersion
            public int Id;               // X-YouTube-Client-Name
            public string UserAgent;
            public string DeviceMake;
            public string DeviceModel;
            public string OsName;
            public string OsVersion;
            public int AndroidSdkVersion; // 0 = not sent
        }

        // Order: VISIONOS, ANDROID_VR, IOS.
        private static readonly PlayerClient[] Clients =
        {
            new PlayerClient
            {
                Name = "VISIONOS", Version = "1.02", Id = 101,
                DeviceMake = "Apple", DeviceModel = "RealityDevice17,1",
                UserAgent = "Mozilla/5.0 (Macintosh; Intel Mac OS X 15_7_3) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15",
                OsName = "visionOS", OsVersion = "26.5.23O471",
            },
            new PlayerClient
            {
                Name = "ANDROID_VR", Version = "1.65.10", Id = 28,
                DeviceMake = "Oculus", DeviceModel = "Quest 3", AndroidSdkVersion = 32,
                UserAgent = "com.google.android.apps.youtube.vr.oculus/1.65.10 (Linux; U; Android 12L; eureka-user Build/SQ3A.220605.009.A1) gzip",
                OsName = "Android", OsVersion = "12L",
            },
            new PlayerClient
            {
                Name = "IOS", Version = "21.26.4", Id = 5,
                DeviceMake = "Apple", DeviceModel = "iPhone16,2",
                UserAgent = "com.google.ios.youtube/21.26.4 (iPhone16,2; U; CPU iOS 18_3_2 like Mac OS X;)",
                OsName = "iPhone", OsVersion = "18.3.2.22D82",
            },
        };

        private sealed class Entry
        {
            public Uri Uri;
            public DateTime Expires;   // UTC
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, Entry> Cache = new Dictionary<string, Entry>();

        /// <summary>
        /// Returns a direct HTTPS URL to an AAC/M4A audio stream (itag 140 preferred, else the
        /// highest-bitrate audio/mp4). Cached per videoId until the URL's "expire" minus 5 min.
        /// </summary>
        public static async Task<Uri> ResolveAsync(string videoId)
        {
            if (!MusicParser.IsVideoId(videoId)) throw new ArgumentException("Invalid video id", nameof(videoId));
            bool high = AudioQuality.HighNow;
            var key = videoId + (high ? "|h" : "|l");

            lock (Gate)
            {
                if (Cache.TryGetValue(key, out var hit))
                {
                    if (hit.Expires > DateTime.UtcNow) return hit.Uri;
                    Cache.Remove(key);
                }
            }

            if (string.IsNullOrEmpty(Music.VisitorData))
            {
                try { await Music.EnsureVisitorAsync(); }
                catch (Exception) { /* try anyway; without visitorData YouTube usually answers LOGIN_REQUIRED */ }
            }

            string last = "no player client returned a stream";
            string tried = "";
            int refused = 0;   // clients that say YouTube no longer has the song
            foreach (var c in Clients)
            {
                try
                {
                    var visitor = Music.VisitorData;
                    var reply = await PostPlayerAsync(c, videoId);
                    var status = reply.Str("playabilityStatus", "status");
                    if (status == "LOGIN_REQUIRED" && c == Clients[0] && await Music.RenewVisitorAsync(visitor))
                    {
                        // "Sign in to confirm you're not a bot": the visitor id was refused, not the song.
                        MetroTunes.ErrorLog.Note("streams: visitor id refused, trying a new one");
                        visitor = Music.VisitorData;
                        reply = await PostPlayerAsync(c, videoId);
                        status = reply.Str("playabilityStatus", "status");
                    }
                    if (status != "OK")
                    {
                        if (status == "UNPLAYABLE" || status == "ERROR") refused++;
                        last = c.Name + ": " + (reply.Str("playabilityStatus", "reason") ?? status ?? "no playability status");
                        tried += last + "; ";
                        continue;
                    }
                    var url = PickAudio(reply.Arr("streamingData", "adaptiveFormats"), high);
                    if (url == null)
                    {
                        last = c.Name + ": no plain audio/mp4 URL";
                        continue;
                    }
                    var uri = new Uri(url);
                    // YouTube gives some visitor ids (about 3 in 10, seen 2026-12-25) links that stop with a
                    // 403 after the start of the song. An id does so for every song or for none, so look for
                    // one that doesn't and stay with it.
                    bool whole = c == Clients[0] && visitor != null && visitor == _goodVisitor || await ServesEndAsync(uri);
                    int swaps = 0;
                    while (!whole && c == Clients[0] && swaps < MaxVisitorSwaps && await Music.RenewVisitorAsync(visitor, true))
                    {
                        swaps++;
                        visitor = Music.VisitorData;
                        reply = await PostPlayerAsync(c, videoId);
                        var again = PickAudio(reply.Arr("streamingData", "adaptiveFormats"), high);
                        if (again == null) continue;
                        url = again;
                        uri = new Uri(url);
                        whole = await ServesEndAsync(uri);
                    }
                    if (swaps > 0) MetroTunes.ErrorLog.Note("streams: links were cut off, " + (whole ? "fine" : "still so") + " after " + swaps + " new visitor id(s)");
                    // A short song fits in the part that is always served, so it proves nothing.
                    if (whole && c == Clients[0] && LengthOf(uri) > 2000000) _goodVisitor = visitor;
                    if (!whole)
                    {
                        tried += c.Name + ": cut-off link; ";
                        last = c.Name + ": the link does not serve the whole song";
                        continue;
                    }
                    if (tried.Length > 0) MetroTunes.ErrorLog.Note("streams: " + videoId + " from " + c.Name + " after " + tried);
                    RecordInfo(videoId, c.Name, reply, url);
                    var expires = ParseExpire(url) ?? DateTime.UtcNow + DefaultLifetime;
                    lock (Gate)
                    {
                        if (Cache.Count > 200) Cache.Clear();
                        Cache[key] = new Entry { Uri = uri, Expires = expires - ExpiryMargin };
                    }
                    return uri;
                }
                catch (Exception ex)
                {
                    last = c.Name + ": " + ex.Message;
                    tried += last + "; ";
                }
            }
            var message = "Cannot play " + videoId + " (" + (tried.Length > 0 ? tried : last) + ")";
            if (refused == Clients.Length) throw new UnavailableException(message);
            throw new Exception(message);
        }

        // ---------------------------------------------------------------- another copy of the song
        //
        // Labels take uploads down and put the same recording up again under a new id. Old likes and
        // playlists keep the old id, so look for the new one before giving up on the song.

        /// <summary>YouTube does not have this video id any more, or not here.</summary>
        private sealed class UnavailableException : Exception
        {
            public UnavailableException(string message) : base(message) { }
        }

        private static readonly Dictionary<string, string> Copies = new Dictionary<string, string>();   // withdrawn id, id of its copy

        /// <summary>As above; for a withdrawn upload, the stream of the same recording under another id.</summary>
        public static async Task<Uri> ResolveAsync(Track t)
        {
            string copy;
            lock (Gate) Copies.TryGetValue(t.VideoId, out copy);
            if (copy == null)
            {
                UnavailableException gone;
                try { return await ResolveAsync(t.VideoId); }
                catch (UnavailableException ex) { gone = ex; }

                foreach (var h in await Music.SearchAsync(t.Title + " " + t.Artist, SearchFilter.Songs))
                {
                    var s = h.Track;
                    if (s == null || s.VideoId == t.VideoId || !MusicParser.IsVideoId(s.VideoId)) continue;
                    if (!SameSong(t.Title, t.Artist, t.Duration, s.Title, s.Artist, s.Duration)) continue;
                    copy = s.VideoId;
                    break;
                }
                if (copy == null) throw gone;
            }

            var uri = await ResolveAsync(copy);
            lock (Gate)
            {
                if (!Copies.ContainsKey(t.VideoId)) MetroTunes.ErrorLog.Note("streams: " + t.VideoId + " is withdrawn, playing " + copy);
                Copies[t.VideoId] = copy;
                if (Infos.TryGetValue(copy, out var info)) Infos[t.VideoId] = info;
            }
            return uri;
        }

        /// <summary>
        /// Same title, an artist in common and the same length (when both are known). Strict on
        /// purpose: a live version, remix or cover is worse than skipping the song.
        /// </summary>
        internal static bool SameSong(string title1, string artist1, int seconds1, string title2, string artist2, int seconds2)
        {
            var name = Plain(title1);
            if (name.Length == 0 || name != Plain(title2)) return false;
            if (seconds1 > 0 && seconds2 > 0 && Math.Abs(seconds1 - seconds2) > 3) return false;
            var artists = new HashSet<string>(Plain(artist1).Split(' '));
            artists.Remove(""); artists.Remove("the"); artists.Remove("and");
            return artists.Overlaps(Plain(artist2).Split(' '));
        }

        /// <summary>Lower case words without punctuation or a "(feat. ...)" note.</summary>
        private static string Plain(string s)
        {
            s = System.Text.RegularExpressions.Regex.Replace((s ?? "").ToLowerInvariant(), @"[\(\[](feat|ft|with)\b[^\)\]]*[\)\]]", " ");
            return System.Text.RegularExpressions.Regex.Replace(s, @"[^\p{L}\p{M}\p{N}]+", " ").Trim();
        }

        private const int MaxVisitorSwaps = 6;
        private static volatile string _goodVisitor;   // the visitor id whose links serve whole songs

        /// <summary>Bytes in the stream according to its link, 0 if it doesn't say.</summary>
        private static long LengthOf(Uri uri)
        {
            var m = System.Text.RegularExpressions.Regex.Match(uri.Query, "[?&]clen=([0-9]+)");
            return m.Success && long.TryParse(m.Groups[1].Value, out var n) ? n : 0;
        }

        /// <summary>Whether the link gives out the last bytes of the song too.</summary>
        private static async Task<bool> ServesEndAsync(Uri uri)
        {
            long length = LengthOf(uri);
            if (length < 2) return true;
            using (var req = new HttpRequestMessage(HttpMethod.Get, uri))
            {
                req.Headers.TryAppendWithoutValidation("Range", "bytes=" + (length - 2) + "-" + (length - 1));
                using (var res = await Http.Client.SendRequestAsync(req)) return res.IsSuccessStatusCode;
            }
        }

        /// <summary>Drops a song's saved link, so the next play asks for a new one, and checks the visitor id again.</summary>
        public static void Forget(string videoId)
        {
            _goodVisitor = null;
            lock (Gate)
            {
                if (Copies.TryGetValue(videoId, out var copy)) videoId = copy;
                Cache.Remove(videoId + "|h");
                Cache.Remove(videoId + "|l");
            }
        }

        private static async Task<JsonObject> PostPlayerAsync(PlayerClient c, string videoId)
        {
            var visitor = Music.VisitorData;

            var client = new JsonObject();
            client["clientName"] = JsonValue.CreateStringValue(c.Name);
            client["clientVersion"] = JsonValue.CreateStringValue(c.Version);
            client["deviceMake"] = JsonValue.CreateStringValue(c.DeviceMake);
            client["deviceModel"] = JsonValue.CreateStringValue(c.DeviceModel);
            if (c.AndroidSdkVersion > 0) client["androidSdkVersion"] = JsonValue.CreateNumberValue(c.AndroidSdkVersion);
            client["userAgent"] = JsonValue.CreateStringValue(c.UserAgent);
            client["osName"] = JsonValue.CreateStringValue(c.OsName);
            client["osVersion"] = JsonValue.CreateStringValue(c.OsVersion);
            client["hl"] = JsonValue.CreateStringValue("en");
            client["gl"] = JsonValue.CreateStringValue(Music.Region);
            if (!string.IsNullOrEmpty(visitor)) client["visitorData"] = JsonValue.CreateStringValue(visitor);

            var ctx = new JsonObject();
            ctx["client"] = client;
            var body = new JsonObject();
            body["context"] = ctx;
            body["videoId"] = JsonValue.CreateStringValue(videoId);
            body["contentCheckOk"] = JsonValue.CreateBooleanValue(true);
            body["racyCheckOk"] = JsonValue.CreateBooleanValue(true);

            var headers = new Dictionary<string, string>
            {
                { "User-Agent", c.UserAgent },
                { "X-YouTube-Client-Name", c.Id.ToString() },
                { "X-YouTube-Client-Version", c.Version },
                { "Origin", "https://www.youtube.com" },
            };
            if (!string.IsNullOrEmpty(visitor)) headers["X-Goog-Visitor-Id"] = visitor;

            var reply = await Http.SendAsync(HttpMethod.Post, PlayerUrl, Http.Json(body), headers);
            var err = reply.Obj("error");
            if (err != null) throw new Exception(err.Str("message") ?? err.Str("status") ?? "player error");

            return reply;
        }

        /// <summary>What was picked for a song, for the audio info page.</summary>
        public sealed class StreamInfo
        {
            public string Client;          // player client that gave the stream (VISIONOS, ...)
            public string Itag;
            public string MimeType;        // audio/mp4; codecs="mp4a.40.2"
            public int Bitrate;            // peak, bits/s
            public int AverageBitrate;     // bits/s, 0 if not given
            public int SampleRate;         // Hz
            public int Channels;
            public long ContentLength;     // bytes, 0 if not given
            public double? LoudnessDb;     // YouTube's loudness measure, if given
            public DateTime? Expires;      // UTC
        }

        private static readonly Dictionary<string, StreamInfo> Infos = new Dictionary<string, StreamInfo>();

        /// <summary>The stream details for a song played (or prefetched) in this session, or null.</summary>
        public static StreamInfo InfoFor(string videoId)
        {
            if (videoId == null) return null;
            lock (Gate) { return Infos.TryGetValue(videoId, out var i) ? i : null; }
        }

        private static void RecordInfo(string videoId, string client, JsonObject reply, string url)
        {
            try
            {
                JsonObject fmt = null;
                foreach (var v in reply.Arr("streamingData", "adaptiveFormats"))
                    if (v.Str("url") == url) { fmt = v.GetObject(); break; }
                if (fmt == null) return;
                var info = new StreamInfo
                {
                    Client = client,
                    Itag = fmt.Str("itag"),
                    MimeType = fmt.Str("mimeType"),
                    Bitrate = Int(fmt.Str("bitrate")),
                    AverageBitrate = Int(fmt.Str("averageBitrate")),
                    SampleRate = Int(fmt.Str("audioSampleRate")),
                    Channels = Int(fmt.Str("audioChannels")),
                    ContentLength = long.TryParse(fmt.Str("contentLength"), out var n) ? n : 0,
                    Expires = ParseExpire(url),
                };
                if (double.TryParse(fmt.Str("loudnessDb"), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var db)) info.LoudnessDb = db;
                lock (Gate)
                {
                    if (Infos.Count > 200) Infos.Clear();
                    Infos[videoId] = info;
                }
            }
            catch (Exception) { /* details are only for display */ }
        }

        private static int Int(string s) => int.TryParse(s, out var n) ? n : 0;

        /// <summary>itag 140 if present, else the highest-bitrate "audio/mp4" format with a plain url.</summary>        internal static string PickAudio(JsonArray formats) => PickAudio(formats, true);

        /// <summary>
        /// High: as above (about 128 kbps). Low: itag 139 (about 48 kbps) if present, else the
        /// lowest-bitrate plain audio/mp4, else whatever high would pick.
        /// </summary>
        internal static string PickAudio(JsonArray formats, bool high)
        {
            if (!high)
            {
                string low = null;
                double lowRate = double.MaxValue;
                foreach (var f in formats)
                {
                    var url = f.Str("url");
                    if (string.IsNullOrEmpty(url)) continue;
                    if (f.Str("itag") == "139") return url;
                    var mime = f.Str("mimeType");
                    if (mime == null || !mime.StartsWith("audio/mp4", StringComparison.OrdinalIgnoreCase)) continue;
                    var b = f.At("bitrate");
                    double rate = b != null && b.ValueType == JsonValueType.Number ? b.GetNumber() : double.MaxValue - 1;
                    if (rate < lowRate) { lowRate = rate; low = url; }
                }
                if (low != null) return low;
            }
            string best = null;
            double bestRate = -1;
            foreach (var f in formats)
            {
                var url = f.Str("url");
                if (string.IsNullOrEmpty(url)) continue;            // signatureCipher / cipher: skip
                if (f.Str("itag") == "140") return url;
                var mime = f.Str("mimeType");
                if (mime == null || !mime.StartsWith("audio/mp4", StringComparison.OrdinalIgnoreCase)) continue;
                var b = f.At("bitrate");
                double rate = b != null && b.ValueType == JsonValueType.Number ? b.GetNumber() : 0;
                if (rate > bestRate) { bestRate = rate; best = url; }
            }
            return best;
        }

        /// <summary>UTC time from the "expire=&lt;unix seconds&gt;" query parameter, or null.</summary>
        internal static DateTime? ParseExpire(string url)
        {
            int q = url.IndexOf('?');
            if (q < 0) return null;
            foreach (var part in url.Substring(q + 1).Split('&'))
            {
                if (!part.StartsWith("expire=", StringComparison.Ordinal)) continue;
                if (long.TryParse(part.Substring(7), out var secs) && secs > 0)
                    return DateTimeOffset.FromUnixTimeSeconds(secs).UtcDateTime;
                return null;
            }
            return null;
        }
    }

    /// <summary>
    /// MixRadio's audio settings (pages\settings\audiosettings.xaml): high quality streams on
    /// Wi-Fi and on mobile data, each a switch. Off means the low (about 48 kbps) stream.
    /// </summary>
    public static class AudioQuality
    {
        private const string WifiKey = "hq_wifi";
        private const string CellKey = "hq_cellular";

        /// <summary>High quality on Wi-Fi (and wired), on by default.</summary>
        public static bool HighOnWifi
        {
            get { return Windows.Storage.ApplicationData.Current.LocalSettings.Values[WifiKey] as bool? ?? true; }
            set { Windows.Storage.ApplicationData.Current.LocalSettings.Values[WifiKey] = value; }
        }

        /// <summary>High quality on mobile data, off by default.</summary>
        public static bool HighOnCellular
        {
            get { return Windows.Storage.ApplicationData.Current.LocalSettings.Values[CellKey] as bool? ?? false; }
            set { Windows.Storage.ApplicationData.Current.LocalSettings.Values[CellKey] = value; }
        }

        /// <summary>Whether the connection in use now should get the high quality stream.</summary>
        public static bool HighNow
        {
            get
            {
                bool cellular = false;
                try
                {
                    var p = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
                    cellular = p != null && p.IsWwanConnectionProfile;
                }
                catch (Exception) { }
                return cellular ? HighOnCellular : HighOnWifi;
            }
        }
    }
}