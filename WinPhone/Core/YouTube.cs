using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
namespace BlueBerry
{
    public class YtStream { public string Url, Mime, UserAgent, VideoId; public long Size; }

    /// Finds the YouTube video for a song (YouTube Music search, like resolver.py) and asks YouTube's player API for a direct audio URL.
    public static class YouTube
    {
        static HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        static readonly string[] Bad = { "live", "cover", "karaoke", "remix", "reaction", "slowed", "reverb", "sped up", "nightcore", "8d", "tutorial", "mashup", "full album", "instrumental", "acoustic" };
        static readonly string[] CleanWords = { "clean", "radio edit", "radio version", "edited", "censored", "clean version" };
        // Client settings copied from yt-dlp. YouTube changes these often; if streaming stops working, update the versions here.
        class Client { public string Name, Version, UA, Make, Model, Os, OsVer; public int Id, Sdk; }
        // yt-dlp (Dec 2026): ANDROID_VR, ANDROID and IOS now need a PO token for direct audio URLs (403 without it). VISIONOS and IOS_PRODUCER do not.
        static readonly Client[] Clients =
        {
            new Client { Name = "VISIONOS", Version = "1.02", Id = 101, Make = "Apple", Model = "RealityDevice17,1", Os = "visionOS", OsVer = "26.5.23O471", UA = "Mozilla/5.0 (Macintosh; Intel Mac OS X 15_7_3) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15" },
            new Client { Name = "IOS_PRODUCER", Version = "0.147.945", Id = 92, Make = "Apple", Model = "iPhone16,2", Os = "iPhone", OsVer = "18.3.2.22D82", UA = "com.google.ios.youtubeproducer/0.147.945 (iPhone16,2; U; CPU iOS 18_3_2 like Mac OS X;)" },
        };
        static string visitor;   // YouTube hands this out in every response; later requests send it back
        const string Desktop = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";

        static string Norm(string s) { return Regex.Replace((s ?? "").ToLowerInvariant(), "[^a-z0-9 ]+", " "); }
        static string Core(string s) { s = Regex.Replace((s ?? "").ToLowerInvariant(), @"[\(\[].*?[\)\]]", " "); s = Regex.Split(s, @"\b(?:feat|ft)\b")[0]; return Norm(s).Trim(); }

        static async Task<Dictionary<string, object>> Post(string url, Dictionary<string, object> body, Dictionary<string, string> headers, CancellationToken ct)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(Json.Write(body), Encoding.UTF8, "application/json") };
            foreach (var h in headers) req.Headers.TryAddWithoutValidation(h.Key, h.Value);
            var r = await http.SendAsync(req, ct).ConfigureAwait(false);
            return Json.Parse(await r.Content.ReadAsStringAsync().ConfigureAwait(false)) as Dictionary<string, object>;
        }

        // ---------- search ----------
        class Item { public string Id, Title, Artist, Album, Kind; public int? Seconds; public bool Explicit; }

        static void Walk(object o, string key, List<object> outl)
        {
            var d = o as Dictionary<string, object>;
            if (d != null) { foreach (var kv in d) { if (kv.Key == key) outl.Add(kv.Value); else Walk(kv.Value, key, outl); } }
            else { var l = o as List<object>; if (l != null) foreach (var v in l) Walk(v, key, outl); }
        }
        static string RunsText(Dictionary<string, object> col) { var t = col.O("text"); var r = t == null ? null : t.Raw("runs"); return r == null ? "" : string.Concat(r.Select(x => ((Dictionary<string, object>)x).S("text"))); }

        static List<Item> YtmItems(Dictionary<string, object> data)
        {
            var found = new List<object>(); Walk(data, "musicResponsiveListItemRenderer", found); var res = new List<Item>();
            foreach (var f in found)
            {
                try
                {
                    var r = (Dictionary<string, object>)f; var cols = r.A("flexColumns");
                    Func<int, List<object>> runs = i => i < cols.Count ? (cols[i].O("musicResponsiveListItemFlexColumnRenderer").O("text").Raw("runs") ?? new List<object>()) : new List<object>();
                    var t = runs(0); var title = t.Count > 0 ? ((Dictionary<string, object>)t[0]).S("text") : "";
                    string vid = r.O("playlistItemData") != null ? r.O("playlistItemData").S("videoId") : null;
                    if (vid == null) { var ids = new List<object>(); Walk(r, "videoId", ids); vid = ids.FirstOrDefault() as string; }
                    if (string.IsNullOrEmpty(vid) || string.IsNullOrEmpty(title)) continue;
                    var parts = new List<string>(); var cur = "";
                    foreach (var run in runs(1)) { var tx = ((Dictionary<string, object>)run).S("text") ?? ""; if (tx.Trim() == "\u2022") { parts.Add(cur.Trim()); cur = ""; } else cur += tx; }
                    parts.Add(cur.Trim());
                    string kind = null;
                    if (parts.Count > 0 && new[] { "song", "video", "single", "ep", "album", "playlist", "artist", "episode", "podcast" }.Contains(parts[0].ToLowerInvariant())) { kind = parts[0].ToLowerInvariant(); parts.RemoveAt(0); }
                    int? secs = null;
                    if (parts.Count > 0 && Regex.IsMatch(parts[parts.Count - 1], @"^\d+:\d{2}(:\d{2})?$")) { int s = 0; foreach (var n in parts[parts.Count - 1].Split(':')) s = s * 60 + int.Parse(n); secs = s; parts.RemoveAt(parts.Count - 1); }
                    bool expl = false; foreach (var b in r.A("badges")) { var bi = b.O("musicInlineBadgeRenderer"); if (bi != null && bi.O("icon") != null && bi.O("icon").S("iconType") == "MUSIC_EXPLICIT_BADGE") expl = true; }
                    res.Add(new Item { Id = vid, Title = title, Artist = parts.Count > 0 ? parts[0] : "", Album = parts.Count > 1 ? parts[1] : "", Seconds = secs, Explicit = expl, Kind = kind });
                }
                catch { }
            }
            return res;
        }

        static double? Score(Item it, string artist, string title, string album, double duration, bool wantsClean)
        {
            string wt = Core(title), gt = Core(it.Title);
            double ratio = Similarity(wt, gt);
            if (ratio < 0.62 && !(wt.Length > 0 && (gt.Contains(wt) || wt.Contains(gt)))) return null;
            double score = (1 - ratio) * 40;
            string aw = Norm(artist).Trim(), ag = Norm(it.Artist).Trim();
            if (!(aw.Length > 0 && (ag.Contains(aw) || aw.Split(' ').Contains(ag.Split(' ')[0]) || aw.Split(' ').Any(w => w.Length > 2 && ag.Contains(w))))) score += 15;
            score += (duration > 0 && it.Seconds.HasValue) ? Math.Min(Math.Abs(it.Seconds.Value - duration), 60) : 10;
            if (album.Length > 0 && it.Album.Length > 0 && Core(album) == Core(it.Album)) score -= 4;
            score += wantsClean ? (it.Explicit ? 12 : 0) : (it.Explicit ? -12 : 0);
            var tn = Norm(it.Title);
            foreach (var w in CleanWords) if (tn.Contains(w) && !wantsClean) score += 30;
            foreach (var w in Bad) if (tn.Contains(w) && !Norm(title + " " + artist).Contains(w)) score += 25;
            return score;
        }
        static double Similarity(string a, string b)
        {   // 1 - normalised edit distance
            if (a.Length == 0 || b.Length == 0) return 0;
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i; for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++) for (int j = 1; j <= b.Length; j++) d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            return 1.0 - (double)d[a.Length, b.Length] / Math.Max(a.Length, b.Length);
        }

        static async Task<string> FindVideoId(Track t, CancellationToken ct)
        {
            string cached = Plat.I.GetSetting("yt." + t.Id); if (!string.IsNullOrEmpty(cached)) return cached;
            bool wantsClean = CleanWords.Any(w => Norm(t.Title + " " + t.Album).Contains(w));
            string query = t.Artist + " " + t.Title; string best = null;
            try
            {
                var body = new Dictionary<string, object> { { "context", new Dictionary<string, object> { { "client", new Dictionary<string, object> { { "clientName", "WEB_REMIX" }, { "hl", "en" }, { "gl", "US" }, { "clientVersion", "1." + DateTime.UtcNow.ToString("yyyyMMdd") + ".01.00" } } } } }, { "query", query }, { "params", "EgWKAQIIAWoMEA4QChADEAQQCRAF" } };
                var data = await Post("https://music.youtube.com/youtubei/v1/search?prettyPrint=false", body, new Dictionary<string, string> { { "Origin", "https://music.youtube.com" }, { "Referer", "https://music.youtube.com/" }, { "User-Agent", Desktop } }, ct);
                double bs = 1e9;
                foreach (var it in YtmItems(data).Where(i => i.Kind == null || i.Kind == "song")) { var sc = Score(it, t.Artist, t.Title, t.Album, t.Duration, wantsClean); if (sc.HasValue && sc.Value < bs) { bs = sc.Value; best = it.Id; } }
            }
            catch { }
            if (best == null) best = await PlainSearch(t, ct);
            if (best == null) throw new Exception("No YouTube match for " + t.Artist + " - " + t.Title);
            Plat.I.SetSetting("yt." + t.Id, best);
            return best;
        }

        static async Task<string> PlainSearch(Track t, CancellationToken ct)
        {
            var body = new Dictionary<string, object> { { "context", new Dictionary<string, object> { { "client", new Dictionary<string, object> { { "clientName", "WEB" }, { "clientVersion", "2." + DateTime.UtcNow.ToString("yyyyMMdd") + ".01.00" }, { "hl", "en" } } } } }, { "query", t.Artist + " " + t.Title } };
            var data = await Post("https://www.youtube.com/youtubei/v1/search?prettyPrint=false", body, new Dictionary<string, string> { { "User-Agent", Desktop } }, ct);
            var found = new List<object>(); Walk(data, "videoRenderer", found); string best = null; double bs = 1e9;
            foreach (var f in found)
            {
                var v = (Dictionary<string, object>)f; var id = v.S("videoId"); if (id == null) continue;
                var tr = v.O("title") != null ? v.O("title").Raw("runs") : null; var title = tr != null && tr.Count > 0 ? ((Dictionary<string, object>)tr[0]).S("text") ?? "" : "";
                var lt = v.O("lengthText"); double secs = 0; if (lt != null && lt.S("simpleText") != null) foreach (var n in lt.S("simpleText").Split(':')) { int x; int.TryParse(n, out x); secs = secs * 60 + x; }
                double sc = t.Duration > 0 && secs > 0 ? Math.Abs(secs - t.Duration) : 30;
                foreach (var w in Bad) if (Norm(title).Contains(w) && !Norm(t.Title + " " + t.Artist).Contains(w)) sc += 25;
                var oc = v.O("ownerText") != null && v.O("ownerText").Raw("runs") != null ? ((Dictionary<string, object>)v.O("ownerText").Raw("runs")[0]).S("text") ?? "" : "";
                if (oc.EndsWith("- Topic")) sc -= 6;
                if (sc < bs) { bs = sc; best = id; }
            }
            return best;
        }

        // ---------- stream ----------
        public static async Task<YtStream> Resolve(Track t, CancellationToken ct)
        {
            string vid = await FindVideoId(t, ct); var errs = new List<string>();
            foreach (var c in Clients)
            {
                try
                {
                    var client = new Dictionary<string, object> { { "clientName", c.Name }, { "clientVersion", c.Version }, { "userAgent", c.UA }, { "osName", c.Os }, { "osVersion", c.OsVer }, { "hl", "en" }, { "gl", "US" } };
                    if (c.Make != null) { client["deviceMake"] = c.Make; client["deviceModel"] = c.Model; }
                    if (c.Sdk > 0) client["androidSdkVersion"] = c.Sdk;
                    if (visitor != null) client["visitorData"] = visitor;
                    var body = new Dictionary<string, object> { { "context", new Dictionary<string, object> { { "client", client } } }, { "videoId", vid }, { "contentCheckOk", true }, { "racyCheckOk", true }, { "playbackContext", new Dictionary<string, object> { { "contentPlaybackContext", new Dictionary<string, object> { { "html5Preference", "HTML5_PREF_WANTS" } } } } } };
                    var hdr = new Dictionary<string, string> { { "User-Agent", c.UA }, { "X-YouTube-Client-Name", c.Id.ToString() }, { "X-YouTube-Client-Version", c.Version }, { "Origin", "https://www.youtube.com" } };
                    if (visitor != null) hdr["X-Goog-Visitor-Id"] = visitor;
                    var data = await Post("https://www.youtube.com/youtubei/v1/player?prettyPrint=false", body, hdr, ct);
                    if (data == null) { errs.Add(c.Name + ": bad response"); continue; }
                    var rc = data.O("responseContext"); if (rc != null && rc.S("visitorData") != null) visitor = rc.S("visitorData");
                    var ps = data.O("playabilityStatus"); var st = ps != null ? ps.S("status") : null;
                    if (st != null && st != "OK") { errs.Add(c.Name + ": " + st + " " + (ps.S("reason") ?? "")); continue; }
                    var sd = data.O("streamingData"); if (sd == null) { errs.Add(c.Name + ": no streamingData"); continue; }
                    var all = sd.A("adaptiveFormats").Concat(sd.A("formats")).Where(f => f.S("url") != null && f.S("mimeType") != null).ToList();
                    var aac = all.Where(f => (f.S("mimeType") ?? "").StartsWith("audio/mp4")).OrderByDescending(f => f.L("bitrate") ?? 0).FirstOrDefault();
                    var pick = aac ?? all.Where(f => (f.S("mimeType") ?? "").StartsWith("video/mp4") && (f.S("audioQuality") != null)).FirstOrDefault();
                    if (pick == null) { errs.Add(c.Name + ": no mp4 audio (" + all.Count + " urls, " + sd.A("adaptiveFormats").Count + " adaptive)"); continue; }
                    long size = pick.L("contentLength") ?? 0;
                    if (size == 0) { var m = Regex.Match(pick.S("url") ?? "", @"[?&]clen=(\d+)"); if (m.Success) long.TryParse(m.Groups[1].Value, out size); }
                    if (size == 0) { errs.Add(c.Name + ": no size"); continue; }
                    // Make sure YouTube really hands out bytes for this URL (403 = it wants a PO token) before we accept it
                    var probe = new HttpRequestMessage(HttpMethod.Get, pick.S("url") + "&range=0-1");
                    probe.Headers.TryAddWithoutValidation("User-Agent", c.UA);
                    using (var pr = await http.SendAsync(probe, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    { if (!pr.IsSuccessStatusCode) { errs.Add(c.Name + ": download refused, HTTP " + (int)pr.StatusCode); continue; } }
                    return new YtStream { Url = pick.S("url"), Size = size, Mime = "audio/mp4", UserAgent = c.UA, VideoId = vid };
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { errs.Add(c.Name + ": " + e.Message); }
            }
            throw new Exception("YouTube refused: " + string.Join(" | ", errs));
        }
    }
}
