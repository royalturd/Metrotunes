using System;
using System.Collections.Generic;
using MetroTunes.Core;
using MetroTunes.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace MetroTunes
{
    /// <summary>One line of the artists or songs list.</summary>
    public sealed class YearRow
    {
        public string Rank { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public string Count { get; set; }
        public string ThumbUrl { get; set; }
        public int Index { get; set; }
    }

    /// <summary>Your year in music. Parameter: the year (int), or nothing for this one.</summary>
    public sealed partial class YearPage : Page
    {
        private const int MaxRows = 100;

        private YearStats _stats;
        private bool _active, _findingArtist;

        public YearPage()
        {
            InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _active = true;
            int year = e.Parameter as int? ?? DateTime.Now.Year;
            YearTitle.Text = "your " + year;
            PlayHistory.Year data = null;
            var years = new List<int>();
            try
            {
                data = await PlayHistory.LoadAsync(year);
                years = await PlayHistory.YearsAsync();
            }
            catch (Exception ex) { ErrorLog.Append(ex); }
            if (_active) Fill(year, data, years);
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _active = false;
        }

        private void Fill(int year, PlayHistory.Year data, List<int> years)
        {
            _stats = new YearStats(data == null ? new List<SongPlays>() : new List<SongPlays>(data.Songs.Values));
            bool any = _stats.Songs.Count > 0;
            Numbers.Visibility = Visibility.Visible;
            Highlights.Visibility = PlayAllButton.Visibility = Ui.Show(any);
            EmptyText.Visibility = ArtistsEmpty.Visibility = SongsEmpty.Visibility = Ui.Show(!any);
            EmptyText.Text = PlayHistory.Enabled
                ? "play some music and it adds up here. a song counts after 30 seconds, and is saved when it stops or changes."
                : "saving what you play is turned off in settings.";

            var songs = new List<YearRow>();
            var artists = new List<YearRow>();
            for (int i = 0; i < _stats.Songs.Count && i < MaxRows; i++)
            {
                var s = _stats.Songs[i];
                songs.Add(new YearRow { Index = i, Rank = (i + 1).ToString(), Title = s.Track.Title, Subtitle = s.Track.Artist,
                                        Count = Count(s.Plays, "play"), ThumbUrl = s.Track.ThumbUrl });
            }
            for (int i = 0; i < _stats.Artists.Count && i < MaxRows; i++)
            {
                var a = _stats.Artists[i];
                artists.Add(new YearRow { Index = i, Rank = (i + 1).ToString(), Title = a.Name, Subtitle = Count(a.Plays, "play"),
                                          Count = Minutes(a.Seconds) + " min", ThumbUrl = a.ThumbUrl });
            }
            SongList.ItemsSource = songs;
            ArtistList.ItemsSource = artists;
            FillNumbers();
            if (any) FillHighlights(data);

            OtherYears.Children.Clear();
            foreach (var y in years)
            {
                if (y == year) continue;
                int other = y;
                var link = new Button
                {
                    Style = (Style)Application.Current.Resources["LinkButton"],
                    Margin = new Thickness(0, 0, 0, 12),
                    Content = new TextBlock { Text = "see your " + y, Style = (Style)Application.Current.Resources["LargeText"] },
                };
                link.Click += (s, a) => Nav.Go(typeof(YearPage), other);
                OtherYears.Children.Add(link);
            }
        }

        private void FillNumbers()
        {
            var minutes = Math.Floor(_stats.Seconds / 60);
            MinutesText.Text = minutes.ToString("N0");
            MinutesLabel.Text = minutes == 1 ? "minute of music" : "minutes of music";
            SongsText.Text = _stats.Songs.Count.ToString("N0");
            SongsLabel.Text = _stats.Songs.Count == 1 ? "song" : "songs";
            ArtistsText.Text = _stats.Artists.Count.ToString("N0");
            ArtistsLabel.Text = _stats.Artists.Count == 1 ? "artist" : "artists";
            PlaysText.Text = _stats.Plays.ToString("N0");
            PlaysLabel.Text = _stats.Plays == 1 ? "play" : "plays";

        }

        private void FillHighlights(PlayHistory.Year data)
        {
            TopArtist.Visibility = Ui.Show(_stats.Artists.Count > 0);
            if (_stats.Artists.Count > 0)
            {
                var a = _stats.Artists[0];
                ArtistName.Text = Ui.Lower(a.Name);
                ArtistInfo.Text = Count(Math.Floor(a.Seconds / 60), "minute");
                ArtistArt.Source = Ui.Bitmap(a.ThumbUrl, 144);
            }
            var s = _stats.Songs[0];
            SongName.Text = Ui.Lower(s.Track.Title);
            SongInfo.Text = (string.IsNullOrEmpty(s.Track.Artist) ? "" : Ui.Lower(s.Track.Artist) + " \u00B7 ") + Count(s.Plays, "play");
            SongArt.Source = Ui.Bitmap(s.Track.ThumbUrl, 144);

            string[] months = { "january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december" };
            SinceText.Text = "counting since " + data.Since.Day + " " + months[data.Since.Month - 1] + ". kept on this phone only.";
        }

        private static string Count(double n, string what) => n.ToString("N0") + " " + what + (n == 1 ? "" : "s");
        private static string Minutes(double seconds) => Math.Floor(seconds / 60).ToString("N0");

        // ---------------------------------------------------------------- taps

        private void PlayAll_Click(object sender, RoutedEventArgs e) => PlayFrom(0);

        private void Song_Click(object sender, ItemClickEventArgs e)
        {
            var row = e.ClickedItem as YearRow;
            if (row != null) PlayFrom(row.Index);
        }

        /// <summary>Plays the songs in the order of the list, starting at one of them.</summary>
        private void PlayFrom(int index)
        {
            if (_stats == null || index >= _stats.Songs.Count) return;
            var tracks = new List<Track>();
            for (int i = 0; i < _stats.Songs.Count && i < MaxRows; i++) tracks.Add(_stats.Songs[i].Track);
            Player.Instance.Play(tracks, index);
        }

        private void TopArtist_Click(object sender, RoutedEventArgs e) => OpenArtist(0);

        private void Artist_Click(object sender, ItemClickEventArgs e)
        {
            var row = e.ClickedItem as YearRow;
            if (row != null) OpenArtist(row.Index);
        }

        /// <summary>The artist's page; without an id, the first artist a search for the name finds.</summary>
        private async void OpenArtist(int index)
        {
            if (_stats == null || index >= _stats.Artists.Count || _findingArtist) return;
            var a = _stats.Artists[index];
            if (!string.IsNullOrEmpty(a.Id))
            {
                Nav.Go(typeof(ArtistPage), new Item { Kind = ItemKind.Artist, Id = a.Id, Title = a.Name });
                return;
            }
            _findingArtist = true;
            try
            {
                Item artist = null;
                foreach (var it in await Music.SearchAsync(a.Name, SearchFilter.Artists))
                    if (it.Kind == ItemKind.Artist && !string.IsNullOrEmpty(it.Id)) { artist = it; break; }
                if (!_active) return;
                if (artist != null) Nav.Go(typeof(ArtistPage), artist);
                else Ui.Toast("could not find " + Ui.Lower(a.Name) + ".");
            }
            catch (Exception ex)
            {
                if (_active) Ui.Toast(Ui.Message(ex, false));
            }
            finally { _findingArtist = false; }
        }
    }
}
