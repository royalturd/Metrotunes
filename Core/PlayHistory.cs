using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;

namespace MetroTunes.Core
{
    /// <summary>
    /// What was played, for "your year in music". One file per year (plays_2026.json) with plays and
    /// seconds per song. It never leaves the phone.
    /// </summary>
    public static class PlayHistory
    {
        private const string Key = "play_history", FilePrefix = "plays_", FileSuffix = ".json";

        /// <summary>One year's songs, and the day counting began.</summary>
        public sealed class Year
        {
            public int Number;
            public DateTime Since;
            public readonly Dictionary<string, SongPlays> Songs = new Dictionary<string, SongPlays>();
        }

        private static readonly ListenClock Clock = new ListenClock();
        private static readonly Stopwatch Watch = Stopwatch.StartNew();
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private static Year _year;      // the one being written; guarded by Gate
        private static int _waiting;    // changes waiting to be saved: only the last one writes the file

        /// <summary>The "save what i play" setting. On by default.</summary>
        public static bool Enabled
        {
            get { return ApplicationData.Current.LocalSettings.Values[Key] as bool? ?? true; }
            set
            {
                if (value == Enabled) return;
                ApplicationData.Current.LocalSettings.Values[Key] = value;
                lock (Clock) Clock.Drop(Watch.Elapsed.TotalSeconds);    // only what is heard from now on
            }
        }

        /// <summary>The player started, stopped or changed songs. item: one per play.</summary>
        public static void Update(Track track, object item, bool playing)
        {
            SongPlays d;
            lock (Clock) d = Clock.Update(track, item, playing, Watch.Elapsed.TotalSeconds);
            if (d == null || !Enabled || string.IsNullOrEmpty(d.Track.VideoId)) return;
            var ignored = SaveAsync(d);
        }

        private static async Task SaveAsync(SongPlays d)
        {
            Interlocked.Increment(ref _waiting);
            await Gate.WaitAsync();
            Interlocked.Decrement(ref _waiting);
            try
            {
                int now = DateTime.Now.Year;
                if (_year == null || _year.Number != now)
                    _year = await ReadAsync(now) ?? new Year { Number = now, Since = DateTime.Now.Date };
                SongPlays s;
                if (!_year.Songs.TryGetValue(d.Track.VideoId, out s))
                    _year.Songs[d.Track.VideoId] = s = new SongPlays { Track = d.Track };
                else
                {
                    // Keep details from earlier plays that this one doesn't have.
                    if (string.IsNullOrEmpty(s.Track.ArtistId)) s.Track.ArtistId = d.Track.ArtistId;
                    if (string.IsNullOrEmpty(s.Track.ThumbUrl)) s.Track.ThumbUrl = d.Track.ThumbUrl;
                }
                s.Plays += d.Plays;
                s.Seconds += d.Seconds;
                if (Volatile.Read(ref _waiting) == 0) await WriteAsync(_year);
            }
            catch (Exception e)
            {
                MetroTunes.ErrorLog.Note("play history: not saved: " + e.Message);
            }
            finally { Gate.Release(); }
        }

        /// <summary>A saved year, or null when nothing was played.</summary>
        public static async Task<Year> LoadAsync(int year)
        {
            await Gate.WaitAsync();
            try
            {
                var y = _year != null && _year.Number == year ? _year : await ReadAsync(year);
                if (y == null) return null;
                // A copy, because the player keeps counting.
                var copy = new Year { Number = y.Number, Since = y.Since };
                foreach (var s in y.Songs)
                    copy.Songs[s.Key] = new SongPlays { Track = s.Value.Track, Plays = s.Value.Plays, Seconds = s.Value.Seconds };
                return copy;
            }
            finally { Gate.Release(); }
        }

        /// <summary>The years with a history, newest first.</summary>
        public static async Task<List<int>> YearsAsync()
        {
            var years = new List<int>();
            foreach (var f in await ApplicationData.Current.LocalFolder.GetFilesAsync())
            {
                int y;
                if (f.Name.StartsWith(FilePrefix, StringComparison.Ordinal) && f.Name.EndsWith(FileSuffix, StringComparison.Ordinal)
                    && int.TryParse(f.Name.Substring(FilePrefix.Length, f.Name.Length - FilePrefix.Length - FileSuffix.Length), out y)) years.Add(y);
            }
            years.Sort((a, b) => b.CompareTo(a));
            return years;
        }

        /// <summary>Deletes the history of every year.</summary>
        public static async Task ClearAsync()
        {
            lock (Clock) Clock.Drop(Watch.Elapsed.TotalSeconds);
            await Gate.WaitAsync();
            try
            {
                _year = null;
                foreach (var f in await ApplicationData.Current.LocalFolder.GetFilesAsync())
                    if (f.Name.StartsWith(FilePrefix, StringComparison.Ordinal)) await f.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            finally { Gate.Release(); }
        }

        // ---------------------------------------------------------------- file

        private static async Task<Year> ReadAsync(int year)
        {
            var file = await ApplicationData.Current.LocalFolder.TryGetItemAsync(FilePrefix + year + FileSuffix) as StorageFile;
            if (file == null) return null;
            JsonObject o;
            if (!JsonObject.TryParse(await FileIO.ReadTextAsync(file), out o))
            {
                // Broken file: move it aside, don't overwrite the only copy.
                await file.RenameAsync(FilePrefix + year + ".broken", NameCollisionOption.GenerateUniqueName);
                MetroTunes.ErrorLog.Note("play history: the file of " + year + " can't be read, starting a new one");
                return null;
            }
            var y = new Year { Number = year };
            DateTime since;
            y.Since = DateTime.TryParseExact(o.Str("since"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out since)
                ? since : new DateTime(year, 1, 1);
            foreach (var v in o.GetNamedArray("songs", new JsonArray()))
            {
                if (v.ValueType != JsonValueType.Object) continue;
                var s = v.GetObject();
                var id = s.Str("v");
                if (string.IsNullOrEmpty(id)) continue;
                y.Songs[id] = new SongPlays
                {
                    Track = new Track
                    {
                        VideoId = id, Title = s.Str("t"), Artist = s.Str("a"), ArtistId = s.Str("c"), ThumbUrl = s.Str("i"),
                        Duration = (int)s.GetNamedNumber("d", 0),
                    },
                    Plays = (int)s.GetNamedNumber("n", 0),
                    Seconds = s.GetNamedNumber("s", 0),
                };
            }
            return y;
        }

        /// <summary>Writes a new file, then swaps it in, so a crash can't leave half a file.</summary>
        private static async Task WriteAsync(Year y)
        {
            var songs = new JsonArray();
            foreach (var p in y.Songs.Values)
            {
                var t = p.Track;
                var s = new JsonObject();
                s["v"] = JsonValue.CreateStringValue(t.VideoId);
                s["t"] = JsonValue.CreateStringValue(t.Title ?? "");
                s["a"] = JsonValue.CreateStringValue(t.Artist ?? "");
                if (!string.IsNullOrEmpty(t.ArtistId)) s["c"] = JsonValue.CreateStringValue(t.ArtistId);
                if (!string.IsNullOrEmpty(t.ThumbUrl)) s["i"] = JsonValue.CreateStringValue(t.ThumbUrl);
                if (t.Duration > 0) s["d"] = JsonValue.CreateNumberValue(t.Duration);
                s["n"] = JsonValue.CreateNumberValue(p.Plays);
                s["s"] = JsonValue.CreateNumberValue(Math.Round(p.Seconds));
                songs.Add(s);
            }
            var o = new JsonObject();
            o["since"] = JsonValue.CreateStringValue(y.Since.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            o["songs"] = songs;
            var file = await ApplicationData.Current.LocalFolder.CreateFileAsync("plays.new", CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(file, o.Stringify());
            await file.RenameAsync(FilePrefix + y.Number + FileSuffix, NameCollisionOption.ReplaceExisting);
        }
    }
}
