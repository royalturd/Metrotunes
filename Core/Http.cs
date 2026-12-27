using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Web.Http;
using Windows.Web.Http.Filters;

namespace MetroTunes.Core
{
    /// <summary>Web request helpers. The whole app shares one HttpClient.</summary>
    public static class Http
    {
        public static readonly HttpClient Client = Create();

        private static HttpClient Create()
        {
            var f = new HttpBaseProtocolFilter();
            f.CacheControl.ReadBehavior = HttpCacheReadBehavior.NoCache;
            f.CacheControl.WriteBehavior = HttpCacheWriteBehavior.NoCache;
            return new HttpClient(f);
        }

        public static HttpFormUrlEncodedContent Form(params string[] kv)
        {
            var d = new List<KeyValuePair<string, string>>();
            for (int i = 0; i + 1 < kv.Length; i += 2) d.Add(new KeyValuePair<string, string>(kv[i], kv[i + 1]));
            return new HttpFormUrlEncodedContent(d);
        }

        public static HttpStringContent Json(IJsonValue v) =>
            new HttpStringContent(v.Stringify(), Windows.Storage.Streams.UnicodeEncoding.Utf8, "application/json");

        /// <summary>
        /// Sends a request and reads the JSON reply. Error replies with JSON are returned too, so check
        /// "error". Other failures throw.
        /// </summary>
        public static async Task<JsonObject> SendAsync(HttpMethod method, string url, IHttpContent body = null,
            IDictionary<string, string> headers = null, CancellationToken ct = default(CancellationToken))
        {
            return (await SendWithStatusAsync(method, url, body, headers, ct)).Item2;
        }

        /// <summary>Like SendAsync, but also returns the HTTP status code.</summary>
        public static async Task<Tuple<int, JsonObject>> SendWithStatusAsync(HttpMethod method, string url,
            IHttpContent body = null, IDictionary<string, string> headers = null,
            CancellationToken ct = default(CancellationToken))
        {
            using (var req = new HttpRequestMessage(method, new Uri(url)) { Content = body })
            {
                req.Headers.Accept.TryParseAdd("application/json");
                if (headers != null)
                    foreach (var h in headers) req.Headers.TryAppendWithoutValidation(h.Key, h.Value);
                using (var res = await Client.SendRequestAsync(req).AsTask(ct))
                {
                    var text = await res.Content.ReadAsStringAsync();
                    int status = (int)res.StatusCode;
                    if (!JsonObject.TryParse(string.IsNullOrWhiteSpace(text) ? "{}" : text, out var json))
                        throw new HttpStatusException(status, res.IsSuccessStatusCode
                            ? $"Unexpected reply from {new Uri(url).Host}"
                            : $"HTTP {status} from {new Uri(url).Host}");
                    if (!res.IsSuccessStatusCode && !json.ContainsKey("error"))
                        throw new HttpStatusException(status, $"HTTP {status} from {new Uri(url).Host}");
                    return Tuple.Create(status, json);
                }
            }
        }
    }

    /// <summary>An HTTP failure that carries the status code.</summary>
    public sealed class HttpStatusException : Exception
    {
        public int StatusCode { get; }
        public HttpStatusException(int status, string message) : base(message) { StatusCode = status; }
    }

    /// <summary>Reads deeply nested JSON without crashing on missing parts.</summary>
    public static class J
    {
        /// <summary>Follows keys and indexes into the JSON. Null if a step is missing.</summary>
        public static IJsonValue At(this IJsonValue v, params object[] path)
        {
            foreach (var p in path)
            {
                if (v == null) return null;
                if (p is string k)
                {
                    if (v.ValueType != JsonValueType.Object) return null;
                    var o = v.GetObject();
                    if (!o.ContainsKey(k)) return null;
                    v = o[k];
                }
                else if (p is int i)
                {
                    if (v.ValueType != JsonValueType.Array) return null;
                    var a = v.GetArray();
                    if (i < 0) i += a.Count;
                    if (i < 0 || i >= a.Count) return null;
                    v = a[i];
                }
                else return null;
                if (v.ValueType == JsonValueType.Null) return null;
            }
            return v;
        }

        public static string Str(this IJsonValue v, params object[] path)
        {
            var x = v.At(path);
            if (x == null) return null;
            if (x.ValueType == JsonValueType.String) return x.GetString();
            if (x.ValueType == JsonValueType.Number) return x.GetNumber().ToString(CultureInfo.InvariantCulture);
            return null;
        }

        /// <summary>A number, also when it is written as text. Else the fallback.</summary>
        public static double Num(this IJsonValue v, double fallback, params object[] path)
        {
            var x = v.At(path);
            if (x == null) return fallback;
            if (x.ValueType == JsonValueType.Number) return x.GetNumber();
            if (x.ValueType == JsonValueType.String &&
                double.TryParse(x.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
            return fallback;
        }

        public static JsonArray Arr(this IJsonValue v, params object[] path)
        {
            var x = v.At(path);
            return x != null && x.ValueType == JsonValueType.Array ? x.GetArray() : new JsonArray();
        }

        public static JsonObject Obj(this IJsonValue v, params object[] path)
        {
            var x = v.At(path);
            return x != null && x.ValueType == JsonValueType.Object ? x.GetObject() : null;
        }

        /// <summary>Joins the text pieces of a {"runs": [...]} object.</summary>
        public static string Runs(this IJsonValue v, params object[] path)
        {
            var runs = v.Arr(AppendPath(path, "runs"));
            if (runs.Count == 0) return v.Str(AppendPath(path, "simpleText")) ?? v.Str(path);
            var sb = new System.Text.StringBuilder();
            foreach (var r in runs) sb.Append(r.Str("text"));
            return sb.ToString();
        }

        private static object[] AppendPath(object[] path, object extra)
        {
            var n = new object[path.Length + 1];
            path.CopyTo(n, 0);
            n[path.Length] = extra;
            return n;
        }
    }
}
