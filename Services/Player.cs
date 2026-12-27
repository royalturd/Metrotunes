using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using MetroTunes.Core;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace MetroTunes.Services
{
    /// <summary>
    /// Single app-wide player: MediaPlayer + MediaPlaybackList. Stream URLs are resolved lazily
    /// through MediaBinder when the list opens (or prefetches) an item. Changed is raised on a
    /// background thread; pages marshal to their Dispatcher.
    ///
    /// Queue and Index are always in play order: with Shuffle on they follow
    /// MediaPlaybackList.ShuffledItems, otherwise MediaPlaybackList.Items.
    /// </summary>
    /// <summary>Gapless playback and crossfade (audio settings).</summary>
    public static class PlaybackSettings
    {
        private const string GaplessKey = "gapless", CrossfadeKey = "crossfade";

        /// <summary>Open the next song early so there is no silence between songs. On by default.</summary>
        public static bool Gapless
        {
            get { return Windows.Storage.ApplicationData.Current.LocalSettings.Values[GaplessKey] as bool? ?? true; }
            set { Windows.Storage.ApplicationData.Current.LocalSettings.Values[GaplessKey] = value; }
        }

        /// <summary>Seconds one song blends into the next; 0 is off (the default), at most 12.</summary>
        public static int CrossfadeSeconds
        {
            get { var v = Windows.Storage.ApplicationData.Current.LocalSettings.Values[CrossfadeKey] as int? ?? 0; return Math.Max(0, Math.Min(12, v)); }
            set { Windows.Storage.ApplicationData.Current.LocalSettings.Values[CrossfadeKey] = Math.Max(0, Math.Min(12, value)); }
        }
    }

    public sealed class Player
    {
        public static Player Instance { get; } = new Player();

        private readonly MediaPlayer _mp;
        private readonly object _gate = new object();
        private MediaPlaybackList _list;

        // _queue[i] is the track of _items[i] (MediaPlaybackList.Items order).
        private List<Track> _queue = new List<Track>();
        private List<MediaPlaybackItem> _items = new List<MediaPlaybackItem>();
        // Play order: _order[p] = index into _items/_queue for queue position p.
        private List<int> _order = new List<int>();
        private IReadOnlyList<Track> _snapshot = new List<Track>().AsReadOnly();
        private int _index = -1;                   // position in play order

        private int _generation;
        private MediaPlaybackItem _recordedItem;   // last item written to Recent
        private int _failStreak;                   // consecutive failed items
        private bool _listEnded;                   // MediaEnded fired at the end of the list
        private bool _repeat;

        public event EventHandler Changed;

        private Player()
        {
            _mp = new MediaPlayer
            {
                AudioCategory = MediaPlayerAudioCategory.Media,
                AutoPlay = true,
            };
            _mp.CommandManager.IsEnabled = true;
            _mp.PlaybackSession.PlaybackStateChanged += OnPlaybackStateChanged;
            _mp.MediaEnded += (s, e) => { _listEnded = true; Raise(); };
            _mp.MediaFailed += (s, e) =>
            {
                Debug.WriteLine("MediaFailed: " + e.Error + " " + e.ErrorMessage);
                MetroTunes.ErrorLog.Note("playback: media failed: " + e.Error + " " + e.ErrorMessage + " (0x" + e.ExtendedErrorCode?.HResult.ToString("X8") + ")");
            };
            // Play from the lock screen or a headset after the connection dropped: open the song again.
            _mp.CommandManager.PlayReceived += (s, e) =>
            {
                if (_stalledAt < 0) return;
                e.Handled = true;
                Retry(_stalledAt);
            };
            ForgetSavedAudioDevice();
        }

        /// <summary>The playback session, for buffering and download progress (audio info page).</summary>
        public MediaPlaybackSession Session => _mp.PlaybackSession;

        /// <summary>
        /// The device the player is set to; null means it follows Windows (headset when connected,
        /// else the speaker), which is how it always runs now.
        ///
        /// 1.0.2 let the user pick a device. On Windows 10 Mobile that broke: with a device set,
        /// every song failed to open (SourceNotSupportedError 0xC00D2EE7), and setting
        /// MediaPlayer.AudioDevice back to null killed the app outright. So the player is never
        /// pointed at a device any more, and a device saved by 1.0.2 is forgotten at start-up.
        /// </summary>
        public Windows.Devices.Enumeration.DeviceInformation AudioDevice => _mp.AudioDevice;

        private static void ForgetSavedAudioDevice()
        {
            try { Windows.Storage.ApplicationData.Current.LocalSettings.Values.Remove("audio_device"); }
            catch (Exception) { }
        }

        public IReadOnlyList<Track> Queue => _snapshot;

        public int Index => _index;

        public Track Current
        {
            get
            {
                var q = _snapshot;
                var i = _index;
                return i >= 0 && i < q.Count ? q[i] : null;
            }
        }

        public bool IsPlaying
        {
            get
            {
                var st = _mp.PlaybackSession.PlaybackState;
                return st == MediaPlaybackState.Playing || st == MediaPlaybackState.Buffering
                    || (st == MediaPlaybackState.Opening && _list != null);
            }
        }

        public TimeSpan Position => _mp.PlaybackSession.Position;

        public TimeSpan Length
        {
            get
            {
                var d = _mp.PlaybackSession.NaturalDuration;
                if (d > TimeSpan.Zero) return d;
                var c = Current;
                return c != null && c.Duration > 0 ? TimeSpan.FromSeconds(c.Duration) : TimeSpan.Zero;
            }
        }

        /// <summary>Shuffles the rest of the current list (MediaPlaybackList.ShuffleEnabled). Reset by a new Play.</summary>
        public bool Shuffle
        {
            get { var l = _list; return l != null && l.ShuffleEnabled; }
            set
            {
                StopFade();   // before _gate: the tick takes _fxGate, then _gate
                lock (_gate)
                {
                    if (_list == null || _list.ShuffleEnabled == value) return;
                    _list.ShuffleEnabled = value;
                    RebuildOrder();
                }
                Raise();
            }
        }

        /// <summary>Repeats the whole list (MediaPlaybackList.AutoRepeatEnabled). Kept across lists.</summary>
        public bool Repeat
        {
            get { return _repeat; }
            set
            {
                lock (_gate)
                {
                    _repeat = value;
                    if (_list != null) _list.AutoRepeatEnabled = value;
                }
                Raise();
            }
        }

        public void Seek(TimeSpan t)
        {
            // CanSeek can still be true while the next item is opening; setting Position then
            // throws E_FAIL. A failed seek just leaves the song where it is.
            StopFade();
            try
            {
                if (_mp.PlaybackSession.CanSeek) _mp.PlaybackSession.Position = t;
            }
            catch (Exception ex)
            {
                MetroTunes.ErrorLog.Note("playback: seek failed: " + ex.Message + " (0x" + ex.HResult.ToString("X8") + ")");
            }
        }

        public void Play(IList<Track> tracks, int start) => Play(tracks, start, false);

        public void Play(IList<Track> tracks, int start, bool shuffle) => Play(tracks, start, shuffle, false);

        /// <summary>inOrder: an album or folder played in order, kept gapless (no crossfade).</summary>
        public void Play(IList<Track> tracks, int start, bool shuffle, bool inOrder)
        {
            _inOrder = inOrder && !shuffle;
            if (tracks == null || tracks.Count == 0) return;
            var startTrack = start >= 0 && start < tracks.Count ? tracks[start] : null;
            var q = new List<Track>(tracks.Count);
            foreach (var t in tracks)
                if (t != null && !string.IsNullOrEmpty(t.VideoId)) q.Add(t);
            if (q.Count == 0) return;
            // Remap start to the filtered list by reference; a dropped start track means "from the top".
            start = startTrack == null ? 0 : q.IndexOf(startTrack);
            if (shuffle)
            {
                var rnd = new Random();
                for (int i = q.Count - 1; i > 0; i--)
                {
                    int j = rnd.Next(i + 1);
                    var tmp = q[i]; q[i] = q[j]; q[j] = tmp;
                }
                start = 0;
            }
            if (start < 0 || start >= q.Count) start = 0;
            StartList(q, start);
        }

        /// <summary>Starts the seed at once, then appends its radio queue when it arrives.</summary>
        public void PlayRadio(Track seed)
        {
            if (seed == null || string.IsNullOrEmpty(seed.VideoId)) return;
            _inOrder = false;
            int gen = StartList(new List<Track> { seed }, 0);
            _radioSeed = seed;
            var ignored = AppendRadioAsync(seed, gen);
        }

        private async Task AppendRadioAsync(Track seed, int gen)
        {
            List<Track> radio;
            // Phone songs radio from the YouTube Music song they matched, when there is one.
            var radioId = LocalMusic.IsLocal(seed) ? seed.MatchId : seed.VideoId;
            if (string.IsNullOrEmpty(radioId)) { Raise(); return; }
            try { radio = await Music.RadioAsync(radioId); }
            catch (Exception ex)
            {
                Debug.WriteLine("RadioAsync failed: " + ex.Message);
                Raise();
                return;
            }
            if (radio == null) { Raise(); return; }

            MediaPlaybackList list = null;
            bool resume = false;
            lock (_gate)
            {
                if (gen != _generation || _list == null) return;
                int added = 0;
                foreach (var t in radio)
                {
                    if (t == null || string.IsNullOrEmpty(t.VideoId) || t.VideoId == seed.VideoId || t.VideoId == radioId) continue;
                    var item = CreateItem(t);
                    _queue.Add(t);
                    _items.Add(item);
                    _list.Items.Add(item);
                    added++;
                }
                RebuildOrder();
                list = _list;
                // The seed may already have finished (short track, slow radio reply): carry on.
                resume = added > 0 && _index + 1 < _snapshot.Count && PlaybackFinished();
            }
            if (resume)
            {
                _listEnded = false;
                list.MoveNext();
                _mp.Play();
            }
            Raise();
        }

        public void Toggle()
        {
            if (_list == null) return;
            if (_stalledAt >= 0) { Retry(_stalledAt); return; }
            if (_mp.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) { StopFade(); _mp.Pause(); }
            else _mp.Play();
        }

        public void Next()
        {
            var l = _list;
            if (l == null || !(_index + 1 < _snapshot.Count || _repeat)) return;
            if (_stalledAt >= 0) { Retry(_index + 1 < _snapshot.Count ? _index + 1 : 0); return; }
            SkipFaded(() =>
            {
                try { l.MoveNext(); }
                catch (Exception ex) { MetroTunes.ErrorLog.Note("playback: next failed: " + ex.Message + " (0x" + ex.HResult.ToString("X8") + ")"); }
            });
        }

        public void Previous()
        {
            var l = _list;
            if (l == null) return;
            if (_stalledAt >= 0) { Retry(Math.Max(0, _index - 1)); return; }
            if (_mp.PlaybackSession.Position > TimeSpan.FromSeconds(3) || _index <= 0) Seek(TimeSpan.Zero);
            else
            {
                SkipFaded(() =>
                {
                    try { l.MovePrevious(); }
                    catch (Exception ex) { MetroTunes.ErrorLog.Note("playback: previous failed: " + ex.Message + " (0x" + ex.HResult.ToString("X8") + ")"); }
                });
            }
        }

        /// <summary>Jumps to a position in Queue (play order).</summary>
        public void JumpTo(int index)
        {
            if (_stalledAt >= 0) { Retry(index); return; }
            MediaPlaybackList l;
            int itemIndex;
            lock (_gate)
            {
                l = _list;
                if (l == null || index < 0 || index >= _order.Count) return;
                itemIndex = _order[index];
            }
            StopFade();
            try { l.MoveTo((uint)itemIndex); }
            catch (Exception ex) { MetroTunes.ErrorLog.Note("playback: jump failed: " + ex.Message + " (0x" + ex.HResult.ToString("X8") + ")"); return; }
            _mp.Play();
        }

        /// <summary>True when the list ran out (MediaEnded) or the player sits idle at the end of the item.</summary>
        private bool PlaybackFinished()
        {
            var ses = _mp.PlaybackSession;
            var st = ses.PlaybackState;
            if (st != MediaPlaybackState.None && st != MediaPlaybackState.Paused) return false;
            if (_listEnded || st == MediaPlaybackState.None) return true;
            var d = ses.NaturalDuration;
            return d > TimeSpan.Zero && ses.Position >= d - TimeSpan.FromSeconds(1);
        }

        /// <summary>Recomputes play order, snapshot and index. Caller holds _gate.</summary>
        private void RebuildOrder()
        {
            var order = new List<int>(_items.Count);
            if (_list != null && _list.ShuffleEnabled)
            {
                foreach (var it in _list.ShuffledItems)
                {
                    int k = _items.IndexOf(it);
                    if (k >= 0) order.Add(k);
                }
                // Anything ShuffledItems has not picked up yet goes at the end.
                if (order.Count < _items.Count)
                    for (int k = 0; k < _items.Count; k++)
                        if (!order.Contains(k)) order.Add(k);
            }
            else
            {
                for (int k = 0; k < _items.Count; k++) order.Add(k);
            }
            _order = order;
            var snap = new List<Track>(order.Count);
            foreach (var k in order) snap.Add(_queue[k]);
            _snapshot = snap.AsReadOnly();
            UpdateIndex();
        }

        /// <summary>Maps the list's current item to a play-order position. Caller holds _gate.</summary>
        private void UpdateIndex()
        {
            if (_list == null) { _index = -1; return; }
            if (_stalledAt >= 0) { _index = _stalledAt; return; }   // waiting for the connection on this song
            var ci = _list.CurrentItemIndex;
            if (ci == uint.MaxValue || ci >= (uint)_items.Count) return;
            int p = _order.IndexOf((int)ci);
            if (p >= 0) _index = p;
        }

        private void OnPlaybackStateChanged(MediaPlaybackSession sender, object args)
        {
            if (sender.PlaybackState == MediaPlaybackState.Playing)
            {
                if (PlaybackSettings.CrossfadeSeconds > 0) EnsureTick();
                _listEnded = false;
                _failStreak = 0;
                RecordPlaying();
            }
            TrackHistory(sender.PlaybackState == MediaPlaybackState.Playing);
            Raise();
        }

        /// <summary>Adds the song to recently played, only once its stream actually plays, once per item.</summary>
        private void RecordPlaying()
        {
            Track now = null;
            lock (_gate)
            {
                var l = _list;
                var item = l == null ? null : l.CurrentItem;
                if (item != null && !ReferenceEquals(item, _recordedItem) && _index >= 0 && _index < _snapshot.Count)
                {
                    _recordedItem = item;
                    now = _snapshot[_index];
                }
            }
            if (now == null) return;
            Recent.AddTrack(now);
            LiveTile.Show(now);
        }

        /// <summary>
        /// Starts a new list at q[start]. shuffledOrder (indices into q) brings back a shuffled play
        /// order instead of making a new one.
        /// </summary>
        private int StartList(List<Track> q, int start, List<int> shuffledOrder = null)
        {
            _radioSeed = null;
            int gen;
            var items = new List<MediaPlaybackItem>(q.Count);
            StopFade();
            var list = new MediaPlaybackList { MaxPlayedItemsToKeepOpen = 2, AutoRepeatEnabled = _repeat };
            // Gapless: open (and for YouTube, resolve) the next song 30 seconds early.
            if (PlaybackSettings.Gapless || PlaybackSettings.CrossfadeSeconds > 0) list.MaxPrefetchTime = TimeSpan.FromSeconds(30);
            foreach (var t in q)
            {
                var item = CreateItem(t);
                items.Add(item);
                list.Items.Add(item);
            }
            list.CurrentItemChanged += OnCurrentItemChanged;
            list.ItemFailed += OnItemFailed;
            list.StartingItem = items[start];
            if (shuffledOrder != null)
            {
                list.ShuffleEnabled = true;
                var shuffled = new List<MediaPlaybackItem>(shuffledOrder.Count);
                foreach (var k in shuffledOrder) shuffled.Add(items[k]);
                list.SetShuffledItems(shuffled);
            }

            MediaPlaybackList old;
            lock (_gate)
            {
                gen = ++_generation;
                old = _list;
                _list = list;
                _queue = q;
                _items = items;
                _stalledAt = -1;
                _netFailed.Clear();
                RebuildOrder();
                _index = Math.Max(0, _order.IndexOf(start));
                _recordedItem = null;
                _failStreak = 0;
                _listEnded = false;
            }
            if (old != null)
            {
                old.CurrentItemChanged -= OnCurrentItemChanged;
                old.ItemFailed -= OnItemFailed;
            }
            _mp.Source = list;
            _mp.Play();
            Raise();
            return gen;
        }

        private static MediaPlaybackItem CreateItem(Track t)
        {
            var binder = new MediaBinder { Token = t.VideoId };
            binder.Binding += (sender, args) => OnBinding(sender, args, t);
            var source = MediaSource.CreateFromMediaBinder(binder);
            source.CustomProperties["id"] = t.VideoId;
            var item = new MediaPlaybackItem(source);

            var props = item.GetDisplayProperties();
            props.Type = MediaPlaybackType.Music;
            props.MusicProperties.Title = t.Title ?? "";
            props.MusicProperties.Artist = t.Artist ?? "";
            props.MusicProperties.AlbumTitle = t.Album ?? "";
            var thumb = Ui.Img(t.ThumbUrl);
            if (thumb != null) props.Thumbnail = RandomAccessStreamReference.CreateFromUri(thumb);
            else if (LocalMusic.IsLocal(t)) props.Thumbnail = RandomAccessStreamReference.CreateFromUri(new Uri("ms-appx:///Assets/mr/DefaultArtwork300.png"));
            item.ApplyDisplayProperties(props);
            return item;
        }

        private static async void OnBinding(MediaBinder sender, MediaBindingEventArgs args, Track t)
        {
            var deferral = args.GetDeferral();
            lock (NoNetwork) NoNetwork.Remove(sender.Token);
            try
            {
                if (sender.Token.StartsWith(LocalMusic.Prefix, StringComparison.Ordinal))
                {
                    // A song on the phone: hand the player the file itself.
                    var path = sender.Token.Substring(LocalMusic.Prefix.Length);
                    args.SetStream(await LocalMusic.OpenAsync(path), LocalMusic.MimeOf(path));
                    return;
                }
                if (Instance._stalledAt >= 0) return;   // the list runs on after a stop: don't look those up
                var uri = await Streams.ResolveAsync(t);
                if (uri == null) return;
                if (!_ownStreams) { args.SetUri(uri); return; }
                var id = sender.Token;
                args.SetStream(await HttpAudioStream.OpenAsync(uri, ex =>
                {
                    if (ex is HttpStatusException) Streams.Forget(id);   // the link was refused, the network is fine
                    else lock (NoNetwork) NoNetwork.Add(id);
                    MetroTunes.ErrorLog.Note("playback: stream broke off for " + id + ": " + ex.Message);
                }), "audio/mp4");
            }
            catch (Exception ex)
            {
                // Left unbound: the item fails and OnItemFailed skips ahead, or stops when it was the network.
                if (Ui.IsNetwork(ex) || ex is TaskCanceledException || ex is TimeoutException)
                    lock (NoNetwork) NoNetwork.Add(sender.Token);
                Debug.WriteLine("Stream resolve failed for " + sender.Token + ": " + ex.Message);
                MetroTunes.ErrorLog.Note("playback: no stream for " + sender.Token + ": " + ex.Message);
            }
            finally
            {
                deferral.Complete();
            }
        }

        private void OnCurrentItemChanged(MediaPlaybackList sender, CurrentMediaPlaybackItemChangedEventArgs args)
        {
            lock (_gate)
            {
                if (sender != _list) return;
                UpdateIndex();
            }
            // Gapless: the next song is open already and the player never leaves the playing state.
            if (args.NewItem != null && args.NewItem.Source.IsOpen
                && _mp.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) RecordPlaying();
            TrackHistory(_mp.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
            Raise();
        }

        /// <summary>Tells the play history which song plays, or that it stopped.</summary>
        private void TrackHistory(bool playing)
        {
            Track t = null;
            MediaPlaybackItem item;
            lock (_gate)
            {
                item = _list?.CurrentItem;
                int k = item == null ? -1 : _items.IndexOf(item);
                if (k >= 0 && k < _queue.Count) t = _queue[k];
            }
            PlayHistory.Update(t, t == null ? null : item, playing);
        }

        private void OnItemFailed(MediaPlaybackList sender, MediaPlaybackItemFailedEventArgs args)
        {
            Debug.WriteLine("Item failed: " + args.Error.ErrorCode + " " + args.Error.ExtendedError);
            string id = null;
            try { id = (args.Item.Source.CustomProperties["id"] as string); } catch (Exception) { }
            MetroTunes.ErrorLog.Note("playback: item failed: " + args.Error.ErrorCode + " 0x" + (args.Error.ExtendedError?.HResult ?? 0).ToString("X8")
                + " " + args.Error.ExtendedError?.Message + (id != null ? " (" + id + ")" : "") + ", device: " + (_mp.AudioDevice?.Name ?? "default"));
            if (sender != _list) return;
            if (_stalledAt >= 0) return;   // already waiting for the connection
            bool offline = !(id != null && id.StartsWith(LocalMusic.Prefix, StringComparison.Ordinal)) && LostNetwork(id, args.Error.ExtendedError);
            if (offline)
            {
                if (!_ownStreams && !Ui.Offline() && IsMediaNetwork(args.Error.ExtendedError))
                {
                    // Online, yet the media player can't reach the server: fetch the audio ourselves.
                    _ownStreams = true;
                    MetroTunes.ErrorLog.Note("playback: the media player has no network, streaming through the app");
                    if (Stall(sender, args.Item, true)) Retry(_stalledAt);
                    return;
                }
                Stall(sender, args.Item);
                return;
            }
            if (id != null) Streams.Forget(id);   // its link may be the trouble
            int streak = ++_failStreak;
            if (streak >= sender.Items.Count)
            {
                // Everything failed in a row: stop instead of cycling through the queue.
                Debug.WriteLine("All queued items failed; stopping.");
                _mp.Pause();
                Ui.Toast("couldn't play any of these songs. try another mix.");
                Raise();
                return;
            }
            // Skip only if the list has not already moved past the failed item by itself,
            // and only if there is something after it in play order.
            var cur = sender.CurrentItem;
            bool more;
            Track failed = null;
            lock (_gate)
            {
                more = _index + 1 < _snapshot.Count || _repeat;
                int k = _items.IndexOf(args.Item);
                if (k >= 0 && k < _queue.Count) failed = _queue[k];
            }
            const string why = "not available";
            string name = failed == null || string.IsNullOrEmpty(failed.Title) ? "" : Ui.Lower(failed.Title) + " · ";
            if (cur != null && ReferenceEquals(cur, args.Item) && more)
            {
                sender.MoveNext();
                Ui.Toast("skipped: " + name + why);
            }
            else if (ReferenceEquals(cur, args.Item)) Ui.Toast("couldn't play this song: " + why);
            Raise();
        }

        // ---------------------------------------------------------------- connection lost
        //
        // A song that can't open because the network is gone is not a bad song: skipping it would run
        // through the whole queue in seconds. The player stops on it instead, and play (or next,
        // previous, a tap in the queue) opens it again. A failed item can't be reopened, so that
        // builds the list afresh.

        private static readonly HashSet<string> NoNetwork = new HashSet<string>();   // ids whose stream lookup lost the network
        private readonly HashSet<MediaPlaybackItem> _netFailed = new HashSet<MediaPlaybackItem>();
        private volatile int _stalledAt = -1;       // play-order position waiting for the connection, or -1
        private Track _radioSeed;                   // PlayRadio's song, to fetch its queue again on retry

        private static bool LostNetwork(string id, Exception error)
        {
            if (Ui.Offline()) return true;
            if (IsMediaNetwork(error)) return true;
            lock (NoNetwork) return id != null && NoNetwork.Contains(id);
        }

        /// <summary>0xC00D2EE0-0xC00D2F8F: the media player's version of the WinINet errors (2EE7: name not resolved).</summary>
        private static bool IsMediaNetwork(Exception error)
        {
            uint h = (uint)(error?.HResult ?? 0);
            return h >= 0xC00D2EE0 && h <= 0xC00D2F8F;
        }

        // Set for the rest of the session once the media player failed to reach a server while the
        // phone was online: songs then go through HttpAudioStream.
        private static volatile bool _ownStreams;

        /// <summary>Stops on the item; false if it wasn't its turn yet. quiet: the caller retries at once.</summary>
        private bool Stall(MediaPlaybackList list, MediaPlaybackItem item, bool quiet = false)
        {
            lock (_gate)
            {
                if (list != _list || _stalledAt >= 0) return false;
                _netFailed.Add(item);
                int p = _order.IndexOf(_items.IndexOf(item));
                if (p < 0) return false;
                // The next song, opened early, while this one still plays: let this one finish.
                if (!ReferenceEquals(list.CurrentItem, item) && _mp.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) return false;
                // Songs just before it that failed the same way were passed over: go back to the first.
                while (p > 0 && _netFailed.Contains(_items[_order[p - 1]])) p--;
                _stalledAt = p;
                _index = p;
            }
            StopFade();
            if (quiet) return true;
            _mp.Pause();
            MetroTunes.ErrorLog.Note("playback: connection lost, stopped at song " + (_stalledAt + 1));
            Ui.Toast("no connection, so the music stopped. press play to try again.");
            Raise();
            return true;
        }

        /// <summary>Opens the queue again at a play-order position after the connection was lost.</summary>
        private void Retry(int position)
        {
            List<Track> q;
            List<int> shuffled = null;
            int start;
            Track seed;
            lock (_gate)
            {
                if (position < 0 || position >= _order.Count) return;
                q = new List<Track>(_queue);
                start = _order[position];
                if (_list != null && _list.ShuffleEnabled) shuffled = new List<int>(_order);
                seed = _radioSeed;
            }
            // Only the song itself is there: its radio never arrived either.
            if (seed != null && q.Count == 1) PlayRadio(seed);
            else StartList(q, start, shuffled);
        }

        // ---------------------------------------------------------------- sleep timer, crossfade
        //
        // One 100 ms tick drives both. Volume is _sleepGain x the crossfade gain of each player.
        //
        // Crossfade: Windows plays one item at a time, so near the end of a song a second player
        // (_b, no media controls) opens the next song and fades in while this one fades out. When
        // the list itself reaches that song, it is moved to _b's position and _b is let go, so the
        // queue, media controls and everything else keep running on _mp alone.

        private readonly object _fxGate = new object();
        private Windows.System.Threading.ThreadPoolTimer _tick;
        private double _sleepGain = 1, _gainA = 1, _gainB;
        private enum Fx { None, Waiting, Fading, Handoff }
        private Fx _fx;
        private MediaPlayer _b;
        private bool _bReady;
        private MediaPlaybackItem _fadeFrom;
        private DateTime _fadeStart, _handoffAt;
        private double _fadeLen;
        private bool _inOrder;                      // album or folder played in order: stay gapless
        private MediaPlaybackItem _sleepItem;

        /// <summary>When the sleep timer stops the music (UTC), or null.</summary>
        public DateTime? SleepAt { get; private set; }
        /// <summary>The sleep timer stops the music at the end of the song playing now.</summary>
        public bool SleepEndOfSong { get; private set; }
        public bool SleepSet => SleepAt.HasValue || SleepEndOfSong;

        /// <summary>Time until the sleep timer stops the music, or null when it is off.</summary>
        public TimeSpan? SleepLeft
        {
            get
            {
                if (SleepAt.HasValue) { var l = SleepAt.Value - DateTime.UtcNow; return l < TimeSpan.Zero ? TimeSpan.Zero : l; }
                if (SleepEndOfSong) { var l = Length - Position; return l < TimeSpan.Zero ? TimeSpan.Zero : l; }
                return null;
            }
        }

        /// <summary>Stops the music after a time, at the end of the song (endOfSong), or never (both off).</summary>
        public void SetSleep(TimeSpan? after, bool endOfSong)
        {
            lock (_fxGate)
            {
                SleepAt = after.HasValue ? DateTime.UtcNow + after.Value : (DateTime?)null;
                SleepEndOfSong = endOfSong && !after.HasValue;
                _sleepItem = SleepEndOfSong ? _list?.CurrentItem : null;
                _sleepGain = 1;
                if (SleepEndOfSong) CancelFade();   // the song should end, not blend into the next
                ApplyVolume();
            }
            EnsureTick();
            Raise();
        }

        private void EnsureTick()
        {
            lock (_fxGate)
            {
                if (_tick != null) return;
                _tick = Windows.System.Threading.ThreadPoolTimer.CreatePeriodicTimer(t => Tick(), TimeSpan.FromMilliseconds(100));
            }
        }

        private void Tick()
        {
            bool raise = false;
            lock (_fxGate)
            {
                try
                {
                    raise = SleepTick();
                    FadeTick();
                }
                catch (Exception ex) { Debug.WriteLine("player tick: " + ex.Message); CancelFade(); }

                bool busy = SleepSet || _fx != Fx.None
                    || (PlaybackSettings.CrossfadeSeconds > 0 && _mp.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
                if (!busy && _tick != null) { _tick.Cancel(); _tick = null; }
            }
            if (raise) Raise();
        }

        /// <summary>Fades the last 10 seconds, then pauses. True when it stopped the music.</summary>
        private bool SleepTick()
        {
            if (!SleepSet) return false;
            bool ended = SleepEndOfSong && _list != null && _sleepItem != null && !ReferenceEquals(_list.CurrentItem, _sleepItem);
            var left = SleepLeft ?? TimeSpan.Zero;
            if (ended || left <= TimeSpan.FromMilliseconds(100))
            {
                SleepAt = null;
                SleepEndOfSong = false;
                _sleepItem = null;
                CancelFade();
                _mp.Pause();
                if (ended) { try { _mp.PlaybackSession.Position = TimeSpan.Zero; } catch (Exception) { } }
                _sleepGain = 1;
                ApplyVolume();
                return true;
            }
            var g = left.TotalSeconds < 10 ? left.TotalSeconds / 10 : 1;
            if (Math.Abs(g - _sleepGain) > 0.005) { _sleepGain = g; ApplyVolume(); }
            return false;
        }

        private void FadeTick()
        {
            int cf = PlaybackSettings.CrossfadeSeconds;
            var l = _list;
            if (l == null) { CancelFade(); return; }
            var ses = _mp.PlaybackSession;
            var cur = l.CurrentItem;

            switch (_fx)
            {
                case Fx.None:
                {
                    if (cf <= 0 || SleepEndOfSong || (_inOrder && !l.ShuffleEnabled)) return;
                    if (ses.PlaybackState != MediaPlaybackState.Playing) return;
                    var len = ses.NaturalDuration;
                    if (len < TimeSpan.FromSeconds(cf * 3)) return;
                    var left = len - ses.Position;
                    if (left > TimeSpan.FromSeconds(cf + 4) || left < TimeSpan.FromSeconds(1)) return;
                    var next = NextTrack();
                    if (next == null) return;
                    // open the next song in the second player, silent and paused, a few seconds early
                    _b = new MediaPlayer { AutoPlay = false, AudioCategory = MediaPlayerAudioCategory.Media, Volume = 0 };
                    _b.CommandManager.IsEnabled = false;
                    _bReady = false;
                    var b = _b;
                    b.MediaOpened += (s, e) => { _bReady = true; };
                    b.MediaFailed += (s, e) => { lock (_fxGate) { if (_b == b) CancelFade(); } };
                    b.Source = CreateItem(next);
                    _fadeFrom = cur;
                    _gainB = 0;
                    _fx = Fx.Waiting;
                    return;
                }
                case Fx.Waiting:
                {
                    if (!ReferenceEquals(cur, _fadeFrom)) { CancelFade(); return; }   // ended before the next one opened
                    var left = ses.NaturalDuration - ses.Position;
                    if (!_bReady || left > TimeSpan.FromSeconds(cf)) return;
                    _fadeStart = DateTime.UtcNow;
                    _fadeLen = Math.Max(1, left.TotalSeconds);
                    _b.Play();
                    _fx = Fx.Fading;
                    return;
                }
                case Fx.Fading:
                {
                    var f = Math.Min(1, (DateTime.UtcNow - _fadeStart).TotalSeconds / _fadeLen);
                    _gainA = 1 - f;
                    _gainB = f;
                    if (!ReferenceEquals(cur, _fadeFrom))
                    {
                        // the list moved on to the song _b is playing: line _mp up with _b, silently
                        _gainA = 0;
                        _gainB = 1;
                        _fx = Fx.Handoff;
                        _handoffAt = DateTime.MinValue;
                    }
                    ApplyVolume();
                    return;
                }
                case Fx.Handoff:
                {
                    if (ses.PlaybackState != MediaPlaybackState.Playing) return;
                    if (_handoffAt == DateTime.MinValue)
                    {
                        try { ses.Position = _b.PlaybackSession.Position + TimeSpan.FromMilliseconds(250); }
                        catch (Exception) { }
                        _handoffAt = DateTime.UtcNow;
                        return;
                    }
                    if (DateTime.UtcNow - _handoffAt < TimeSpan.FromMilliseconds(300)) return;
                    CancelFade();   // _mp back to full volume, _b let go
                    return;
                }
            }
        }

        /// <summary>The song after this one in play order (the first one again with repeat on).</summary>
        private Track NextTrack()
        {
            lock (_gate)
            {
                if (_index + 1 < _snapshot.Count) return _snapshot[_index + 1];
                return _repeat && _snapshot.Count > 1 ? _snapshot[0] : null;
            }
        }

        /// <summary>Stops a crossfade in progress: the second player goes, this one plays at full volume.</summary>
        private void CancelFade()
        {
            var b = _b;
            _b = null;
            _bReady = false;
            _fx = Fx.None;
            _fadeFrom = null;
            _gainA = 1;
            _gainB = 0;
            if (b != null)
            {
                try { b.Pause(); b.Source = null; b.Dispose(); } catch (Exception) { }
            }
            ApplyVolume();
        }

        private void StopFade() { lock (_fxGate) CancelFade(); }

        private void ApplyVolume()
        {
            try
            {
                _mp.Volume = Math.Max(0, Math.Min(1, _sleepGain * _gainA));
                var b = _b;
                if (b != null) b.Volume = Math.Max(0, Math.Min(1, _sleepGain * _gainB));
            }
            catch (Exception) { }
        }

        /// <summary>With crossfade on, next and previous fade out quickly and back in instead of cutting.</summary>
        private async void SkipFaded(Action move)
        {
            StopFade();
            if (PlaybackSettings.CrossfadeSeconds <= 0 || _mp.PlaybackSession.PlaybackState != MediaPlaybackState.Playing)
            {
                move();
                return;
            }
            for (int i = 5; i >= 0; i--) { lock (_fxGate) { _gainA = i / 6.0; ApplyVolume(); } await Task.Delay(50); }
            move();
            await Task.Delay(150);
            for (int i = 1; i <= 6; i++) { lock (_fxGate) { if (_fx == Fx.None) { _gainA = i / 6.0; ApplyVolume(); } } await Task.Delay(50); }
        }

        private void Raise()
        {
            try { Changed?.Invoke(this, EventArgs.Empty); }
            catch (Exception ex) { Debug.WriteLine("Player.Changed handler threw: " + ex); }
        }
    }
}
