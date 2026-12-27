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
using Windows.UI.Xaml.Navigation;

namespace MetroTunes
{
    public sealed partial class MainPage : Page
    {
        private const int PlayIndex = 0, MixesIndex = 1, MyMusicIndex = 2, LocalIndex = 3, SearchIndex = 4;

        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly DispatcherTimer _flipTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        private int _flipNext;
        private bool _active;

        private List<Shelf> _home;
        private bool _mixesLoading;

        private bool? _libraryFor;      // SignedIn value the library was loaded for
        private bool _libraryMusicOnly; // Google.LikedMusicOnly value it was loaded with
        private bool _libraryLoading;
        private List<Track> _liked;

        private string _query;
        private int _suggestVersion;
        private int _searchVersion;

        private string _shownId;
        private bool _playMeBusy;
        private int _counterMode = -1;

        public MainPage()
        {
            InitializeComponent();
            _timer.Tick += (s, e) => UpdateTime();
            _flipTimer.Tick += (s, e) => FlipNextTile();
            // This page is kept alive (NavigationCacheMode), so it lets go of its art whenever the app
            // goes to the background, even from another page, and takes it back when shown again.
            Application.Current.EnteredBackground += (s, e) => { var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.High, ReleaseArt); };
            Application.Current.LeavingBackground += (s, e) => { var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.High, () => { if (_active) RestoreArt(); }); };
        }

        private readonly Dictionary<ItemsControl, object> _parked = new Dictionary<ItemsControl, object>();

        /// <summary>Drops every decoded picture on this page: tiles, backdrop and the lists of art.</summary>
        private void ReleaseArt()
        {
            NowArt.Source = null;
            BackArt.Source = null;
            BackArt.Tag = null;
            _shownId = null;
            foreach (var b in new[] { Recent0, Recent1, Recent2 }) b.Tag = null;
            Recent0Art.Source = Recent1Art.Source = Recent2Art.Source = null;
            foreach (var list in new ItemsControl[] { FeaturedGrid, ChartsGrid, LibAlbums, LibPlaylists, MusicResults, MixResults, RecentList })
            {
                if (list.ItemsSource == null || _parked.ContainsKey(list)) continue;
                _parked[list] = list.ItemsSource;
                list.ItemsSource = null;
            }
        }

        private void RestoreArt()
        {
            foreach (var p in _parked) p.Key.ItemsSource = p.Value;
            _parked.Clear();
            UpdatePlayer();          // _shownId was cleared: art and backdrop load again
            LoadRecentTiles();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _active = true;
            // NavigationCacheMode=Required keeps this instance alive, so every subscription made
            // here is undone in OnNavigatedFrom.
            Player.Instance.Changed += OnPlayerChanged;
            Window.Current.VisibilityChanged += OnWindowVisibilityChanged;
            _shownId = null; // also re-applies the backdrop if blur was toggled elsewhere
            if (_parked.Count > 0) { foreach (var p in _parked) p.Key.ItemsSource = p.Value; _parked.Clear(); }
            if (Welcome.Needed) ShowWelcome(true);
            UpdatePlayer();
            LoadRecentTiles();
            RecentSearches.ItemsSource = Recent.Searches();
            if (_home == null) StartMixes();
            if (Hub.SelectedIndex == MyMusicIndex || _libraryFor.HasValue) EnsureLibrary();
            UpdateTimer();
            ShowUpdateNote();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _active = false;
            Player.Instance.Changed -= OnPlayerChanged;
            Window.Current.VisibilityChanged -= OnWindowVisibilityChanged;
            UpdateTimer();
        }

        private void OnWindowVisibilityChanged(object sender, VisibilityChangedEventArgs e) => UpdateTimer();

        private void UpdateTimer()
        {
            bool run = _active && Window.Current.Visible && Hub.SelectedIndex == PlayIndex && Player.Instance.Current != null;
            if (run && !_timer.IsEnabled) _timer.Start();
            else if (!run && _timer.IsEnabled) _timer.Stop();

            bool flip = _active && Window.Current.Visible && Hub.SelectedIndex == PlayIndex;
            if (flip && !_flipTimer.IsEnabled) _flipTimer.Start();
            else if (!flip && _flipTimer.IsEnabled) { _flipTimer.Stop(); UnflipTiles(); }
        }

        private void Hub_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LibraryPivot == null) return;   // can fire while the page is still being built
            UpdateTimer();
            if (Hub.SelectedIndex == MixesIndex && _home == null && !_mixesLoading) StartMixes();
            if (Hub.SelectedIndex == MyMusicIndex) EnsureLibrary();
        }

        // ---------------------------------------------------------------- player / play hub

        private void OnPlayerChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (_active) UpdatePlayer();
            });
        }

        private DataTemplate _titleTemplate;

        private void UpdatePlayer()
        {
            var t = Player.Instance.Current;
            bool has = t != null;

            if (has && t.VideoId != _shownId)
            {
                _shownId = t.VideoId;
                NowArt.Source = Ui.Bitmap(t.ThumbUrl, 480);
                Backdrop.Apply(BackArt, t.ThumbUrl, 720);
                NowName.Text = t.Title ?? "";
                NowName.Visibility = Ui.Show(Ui.Img(t.ThumbUrl) == null);
                LoadRecentTiles();
            }

            // While a song plays the top bar shows (TopBar.IsHome) and the big title gives way to it.
            if (_titleTemplate == null) _titleTemplate = Hub.TitleTemplate;
            var title = has ? (DataTemplate)Resources["NoTitle"] : _titleTemplate;
            if (Hub.TitleTemplate != title) Hub.TitleTemplate = title;

            PlayMeBig.Visibility = Ui.Show(!has);
            NowShade.Visibility = Ui.Show(has);
            NowCounter.Visibility = Ui.Show(has);
            if (!has) NowName.Visibility = Visibility.Collapsed;
            PlayMeSmall.Visibility = Ui.Show(has);
            SearchTile.Visibility = Ui.Show(!has);
            if (_recentVersion != Recent.Version) LoadRecentTiles();   // recorded a moment after the song changed

            UpdateTime();
            UpdateTimer();
        }

        /// <summary>
        /// Tile counter: minutes (or h:mm) and seconds in two blocks, sized by length like the
        /// WP8 mini player (124 / 94 / 68 px, x0.75).
        /// </summary>
        private void UpdateTime()
        {
            if (Player.Instance.Current == null) return;
            var pos = Player.Instance.Position;
            if (pos < TimeSpan.Zero) pos = TimeSpan.Zero;
            int mode = pos.TotalHours >= 1 ? 2 : (pos.TotalMinutes >= 10 ? 1 : 0);
            NowMins.Text = pos.TotalHours >= 1
                ? (int)pos.TotalHours + ":" + pos.Minutes.ToString("00") + ":"
                : (int)pos.TotalMinutes + ":";
            NowSecs.Text = pos.Seconds.ToString("00");
            if (mode == _counterMode) return;
            _counterMode = mode;
            double size, secs, left, bottom;
            switch (mode)
            {
                case 0: size = 93; secs = 130.5; left = -75; bottom = -25.5; break;
                case 1: size = 70.5; secs = 99; left = -45; bottom = -19.5; break;
                default: size = 51; secs = 72; left = -15; bottom = -13.5; break;
            }
            NowMins.FontSize = size;
            NowSecs.FontSize = size;
            NowSecsColumn.Width = new GridLength(secs);
            NowCounter.Margin = new Thickness(left, 0, 0, bottom);
        }

        private void NowTile_Click(object sender, RoutedEventArgs e)
        {
            if (Player.Instance.Current != null) Nav.Go(typeof(NowPlayingPage), null, NowTile);
            else PlayMe_Click(sender, e);
        }


        /// <summary>"play me": a radio from a liked song, else a recent track, else the first home song.</summary>
        private async void PlayMe_Click(object sender, RoutedEventArgs e)
        {
            if (_playMeBusy) return;
            _playMeBusy = true;
            try
            {
                Track seed = null;
                if (SignedIn())
                {
                    try
                    {
                        var liked = _liked ?? await Google.LikedSongsAsync(50);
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
                    // Right after start-up the mixes may still be on their way: wait for them.
                    while (_home == null && _mixesLoading) await Task.Delay(100);
                    if (_home == null) await LoadMixesAsync();
                    seed = FirstHomeSong();
                }
                if (seed != null) Player.Instance.PlayRadio(seed);
                else Hub.SelectedIndex = MixesIndex;
            }
            finally { _playMeBusy = false; }
        }

        private Track FirstHomeSong()
        {
            if (_home == null) return null;
            foreach (var s in _home)
                foreach (var it in s.Items)
                    if (it.Kind == ItemKind.Song) return Ui.ToTrack(it);
            return null;
        }

        // ---------------------------------------------------------------- first run

        private void ShowWelcome(bool show)
        {
            WelcomePanel.Visibility = Ui.Show(show);
            BottomAppBar.Visibility = Ui.Show(!show);
            if (!show) Welcome.Done();
        }

        private void WelcomePlay_Click(object sender, RoutedEventArgs e)
        {
            ShowWelcome(false);
            PlayMe_Click(sender, e);
        }

        private void WelcomeYes_Click(object sender, RoutedEventArgs e)
        {
            ShowWelcome(false);
            LocalMusic.Allowed = true;
            Hub.SelectedIndex = LocalIndex;
        }

        private void WelcomeNo_Click(object sender, RoutedEventArgs e) => ShowWelcome(false);

        // ---------------------------------------------------------------- update note

        private Release _update;

        private async void ShowUpdateNote()
        {
            _update = await Updates.PendingAsync();
            if (_update != null) UpdateText.Text = "metrotunes " + _update.Name + " is out";
            UpdateNote.Visibility = Ui.Show(_update != null);
        }

        private void UpdateNote_Click(object sender, RoutedEventArgs e)
        {
            if (_update != null) Nav.Go(typeof(UpdatePage), _update);
        }

        private void UpdateHide_Click(object sender, RoutedEventArgs e)
        {
            Updates.Hide();
            UpdateNote.Visibility = Visibility.Collapsed;
        }

        // ---------------------------------------------------------------- live tiles

        /// <summary>
        /// Live tiles, as on the WP Start screen: every 4 s one tile with art flips over to show the
        /// song's name, and flips back to its art on its next turn. Only while the "play" hub item
        /// is on screen; leaving it flips every tile back to its art at once.
        /// </summary>
        private void FlipNextTile()
        {
            for (int tries = 0; tries < 4; tries++)
            {
                int i = _flipNext;
                _flipNext = (_flipNext + 1) % 4;
                if (TryFlip(i)) return;
            }
        }

        private bool TryFlip(int i)
        {
            if (i == 3)
            {
                var t = Player.Instance.Current;
                if (t == null || Ui.Img(t.ThumbUrl) == null) return false;
                Motion.Flip(NowTile, () => NowName.Visibility = Ui.Show(NowName.Visibility != Visibility.Visible));
                return true;
            }
            var b = i == 0 ? Recent0 : i == 1 ? Recent1 : Recent2;
            var band = i == 0 ? Recent0Band : i == 1 ? Recent1Band : Recent2Band;
            var track = b.Tag as Track;
            if (track == null || Ui.Img(track.ThumbUrl) == null) return false;
            Motion.Flip(b, () => band.Visibility = Ui.Show(band.Visibility != Visibility.Visible));
            return true;
        }

        private void UnflipTiles()
        {
            foreach (var b in new[] { Recent0, Recent1, Recent2 })
            {
                var track = b.Tag as Track;
                var band = b == Recent0 ? Recent0Band : b == Recent1 ? Recent1Band : Recent2Band;
                band.Visibility = Ui.Show(track != null && Ui.Img(track.ThumbUrl) == null);
            }
            var cur = Player.Instance.Current;
            NowName.Visibility = Ui.Show(cur != null && Ui.Img(cur.ThumbUrl) == null);
        }

        private int _recentVersion = -1;    // Recent.Version the list shows

        private void LoadRecentTiles()
        {
            int version = Recent.Version;
            var r = Recent.Tracks();
            if (version != _recentVersion && !_parked.ContainsKey(RecentList))
            {
                _recentVersion = version;
                RecentList.ItemsSource = r;
                RecentEmpty.Visibility = Ui.Show(r.Count == 0);
            }
            SetRecent(Recent0, Recent0Art, Recent0Band, Recent0Name, r.Count > 0 ? r[0] : null);
            SetRecent(Recent1, Recent1Art, Recent1Band, Recent1Name, r.Count > 1 ? r[1] : null);
            SetRecent(Recent2, Recent2Art, Recent2Band, Recent2Name, r.Count > 2 ? r[2] : null);
        }

        private static void SetRecent(Button b, Image art, FrameworkElement band, TextBlock name, Track t)
        {
            var old = b.Tag as Track;
            if (old != null && t != null && old.VideoId == t.VideoId) return;
            b.Tag = t;
            art.Source = t == null ? null : Ui.Bitmap(t.ThumbUrl, 150);
            name.Text = t == null ? "" : Ui.Lower(t.Title);
            // MixRadio's recent tile: art only; the name shows only when there is no art.
            band.Visibility = Ui.Show(t != null && Ui.Img(t.ThumbUrl) == null);
        }

        private void Recent_Click(object sender, RoutedEventArgs e)
        {
            var t = ((FrameworkElement)sender).Tag as Track;
            if (t != null) Player.Instance.PlayRadio(t);
        }

        private void RecentList_Click(object sender, ItemClickEventArgs e)
        {
            var t = e.ClickedItem as Track;
            if (t != null) Player.Instance.PlayRadio(t);
        }

        private void SearchTile_Click(object sender, RoutedEventArgs e) => Hub.SelectedIndex = SearchIndex;
        private void MixesTile_Click(object sender, RoutedEventArgs e) => Hub.SelectedIndex = MixesIndex;
        private void MyMusicTile_Click(object sender, RoutedEventArgs e) => Hub.SelectedIndex = MyMusicIndex;

        // ---------------------------------------------------------------- mixes

        private void StartMixes() { var ignored = LoadMixesAsync(); }

        private bool _fromCache;        // the mixes on screen are the saved ones, not yet refreshed

        /// <summary>
        /// Shows the mixes saved last time at once (first load only), then fetches fresh ones and
        /// swaps them in. If the refresh fails while saved mixes are up, they stay and a toast says so.
        /// </summary>
        private async Task LoadMixesAsync()
        {
            if (_mixesLoading) return;
            _mixesLoading = true;
            MixesError.Visibility = Visibility.Collapsed;
            MixesProgress.Visibility = Visibility.Visible;
            try
            {
                if (_home == null)
                {
                    var saved = await ShelfCache.LoadAsync();
                    if (saved != null && _home == null)
                    {
                        ShowShelves(saved.Home, saved.Charts);
                        _fromCache = true;
                    }
                }

                var home = await Music.HomeAsync() ?? new List<Shelf>();
                home.RemoveAll(s => s == null || s.Items == null || s.Items.Count == 0);

                List<Shelf> charts = null;
                try { charts = await Music.ChartsAsync(); }
                catch (Exception ex) { Debug.WriteLine("charts: " + ex.Message); }
                charts = charts ?? new List<Shelf>();
                charts.RemoveAll(s => s == null || s.Items == null || s.Items.Count == 0);

                if (home.Count == 0 && charts.Count == 0)
                {
                    if (!_fromCache) ShowError(MixesError, MixesErrorText, "no mixes right now. tap retry in a while.");
                    return;
                }
                ShowShelves(home, charts);
                _fromCache = false;
                var ignored = ShelfCache.SaveAsync(home, charts);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("home: " + ex);
                if (_fromCache) Ui.Toast("showing your saved mixes: " + Ui.Message(ex, false));
                else ShowError(MixesError, MixesErrorText, Ui.Message(ex));
            }
            finally
            {
                MixesProgress.Visibility = Visibility.Collapsed;
                _mixesLoading = false;
            }
        }

        private void ShowShelves(List<Shelf> home, List<Shelf> charts)
        {
            _home = home;
            FeaturedGrid.ItemsSource = Grouped(home);
            ChartsGrid.ItemsSource = Grouped(charts);
            ChartsEmpty.Visibility = Ui.Show(charts.Count == 0);
        }

        private static object Grouped(List<Shelf> shelves)
        {
            var cvs = new CollectionViewSource
            {
                IsSourceGrouped = true,
                ItemsPath = new PropertyPath("Items"),
                Source = shelves,
            };
            return cvs.View;
        }

        private void MixesRetry_Click(object sender, RoutedEventArgs e) => StartMixes();

        private void Item_Click(object sender, ItemClickEventArgs e) => Ui.Open(Frame, e.ClickedItem as Item);

        // ---------------------------------------------------------------- my music

        private static bool SignedIn()
        {
            try { return Google.SignedIn; }
            catch (Exception ex) { Debug.WriteLine(ex.Message); return false; }
        }

        private void EnsureLibrary()
        {
            bool signedIn = SignedIn();
            bool current = _libraryFor == signedIn && (!signedIn || _libraryMusicOnly == Google.LikedMusicOnly);
            if (current || _libraryLoading) return;
            if (!signedIn)
            {
                _libraryFor = false;
                _liked = null;
                SignedOutPanel.Visibility = Visibility.Visible;
                LibraryPivot.Visibility = Visibility.Collapsed;
                LibArtists.ItemsSource = LibAlbums.ItemsSource = LibSongs.ItemsSource = LibPlaylists.ItemsSource = null;
                LibraryError.Visibility = Visibility.Collapsed;
                return;
            }
            var ignored = LoadLibraryAsync();
        }

        private async Task LoadLibraryAsync()
        {
            _libraryLoading = true;
            _libraryMusicOnly = Google.LikedMusicOnly;
            SignedOutPanel.Visibility = Visibility.Collapsed;
            LibraryError.Visibility = Visibility.Collapsed;
            LibraryPivot.Visibility = Visibility.Visible;
            LibraryProgress.Visibility = Visibility.Visible;
            try
            {
                var likedTask = Google.LikedSongsAsync();
                var listsTask = Google.MyPlaylistsAsync();
                var liked = await likedTask ?? new List<Track>();
                var lists = await listsTask ?? new List<Item>();
                _liked = liked;

                // Distinct artists and albums derived from the liked songs.
                var artists = new List<Item>();
                var albums = new List<Item>();
                var seenArtists = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var seenAlbums = new HashSet<string>();
                foreach (var t in liked)
                {
                    if (!string.IsNullOrWhiteSpace(t.Artist) && seenArtists.Add(t.ArtistId ?? t.Artist))
                        artists.Add(new Item { Kind = ItemKind.Artist, Id = t.ArtistId, Title = t.Artist, Track = t });
                    if (!string.IsNullOrEmpty(t.AlbumId) && seenAlbums.Add(t.AlbumId))
                        albums.Add(new Item
                        {
                            Kind = ItemKind.Album, Id = t.AlbumId, Title = t.Album ?? "", Subtitle = t.Artist, ThumbUrl = t.ThumbUrl,
                        });
                }
                artists.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase));
                albums.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase));

                LibArtists.ItemsSource = artists;
                LibAlbums.ItemsSource = albums;
                LibSongs.ItemsSource = liked;
                LibPlaylists.ItemsSource = lists;
                _libraryFor = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("library: " + ex);
                _libraryFor = null;
                ShowError(LibraryError, LibraryErrorText, Ui.Message(ex));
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

        private void LibArtist_Click(object sender, ItemClickEventArgs e)
        {
            var it = e.ClickedItem as Item;
            if (it == null) return;
            if (!string.IsNullOrEmpty(it.Id)) Nav.Go(typeof(ArtistPage), it);
            else if (it.Track != null) Player.Instance.PlayRadio(it.Track);   // no artist id: play their song's radio
        }

        private void LibSong_Click(object sender, ItemClickEventArgs e)
        {
            if (_liked == null) return;
            int i = _liked.IndexOf(e.ClickedItem as Track);
            if (i >= 0) Player.Instance.Play(_liked, i);
        }

        private void LibPlaylist_Click(object sender, ItemClickEventArgs e)
        {
            var it = e.ClickedItem as Item;
            if (it != null) Nav.Go(typeof(CollectionPage), new CollectionArgs { Item = it, FromLibrary = true });
        }

        private void SignIn_Click(object sender, RoutedEventArgs e) => Nav.Go(typeof(SettingsPage), SettingsPage.SignIn);

        /// <summary>No help pages of our own: open the project page.</summary>
        private async void Help_Click(object sender, RoutedEventArgs e)
        {
            try { await Windows.System.Launcher.LaunchUriAsync(new Uri("https://github.com/royalturd/Metrotunes")); }
            catch (Exception ex) { Debug.WriteLine("help: " + ex.Message); }
        }

        private void Settings_Click(object sender, RoutedEventArgs e) => Nav.Go(typeof(SettingsPage));

        private void Year_Click(object sender, RoutedEventArgs e) => Nav.Go(typeof(YearPage));

        private void Liked_Click(object sender, RoutedEventArgs e)
        {
            Nav.Go(typeof(CollectionPage), new CollectionArgs
            {
                Item = new Item { Kind = ItemKind.Playlist, Id = CollectionPage.LikedId, Title = "liked songs" },
                FromLibrary = true,
            });
        }

        // ---------------------------------------------------------------- search

        private async void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            var text = sender.Text ?? "";
            int v = ++_suggestVersion;
            if (text.Trim().Length == 0)
            {
                sender.ItemsSource = null;
                _query = null;
                ++_searchVersion;
                ResultsPivot.Visibility = Visibility.Collapsed;
                SearchError.Visibility = Visibility.Collapsed;
                SearchProgress.Visibility = Visibility.Collapsed;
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
            RunSearch(args.ChosenSuggestion as string ?? args.QueryText);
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

        /// <summary>"music" = songs, albums and artists; "mixes" = playlists.</summary>
        private async void RunSearch(string q)
        {
            if (string.IsNullOrWhiteSpace(q)) return;
            q = q.Trim();
            _query = q;
            int v = ++_searchVersion;
            Recent.AddSearch(q);
            RecentSearches.Visibility = Visibility.Collapsed;
            SearchError.Visibility = Visibility.Collapsed;
            ResultsPivot.Visibility = Visibility.Collapsed;
            SearchProgress.Visibility = Visibility.Visible;
            Hub.Focus(FocusState.Programmatic);   // drops the keyboard
            try
            {
                var allTask = Music.SearchAsync(q, SearchFilter.All);
                var listsTask = Music.SearchAsync(q, SearchFilter.Playlists);
                var all = await allTask ?? new List<Item>();
                List<Item> lists;
                try { lists = await listsTask ?? new List<Item>(); }
                catch (Exception ex) { Debug.WriteLine("search playlists: " + ex.Message); lists = new List<Item>(); }
                if (v != _searchVersion) return;

                var music = all.FindAll(i => i.Kind != ItemKind.Playlist);
                if (lists.Count == 0) lists = all.FindAll(i => i.Kind == ItemKind.Playlist);

                MusicResults.ItemsSource = music;
                MixResults.ItemsSource = lists;
                MusicEmpty.Text = "nothing found for \"" + q + "\".";
                MixEmpty.Text = "no mixes found for \"" + q + "\".";
                MusicEmpty.Visibility = Ui.Show(music.Count == 0);
                MixEmpty.Visibility = Ui.Show(lists.Count == 0);
                ResultsPivot.SelectedIndex = 0;
                ResultsPivot.Visibility = Visibility.Visible;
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
