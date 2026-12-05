using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
namespace BlueBerry
{
    public class DZAlbum { public int Id; public string Title, Artist, Cover; }
    public class DZArtist { public int Id; public string Name, Picture; }
    public class DZResults { public List<Track> Songs = new List<Track>(); public List<DZArtist> Artists = new List<DZArtist>(); public List<DZAlbum> Albums = new List<DZAlbum>(); }

    /// Deezer's public API: search, charts, album and artist pages (metadata + covers only).
    public static class Deezer
    {
        static HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        static async Task<Dictionary<string, object>> Get(string path, string query = "")
        {
            var s = await http.GetStringAsync("https://api.deezer.com/" + path + (query.Length > 0 ? "?" + query : "")).ConfigureAwait(false);
            return (Dictionary<string, object>)Json.Parse(s);
        }
        static string Q(string s) { return Uri.EscapeDataString(s); }
        static string Pic(Dictionary<string, object> d, params string[] keys) { foreach (var k in keys) { var v = d.S(k); if (!string.IsNullOrEmpty(v)) return v; } return null; }

        static Track ToTrack(Dictionary<string, object> t, Dictionary<string, object> fallback = null)
        {
            var al = t.O("album") ?? fallback; var ar = t.O("artist");
            return new Track
            {
                Id = "dz:" + t.L("id"), Title = t.S("title") ?? "Unknown", Artist = ar != null ? (ar.S("name") ?? "Unknown Artist") : "Unknown Artist",
                Album = al != null ? (al.S("title") ?? "Single") : "Single", Year = al != null && (al.S("release_date") ?? "").Length >= 4 ? (int.TryParse(al.S("release_date").Substring(0, 4), out int y) ? y : 0) : 0,
                Duration = t.D("duration") ?? 0, Cover = al != null ? Pic(al, "cover_big", "cover_xl") : null
            };
        }
        static DZAlbum ToAlbum(Dictionary<string, object> a) { if (!a.L("id").HasValue) return null; var ar = a.O("artist"); return new DZAlbum { Id = (int)a.L("id").Value, Title = a.S("title") ?? "Album", Artist = ar != null ? (ar.S("name") ?? "") : "", Cover = Pic(a, "cover_big", "cover_xl") }; }
        static DZArtist ToArtist(Dictionary<string, object> a) { if (!a.L("id").HasValue) return null; return new DZArtist { Id = (int)a.L("id").Value, Name = a.S("name") ?? "Artist", Picture = Pic(a, "picture_big", "picture_xl") }; }

        public static async Task<DZResults> Search(string q)
        {
            var s = Get("search", "q=" + Q(q) + "&limit=40"); var ar = Get("search/artist", "q=" + Q(q) + "&limit=8"); var al = Get("search/album", "q=" + Q(q) + "&limit=12");
            await Task.WhenAll(s, ar, al);
            return new DZResults { Songs = s.Result.A("data").Select(x => ToTrack(x)).ToList(), Artists = ar.Result.A("data").Select(ToArtist).Where(x => x != null).ToList(), Albums = al.Result.A("data").Select(ToAlbum).Where(x => x != null).ToList() };
        }
        public static async Task<DZResults> Chart()
        {
            var c = await Get("chart", "limit=30");
            Func<string, List<Dictionary<string, object>>> arr = k => c.O(k) != null ? c.O(k).A("data") : new List<Dictionary<string, object>>();
            return new DZResults { Songs = arr("tracks").Select(x => ToTrack(x)).ToList(), Artists = arr("artists").Select(ToArtist).Where(x => x != null).ToList(), Albums = arr("albums").Select(ToAlbum).Where(x => x != null).ToList() };
        }
        public static async Task<List<Track>> AlbumTracks(int id)
        {
            var a = await Get("album/" + id);
            var fb = new Dictionary<string, object> { { "id", a.L("id") }, { "title", a.S("title") }, { "cover_big", a.S("cover_big") }, { "cover_xl", a.S("cover_xl") }, { "release_date", a.S("release_date") } };
            return (a.O("tracks") != null ? a.O("tracks").A("data") : new List<Dictionary<string, object>>()).Select(x => ToTrack(x, fb)).ToList();
        }
        public static async Task<List<Track>> ArtistTop(int id) { return (await Get("artist/" + id + "/top", "limit=50")).A("data").Select(x => ToTrack(x)).ToList(); }
        public static async Task<List<DZAlbum>> ArtistAlbums(int id) { return (await Get("artist/" + id + "/albums", "limit=30")).A("data").Select(ToAlbum).Where(x => x != null).ToList(); }
    }
}
