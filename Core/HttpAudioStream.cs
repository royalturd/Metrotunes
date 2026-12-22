using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.Web.Http;
using Windows.Web.Http.Headers;

namespace MetroTunes.Core
{
    /// <summary>
    /// A song's audio read through the app's own HttpClient, in ranges as the player asks for it.
    /// For when Windows' media player can't reach the server by itself although the app can.
    /// </summary>
    public sealed class HttpAudioStream : IRandomAccessStream
    {
        private const int ChunkSize = 256 * 1024;   // about 16 s at 128 kbps
        private const int Tries = 3;
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

        private readonly Uri _uri;
        private readonly Action<Exception> _failed;
        private ulong _size;
        private ulong _position;
        private byte[] _chunk;
        private ulong _chunkStart;

        private HttpAudioStream(Uri uri, Action<Exception> failed)
        {
            _uri = uri;
            _failed = failed;
        }

        /// <summary>Fetches the start of the song; throws if that fails. failed: a later read gave up.</summary>
        public static async Task<HttpAudioStream> OpenAsync(Uri uri, Action<Exception> failed)
        {
            var s = new HttpAudioStream(uri, failed);
            await s.FetchAsync(0, CancellationToken.None);
            return s;
        }

        private async Task FetchAsync(ulong start, CancellationToken ct)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    using (var req = new HttpRequestMessage(HttpMethod.Get, _uri))
                    {
                        limit.CancelAfter(Timeout);
                        req.Headers.TryAppendWithoutValidation("Range", "bytes=" + start + "-" + (start + ChunkSize - 1));
                        using (var res = await Http.Client.SendRequestAsync(req).AsTask(limit.Token))
                        {
                            if (res.StatusCode != HttpStatusCode.PartialContent)
                                throw new HttpStatusException((int)res.StatusCode, "HTTP " + (int)res.StatusCode + " from " + _uri.Host);
                            HttpContentRangeHeaderValue range = res.Content.Headers.ContentRange;
                            if (range == null || range.Length == null) throw new Exception("no length from " + _uri.Host);
                            var data = await res.Content.ReadAsBufferAsync().AsTask(limit.Token);
                            if (data.Length == 0) throw new Exception("empty reply from " + _uri.Host);
                            _size = range.Length.Value;
                            _chunk = data.ToArray();
                            _chunkStart = start;
                            return;
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested || attempt >= Tries || ex is HttpStatusException) throw;
                }
                await Task.Delay(500 * attempt, ct);
            }
        }

        public IAsyncOperationWithProgress<IBuffer, uint> ReadAsync(IBuffer buffer, uint count, InputStreamOptions options)
        {
            return AsyncInfo.Run<IBuffer, uint>(async (ct, progress) =>
            {
                try
                {
                    uint done = 0;
                    count = Math.Min(count, buffer.Capacity);
                    while (done < count && _position < _size)
                    {
                        if (_position < _chunkStart || _position >= _chunkStart + (ulong)_chunk.Length)
                            await FetchAsync(_position, ct);
                        int from = (int)(_position - _chunkStart);
                        int n = (int)Math.Min(count - done, (uint)(_chunk.Length - from));
                        if (buffer.Length < done + (uint)n) buffer.Length = done + (uint)n;
                        _chunk.CopyTo(from, buffer, done, n);
                        done += (uint)n;
                        _position += (ulong)n;
                    }
                    buffer.Length = done;
                    return buffer;
                }
                catch (Exception ex)
                {
                    if (!ct.IsCancellationRequested) _failed?.Invoke(ex);
                    throw;
                }
            });
        }

        public bool CanRead => true;
        public bool CanWrite => false;
        public ulong Position => _position;
        public ulong Size { get { return _size; } set { throw new NotSupportedException(); } }
        public void Seek(ulong position) => _position = position;

        public IRandomAccessStream CloneStream() =>
            new HttpAudioStream(_uri, _failed) { _size = _size, _chunk = _chunk, _chunkStart = _chunkStart };

        public IInputStream GetInputStreamAt(ulong position)
        {
            var s = CloneStream();
            s.Seek(position);
            return s;
        }

        public IOutputStream GetOutputStreamAt(ulong position) { throw new NotSupportedException(); }
        public IAsyncOperationWithProgress<uint, uint> WriteAsync(IBuffer buffer) { throw new NotSupportedException(); }
        public IAsyncOperation<bool> FlushAsync() { throw new NotSupportedException(); }
        public void Dispose() { }
    }
}
