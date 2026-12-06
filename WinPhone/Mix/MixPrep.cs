using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
namespace BlueBerry
{
    /// Everything Automix needs of one song, made in the background: the audio as a WAV (downloaded, decoded), cut into 5 s pieces, and the beat / energy analysis.
    public sealed class Prep
    {
        public Track T; public string Dir, Wav; public WavInfo W; public string[] Chunks; public double Duration;
        public IntPtr Song = IntPtr.Zero; public string Note = "";
        public Task Audio, Analysis; public IntPtr Cancel = IntPtr.Zero; public bool Dropped;
    }

    public static class MixPrep
    {
        public const double ChunkSec = 5;
        public const int Networks = 3;                 // madmom networks used for the beat grid (1..8): fewer is faster on an old phone
        static readonly Dictionary<string, Prep> map = new Dictionary<string, Prep>();
        static readonly SemaphoreSlim cpu = new SemaphoreSlim(1, 1);
        static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        static string root, cache;

        public static void Init()
        {
            root = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "mix");
            cache = Path.Combine(ApplicationData.Current.LocalFolder.Path, "mixcache");
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }      // leftovers of an earlier run
            Directory.CreateDirectory(root); Directory.CreateDirectory(cache);
        }
        static string Safe(string id) { var c = Path.GetInvalidFileNameChars(); var s = id; foreach (var ch in c) s = s.Replace(ch, '_'); return s.Replace(':', '_'); }

        public static Prep Peek(string id) { lock (map) { Prep p; return map.TryGetValue(id, out p) ? p : null; } }

        /// Starts (once) the preparation of a song. `resolve` gives the YouTube stream.
        public static Prep Get(Track t, Func<Task<YtStream>> resolve)
        {
            lock (map)
            {
                Prep p; if (map.TryGetValue(t.Id, out p) && !p.Dropped && !(p.Audio.IsFaulted || p.Audio.IsCanceled)) return p;
                p = new Prep { T = t, Dir = Path.Combine(root, Safe(t.Id)) };
                var resolving = resolve();                                            // started here, on the caller's thread
                p.Audio = Task.Run(() => RunAudio(p, resolving));
                p.Analysis = RunAnalysis(p);
                map[t.Id] = p; return p;
            }
        }

        public static void Drop(string id)
        {
            Prep p; lock (map) { if (!map.TryGetValue(id, out p)) return; map.Remove(id); }
            p.Dropped = true;
            if (p.Cancel != IntPtr.Zero) { try { Nx.wp_cancel_set(p.Cancel); } catch { } }
            var _ = Task.Run(async () =>
            {
                try { await p.Audio; } catch { }
                try { await p.Analysis; } catch { }
                if (p.Song != IntPtr.Zero) { try { Nx.wp_song_free(p.Song); } catch { } p.Song = IntPtr.Zero; }
                try { if (Directory.Exists(p.Dir)) Directory.Delete(p.Dir, true); } catch { }          // files still open by the player stay until the next start
            });
        }

        // ---------------- audio: download, decode to WAV, cut into pieces
        static async Task RunAudio(Prep p, Task<YtStream> resolving)
        {
            Directory.CreateDirectory(p.Dir);
            p.Wav = Path.Combine(p.Dir, "song.wav");
            if (!File.Exists(p.Wav))
            {
                var info = await resolving.ConfigureAwait(false);
                var src = Path.Combine(p.Dir, "src.m4a");
                await Download(info, src).ConfigureAwait(false);
                await Transcode(src, p.Dir, "song.wav").ConfigureAwait(false);
                try { File.Delete(src); } catch { }
            }
            p.W = Wav.Open(p.Wav); p.Duration = p.W.Seconds;
            if (p.Duration < 5) throw new Exception("decoded audio is empty");
            long per = (long)(ChunkSec * p.W.Rate); int n = (int)((p.W.Frames + per - 1) / per);
            p.Chunks = new string[n];
            for (int k = 0; k < n; k++)
            {
                var f = Path.Combine(p.Dir, "c" + k + ".wav"); p.Chunks[k] = f;
                if (!File.Exists(f)) Wav.Slice(p.Wav, p.W, k * per, Math.Min(p.W.Frames, (k + 1) * per), f);
            }
        }

        static async Task Download(YtStream info, string dst)
        {
            using (var fs = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                long pos = 0;
                while (pos < info.Size)
                {
                    long end = Math.Min(pos + 1024 * 1024, info.Size) - 1; byte[] b = null;
                    for (int a = 0; ; a++)
                    {
                        try
                        {
                            var req = new HttpRequestMessage(HttpMethod.Get, info.Url + "&range=" + pos + "-" + end);
                            req.Headers.TryAddWithoutValidation("User-Agent", info.UserAgent);
                            using (var r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                            { r.EnsureSuccessStatusCode(); b = await r.Content.ReadAsByteArrayAsync().ConfigureAwait(false); }
                            if (b.Length == 0) throw new Exception("empty chunk"); break;
                        }
                        catch { if (a >= 2) throw; await Task.Delay(400 * (a + 1)).ConfigureAwait(false); }
                    }
                    await fs.WriteAsync(b, 0, b.Length).ConfigureAwait(false); pos += b.Length;
                }
            }
        }

        static async Task Transcode(string src, string dir, string name)
        {
            var from = await StorageFile.GetFileFromPathAsync(src);
            var folder = await StorageFolder.GetFolderFromPathAsync(dir);
            var to = await folder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
            var prep = await new MediaTranscoder().PrepareFileTranscodeAsync(from, to, MediaEncodingProfile.CreateWav(AudioEncodingQuality.High));
            if (!prep.CanTranscode) throw new Exception("the phone can't decode this audio (" + prep.FailureReason + ")");
            await prep.TranscodeAsync();
        }

        // ---------------- analysis: madmom beat grid + the engine's energy / bar analysis (one song at a time)
        static async Task RunAnalysis(Prep p)
        {
            try { await p.Audio.ConfigureAwait(false); } catch { return; }
            await cpu.WaitAsync().ConfigureAwait(false);
            try { await Task.Run(() => AnalyzeSync(p)).ConfigureAwait(false); }
            catch (Exception e) { p.Note = "analysis failed: " + e.Message; }
            finally { cpu.Release(); }
        }

        static void AnalyzeSync(Prep p)
        {
            if (p.Dropped) return;
            var file = Path.Combine(cache, "v1_" + Safe(p.T.Id) + ".bin");
            if (File.Exists(file))
            {
                try { var b = File.ReadAllBytes(file); var h = Nx.wp_song_read(b, b.Length); if (h != IntPtr.Zero) { p.Song = h; p.Note = "analysis from cache"; return; } } catch { }
            }
            if (p.Duration < 30 || p.Duration > 12 * 60) { p.Note = "song is too short or too long to mix"; return; }
            float[] m44 = Wav.LoadMono(p.Wav, p.W);
            if (p.W.Rate != 44100) m44 = Wav.Resample(m44, p.W.Rate, 44100);
            float[] m22 = Wav.Resample(m44, 44100, 22050);
            p.Cancel = Nx.wp_cancel_new();
            var stats = new double[6]; var sw = System.Diagnostics.Stopwatch.StartNew();
            IntPtr song;
            try { song = Nx.wp_analyze(m22, m22.Length, m44, m44.Length, Networks, p.Cancel, stats); }
            finally { var c = p.Cancel; p.Cancel = IntPtr.Zero; Nx.wp_cancel_free(c); }
            if (song == IntPtr.Zero) { p.Note = "no usable beat grid"; return; }
            if (p.Dropped) { Nx.wp_song_free(song); return; }
            p.Song = song;
            p.Note = string.Format("analysed in {0:0.0}s ({1}, {2:0} BPM)", sw.Elapsed.TotalSeconds, stats[4] > 0 ? "madmom" : "built-in tracker", Nx.wp_song_bpm(song));
            try { long n = Nx.wp_song_write(song, null); var bytes = new byte[n]; Nx.wp_song_write(song, bytes); File.WriteAllBytes(file, bytes); } catch { }
        }
    }
}
