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

        public void Play(IList<Track> tracks, int start, bool shuffle)
        {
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
            int gen = StartList(new List<Track> { seed }, 0);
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
            if (_mp.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) _mp.Pause();
            else _mp.Play();
        }

        public void Next()
        {
            var l = _list;
            if (l == null || !(_index + 1 < _snapshot.Count || _repeat)) return;
            try { l.MoveNext(); }
            catch (Exception ex) { MetroTunes.ErrorLog.Note("playback: next failed: " + ex.Message + " (0x" + ex.HResult.ToString("X8") + ")"); }
        }

        public void Previous()
        {
            var l = _list;
            if (l == null) return;
            if (_mp.PlaybackSession.Position > TimeSpan.FromSeconds(3) || _index <= 0) Seek(TimeSpan.Zero);
            else
            {
                try { l.MovePrevious(); }
                catch (Exception ex) { MetroTunes.ErrorLog.Note("playback: previous failed: " + ex.Message + " (0x" + ex.HResult.ToString("X8") + ")"); }
            }
        }

        /// <summary>Jumps to a position in Queue (play order).</summary>
        public void JumpTo(int index)
        {
            MediaPlaybackList l;
            int itemIndex;
            lock (_gate)
            {
                l = _list;
                if (l == null || index < 0 || index >= _order.Count) return;
                itemIndex = _order[index];
            }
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
            var ci = _list.CurrentItemIndex;
            if (ci == uint.MaxValue || ci >= (uint)_items.Count) return;
            int p = _order.IndexOf((int)ci);
            if (p >= 0) _index = p;
        }

        private void OnPlaybackStateChanged(MediaPlaybackSession sender, object args)
        {
            if (sender.PlaybackState == MediaPlaybackState.Playing)
            {
                _listEnded = false;
                _failStreak = 0;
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
                // Record only once the stream actually plays, once per item.
                if (now != null)
                {
                    Recent.AddTrack(now);
                    LiveTile.Show(now);
                }
            }
            Raise();
        }

        private int StartList(List<Track> q, int start)
        {
            int gen;
            var items = new List<MediaPlaybackItem>(q.Count);
            var list = new MediaPlaybackList { MaxPlayedItemsToKeepOpen = 2, AutoRepeatEnabled = _repeat };
            foreach (var t in q)
            {
                var item = CreateItem(t);
                items.Add(item);
                list.Items.Add(item);
            }
            list.CurrentItemChanged += OnCurrentItemChanged;
            list.ItemFailed += OnItemFailed;
            list.StartingItem = items[start];

            MediaPlaybackList old;
            lock (_gate)
            {
                gen = ++_generation;
                old = _list;
                _list = list;
                _queue = q;
                _items = items;
                RebuildOrder();
                _index = start;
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
            binder.Binding += OnBinding;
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

        private static async void OnBinding(MediaBinder sender, MediaBindingEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                if (sender.Token.StartsWith(LocalMusic.Prefix, StringComparison.Ordinal))
                {
                    // A song on the phone: hand the player the file itself.
                    var path = sender.Token.Substring(LocalMusic.Prefix.Length);
                    args.SetStream(await LocalMusic.OpenAsync(path), LocalMusic.MimeOf(path));
                    return;
                }
                var uri = await Streams.ResolveAsync(sender.Token);
                if (uri != null) args.SetUri(uri);
            }
            catch (Exception ex)
            {
                // Left unbound: the item fails and OnItemFailed skips ahead.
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
            Raise();
        }

        private void OnItemFailed(MediaPlaybackList sender, MediaPlaybackItemFailedEventArgs args)
        {
            Debug.WriteLine("Item failed: " + args.Error.ErrorCode + " " + args.Error.ExtendedError);
            string id = null;
            try { id = (args.Item.Source.CustomProperties["id"] as string); } catch (Exception) { }
            MetroTunes.ErrorLog.Note("playback: item failed: " + args.Error.ErrorCode + " 0x" + (args.Error.ExtendedError?.HResult ?? 0).ToString("X8")
                + " " + args.Error.ExtendedError?.Message + (id != null ? " (" + id + ")" : "") + ", device: " + (_mp.AudioDevice?.Name ?? "default"));
            if (sender != _list) return;
            int streak = ++_failStreak;
            if (streak >= sender.Items.Count)
            {
                // Everything failed in a row: stop instead of cycling through the queue.
                Debug.WriteLine("All queued items failed; stopping.");
                _mp.Pause();
                Raise();
                return;
            }
            // Skip only if the list has not already moved past the failed item by itself,
            // and only if there is something after it in play order.
            var cur = sender.CurrentItem;
            bool more;
            lock (_gate) { more = _index + 1 < _snapshot.Count || _repeat; }
            if (cur != null && ReferenceEquals(cur, args.Item) && more)
                sender.MoveNext();
            Raise();
        }

        private void Raise()
        {
            try { Changed?.Invoke(this, EventArgs.Empty); }
            catch (Exception ex) { Debug.WriteLine("Player.Changed handler threw: " + ex); }
        }
    }
}
