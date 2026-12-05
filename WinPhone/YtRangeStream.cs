using System;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Storage.Streams;
namespace BlueBerry
{
    /// A read-only stream over a YouTube audio URL. MediaPlayer reads it; pieces are fetched with ranged requests, so playback starts after the first ~256 KB.
    public sealed class YtRangeStream : IRandomAccessStreamWithContentType
    {
        static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        readonly YtStream info; ulong pos; byte[] buf; long bufStart = -1;
        public YtRangeStream(YtStream i, ulong p = 0) { info = i; pos = p; }

        public string ContentType { get { return info.Mime; } }
        public bool CanRead { get { return true; } }
        public bool CanWrite { get { return false; } }
        public ulong Position { get { return pos; } }
        public ulong Size { get { return (ulong)info.Size; } set { throw new NotSupportedException(); } }
        public IInputStream GetInputStreamAt(ulong position) { return new YtRangeStream(info, position); }
        public IOutputStream GetOutputStreamAt(ulong position) { throw new NotSupportedException(); }
        public void Seek(ulong position) { pos = position; }
        public IRandomAccessStream CloneStream() { return new YtRangeStream(info, pos); }
        public void Dispose() { }
        public IAsyncOperation<bool> FlushAsync() { throw new NotSupportedException(); }
        public IAsyncOperationWithProgress<uint, uint> WriteAsync(IBuffer buffer) { throw new NotSupportedException(); }

        public IAsyncOperationWithProgress<IBuffer, uint> ReadAsync(IBuffer buffer, uint count, InputStreamOptions options)
        {
            return AsyncInfo.Run<IBuffer, uint>(async (ct, progress) =>
            {
                if (pos >= (ulong)info.Size) { buffer.Length = 0; return buffer; }
                if (buf == null || (long)pos < bufStart || (long)pos >= bufStart + buf.Length) await Fill((long)pos);
                int off = (int)((long)pos - bufStart);
                int n = (int)Math.Min(Math.Min(count, buffer.Capacity), buf.Length - off);
                buf.CopyTo(off, buffer, 0, n);
                buffer.Length = (uint)n; pos += (ulong)n;
                return buffer;
            });
        }

        async Task Fill(long start)
        {
            long len = start < 1024 * 1024 ? 256 * 1024 : 1024 * 1024;
            long end = Math.Min(start + len, info.Size) - 1;
            Exception last = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, info.Url + "&range=" + start + "-" + end);
                    req.Headers.TryAddWithoutValidation("User-Agent", info.UserAgent);
                    var r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
                    r.EnsureSuccessStatusCode();
                    var b = await r.Content.ReadAsByteArrayAsync();
                    if (b.Length == 0) throw new Exception("empty chunk");
                    buf = b; bufStart = start; return;
                }
                catch (Exception e) { last = e; await Task.Delay(400 * (attempt + 1)); }
            }
            throw last;
        }
    }
}
