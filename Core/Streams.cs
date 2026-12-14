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
    /// RISK: the URL is fetched later by Windows.Media (MediaBinder -> args.SetUri), which
    /// sends its own User-Agent, not the player client's. googlevideo URLs from mobile/VR
    /// clients may be bound to the requesting client (and may need a PO token), and then fail
    /// with HTTP 403 in the media pipeline. If that happens, the fallback is to download
    /// through Http.Client with the client's User-Agent and hand the stream to
    /// MediaSource.CreateFromStream instead of a URI.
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

            lock (Gate)
            {
                if (Cache.TryGetValue(videoId, out var hit))
                {
                    if (hit.Expires > DateTime.UtcNow) return hit.Uri;
                    Cache.Remove(videoId);
                }
            }

            if (string.IsNullOrEmpty(Music.VisitorData))
            {
                try { await Music.EnsureVisitorAsync(); }
                catch (Exception) { /* not fatal: player works without it, just less reliably */ }
            }

            string last = "no player client returned a stream";
            foreach (var c in Clients)
            {
                try
                {
                    var reply = await PostPlayerAsync(c, videoId);
                    var status = reply.Str("playabilityStatus", "status");
                    if (status != "OK")
                    {
                        last = c.Name + ": " + (reply.Str("playabilityStatus", "reason") ?? status ?? "no playability status");
                        continue;
                    }
                    var url = PickAudio(reply.Arr("streamingData", "adaptiveFormats"));
                    if (url == null)
                    {
                        last = c.Name + ": no plain audio/mp4 URL";
                        continue;
                    }
                    var uri = new Uri(url);
                    var expires = ParseExpire(url) ?? DateTime.UtcNow + DefaultLifetime;
                    lock (Gate)
                    {
                        if (Cache.Count > 200) Cache.Clear();
                        Cache[videoId] = new Entry { Uri = uri, Expires = expires - ExpiryMargin };
                    }
                    return uri;
                }
                catch (Exception ex)
                {
                    last = c.Name + ": " + ex.Message;
                }
            }
            throw new Exception("Cannot play " + videoId + " (" + last + ")");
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

            var vd = reply.Str("responseContext", "visitorData");
            if (!string.IsNullOrEmpty(vd) && string.IsNullOrEmpty(Music.VisitorData)) Music.VisitorData = vd;
            return reply;
        }

        /// <summary>itag 140 if present, else the highest-bitrate "audio/mp4" format with a plain url.</summary>
        private static string PickAudio(JsonArray formats)
        {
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
        private static DateTime? ParseExpire(string url)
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
}
