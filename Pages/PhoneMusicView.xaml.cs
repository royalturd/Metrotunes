using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using MetroTunes.Core;
using MetroTunes.Services;
using Windows.Storage.Pickers;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace MetroTunes
{
    /// <summary>What a PhoneMusicView shows: everything (null), or one artist, album or folder.</summary>
    public sealed class PhoneArgs
    {
        public string Kind;    // "artist", "album", "folder"
        public string Key;     // artist or album name, folder path
        public string Title;
    }

    /// <summary>A row in PhoneMusicView: a song, an artist, an album or a folder.</summary>
    public sealed class PhoneRow
    {
        public string Title { get; set; }
        public string Sub { get; set; }
        public Uri Art { get; set; }
        public string Glyph { get; set; }
        public Visibility ArtVisible => Glyph == null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility GlyphVisible => Glyph != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility MatchVisible { get; set; } = Visibility.Collapsed;

        public LocalSong Song;           // songs
        public PhoneArgs Open;           // artists, albums, folders
    }

    /// <summary>
    /// Songs on the phone (LocalMusic): songs, artists, albums and a folder browser, with shuffle,
    /// "open file" and rescan. Home's "local music" section shows all of it; PhoneMusicPage shows one
    /// artist, album or folder. Lists rebuild when LocalMusic changes (new files, matches).
    /// </summary>
    public sealed partial class PhoneMusicView : UserControl
    {
        private const string PhoneRoot = @"C:\Data\Users\Public";
        private PhoneArgs _args;
        private bool _setUp, _queued, _listening;
        private List<LocalSong> _songs = new List<LocalSong>();      // songs tab, play order
        private List<LocalSong> _folderSongs = new List<LocalSong>(); // songs directly in this folder

        public PhoneMusicView()
        {
            InitializeComponent();
            Loaded += (s, e) =>
            {
                Setup();
                if (!_listening) { _listening = true; LocalMusic.Changed += OnMusicChanged; }
                LocalMusic.Start();
                Fill();
            };
            Unloaded += (s, e) =>
            {
                if (_listening) { _listening = false; LocalMusic.Changed -= OnMusicChanged; }
            };
        }

        /// <summary>Set before the view loads: one artist, album or folder instead of everything.</summary>
        public PhoneArgs Args { get { return _args; } set { _args = value; } }

        private void Setup()
        {
            if (_setUp) return;
            _setUp = true;
            if (_args == null) return;
            OpenButton.Visibility = RescanButton.Visibility = Visibility.Collapsed;
            ShuffleButton.Visibility = Visibility.Visible;
            Tabs.Items.Remove(ArtistsItem);
            Tabs.Items.Remove(AlbumsItem);
            if (_args.Kind == "folder")
            {
                Tabs.Items.Remove(SongsItem);
                FoldersItem.Header = "folder";
                PlayButton.Content = "play folder";
            }
            else
            {
                Tabs.Items.Remove(FoldersItem);
                PlayButton.Content = "play all";
            }
        }

        private void OnMusicChanged(object sender, EventArgs e)
        {
            if (_queued) return;
            _queued = true;
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => { _queued = false; Fill(); });
        }

        // ------------------------------------------------------------------ lists

        private void Fill()
        {
            var all = LocalMusic.Songs();
            bool folder = _args != null && _args.Kind == "folder";
            if (!folder)
            {
                _songs = _args == null ? all
                    : _args.Kind == "artist" ? all.Where(s => Same(s.Artist, _args.Key)).ToList()
                    : all.Where(s => Same(s.Album, _args.Key)).OrderBy(s => s.Path, StringComparer.OrdinalIgnoreCase).ToList();
                SongList.ItemsSource = _songs.Select(SongRow).ToList();
            }
            if (_args == null)
            {
                ArtistList.ItemsSource = Groups(all, s => s.Artist, "artist");
                AlbumList.ItemsSource = Groups(all.Where(s => !string.IsNullOrEmpty(s.Album)), s => s.Album, "album");
            }
            if (_args == null || folder) FillFolder(all, _args?.Key);

            int shown = folder ? Under(all, _args.Key).Count : _songs.Count;
            StatusText.Text = _args == null ? Status(all)
                : (folder ? _args.Key + " · " : "") + shown + (shown == 1 ? " song" : " songs");
            PlayButton.IsEnabled = ShuffleButton.IsEnabled = shown > 0;

            bool none = all.Count == 0;
            Tabs.Visibility = Ui.Show(!none);
            bool allowed = LocalMusic.Allowed;
            EmptyPanel.Visibility = Ui.Show(none);
            AllowButton.Visibility = Ui.Show(!allowed);
            RescanButton.Visibility = Ui.Show(allowed && _args == null);
            EmptyText.Text = !allowed ? "metrotunes can play the music saved on this phone and its sd card."
                : LocalMusic.Scanning ? "looking for music on your phone…"
                : "no music found. copy mp3 files to the phone or the sd card, or use open file.";
        }

        private static string Status(List<LocalSong> all)
        {
            if (LocalMusic.Scanning && all.Count == 0) return "looking for music…";
            int artists = all.Select(s => s.Artist).Distinct(StringComparer.CurrentCultureIgnoreCase).Count();
            int albums = all.Where(s => !string.IsNullOrEmpty(s.Album)).Select(s => s.Album).Distinct(StringComparer.CurrentCultureIgnoreCase).Count();
            var t = all.Count + (all.Count == 1 ? " song" : " songs") + " · " + artists + " artists · " + albums + " albums";
            if (LocalMusic.Scanning) t += " · scanning";
            if (LocalMusic.Matching > 0) t += " · matching " + LocalMusic.Matching;
            return t;
        }

        private static PhoneRow SongRow(LocalSong s) => new PhoneRow
        {
            Title = s.Title,
            Sub = s.Artist + (string.IsNullOrEmpty(s.Album) ? "" : " · " + s.Album),
            Art = s.Art == null ? null : new Uri("ms-appdata:///local/art/" + s.Art),
            MatchVisible = Ui.Show(s.MatchShown),
            Song = s,
        };

        private static List<PhoneRow> Groups(IEnumerable<LocalSong> songs, Func<LocalSong, string> key, string kind)
        {
            return songs.GroupBy(key, StringComparer.CurrentCultureIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
                .Select(g =>
                {
                    var art = g.FirstOrDefault(s => s.Art != null)?.Art;
                    int n = g.Count();
                    var sub = n + (n == 1 ? " song" : " songs");
                    if (kind == "album") sub = g.First().Artist + " · " + sub;
                    return new PhoneRow
                    {
                        Title = g.Key,
                        Sub = sub,
                        Art = art == null ? null : new Uri("ms-appdata:///local/art/" + art),
                        Open = new PhoneArgs { Kind = kind, Key = g.Key, Title = g.Key },
                    };
                }).ToList();
        }

        /// <summary>Folder browser: subfolders that hold music somewhere below, then the songs here.</summary>
        private void FillFolder(List<LocalSong> all, string folder)
        {
            var rows = new List<PhoneRow>();
            _folderSongs = new List<LocalSong>();
            if (folder == null)
            {
                // top level: phone storage, sd card, anything else (opened files)
                foreach (var g in all.GroupBy(s => RootOf(s.Path), StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key))
                    rows.Add(FolderRow(g.Key, RootName(g.Key), g.Count()));
            }
            else
            {
                var prefix = folder.TrimEnd('\\') + "\\";
                var subs = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var s in all)
                {
                    if (!s.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    var rest = s.Path.Substring(prefix.Length);
                    int slash = rest.IndexOf('\\');
                    if (slash < 0) { _folderSongs.Add(s); continue; }
                    var name = rest.Substring(0, slash);
                    int c; subs.TryGetValue(name, out c); subs[name] = c + 1;
                }
                foreach (var kv in subs.OrderBy(k => k.Key, StringComparer.CurrentCultureIgnoreCase))
                    rows.Add(FolderRow(prefix + kv.Key, kv.Key, kv.Value));
                _folderSongs = _folderSongs.OrderBy(s => s.Path, StringComparer.OrdinalIgnoreCase).ToList();
                rows.AddRange(_folderSongs.Select(SongRow));
            }
            FolderList.ItemsSource = rows;
        }

        private static List<LocalSong> Under(List<LocalSong> all, string folder)
        {
            var prefix = folder.TrimEnd('\\') + "\\";
            return all.Where(s => s.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                      .OrderBy(s => s.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static PhoneRow FolderRow(string path, string name, int count) => new PhoneRow
        {
            Title = Ui.Lower(name),
            Sub = count + (count == 1 ? " song" : " songs"),
            Glyph = path.Length <= 3 ? "\uE7F1" : "\uE8B7",   // sd card / folder
            Open = new PhoneArgs { Kind = "folder", Key = path, Title = name },
        };

        private static string RootOf(string path)
        {
            if (path.StartsWith(PhoneRoot + "\\", StringComparison.OrdinalIgnoreCase)) return PhoneRoot;
            var r = System.IO.Path.GetPathRoot(path);
            return string.IsNullOrEmpty(r) ? path : r.TrimEnd('\\');
        }

        private static string RootName(string root)
        {
            if (string.Equals(root, PhoneRoot, StringComparison.OrdinalIgnoreCase)) return "phone";
            if (string.Equals(root, "D:", StringComparison.OrdinalIgnoreCase)) return "sd card";
            return root;
        }

        private static bool Same(string a, string b) => string.Equals(a ?? "", b ?? "", StringComparison.CurrentCultureIgnoreCase);

        // ------------------------------------------------------------------ actions

        private void Play(List<LocalSong> songs, int start, bool shuffle = false)
        {
            if (songs.Count == 0) return;
            // an album or folder in order stays gapless (no crossfade)
            bool inOrder = _args != null && (_args.Kind == "album" || _args.Kind == "folder");
            Player.Instance.Play(songs.Select(s => s.ToTrack()).ToList(), start, shuffle, inOrder);
        }

        /// <summary>The songs the play and shuffle links act on.</summary>
        private List<LocalSong> Current() =>
            _args != null && _args.Kind == "folder" ? Under(LocalMusic.Songs(), _args.Key) : _songs;

        private void Play_Click(object sender, RoutedEventArgs e) => Play(Current(), 0, _args == null);
        private void Shuffle_Click(object sender, RoutedEventArgs e) => Play(Current(), 0, true);

        private void Song_Click(object sender, ItemClickEventArgs e)
        {
            var row = e.ClickedItem as PhoneRow;
            int i = row == null ? -1 : _songs.IndexOf(row.Song);
            if (i >= 0) Play(_songs, i);
        }

        private void Group_Click(object sender, ItemClickEventArgs e)
        {
            var row = e.ClickedItem as PhoneRow;
            if (row?.Open != null) Nav.Go(typeof(PhoneMusicPage), row.Open);
        }

        private void Folder_Click(object sender, ItemClickEventArgs e)
        {
            var row = e.ClickedItem as PhoneRow;
            if (row == null) return;
            if (row.Open != null) { Nav.Go(typeof(PhoneMusicPage), row.Open); return; }
            int i = _folderSongs.IndexOf(row.Song);
            if (i >= 0) Play(_folderSongs, i);
        }

        private void Allow_Click(object sender, RoutedEventArgs e) => LocalMusic.Allowed = true;

        private void Rescan_Click(object sender, RoutedEventArgs e)
        {
            LocalMusic.Rescan();
            StatusText.Text = Status(LocalMusic.Songs()) + " · scanning";
        }

        private async void OpenFile_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
                foreach (var x in new[] { ".mp3", ".m4a", ".aac", ".wma", ".wav", ".flac" }) picker.FileTypeFilter.Add(x);
                var file = await picker.PickSingleFileAsync();
                if (file == null) return;
                var t = await LocalMusic.AddOpenedAsync(file);
                if (t != null) Player.Instance.Play(new List<Track> { t }, 0);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("open file: " + ex);
                MetroTunes.ErrorLog.Note("phone music: open file failed: " + ex.Message);
            }
        }

        /// <summary>Press and hold a song: undo or redo its YouTube Music match.</summary>
        private void Row_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            var fe = e.OriginalSource as FrameworkElement;
            var row = fe?.DataContext as PhoneRow;
            if (row?.Song == null) return;
            var path = row.Song.Path;
            var menu = new MenuFlyout();
            if (row.Song.Matched)
            {
                var undo = new MenuFlyoutItem { Text = "undo match" };
                undo.Click += async (s, a) => await LocalMusic.UndoMatchAsync(path);
                menu.Items.Add(undo);
            }
            var again = new MenuFlyoutItem { Text = "match again" };
            again.Click += async (s, a) => await LocalMusic.MatchAgainAsync(path);
            menu.Items.Add(again);
            menu.ShowAt(fe);
            e.Handled = true;
        }
    }
}
