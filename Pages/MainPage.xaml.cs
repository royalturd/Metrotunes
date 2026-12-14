using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using MetroTunes.Core;
using MetroTunes.Services;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace MetroTunes
{
    public sealed partial class MainPage : Page
    {
        private const int PlayIndex = 0, MixesIndex = 1, MyMusicIndex = 2, SearchIndex = 3;

        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private bool _active;

        private List<Shelf> _shelves;
        private bool _mixesLoading;

        private bool? _libraryFor;      // SignedIn value the library list was loaded for
        private bool _libraryLoading;

        private SearchFilter _filter = SearchFilter.All;
        private string _query;
        private int _suggestVersion;
        private int _searchVersion;

        private string _shownId;
        private bool _playMeBusy;

        public MainPage()
        {
            InitializeComponent();
            _timer.Tick += (s, e) => UpdateTime();
            BuildFilterBar();
            Window.Current.VisibilityChanged += OnWindowVisibilityChanged;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _active = true;
            Player.Instance.Changed += OnPlayerChanged;
            _shownId = null;
            UpdatePlayer();
            LoadRecentTiles();
            RecentSearches.ItemsSource = Recent.Searches();
            if (_shelves == null) StartMixes();
            if (Hub.SelectedIndex == MyMusicIndex || _libraryFor.HasValue) EnsureLibrary();
            UpdateTimer();
        }

        // Fire-and-forget wrapper; LoadMixesAsync handles its own errors.
        private void StartMixes() { var ignored = LoadMixesAsync(); }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _active = false;
            Player.Instance.Changed -= OnPlayerChanged;
            UpdateTimer();
        }

        private void OnWindowVisibilityChanged(object sender, VisibilityChangedEventArgs e) => UpdateTimer();

        private void UpdateTimer()
        {
            bool run = _active && Window.Current.Visible && Hub.SelectedIndex == PlayIndex && Player.Instance.Current != null;
            if (run && !_timer.IsEnabled) _timer.Start();
            else if (!run && _timer.IsEnabled) _timer.Stop();
        }

        private void Hub_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (MiniBar == null) return;   // can fire while the page is still being built
            UpdateMiniBarVisibility();
            UpdateTimer();
            if (Hub.SelectedIndex == MixesIndex && _shelves == null && !_mixesLoading) StartMixes();
            if (Hub.SelectedIndex == MyMusicIndex) EnsureLibrary();
        }

        // ---------------------------------------------------------------- player

        private void OnPlayerChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (_active) UpdatePlayer();
            });
        }

        private void UpdatePlayer()
        {
            var p = Player.Instance;
            var t = p.Current;
            bool has = t != null;

            if (has && t.VideoId != _shownId)
            {
                _shownId = t.VideoId;
                MiniArt.Source = Ui.Bitmap(t.ThumbUrl, 240);
                NowArt.Source = Ui.Bitmap(t.ThumbUrl, 480);
                BackArt.Source = Ui.Bitmap(t.ThumbUrl, 480);
                MiniTitle.Text = t.Title ?? "";
                MiniArtist.Text = t.Artist ?? "";
                NowName.Text = t.Title ?? "";
                NowName.Visibility = Ui.Show(Ui.Img(t.ThumbUrl) == null);
                LoadRecentTiles();
            }

            PlayMeBig.Visibility = Ui.Show(!has);
            NowShade.Visibility = Ui.Show(has);
            NowTime.Visibility = Ui.Show(has);
            if (!has) NowName.Visibility = Visibility.Collapsed;
            PlayMeSmall.Visibility = Ui.Show(has);
            SearchTile.Visibility = Ui.Show(!has);
            QueueLink.Visibility = Ui.Show(has);

            MiniPlay.Content = p.IsPlaying ? "" : "";
            UpdateMiniBarVisibility();
            UpdateTime();
            UpdateTimer();
        }

        private void UpdateMiniBarVisibility()
        {
            MiniBar.Visibility = Ui.Show(Player.Instance.Current != null && Hub.SelectedIndex != PlayIndex);
        }

        private void UpdateTime()
        {
            if (Player.Instance.Current == null) return;
            NowTime.Text = Ui.Time(Player.Instance.Position);
        }

        private void NowTile_Click(object sender, RoutedEventArgs e)
        {
            if (Player.Instance.Current != null) Frame.Navigate(typeof(NowPlayingPage));
            else PlayMe_Click(sender, e);
        }

        private void MiniBar_Tapped(object sender, TappedRoutedEventArgs e) => Frame.Navigate(typeof(NowPlayingPage));
        private void QueueLink_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(NowPlayingPage), "queue");
        private void MiniPlay_Click(object sender, RoutedEventArgs e) => Player.Instance.Toggle();
        private void MiniNext_Click(object sender, RoutedEventArgs e) => Player.Instance.Next();

        /// <summary>"play me": a radio from a liked song, else a recent track, else the first home song.</summary>
        private async void PlayMe_Click(object sender, RoutedEventArgs e)
        {
            if (_playMeBusy) return;
            _playMeBusy = true;
            try
            {
                Track seed = null;
                bool signedIn = false;
                try { signedIn = Google.SignedIn; } catch (Exception ex) { Debug.WriteLine(ex.Message); }
                if (signedIn)
                {
                    try
                    {
                        var liked = await Google.LikedSongsAsync(50);
                        if (liked != null && liked.Count > 0) seed = liked[new Random().Next(liked.Count)];
                    }
                    catch (Exception ex) { Debug.WriteLine("play me (liked): " + ex.Message); }
                }
                if (seed == null)
                {
                    var recent = Recent.Tracks();
                    if (recent.Count > 0) seed = recent[0];
                }
                if (seed == null)
                {
                    if (_shelves == null) await LoadMixesAsync();
                    seed = FirstHomeSong();
                }
                if (seed != null) Player.Instance.PlayRadio(seed);
                else Hub.SelectedIndex = MixesIndex;
            }
            finally { _playMeBusy = false; }
        }

        private Track FirstHomeSong()
        {
            if (_shelves == null) return null;
            foreach (var s in _shelves)
                foreach (var it in s.Items)
                    if (it.Kind == ItemKind.Song) return Ui.ToTrack(it);
            return null;
        }

        private void LoadRecentTiles()
        {
            var r = Recent.Tracks();
            SetRecent(Recent0, Recent0Art, r.Count > 0 ? r[0] : null);
            SetRecent(Recent1, Recent1Art, r.Count > 1 ? r[1] : null);
            SetRecent(Recent2, Recent2Art, r.Count > 2 ? r[2] : null);
        }

        private static void SetRecent(Button b, Image art, Track t)
        {
            var old = b.Tag as Track;
            if (old != null && t != null && old.VideoId == t.VideoId) return;
            b.Tag = t;
            art.Source = t == null ? null : Ui.Bitmap(t.ThumbUrl, 150);
        }

        private void Recent_Click(object sender, RoutedEventArgs e)
        {
            var t = ((FrameworkElement)sender).Tag as Track;
            if (t != null) Player.Instance.PlayRadio(t);
        }

        private void SearchTile_Click(object sender, RoutedEventArgs e) => Hub.SelectedIndex = SearchIndex;
        private void MixesTile_Click(object sender, RoutedEventArgs e) => Hub.SelectedIndex = MixesIndex;
        private void MyMusicTile_Click(object sender, RoutedEventArgs e) => Hub.SelectedIndex = MyMusicIndex;

        // ---------------------------------------------------------------- mixes

        private async Task LoadMixesAsync()
        {
            if (_mixesLoading) return;
            _mixesLoading = true;
            MixesError.Visibility = Visibility.Collapsed;
            MixesProgress.Visibility = Visibility.Visible;
            try
            {
                var shelves = new List<Shelf>();
                var home = await Music.HomeAsync();
                if (home != null) shelves.AddRange(home);
                try
                {
                    var charts = await Music.ChartsAsync();
                    if (charts != null) shelves.AddRange(charts);
                }
                catch (Exception ex) { Debug.WriteLine("charts: " + ex.Message); }
                shelves.RemoveAll(s => s == null || s.Items == null || s.Items.Count == 0);

                _shelves = shelves;
                var cvs = new CollectionViewSource
                {
                    IsSourceGrouped = true,
                    ItemsPath = new PropertyPath("Items"),
                    Source = shelves,
                };
                MixesGrid.ItemsSource = cvs.View;
                if (shelves.Count == 0) ShowError(MixesError, MixesErrorText, "no mixes right now.");
            }
            catch (Exception ex)
            {
                Debug.WriteLine("home: " + ex);
                ShowError(MixesError, MixesErrorText, Ui.Message(ex));
            }
            finally
            {
                MixesProgress.Visibility = Visibility.Collapsed;
                _mixesLoading = false;
            }
        }

        private void MixesRetry_Click(object sender, RoutedEventArgs e) => StartMixes();

        private void Item_Click(object sender, ItemClickEventArgs e) => Ui.Open(Frame, e.ClickedItem as Item);

        // ---------------------------------------------------------------- my music

        private void EnsureLibrary()
        {
            bool signedIn = false;
            try { signedIn = Google.SignedIn; } catch (Exception ex) { Debug.WriteLine(ex.Message); }
            if (_libraryFor == signedIn || _libraryLoading) return;
            if (!signedIn)
            {
                _libraryFor = false;
                SignedOutPanel.Visibility = Visibility.Visible;
                LibraryList.Visibility = Visibility.Collapsed;
                LibraryList.ItemsSource = null;
                LibraryError.Visibility = Visibility.Collapsed;
                return;
            }
            var ignored = LoadLibraryAsync();
        }

        private async Task LoadLibraryAsync()
        {
            _libraryLoading = true;
            SignedOutPanel.Visibility = Visibility.Collapsed;
            LibraryError.Visibility = Visibility.Collapsed;
            LibraryList.Visibility = Visibility.Visible;
            LibraryProgress.Visibility = Visibility.Visible;
            try
            {
                LibraryList.ItemsSource = await Google.MyPlaylistsAsync();
                _libraryFor = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("library: " + ex);
                _libraryFor = null;
                ShowError(LibraryError, LibraryErrorText, Ui.Message(ex));
                LibraryList.Visibility = Visibility.Collapsed;
            }
            finally
            {
                LibraryProgress.Visibility = Visibility.Collapsed;
                _libraryLoading = false;
            }
        }

        private void LibraryRetry_Click(object sender, RoutedEventArgs e)
        {
            _libraryFor = null;
            EnsureLibrary();
        }

        private void SignIn_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(SignInPage));

        private void Liked_Click(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(CollectionPage), new CollectionArgs
            {
                Item = new Item { Kind = ItemKind.Playlist, Id = CollectionPage.LikedId, Title = "liked songs" },
                FromLibrary = true,
            });
        }

        private void Library_ItemClick(object sender, ItemClickEventArgs e)
        {
            var it = e.ClickedItem as Item;
            if (it == null) return;
            Frame.Navigate(typeof(CollectionPage), new CollectionArgs { Item = it, FromLibrary = true });
        }

        // ---------------------------------------------------------------- search

        private static readonly string[] FilterNames = { "all", "songs", "albums", "artists", "playlists" };
        private static readonly SearchFilter[] Filters =
            { SearchFilter.All, SearchFilter.Songs, SearchFilter.Albums, SearchFilter.Artists, SearchFilter.Playlists };

        private void BuildFilterBar()
        {
            for (int i = 0; i < FilterNames.Length; i++)
            {
                var b = new Button
                {
                    Style = (Style)Application.Current.Resources["LinkButton"],
                    Content = new TextBlock { Text = FilterNames[i], FontSize = 17 },
                    Margin = new Thickness(0, 0, 14, 0),
                    Tag = Filters[i],
                };
                b.Click += Filter_Click;
                FilterBar.Children.Add(b);
            }
            PaintFilterBar();
        }

        private void PaintFilterBar()
        {
            var white = (Brush)Application.Current.Resources["WhiteBrush"];
            var subtle = (Brush)Application.Current.Resources["SubtleBrush"];
            foreach (var c in FilterBar.Children)
            {
                var b = c as Button;
                var tb = b == null ? null : b.Content as TextBlock;
                if (tb != null) tb.Foreground = (SearchFilter)b.Tag == _filter ? white : subtle;
            }
        }

        private void Filter_Click(object sender, RoutedEventArgs e)
        {
            _filter = (SearchFilter)((FrameworkElement)sender).Tag;
            PaintFilterBar();
            if (!string.IsNullOrWhiteSpace(_query)) RunSearch(_query);
        }

        private async void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            var text = sender.Text ?? "";
            int v = ++_suggestVersion;
            if (text.Trim().Length == 0)
            {
                sender.ItemsSource = null;
                _query = null;
                ResultsList.Visibility = Visibility.Collapsed;
                SearchError.Visibility = Visibility.Collapsed;
                RecentSearches.ItemsSource = Recent.Searches();
                RecentSearches.Visibility = Visibility.Visible;
                return;
            }
            if (text.Trim().Length < 2) return;
            try
            {
                var list = await Music.SuggestAsync(text);
                if (v == _suggestVersion) sender.ItemsSource = list;
            }
            catch (Exception ex) { Debug.WriteLine("suggest: " + ex.Message); }
        }

        private void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        {
            var q = args.ChosenSuggestion as string ?? args.QueryText;
            RunSearch(q);
        }

        private void RecentSearches_Tapped(object sender, TappedRoutedEventArgs e)
        {
            var fe = e.OriginalSource as FrameworkElement;
            var q = fe == null ? null : fe.DataContext as string;
            if (string.IsNullOrEmpty(q)) return;
            SearchBox.Text = q;
            RunSearch(q);
        }

        private void SearchRetry_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_query)) RunSearch(_query);
        }

        private async void RunSearch(string q)
        {
            if (string.IsNullOrWhiteSpace(q)) return;
            q = q.Trim();
            _query = q;
            int v = ++_searchVersion;
            Recent.AddSearch(q);
            RecentSearches.Visibility = Visibility.Collapsed;
            SearchError.Visibility = Visibility.Collapsed;
            ResultsList.Visibility = Visibility.Collapsed;
            SearchProgress.Visibility = Visibility.Visible;
            Hub.Focus(FocusState.Programmatic);   // drops the keyboard
            try
            {
                var results = await Music.SearchAsync(q, _filter);
                if (v != _searchVersion) return;
                ResultsList.ItemsSource = results;
                if (results == null || results.Count == 0)
                    ShowError(SearchError, SearchErrorText, "nothing found for \"" + q + "\".");
                else
                    ResultsList.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                if (v != _searchVersion) return;
                Debug.WriteLine("search: " + ex);
                ShowError(SearchError, SearchErrorText, Ui.Message(ex));
            }
            finally
            {
                if (v == _searchVersion) SearchProgress.Visibility = Visibility.Collapsed;
            }
        }

        private static void ShowError(FrameworkElement panel, TextBlock text, string message)
        {
            text.Text = message;
            panel.Visibility = Visibility.Visible;
        }
    }
}
