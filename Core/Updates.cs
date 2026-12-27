using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Data.Json;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.Core;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.Web.Http;

namespace MetroTunes.Core
{
    /// <summary>A file attached to a release.</summary>
    public sealed class ReleaseFile
    {
        public string Name, Url, Sha256;
        public ulong Size;
    }

    /// <summary>A MetroTunes release on GitHub.</summary>
    public sealed class Release
    {
        public Version Version;
        public string PageUrl;
        public DateTimeOffset? Date;
        /// <summary>The "What's new" list of the release notes, as plain text.</summary>
        public readonly List<string> Changes = new List<string>();
        public readonly List<ReleaseFile> Files = new List<ReleaseFile>();

        public string Name => Version.ToString(3);
        public bool IsNewer => Version > Updates.Installed;
    }

    /// <summary>
    /// Looks for a newer MetroTunes on GitHub, at most once a day, and saves its files to the Downloads
    /// folder. Installing them is up to the user: an app cannot install a package on Windows 10 Mobile
    /// without a restricted capability.
    /// </summary>
    public static class Updates
    {
        private const string LatestUrl = "https://api.github.com/repos/royalturd/Metrotunes/releases/latest";
        private const string FilePrefix = "https://github.com/royalturd/Metrotunes/releases/download/";
        private const string EnabledKey = "updates_on", CheckedKey = "updates_checked", SkipKey = "updates_skip",
                             HiddenKey = "updates_hidden", FolderKey = "updates_folder";
        private const string CacheFile = "release.json", FolderToken = "updatefolder";
        private static readonly TimeSpan Every = TimeSpan.FromDays(1), RetryAfter = TimeSpan.FromHours(1);
        private static DateTimeOffset _tried;

        private static IDictionary<string, object> Settings => ApplicationData.Current.LocalSettings.Values;

        /// <summary>This app's version, without the revision that only test builds use.</summary>
        public static Version Installed
        {
            get
            {
                var v = Package.Current.Id.Version;
                return new Version(v.Major, v.Minor, v.Build);
            }
        }

        /// <summary>Look by itself and show a note on home. On by default.</summary>
        public static bool Enabled
        {
            get { return !(Read(EnabledKey) is bool b) || b; }
            set { Settings[EnabledKey] = value; }
        }

        /// <summary>No more notes about this version; a newer one shows again.</summary>
        public static void Skip(Release r) => Settings[SkipKey] = r.Name;

        /// <summary>No note until the next daily check.</summary>
        public static void Hide() => Settings[HiddenKey] = true;

        /// <summary>
        /// The release to show on home, or null. Asks GitHub when the last answer is a day old, else
        /// uses that answer. Stays quiet when it can't reach GitHub.
        /// </summary>
        public static async Task<Release> PendingAsync()
        {
            if (!Enabled) return null;
            Release r = null;
            var now = DateTimeOffset.UtcNow;
            // Abs: a clock that was set back must not stop the checks.
            bool due = !(Read(CheckedKey) is DateTimeOffset at) || (now - at).Duration() >= Every;
            if (due && (now - _tried).Duration() >= RetryAfter)
            {
                _tried = now;
                try { r = await CheckAsync(); }
                catch (Exception e) { Debug.WriteLine("updates: " + e.Message); }
            }
            if (r == null) r = await CachedAsync();
            if (r == null || !r.IsNewer || Read(HiddenKey) != null || r.Name == Read(SkipKey) as string) return null;
            return r;
        }

        /// <summary>Asks GitHub now. Throws when it can't be reached.</summary>
        public static async Task<Release> CheckAsync()
        {
            JsonObject j;
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                j = await Http.SendAsync(HttpMethod.Get, LatestUrl, null,
                    new Dictionary<string, string> { { "User-Agent", "MetroTunes/" + Installed.ToString(3) } }, cts.Token);
            var r = Parse(j);
            if (r == null) throw new FormatException("the latest release has no version number");
            var file = await ApplicationData.Current.LocalCacheFolder.CreateFileAsync(CacheFile, CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(file, j.Stringify());
            Settings[CheckedKey] = DateTimeOffset.UtcNow;
            Settings.Remove(HiddenKey);
            return r;
        }

        private static async Task<Release> CachedAsync()
        {
            try
            {
                var file = await ApplicationData.Current.LocalCacheFolder.TryGetItemAsync(CacheFile) as StorageFile;
                if (file == null) return null;
                return JsonObject.TryParse(await FileIO.ReadTextAsync(file), out var j) ? Parse(j) : null;
            }
            catch (Exception e) { Debug.WriteLine("updates: " + e.Message); return null; }
        }

        private static object Read(string key) => Settings.TryGetValue(key, out var v) ? v : null;

        private static Release Parse(JsonObject j)
        {
            if (!Version.TryParse((j.Str("tag_name") ?? "").TrimStart('v', 'V'), out var v)) return null;
            var r = new Release
            {
                Version = new Version(v.Major, v.Minor, Math.Max(0, v.Build)),
                PageUrl = j.Str("html_url"),
            };
            if (DateTimeOffset.TryParse(j.Str("published_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) r.Date = d;
            r.Changes.AddRange(ChangesIn(j.Str("body")));
            foreach (var a in j.Arr("assets"))
            {
                var name = a.Str("name");
                var url = a.Str("browser_download_url");
                if (string.IsNullOrEmpty(name) || name != Path.GetFileName(name)) continue;
                if (url == null || !url.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase)) continue;
                var digest = a.Str("digest") ?? "";
                r.Files.Add(new ReleaseFile
                {
                    Name = name,
                    Url = url,
                    Size = (ulong)a.Num(0, "size"),
                    Sha256 = digest.StartsWith("sha256:") ? digest.Substring(7) : null,
                });
            }
            return r;
        }

        /// <summary>The list items under the "What's new" heading, without Markdown marks.</summary>
        private static List<string> ChangesIn(string body)
        {
            var list = new List<string>();
            bool inside = false, open = false;
            foreach (var raw in (body ?? "").Replace("\r", "").Split('\n'))
            {
                var line = raw.Trim();
                if (line.StartsWith("## "))
                {
                    if (inside) break;
                    inside = line.Replace('\u2019', '\'').IndexOf("what's new", StringComparison.OrdinalIgnoreCase) >= 0;
                }
                else if (!inside) continue;
                else if (line.StartsWith("- ") || line.StartsWith("* "))
                {
                    list.Add(Plain(line.Substring(2)));
                    open = true;
                }
                else if (line.Length == 0 || line.StartsWith("#")) open = false;
                else if (open) list[list.Count - 1] += " " + Plain(line);   // a wrapped item
            }
            return list;
        }

        private static string Plain(string s) =>
            Regex.Replace(s, @"\[([^\]]*)\]\([^)]*\)", "$1").Replace("**", "").Replace("`", "").Trim();

        /// <summary>
        /// Saves every file of the release to a folder named after the version, in Downloads, and returns
        /// that folder. Each file is checked against the size and SHA-256 that GitHub lists for it before
        /// it is written.
        /// </summary>
        public static async Task<StorageFolder> DownloadAsync(Release r, Action<int> starting, CancellationToken ct)
        {
            if (r.Files.Count == 0) throw new InvalidOperationException("the release has no files");
            var folder = await FolderAsync(r);
            for (int i = 0; i < r.Files.Count; i++)
            {
                starting(i);
                var f = r.Files[i];
                var data = await Http.Client.GetBufferAsync(new Uri(f.Url)).AsTask(ct);
                var hash = CryptographicBuffer.EncodeToHexString(
                    HashAlgorithmProvider.OpenAlgorithm(HashAlgorithmNames.Sha256).HashData(data));
                if (data.Length != f.Size || f.Sha256 != null && !hash.Equals(f.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(f.Name + " did not arrive whole");
                var file = await folder.CreateFileAsync(f.Name, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteBufferAsync(file, data);
            }
            return folder;
        }

        /// <summary>The folder with every file of the release from an earlier download, or null.</summary>
        public static async Task<StorageFolder> SavedAsync(Release r)
        {
            var folder = await KnownFolderAsync(r);
            if (folder == null || r.Files.Count == 0) return null;
            try
            {
                foreach (var f in r.Files)
                    if (await folder.TryGetItemAsync(f.Name) == null) return null;
                return folder;
            }
            catch (Exception e) { Debug.WriteLine("updates: " + e.Message); return null; }
        }

        private static async Task<StorageFolder> KnownFolderAsync(Release r)
        {
            var known = StorageApplicationPermissions.FutureAccessList;
            if (Read(FolderKey) as string != r.Name || !known.ContainsItem(FolderToken)) return null;
            try { return await known.GetFolderAsync(FolderToken); }
            catch (Exception e) { Debug.WriteLine("updates: " + e.Message); return null; }   // deleted since
        }

        /// <summary>The version's folder: the one of an earlier try if it is still there, else a new one.</summary>
        private static async Task<StorageFolder> FolderAsync(Release r)
        {
            var folder = await KnownFolderAsync(r);
            if (folder != null) return folder;
            folder = await DownloadsFolder.CreateFolderAsync(r.Name, CreationCollisionOption.GenerateUniqueName);
            StorageApplicationPermissions.FutureAccessList.AddOrReplace(FolderToken, folder);
            Settings[FolderKey] = r.Name;
            return folder;
        }
    }
}
