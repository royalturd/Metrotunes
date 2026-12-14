using System;
using System.Diagnostics;
using System.Threading.Tasks;
using MetroTunes.Core;
using MetroTunes.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace MetroTunes
{
    /// <summary>Artist drilldown. Parameter: Item (Kind = Artist, Id = browseId).</summary>
    public sealed partial class ArtistPage : Page
    {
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
            if (_item == null) return;
            TitleBar.Text = Ui.Upper(_item.Title);
            BackArt.Source = Ui.Bitmap(_item.ThumbUrl, 480);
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
                _info = info;

                if (!string.IsNullOrEmpty(info.Name)) TitleBar.Text = Ui.Upper(info.Name);
                if (!string.IsNullOrEmpty(info.ThumbUrl)) BackArt.Source = Ui.Bitmap(info.ThumbUrl, 720);

                bool hasSongs = info.TopSongs != null && info.TopSongs.Count > 0;
                TopSongs.ItemsSource = info.TopSongs;
                RadioButton.IsEnabled = hasSongs;
                ShuffleButton.IsEnabled = hasSongs;

                // Remove shelf pivot items from an earlier load (retry), keep "top songs".
                while (Hub.Items.Count > 1) Hub.Items.RemoveAt(Hub.Items.Count - 1);
                if (info.Shelves != null)
                    foreach (var shelf in info.Shelves)
                        if (shelf != null && shelf.Items != null && shelf.Items.Count > 0)
                            Hub.Items.Add(CreateShelfItem(shelf));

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

        private PivotItem CreateShelfItem(Shelf shelf)
        {
            int artists = 0;
            foreach (var it in shelf.Items) if (it.Kind == ItemKind.Artist) artists++;
            bool artistGrid = artists * 2 > shelf.Items.Count;

            ListViewBase list;
            if (artistGrid)
            {
                var grid = new GridView
                {
                    ItemTemplate = (DataTemplate)Resources["ArtistTile"],
                    ItemContainerStyle = (Style)Application.Current.Resources["PlainGridItem"],
                    ItemsPanel = (ItemsPanelTemplate)Resources["WrapPanel"],
                };
                list = grid;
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

            return new PivotItem { Header = Ui.Lower(shelf.Title), Content = list };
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

        /// <summary>"play artist mix": radio seeded from the artist's top song.</summary>
        private void Radio_Click(object sender, RoutedEventArgs e)
        {
            if (_info != null && _info.TopSongs.Count > 0) Player.Instance.PlayRadio(_info.TopSongs[0]);
        }

        private void Shuffle_Click(object sender, RoutedEventArgs e)
        {
            if (_info != null && _info.TopSongs.Count > 0) Player.Instance.Play(_info.TopSongs, 0, true);
        }
    }
}
