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
    /// <summary>
    /// Artist drilldown. Parameter: Item (Kind = Artist, Id = browseId).
    /// Pivot: about, top songs, albums, singles, similar artists (+ any other shelf at the end).
    /// </summary>
    public sealed partial class ArtistPage : Page
    {
        private const int FixedItems = 2;   // about, top songs

        private Item _item;
        private ArtistInfo _info;

        public ArtistPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _item = e.Parameter as Item;
            NowPlayingBarButton.IsEnabled = Player.Instance.Current != null;
            if (_item == null) return;
            NameTitle.Text = Ui.Lower(_item.Title);
            BackArt.Source = Ui.Bitmap(_item.ThumbUrl, 480);
            ArtistArt.Source = Ui.Bitmap(_item.ThumbUrl, 320);
            var ignored = LoadAsync();
        }

        private async Task LoadAsync()
        {
            ErrorPanel.Visibility = Visibility.Collapsed;
            Progress.Visibility = Visibility.Visible;
            try
            {
                var info = await Music.ArtistAsync(_item.Id);
                if (info == null) throw new Exception("no artist data");
                if (info.TopSongs == null) info.TopSongs = new List<Track>();
                _info = info;

                if (!string.IsNullOrEmpty(info.Name)) NameTitle.Text = Ui.Lower(info.Name);
                if (!string.IsNullOrEmpty(info.ThumbUrl))
                {
                    BackArt.Source = Ui.Bitmap(info.ThumbUrl, 720);
                    ArtistArt.Source = Ui.Bitmap(info.ThumbUrl, 320);
                }

                bool hasSongs = info.TopSongs.Count > 0;
                TopSongs.ItemsSource = info.TopSongs;
                TopSongsEmpty.Visibility = Ui.Show(!hasSongs);
                RadioButton.IsEnabled = hasSongs;
                ShuffleButton.IsEnabled = hasSongs;

                // Shelves mapped by title into the fixed order; others follow.
                while (Hub.Items.Count > FixedItems) Hub.Items.RemoveAt(Hub.Items.Count - 1);
                Shelf albums = null, singles = null, similar = null;
                var others = new List<Shelf>();
                if (info.Shelves != null)
                    foreach (var shelf in info.Shelves)
                    {
                        if (shelf == null || shelf.Items == null || shelf.Items.Count == 0) continue;
                        var t = Ui.Lower(shelf.Title);
                        if (albums == null && t.Contains("album")) albums = shelf;
                        else if (singles == null && (t.Contains("single") || t.Contains("eps"))) singles = shelf;
                        else if (similar == null && (t.Contains("also like") || t.Contains("similar") || t.Contains("fans")))
                            similar = shelf;
                        else others.Add(shelf);
                    }
                if (albums != null) Hub.Items.Add(CreateShelfItem("albums", albums));
                if (singles != null) Hub.Items.Add(CreateShelfItem("singles", singles));
                if (similar != null) Hub.Items.Add(CreateShelfItem("similar artists", similar));
                foreach (var o in others) Hub.Items.Add(CreateShelfItem(Ui.Lower(o.Title), o));

                Hub.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("artist: " + ex);
                ErrorText.Text = Ui.Message(ex);
                ErrorPanel.Visibility = Visibility.Visible;
            }
            finally
            {
                Progress.Visibility = Visibility.Collapsed;
            }
        }

        private PivotItem CreateShelfItem(string header, Shelf shelf)
        {
            int artists = 0;
            foreach (var it in shelf.Items) if (it.Kind == ItemKind.Artist) artists++;
            bool artistGrid = artists * 2 > shelf.Items.Count;

            ListViewBase list;
            if (artistGrid)
            {
                list = new GridView
                {
                    ItemTemplate = (DataTemplate)Resources["ArtistTile"],
                    ItemContainerStyle = (Style)Application.Current.Resources["PlainGridItem"],
                    ItemsPanel = (ItemsPanelTemplate)Resources["WrapPanel"],
                };
            }
            else
            {
                list = new ListView
                {
                    ItemTemplate = (DataTemplate)Resources["ItemRow"],
                    ItemContainerStyle = (Style)Application.Current.Resources["PlainListItem"],
                };
            }
            list.SelectionMode = ListViewSelectionMode.None;
            list.IsItemClickEnabled = true;
            list.ItemClick += Item_Click;
            list.ItemsSource = shelf.Items;

            return new PivotItem { Header = header, Content = list };
        }

        private void Retry_Click(object sender, RoutedEventArgs e)
        {
            var ignored = LoadAsync();
        }

        private void Item_Click(object sender, ItemClickEventArgs e) => Ui.Open(Frame, e.ClickedItem as Item);

        private void TopSong_Click(object sender, ItemClickEventArgs e)
        {
            if (_info == null) return;
            int i = _info.TopSongs.IndexOf(e.ClickedItem as Track);
            if (i >= 0) Player.Instance.Play(_info.TopSongs, i);
        }

        /// <summary>"start radio": radio seeded from the artist's top song.</summary>
        private void Radio_Click(object sender, RoutedEventArgs e)
        {
            if (_info != null && _info.TopSongs.Count > 0) Player.Instance.PlayRadio(_info.TopSongs[0]);
        }

        private void Shuffle_Click(object sender, RoutedEventArgs e)
        {
            if (_info != null && _info.TopSongs.Count > 0) Player.Instance.Play(_info.TopSongs, 0, true);
        }

        private void NowPlayingBar_Click(object sender, RoutedEventArgs e)
        {
            if (Player.Instance.Current != null) Frame.Navigate(typeof(NowPlayingPage));
        }
    }
}
