using System;
using System.Collections.Generic;

namespace MetroTunes.Core
{
    /// <summary>A song. VideoId is its YouTube id (11 characters).</summary>
    public sealed class Track
    {
        public string VideoId { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }      // text to show, "A, B" for several
        public string ArtistId { get; set; }    // page id of the first artist (UC...), may be null
        public string Album { get; set; }
        public string AlbumId { get; set; }     // page id (MPRE...), may be null
        public string ThumbUrl { get; set; }    // square art, ~226px or larger, may be null
        public int Duration { get; set; }       // seconds, 0 if unknown
        /// <summary>For songs on the phone: the YouTube Music song they match, for lyrics and radio.</summary>
        public string MatchId { get; set; }

        public string DurationText =>
            Duration <= 0 ? "" : (Duration / 60) + ":" + (Duration % 60).ToString("00");
    }

    public enum ItemKind { Song, Album, Artist, Playlist }

    /// <summary>A tile in a row or a search result.</summary>
    public sealed class Item
    {
        public ItemKind Kind { get; set; }
        /// <summary>Song: video id. Album or artist: page id. Playlist: its id without "VL".</summary>
        public string Id { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public string ThumbUrl { get; set; }
        /// <summary>Set for songs, so they can play without another request.</summary>
        public Track Track { get; set; }
    }

    /// <summary>A row of items with a title.</summary>
    public sealed class Shelf
    {
        public string Title { get; set; }
        public List<Item> Items { get; set; } = new List<Item>();
    }

    /// <summary>An album or playlist with its tracks.</summary>
    public sealed class Collection
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }    // "Album • Artist • 2013" or owner
        public string ThumbUrl { get; set; }
        public List<Track> Tracks { get; set; } = new List<Track>();
    }

    public sealed class ArtistInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string ThumbUrl { get; set; }
        public List<Track> TopSongs { get; set; } = new List<Track>();
        /// <summary>Albums, Singles, Fans might also like, etc.</summary>
        public List<Shelf> Shelves { get; set; } = new List<Shelf>();
    }

    public enum SearchFilter { All, Songs, Albums, Artists, Playlists }

    /// <summary>One line of timed lyrics.</summary>
    public sealed class LyricLine
    {
        public TimeSpan Start { get; set; }
        public string Text { get; set; }
    }

    /// <summary>Lyrics and their credit line, e.g. "Source: LyricFind".</summary>
    public sealed class Lyrics
    {
        public string Text { get; set; }
        /// <summary>The lyrics line by line with their times. Null when there are no times.</summary>
        public List<LyricLine> Lines { get; set; }

        /// <summary>The line being sung at pos, or -1 before the first.</summary>
        public static int LineAt(List<LyricLine> lines, TimeSpan pos)
        {
            pos += TimeSpan.FromMilliseconds(150);   // makes up for the timer and drawing delay
            int i = -1;
            while (i + 1 < lines.Count && lines[i + 1].Start <= pos) i++;
            return i;
        }
        public string Source { get; set; }
    }

    /// <summary>Google sign-in where the user types a code on another device.</summary>
    public sealed class DeviceCode
    {
        public string UserCode { get; set; }
        public string DeviceCodeValue { get; set; }
        public string VerificationUrl { get; set; }
        public int Interval { get; set; }
        public int ExpiresIn { get; set; }
    }
}
