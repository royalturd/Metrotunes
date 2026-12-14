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
    /// </summary>
    public sealed class Player
    {
        public static Player Instance { get; } = new Player();

        private readonly MediaPlayer _mp;
        private readonly object _gate = new object();
        private MediaPlaybackList _list;
        private List<Track> _queue = new List<Track>();
        private IReadOnlyList<Track> _snapshot = new List<Track>().AsReadOnly();
        private int _index = -1;
        private int _generation;

        public event EventHandler Changed;

        private Player()
        {
            _mp = new MediaPlayer
            {
                AudioCategory = MediaPlayerAudioCategory.Media,
                AutoPlay = true,
            };
            _mp.CommandManager.IsEnabled = true;
            _mp.PlaybackSession.PlaybackStateChanged += (s, e) => Raise();
            _mp.MediaFailed += (s, e) => Debug.WriteLine("MediaFailed: " + e.Error + " " + e.ErrorMessage);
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

        public void Seek(TimeSpan t)
        {
            if (_mp.PlaybackSession.CanSeek) _mp.PlaybackSession.Position = t;
        }

        public void Play(IList<Track> tracks, int start) => Play(tracks, start, false);

        public void Play(IList<Track> tracks, int start, bool shuffle)
        {
            if (tracks == null || tracks.Count == 0) return;
            var q = new List<Track>(tracks);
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
            try { radio = await Music.RadioAsync(seed.VideoId); }
            catch (Exception ex)
            {
                Debug.WriteLine("RadioAsync failed: " + ex.Message);
                return;
            }
            if (radio == null) return;
            lock (_gate)
            {
                if (gen != _generation || _list == null) return;
                foreach (var t in radio)
                {
                    if (t == null || string.IsNullOrEmpty(t.VideoId) || t.VideoId == seed.VideoId) continue;
                    _queue.Add(t);
                    _list.Items.Add(CreateItem(t));
                }
                _snapshot = new List<Track>(_queue).AsReadOnly();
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
            if (l != null && _index + 1 < _snapshot.Count) l.MoveNext();
        }

        public void Previous()
        {
            var l = _list;
            if (l == null) return;
            if (_mp.PlaybackSession.Position > TimeSpan.FromSeconds(3) || _index <= 0) Seek(TimeSpan.Zero);
            else l.MovePrevious();
        }

        /// <summary>Jumps to a position in the current queue.</summary>
        public void JumpTo(int index)
        {
            var l = _list;
            if (l == null || index < 0 || index >= l.Items.Count) return;
            l.MoveTo((uint)index);
            _mp.Play();
        }

        private int StartList(List<Track> q, int start)
        {
            int gen;
            var list = new MediaPlaybackList { MaxPlayedItemsToKeepOpen = 2 };
            foreach (var t in q) list.Items.Add(CreateItem(t));
            list.CurrentItemChanged += OnCurrentItemChanged;
            list.ItemFailed += OnItemFailed;
            list.StartingItem = list.Items[start];

            MediaPlaybackList old;
            lock (_gate)
            {
                gen = ++_generation;
                old = _list;
                _list = list;
                _queue = q;
                _snapshot = new List<Track>(q).AsReadOnly();
                _index = start;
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
            var item = new MediaPlaybackItem(MediaSource.CreateFromMediaBinder(binder));

            var props = item.GetDisplayProperties();
            props.Type = MediaPlaybackType.Music;
            props.MusicProperties.Title = t.Title ?? "";
            props.MusicProperties.Artist = t.Artist ?? "";
            props.MusicProperties.AlbumTitle = t.Album ?? "";
            var thumb = Ui.Img(t.ThumbUrl);
            if (thumb != null) props.Thumbnail = RandomAccessStreamReference.CreateFromUri(thumb);
            item.ApplyDisplayProperties(props);
            return item;
        }

        private static async void OnBinding(MediaBinder sender, MediaBindingEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                var uri = await Streams.ResolveAsync(sender.Token);
                if (uri != null) args.SetUri(uri);
            }
            catch (Exception ex)
            {
                // Left unbound: the item fails and OnItemFailed skips ahead.
                Debug.WriteLine("Stream resolve failed for " + sender.Token + ": " + ex.Message);
            }
            finally
            {
                deferral.Complete();
            }
        }

        private void OnCurrentItemChanged(MediaPlaybackList sender, CurrentMediaPlaybackItemChangedEventArgs args)
        {
            Track now = null;
            lock (_gate)
            {
                if (sender != _list) return;
                var i = sender.CurrentItemIndex;
                if (i != uint.MaxValue && i < (uint)_queue.Count)
                {
                    _index = (int)i;
                    now = _queue[_index];
                }
            }
            if (now != null) Recent.AddTrack(now);
            Raise();
        }

        private void OnItemFailed(MediaPlaybackList sender, MediaPlaybackItemFailedEventArgs args)
        {
            Debug.WriteLine("Item failed: " + args.Error.ErrorCode + " " + args.Error.ExtendedError);
            if (sender != _list) return;
            if (args.Item == sender.CurrentItem && sender.CurrentItemIndex + 1 < sender.Items.Count)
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
