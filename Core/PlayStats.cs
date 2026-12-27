using System;
using System.Collections.Generic;

namespace MetroTunes.Core
{
    /// <summary>A song with how often and how long it was played in a year.</summary>
    public sealed class SongPlays
    {
        public Track Track;
        public int Plays;
        public double Seconds;
    }

    /// <summary>An artist with the plays of all their songs together.</summary>
    public sealed class ArtistPlays
    {
        public string Name;
        public string Id;           // browseId, may be null
        public string ThumbUrl;     // cover of their most played song
        public int Plays;
        public double Seconds;
    }

    /// <summary>
    /// Measures how long a song was really heard: the time the player spent playing it, so pauses and
    /// skipped parts don't count. A song counts as played after 30 seconds (half of a shorter one);
    /// anything less leaves no trace. Not thread safe.
    /// </summary>
    public sealed class ListenClock
    {
        private object _item;
        private Track _track;
        private double _since = -1;     // when it last started playing, or -1
        private double _heard, _savedSeconds;
        private int _savedPlays;

        /// <summary>
        /// Tells the clock what the player does now (now: seconds on any steady clock). Returns what
        /// there is to save when the song stopped or changed, else null.
        /// </summary>
        public SongPlays Update(Track track, object item, bool playing, double now)
        {
            if (_since >= 0) _heard += Math.Max(0, now - _since);
            _since = -1;
            SongPlays done = null;
            if (!ReferenceEquals(item, _item))
            {
                done = Take();
                _item = item;
                _track = track;
                _heard = _savedSeconds = 0;
                _savedPlays = 0;
            }
            else if (!playing) done = Take();
            if (playing && item != null) _since = now;
            return done;
        }

        /// <summary>Forgets what was heard so far.</summary>
        public void Drop(double now)
        {
            if (_since >= 0) _since = now;
            _heard = _savedSeconds = 0;
            _savedPlays = 0;
        }

        private SongPlays Take()
        {
            if (_track == null) return null;
            double length = _track.Duration;
            if (_heard < (length > 0 ? Math.Min(30, length / 2) : 30)) return null;
            // On repeat the same item goes round: a second play for every further full length.
            int plays = length > 0 ? Math.Max(1, (int)Math.Round(_heard / length)) : 1;
            var d = new SongPlays { Track = _track, Plays = Math.Max(0, plays - _savedPlays), Seconds = _heard - _savedSeconds };
            _savedPlays = Math.Max(plays, _savedPlays);
            _savedSeconds = _heard;
            return d.Plays == 0 && d.Seconds < 0.5 ? null : d;
        }
    }

    /// <summary>The numbers of a year, from its songs.</summary>
    public sealed class YearStats
    {
        public int Plays { get; private set; }
        public double Seconds { get; private set; }
        /// <summary>Most plays first.</summary>
        public List<SongPlays> Songs { get; private set; }
        /// <summary>Longest heard first.</summary>
        public List<ArtistPlays> Artists { get; private set; }

        public YearStats(IEnumerable<SongPlays> songs)
        {
            Songs = new List<SongPlays>(songs);
            Songs.Sort((a, b) => a.Plays != b.Plays ? b.Plays.CompareTo(a.Plays)
                : a.Seconds != b.Seconds ? b.Seconds.CompareTo(a.Seconds)
                : string.CompareOrdinal(a.Track.VideoId, b.Track.VideoId));

            var byId = new Dictionary<string, ArtistPlays>();
            var byName = new Dictionary<string, ArtistPlays>(StringComparer.OrdinalIgnoreCase);
            Artists = new List<ArtistPlays>();
            foreach (var s in Songs)
            {
                Plays += s.Plays;
                Seconds += s.Seconds;
                var id = s.Track.ArtistId;
                var name = (s.Track.Artist ?? "").Trim();
                if (string.IsNullOrEmpty(id) || name.Length == 0) continue;
                ArtistPlays a;
                if (!byId.TryGetValue(id, out a)) Artists.Add(byId[id] = a = new ArtistPlays { Id = id, Name = name });
                // The id is the first artist's, the name lists them all: the shortest one is the
                // closest to that artist alone.
                else if (name.Length < a.Name.Length) a.Name = name;
                Add(a, s);
            }
            foreach (var a in Artists) byName[a.Name] = a;
            // Songs without an artist id (radio, songs on the phone) join the artist of the same name.
            foreach (var s in Songs)
            {
                var name = (s.Track.Artist ?? "").Trim();
                if (!string.IsNullOrEmpty(s.Track.ArtistId) || name.Length == 0) continue;
                ArtistPlays a;
                int cut = name.IndexOf(", ", StringComparison.Ordinal);
                if (!byName.TryGetValue(name, out a) && !(cut > 0 && byName.TryGetValue(name.Substring(0, cut), out a)))
                    Artists.Add(byName[name] = a = new ArtistPlays { Name = name });
                Add(a, s);
            }
            Artists.Sort((x, y) => x.Seconds != y.Seconds ? y.Seconds.CompareTo(x.Seconds) : string.CompareOrdinal(x.Name, y.Name));
        }

        // Songs come most played first, so the first cover is the one of the most played song.
        private static void Add(ArtistPlays a, SongPlays s)
        {
            a.Plays += s.Plays;
            a.Seconds += s.Seconds;
            if (string.IsNullOrEmpty(a.ThumbUrl)) a.ThumbUrl = s.Track.ThumbUrl;
        }
    }
}
