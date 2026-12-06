using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
namespace BlueBerry
{
    /// Automix: plays the queue as one gapless list of WAV pieces and swaps the end of a song for a pre-rendered transition into the next one.
    /// Song 1 of a session streams as before; once its audio is decoded (a few seconds) playback moves onto the pieces.
    public sealed partial class PlayerService
    {
        public string MixStatus = "";
        public static bool MixEnabled { get { return Plat.I == null || Plat.I.GetSetting("automix") != "0"; } set { Plat.I.SetSetting("automix", value ? "1" : "0"); } }

        sealed class Seg
        {
            public MediaPlaybackItem Item; public string Path; public int Song, NextSong; public bool Trans, Cued;
            public long F0, F1; public double T0; public MixRender Rt;
        }
        sealed class MixRender { public string Wav; public double FileStart, CueTime, SpliceSong; public double[] KnotFile, KnotSong; public int Style; }

        bool mixOn; MediaPlaybackList list; readonly List<Seg> tl = new List<Seg>(); int mixSession;
        double renderBudget = 45; int lastStyle = -1;
        static bool nativeTried, nativeOk;
        bool MixOn { get { return mixOn && list != null; } }

        void Status(string s) { MixStatus = s; Raise(); }
        void MixReset() { mixSession++; mixOn = false; list = null; tl.Clear(); }

        // ---------------------------------------------------------------- start
        async Task<bool> MixInit()
        {
            if (nativeTried) return nativeOk; nativeTried = true;
            try
            {
                Nx.wp_version();                                    // throws when AutomixCore.dll is not in the app
                byte[] model = null;
                try { var f = await StorageFile.GetFileFromApplicationUriAsync(new Uri("ms-appx:///Assets/MadmomBeats.bin")); model = (await FileIO.ReadBufferAsync(f)).ToArray(); } catch { }
                bool mm = Nx.wp_init(model, model == null ? 0 : model.Length) == 1;
                MixPrep.Init(); nativeOk = true;
                MixStatus = mm ? "Automix ready (madmom beat tracking)" : "Automix ready (built-in beat tracking: the model file is missing)";
            }
            catch (Exception e) { nativeOk = false; MixStatus = "Automix unavailable: " + e.GetType().Name + ": " + e.Message; }
            Raise(); return nativeOk;
        }

        async Task MixBegin(int i, int session)
        {
            if (!MixEnabled) { Status("Automix is off"); return; }
            try
            {
                if (!await MixInit()) return;
                var t = queue[i]; var p = MixPrep.Get(t, () => Resolved(t));
                if (i + 1 < queue.Count) { var n = queue[i + 1]; MixPrep.Get(n, () => Resolved(n)); }
                Status("Automix: preparing \u201c" + t.Title + "\u201d\u2026");
                await p.Audio;
                if (session != mixSession) return;
                if (!await MixBuildList(i, session, Math.Max(0, mp.PlaybackSession.Position.TotalSeconds + 0.4))) return;
                Status("Automix: playing \u201c" + t.Title + "\u201d from the decoded audio");
                var _ = MixLoop(session);
            }
            catch (Exception e) { if (session == mixSession) Status("Automix couldn't start: " + e.Message); }
        }

        // ---------------------------------------------------------------- list building
        async Task<List<Seg>> MixBodySegs(Prep p, int song, double from, double to)
        {
            int rate = p.W.Rate; long per = (long)(MixPrep.ChunkSec * rate), fa = Wav.F(from, rate), fb = to >= p.Duration ? p.W.Frames : Math.Min(p.W.Frames, Wav.F(to, rate));
            var segs = new List<Seg>(); var cuts = new List<Tuple<long, long, string>>();
            for (long s = fa; s < fb;)
            {
                long k = s / per, ce = Math.Min((k + 1) * per, p.W.Frames), e = Math.Min(ce, fb); string path;
                if (s == k * per && e == ce) path = p.Chunks[k];
                else { path = Path.Combine(p.Dir, "cut_" + s + "_" + e + ".wav"); cuts.Add(Tuple.Create(s, e, path)); }
                segs.Add(new Seg { Path = path, Song = song, NextSong = song, F0 = s, F1 = e, T0 = (double)s / rate }); s = e;
            }
            if (cuts.Count > 0) await Task.Run(() => { foreach (var c in cuts) if (!File.Exists(c.Item3)) Wav.Slice(p.Wav, p.W, c.Item1, c.Item2, c.Item3); });
            return segs;
        }

        async Task<MediaPlaybackItem> MixItem(string path, Track t)
        {
            var f = await StorageFile.GetFileFromPathAsync(path);
            var item = new MediaPlaybackItem(MediaSource.CreateFromStorageFile(f));
            var props = item.GetDisplayProperties(); props.Type = Windows.Media.MediaPlaybackType.Music; props.MusicProperties.Title = t.Title; props.MusicProperties.Artist = t.Artist; props.MusicProperties.AlbumTitle = t.Album;
            if (!string.IsNullOrEmpty(t.Cover)) props.Thumbnail = Windows.Storage.Streams.RandomAccessStreamReference.CreateFromUri(new Uri(t.Cover));
            item.ApplyDisplayProperties(props);
            return item;
        }

        async Task<bool> MixBuildList(int i, int session, double from)
        {
            var p = MixPrep.Peek(queue[i].Id); if (p == null || p.W == null) return false;
            from = Math.Min(from, Math.Max(0, p.Duration - 3));
            var segs = await MixBodySegs(p, i, from, p.Duration);
            foreach (var s in segs) s.Item = await MixItem(s.Path, queue[i]);
            if (session != mixSession) return false;
            var l = new MediaPlaybackList { AutoRepeatEnabled = false };
            foreach (var s in segs) l.Items.Add(s.Item);
            l.CurrentItemChanged += (a, e) => { var _ = Run(() => MixItemChanged(e.NewItem)); };
            l.ItemFailed += (a, e) => { Error = "Automix playback failed (0x" + ((uint)e.Error.ExtendedError.HResult).ToString("X8") + ")"; var _ = Run(() => Raise()); };
            tl.Clear(); tl.AddRange(segs); list = l; mixOn = true;
            mp.Source = l; mp.Play(); Raise();
            return true;
        }

        void MixItemChanged(MediaPlaybackItem it)
        {
            var s = tl.FirstOrDefault(x => x.Item == it);
            if (s != null && !s.Trans && idx != s.Song) { idx = s.Song; Raise(); }
        }

        Seg MixCur() { if (list == null) return null; var it = list.CurrentItem; return it == null ? null : tl.FirstOrDefault(x => x.Item == it); }

        /// Called by the UI timer: switches "now playing" to the next song when a transition reaches its cue point.
        public void Tick()
        {
            if (!MixOn) return;
            var s = MixCur();
            if (s != null && s.Trans && !s.Cued && mp.PlaybackSession.Position.TotalSeconds >= s.Rt.CueTime) { s.Cued = true; idx = s.NextSong; Raise(); }
        }

        double MixPosition()
        {
            var s = MixCur(); if (s == null) return 0; double pos = mp.PlaybackSession.Position.TotalSeconds;
            if (!s.Trans) return s.T0 + pos;
            if (pos < s.Rt.CueTime) return s.Rt.FileStart + pos;
            var r = s.Rt; var f = r.KnotFile; var g = r.KnotSong; if (f == null || f.Length < 2) return r.SpliceSong;
            if (pos <= f[0]) return g[0];
            for (int k = 1; k < f.Length; k++) if (pos <= f[k]) return g[k - 1] + (pos - f[k - 1]) / Math.Max(1e-9, f[k] - f[k - 1]) * (g[k] - g[k - 1]);
            return g[g.Length - 1];
        }
        double MixLength() { var p = Current == null ? null : MixPrep.Peek(Current.Id); return p != null ? p.Duration : (Current != null ? Current.Duration : 0); }

        // ---------------------------------------------------------------- the loop: song by song, prepare the next one, plan, render, install
        async Task MixLoop(int session)
        {
            try
            {
                int k = idx;
                while (session == mixSession && k + 1 < queue.Count)
                {
                    while (session == mixSession && idx < k) await Task.Delay(500);
                    if (session != mixSession) return;
                    var tk = queue[k]; var tn = queue[k + 1];
                    var pk = MixPrep.Get(tk, () => Resolved(tk)); var pn = MixPrep.Get(tn, () => Resolved(tn));
                    Status("Automix: getting \u201c" + tn.Title + "\u201d ready\u2026");
                    bool ok = await MixTransition(k, session, pk, pn);
                    if (session != mixSession) return;
                    if (!ok && !await MixAppendPlain(k, session, pn)) return;
                    if (k >= 1) MixPrep.Drop(queue[k - 1].Id);
                    k++;
                }
                if (session == mixSession) Status("Automix: last song in the queue");
            }
            catch (Exception e) { if (session == mixSession) Status("Automix stopped: " + e.Message); }
        }

        static uint AlbumKey(Track t)
        {
            var album = (t.Album ?? "").Trim().ToLowerInvariant(); if (album.Length == 0) return 0;
            uint h = 5381; foreach (char c in album + "|" + (t.Artist ?? "").ToLowerInvariant()) h = unchecked(h * 33 + c); return h == 0 ? 1u : h;
        }
        static readonly Regex Spoken = new Regex(@"\b(podcast|episode|audiobook|concert)\b", RegexOptions.IgnoreCase);
        static readonly Regex Live = new Regex(@"[(\[]\s*(?:[^)\]]*\s)?live(?:\s+(?:at|from|in|on|version|session|recording|performance|edit)\b[^)\]]*)?\s*[)\]]|[-\u2013\u2014]\s*live(?:\s+(?:at|from|in|on|version|session|recording|performance|edit)\b.*)?\s*$|^\s*live\s*(?::|\s(?:at|from|in|on)\b)", RegexOptions.IgnoreCase);
        static int SpokenOrLive(Track t) { return Spoken.IsMatch((t.Title ?? "") + " " + (t.Artist ?? "") + " " + (t.Album ?? "")) || Live.IsMatch(t.Title ?? "") || Live.IsMatch(t.Album ?? "") ? 1 : 0; }

        async Task<bool> MixTransition(int k, int session, Prep pk, Prep pn)
        {
            try { await pk.Audio; await pn.Audio; await pk.Analysis; await pn.Analysis; }
            catch (Exception e) { Status("Automix: couldn't prepare the next song (" + e.Message + ")"); return false; }
            if (session != mixSession) return false;
            if (pk.Song == IntPtr.Zero || pn.Song == IntPtr.Zero)
            { Status("Automix: no beat grid for " + (pk.Song == IntPtr.Zero ? pk.T.Title : pn.T.Title) + " (" + (pk.Song == IntPtr.Zero ? pk.Note : pn.Note) + "), playing it straight"); return false; }
            uint excl = 0;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                double notBefore = MixPosition() + renderBudget;
                if (notBefore + 8 > pk.Duration) { Status("Automix: too close to the end of the song to mix into \u201c" + pn.T.Title + "\u201d"); return false; }
                var ta = pk.T; var tb = pn.T; int last = lastStyle; uint ex = excl;
                IntPtr plan = await Task.Run(() => Nx.wp_plan(pk.Song, pn.Song, pk.Duration, pn.Duration, notBefore, ex, last, AlbumKey(ta) != 0 && AlbumKey(ta) == AlbumKey(tb) ? 1 : 0, AlbumKey(ta), AlbumKey(tb), SpokenOrLive(ta), SpokenOrLive(tb)));
                if (plan == IntPtr.Zero) { Status("Automix: the planner found no transition into \u201c" + pn.T.Title + "\u201d, playing it straight"); return false; }
                try
                {
                    var pi = new double[8]; Nx.wp_plan_info(plan, pi);
                    var sb = new byte[320]; Nx.wp_plan_text(plan, sb, sb.Length); string why = Encoding.UTF8.GetString(sb).TrimEnd('\0');
                    Status("Automix: rendering the mix into \u201c" + pn.T.Title + "\u201d\u2026");
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var outWav = Path.Combine(pk.Dir, "mix_" + pn.T.Id.Replace(':', '_') + "_" + attempt + ".wav");
                    MixRender rt;
                    try { rt = await Task.Run(() => MixRenderSync(pk, pn, plan, pi, outWav)); }
                    catch (Exception e) { excl |= 1u << (int)pi[0]; Status("Automix: render failed (" + e.Message + "), trying a simpler style"); continue; }
                    renderBudget = Math.Max(20, sw.Elapsed.TotalSeconds * 1.5 + 8);
                    if (session != mixSession) return false;
                    int inst = await MixInstall(k, session, pk, pn, rt);
                    if (inst == 1) { lastStyle = rt.Style; Status("Automix: " + pk.T.Title + " \u2192 " + pn.T.Title + " (" + why + "; rendered in " + sw.Elapsed.TotalSeconds.ToString("0") + " s)"); return true; }
                    if (inst < 0) return false;
                    Status("Automix: the mix wasn't ready in time (" + sw.Elapsed.TotalSeconds.ToString("0") + " s to render), planning again");
                }
                finally { Nx.wp_plan_free(plan); }
            }
            return false;
        }

        MixRender MixRenderSync(Prep a, Prep b, IntPtr plan, double[] pi, string outWav)
        {
            var wa = Wav.ReadWindow(a.Wav, a.W, pi[1], pi[2]); var wb = Wav.ReadWindow(b.Wav, b.W, pi[3], pi[4]);
            var info = new double[8];
            IntPtr h = Nx.wp_render(plan, wa.L, wa.R, wa.Frames, wa.Rate, wa.Start, wb.L, wb.R, wb.Frames, wb.Rate, wb.Start, info);
            if (h == IntPtr.Zero) throw new Exception("engine status " + info[0]);
            try
            {
                long frames = (long)info[2]; int rate = (int)info[1];
                var L = new float[frames]; var R = new float[frames]; Nx.wp_render_copy(h, L, R);
                long keep = Math.Min(frames, Wav.F(info[6], rate));              // the file ends where the plain incoming song takes over
                Wav.WriteStereo16(outWav, L, R, keep, rate);
                var kf = new List<double>(); var ks = new List<double>(); double f, s;
                for (int i = 0; i < 4096 && Nx.wp_render_knot(h, i, out f, out s) != 0; i++) { kf.Add(f); ks.Add(s); }
                return new MixRender { Wav = outWav, FileStart = info[3], CueTime = info[4], SpliceSong = info[7], KnotFile = kf.ToArray(), KnotSong = ks.ToArray(), Style = (int)pi[0] };
            }
            finally { Nx.wp_render_free(h); }
        }

        /// 1 = installed, 0 = too late (plan again), -1 = give up.
        async Task<int> MixInstall(int k, int session, Prep pk, Prep pn, MixRender rt)
        {
            if (!MixOn) return -1;
            int rate = pk.W.Rate; long cutFrame = Wav.F(rt.FileStart, rate);
            var seg = tl.FirstOrDefault(x => !x.Trans && x.Song == k && x.F1 > cutFrame);
            if (seg == null || cutFrame <= 0 || cutFrame >= pk.W.Frames) return -1;
            // everything that has to exist before the list is touched
            Seg head = null;
            if (cutFrame > seg.F0 + 64)
            {
                var hp = Path.Combine(pk.Dir, "head_" + cutFrame + ".wav");
                await Task.Run(() => { if (!File.Exists(hp)) Wav.Slice(pk.Wav, pk.W, seg.F0, cutFrame, hp); });
                head = new Seg { Path = hp, Song = k, NextSong = k, F0 = seg.F0, F1 = cutFrame, T0 = seg.T0 };
                head.Item = await MixItem(hp, pk.T);
            }
            var trans = new Seg { Path = rt.Wav, Song = k, NextSong = k + 1, Trans = true, Rt = rt };
            trans.Item = await MixItem(rt.Wav, pk.T);
            var body = await MixBodySegs(pn, k + 1, rt.SpliceSong, pn.Duration);
            foreach (var s in body) s.Item = await MixItem(s.Path, pn.T);
            if (session != mixSession || !MixOn) return -1;
            // from here no await: the list is changed in one go. Items right after the playing one may already be loaded, so keep two.
            int jb = tl.IndexOf(seg); uint ci = list.CurrentItemIndex;
            if (ci != uint.MaxValue && jb < (int)ci + 2) return 0;
            while (tl.Count > jb) { list.Items.RemoveAt(tl.Count - 1); tl.RemoveAt(tl.Count - 1); }
            if (head != null) { list.Items.Add(head.Item); tl.Add(head); }
            list.Items.Add(trans.Item); tl.Add(trans);
            foreach (var s in body) { list.Items.Add(s.Item); tl.Add(s); }
            return 1;
        }

        async Task<bool> MixAppendPlain(int k, int session, Prep pn)
        {
            try
            {
                await pn.Audio; if (session != mixSession || !MixOn) return false;
                var body = await MixBodySegs(pn, k + 1, 0, pn.Duration);
                foreach (var s in body) s.Item = await MixItem(s.Path, pn.T);
                if (session != mixSession || !MixOn) return false;
                foreach (var s in body) { list.Items.Add(s.Item); tl.Add(s); }
                return true;
            }
            catch (Exception e) { Status("Automix: couldn't queue the next song (" + e.Message + ")"); return false; }
        }

        // ---------------------------------------------------------------- controls while mixing
        void MixSeek(double seconds)
        {
            int i = idx; mixSession++; int session = mixSession; tl.Clear();
            var _ = Task.Run(async () =>
            {
                await Run(async () =>
                {
                    try { if (await MixBuildList(i, session, Math.Max(0, seconds))) { var __ = MixLoop(session); } }
                    catch (Exception e) { Status("Automix: seek failed (" + e.Message + ")"); }
                });
            });
        }
        void MixTrimAhead()
        {
            if (!MixOn) return;
            uint ci = list.CurrentItemIndex; if (ci == uint.MaxValue) return;
            while (tl.Count > (int)ci + 2 && tl.Count > 0) { list.Items.RemoveAt(tl.Count - 1); tl.RemoveAt(tl.Count - 1); }
            mixSession++; int session = mixSession; var _ = MixLoop(session);        // plan again for the new next song
        }
    }
}
