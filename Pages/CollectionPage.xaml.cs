using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using MetroTunes.Core;
using MetroTunes.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace MetroTunes
{
    /// <summary>Navigation parameter for CollectionPage when the source is the signed-in library.</summary>
    public sealed class CollectionArgs
    {
        public Item Item;
        /// <summary>True: load through Google (Data API). False: anonymous YouTube Music.</summary>
        public bool FromLibrary;
    }

    /// <summary>Album or playlist. Parameter: Item, or CollectionArgs.</summary>
    public sealed partial class CollectionPage : Page
    {
        /// <summary>Item.Id for the signed-in user's liked songs (with FromLibrary = true).</summary>
        public const string LikedId = "LL";

        private CollectionArgs _args;
        private Collection _collection;

        public CollectionPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _args = e.Parameter as CollectionArgs;
            if (_args == null)
            {
                var it = e.Parameter as Item;
                _args = new CollectionArgs { Item = it, FromLibrary = false };
            }
            var item = _args.Item;
            if (item == null) return;

            TitleBar.Text = Ui.Upper(item.Title);
            NowPlayingBarButton.IsEnabled = Player.Instance.Current != null;
            TracksItem.Header = item.Kind == ItemKind.Album ? "album" : (item.Id == LikedId && _args.FromLibrary ? "liked" : "playlist");
            NameText.Text = item.Title ?? "";
            SubText.Text = item.Subtitle ?? "";
            Art.Source = Ui.Bitmap(item.ThumbUrl, 400);
            var ignored = LoadAsync();
        }

        private async Task LoadAsync()
        {
            var item = _args.Item;
            ErrorPanel.Visibility = Visibility.Collapsed;
            Progress.Visibility = Visibility.Visible;
            try
            {
                Collection c;
                if (_args.FromLibrary && item.Id == LikedId)
                {
                    var tracks = await Google.LikedSongsAsync();
                    c = new Collection { Id = LikedId, Title = "liked songs", Tracks = tracks ?? new List<Track>() };
                }
                else if (_args.FromLibrary)
                    c = await Google.PlaylistAsync(item.Id);
                else if (item.Kind == ItemKind.Album)
                    c = await Music.AlbumAsync(item.Id);
                else
                    c = await Music.PlaylistAsync(item.Id);

                _collection = c ?? new Collection();
                if (_collection.Tracks == null) _collection.Tracks = new List<Track>();
                if (!string.IsNullOrEmpty(_collection.Title))
                {
                    NameText.Text = _collection.Title;
                    TitleBar.Text = Ui.Upper(_collection.Title);
                }
                if (!string.IsNullOrEmpty(_collection.Subtitle)) SubText.Text = _collection.Subtitle;
                if (!string.IsNullOrEmpty(_collection.ThumbUrl)) Art.Source = Ui.Bitmap(_collection.ThumbUrl, 400);
                else if (_collection.Tracks.Count > 0 && Art.Source == null) Art.Source = Ui.Bitmap(_collection.Tracks[0].ThumbUrl, 400);

                // Album tracks often come without art; fall back to the album's so the player shows it.
                foreach (var t in _collection.Tracks)
                {
                    if (string.IsNullOrEmpty(t.ThumbUrl)) t.ThumbUrl = _collection.ThumbUrl ?? item.ThumbUrl;
                    if (item.Kind == ItemKind.Album && string.IsNullOrEmpty(t.Album)) t.Album = _collection.Title;
                }

                TrackList.ItemsSource = _collection.Tracks;

                // Contributing artists: distinct artists of the tracks that have an artist page.
                var artists = new List<Item>();
                var seen = new HashSet<string>();
                foreach (var t in _collection.Tracks)
                    if (!string.IsNullOrEmpty(t.ArtistId) && seen.Add(t.ArtistId))
                        artists.Add(new Item { Kind = ItemKind.Artist, Id = t.ArtistId, Title = t.Artist });
                ArtistGrid.ItemsSource = artists;
                ArtistsEmpty.Visibility = Ui.Show(artists.Count == 0);
                HeaderPanel.Visibility = Visibility.Visible;
                bool any = _collection.Tracks.Count > 0;
                PlayAllButton.IsEnabled = any;
                ShuffleButton.IsEnabled = any;
                if (!any)
                {
                    ErrorText.Text = "there are no songs here.";
                    ErrorPanel.Visibility = Visibility.Visible;
                    ErrorPanel.Margin = new Thickness(0, 170, 0, 0);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("collection: " + ex);
                ErrorText.Text = Ui.Message(ex);
                ErrorPanel.Margin = new Thickness(0);
                ErrorPanel.Visibility = Visibility.Visible;
            }
            finally
            {
                Progress.Visibility = Visibility.Collapsed;
            }
        }

        private void Artist_Click(object sender, ItemClickEventArgs e) => Ui.Open(Frame, e.ClickedItem as Item);

        private void NowPlayingBar_Click(object sender, RoutedEventArgs e)
        {
            if (Player.Instance.Current != null) Frame.Navigate(typeof(NowPlayingPage));
        }

        private void Retry_Click(object sender, RoutedEventArgs e)
        {
            var ignored = LoadAsync();
        }

        private void Track_Click(object sender, ItemClickEventArgs e)
        {
            if (_collection == null) return;
            var t = e.ClickedItem as Track;
            int i = _collection.Tracks.IndexOf(t);
            if (i >= 0) Player.Instance.Play(_collection.Tracks, i);
        }

        private void PlayAll_Click(object sender, RoutedEventArgs e)
        {
            if (_collection != null && _collection.Tracks.Count > 0) Player.Instance.Play(_collection.Tracks, 0);
        }

        private void Shuffle_Click(object sender, RoutedEventArgs e)
        {
            if (_collection != null && _collection.Tracks.Count > 0) Player.Instance.Play(_collection.Tracks, 0, true);
        }
    }
}
