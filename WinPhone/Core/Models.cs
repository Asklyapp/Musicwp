using System;
using System.Collections.Generic;
using System.Linq;
namespace BlueBerry
{
    public class Track
    {
        public string Id = ""; public string Title = ""; public string Artist = ""; public string Album = "";
        public int Year; public double Duration; public string Cover;
        public bool IsOnline { get { return Id.StartsWith("dz:"); } }
        public Dictionary<string, object> ToDict() { return new Dictionary<string, object> { { "id", Id }, { "title", Title }, { "artist", Artist }, { "album", Album }, { "year", Year }, { "duration", Duration }, { "cover", Cover } }; }
        public static Track From(Dictionary<string, object> d) { return new Track { Id = d.S("id") ?? "", Title = d.S("title") ?? "", Artist = d.S("artist") ?? "", Album = d.S("album") ?? "", Year = d.I("year") ?? 0, Duration = d.D("duration") ?? 0, Cover = d.S("cover") }; }
    }

    /// Details of songs we have seen (so playlists can show titles after a restart or when they come from another device).
    public static class OnlineStore
    {
        static Dictionary<string, Track> known = new Dictionary<string, Track>();
        static bool loaded;
        static void Load()
        {
            if (loaded) return; loaded = true;
            try { var t = Plat.I.ReadText("online.json"); if (t != null) foreach (var o in (List<object>)Json.Parse(t)) { var tr = Track.From((Dictionary<string, object>)o); known[tr.Id] = tr; } } catch { }
        }
        static void Save() { try { Plat.I.WriteText("online.json", Json.Write(known.Values.Select(t => t.ToDict()).ToList())); } catch { } }
        public static void Remember(Track t) { Load(); if (t.IsOnline && !known.ContainsKey(t.Id)) { known[t.Id] = t; Save(); } }
        public static Track Lookup(string id) { Load(); Track t; return known.TryGetValue(id ?? "", out t) ? t : null; }
        public static void RememberRemote(IEnumerable<Track> items) { Load(); bool ch = false; foreach (var t in items) if (!known.ContainsKey(t.Id)) { known[t.Id] = t; ch = true; } if (ch) Save(); }
    }

    public class PlaylistEntry
    {
        public const long Gap = 1024;
        public Guid Id = Guid.NewGuid(); public string TrackId = ""; public long Sort; public int Dup; public long Version; public bool Deleted;
        public Dictionary<string, object> ToDict() { return new Dictionary<string, object> { { "id", Id }, { "t", TrackId }, { "s", Sort }, { "d", Dup }, { "v", Version }, { "x", Deleted } }; }
        public static PlaylistEntry From(Dictionary<string, object> d) { return new PlaylistEntry { Id = Guid.Parse(d.S("id")), TrackId = d.S("t") ?? "", Sort = d.L("s") ?? 0, Dup = d.I("d") ?? 0, Version = d.L("v") ?? 0, Deleted = d.B("x") ?? false }; }
    }

    public class Playlist
    {
        public Guid Id = Guid.NewGuid(); public string Name = ""; public List<PlaylistEntry> Entries = new List<PlaylistEntry>();
        public bool Linked; public long BigVersion, InfoVersion, SongsVersion, RemoteSongsVersion; public int? RemoteCount;
        public List<PlaylistEntry> Live() { return Entries.Where(e => !e.Deleted).OrderBy(e => e.Sort).ThenBy(e => e.Id.ToString()).ToList(); }
        public int LiveCount { get { return Entries.Count(e => !e.Deleted); } }
        public int DisplayCount { get { if (Linked && RemoteSongsVersion > SongsVersion && RemoteCount.HasValue) return RemoteCount.Value; return LiveCount; } }
        public static string Key(string s) { return string.Join(" ", (s ?? "").Split(new char[] { ' ', '\t', '\n' }, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant(); }
        public Dictionary<string, object> ToDict()
        {
            return new Dictionary<string, object> { { "id", Id }, { "name", Name }, { "entries", Entries.Select(e => e.ToDict()).ToList() }, { "linked", Linked },
                { "big", BigVersion }, { "info", InfoVersion }, { "songs", SongsVersion }, { "rsongs", RemoteSongsVersion }, { "rcount", RemoteCount } };
        }
        public static Playlist From(Dictionary<string, object> d)
        {
            var p = new Playlist { Id = Guid.Parse(d.S("id")), Name = d.S("name") ?? "", Linked = d.B("linked") ?? false, BigVersion = d.L("big") ?? 0, InfoVersion = d.L("info") ?? 0, SongsVersion = d.L("songs") ?? 0, RemoteSongsVersion = d.L("rsongs") ?? 0, RemoteCount = d.I("rcount") };
            foreach (var e in d.A("entries")) p.Entries.Add(PlaylistEntry.From(e));
            return p;
        }
    }

    public class PlaylistException : Exception { public PlaylistException(string m) : base(m) { } }

    public sealed class Library
    {
        public static readonly Library I = new Library();
        public List<Playlist> Playlists = new List<Playlist>();
        public event Action Changed;
        Library() { }
        public void Load()
        {
            try { var t = Plat.I.ReadText("library.json"); if (t != null) foreach (var o in (List<object>)Json.Parse(t)) Playlists.Add(Playlist.From((Dictionary<string, object>)o)); } catch { }
        }
        public void Save() { try { Plat.I.WriteText("library.json", Json.Write(Playlists.Select(p => p.ToDict()).ToList())); } catch { } }
        public void Notify() { Save(); var c = Changed; if (c != null) c(); }

        public Playlist Find(Guid id) { return Playlists.FirstOrDefault(p => p.Id == id); }
        public void Update(Guid id, Action<Playlist> body) { var p = Find(id); if (p != null) { body(p); Notify(); } }
        public void InsertRemote(Playlist p) { Playlists.Add(p); Notify(); }
        public void RemoveLocally(Guid id) { Playlists.RemoveAll(p => p.Id == id); Notify(); }
        public void Reassign(Guid from, Guid to)
        {
            if (from == to) return; var p = Find(from); if (p == null) return;
            if (Find(to) != null) { Playlists.Remove(p); Notify(); return; }
            p.Id = to; Notify();
        }
        public void Unlink(Guid id)
        {
            Update(id, p => { p.Linked = false; p.BigVersion = 0; p.InfoVersion = 0; p.SongsVersion = 0; p.RemoteSongsVersion = 0; p.RemoteCount = null; p.Entries.RemoveAll(e => e.Deleted); foreach (var e in p.Entries) e.Version = 0; });
        }
        public void UnlinkAll() { foreach (var p in Playlists.ToList()) Unlink(p.Id); }
        public bool NameTaken(string n, Guid? except = null) { var k = Playlist.Key(n); return Playlists.Any(p => p.Id != except && p.NameKey() == k); }

        public Playlist Create(string name)
        {
            var n = (name ?? "").Trim();
            if (n.Length == 0) throw new PlaylistException("Please enter a name.");
            if (NameTaken(n)) throw new PlaylistException("You already have a playlist with that name. Choose a different name.");
            var p = new Playlist { Name = n };
            if (SyncEngine.I.IsActive) { p.Linked = true; }
            Playlists.Add(p); Notify();
            if (p.Linked) SyncEngine.I.Record(new SyncOp { Kind = "create", PlaylistId = p.Id, Name = p.Name });
            return p;
        }
        public void Rename(Guid id, string name)
        {
            var n = (name ?? "").Trim();
            if (n.Length == 0) throw new PlaylistException("Please enter a name.");
            if (NameTaken(n, id)) throw new PlaylistException("You already have a playlist with that name. Choose a different name.");
            var p = Find(id); if (p == null) return; p.Name = n; Notify();
            if (p.Linked) SyncEngine.I.Record(new SyncOp { Kind = "rename", PlaylistId = id, Name = n });
        }
        public void Delete(Guid id)
        {
            var p = Find(id); if (p == null) return; bool was = p.Linked;
            Playlists.Remove(p); Notify();
            if (was) SyncEngine.I.Record(new SyncOp { Kind = "delete", PlaylistId = id });
        }
        public string Add(Track t, Guid pid)
        {
            OnlineStore.Remember(t);
            var p = Find(pid); if (p == null) return null;
            if (p.Linked && t.IsOnline) { var msg = SyncEngine.I.LimitMessage(1); if (msg != null) return msg; }
            var e = new PlaylistEntry { TrackId = t.Id, Sort = (p.Entries.Count == 0 ? 0 : p.Entries.Max(x => x.Sort)) + PlaylistEntry.Gap };
            p.Entries.Add(e); Notify();
            if (p.Linked) { var oe = SyncEngine.OpEntryFor(e); if (oe != null) SyncEngine.I.Record(new SyncOp { Kind = "add", PlaylistId = pid, Entries = new List<OpEntry> { oe } }); }
            return null;
        }
        public void RemoveEntries(HashSet<Guid> ids, Guid pid)
        {
            var p = Find(pid); if (p == null) return;
            var syncable = new HashSet<Guid>(p.Entries.Where(e => ids.Contains(e.Id) && !e.Deleted && e.TrackId.StartsWith("dz:")).Select(e => e.Id));
            var cancellable = new HashSet<Guid>();
            if (p.Linked) cancellable = SyncEngine.I.CancelPendingAdds(pid, new HashSet<Guid>(p.Entries.Where(e => syncable.Contains(e.Id) && e.Version == 0).Select(e => e.Id)));
            var drop = new HashSet<Guid>(); var tomb = new List<Guid>();
            foreach (var e in p.Entries)
            {
                if (!ids.Contains(e.Id) || e.Deleted) continue;
                if (!p.Linked || !syncable.Contains(e.Id) || cancellable.Contains(e.Id)) drop.Add(e.Id);
                else { e.Deleted = true; e.TrackId = ""; tomb.Add(e.Id); }
            }
            p.Entries.RemoveAll(e => drop.Contains(e.Id)); Notify();
            if (tomb.Count > 0) SyncEngine.I.Record(new SyncOp { Kind = "remove", PlaylistId = pid, EntryIds = tomb });
        }
        public void Move(Guid pid, Guid id, Guid? after)
        {
            var p = Find(pid); if (p == null) return; var k = p.Entries.FirstOrDefault(e => e.Id == id); if (k == null) return;
            var others = p.Live().Where(e => e.Id != id).ToList();
            long? lo = null, hi = null; int at = 0;
            if (after.HasValue)
            {
                int pi = others.FindIndex(e => e.Id == after.Value); if (pi < 0) return;
                lo = others[pi].Sort; at = pi + 1; if (pi + 1 < others.Count) hi = others[pi + 1].Sort;
            }
            else if (others.Count > 0) hi = others[0].Sort;
            if (lo.HasValue && hi.HasValue && hi.Value - lo.Value < 2)
            {
                others.Insert(at, k);
                for (int n = 0; n < others.Count; n++) others[n].Sort = (n + 1) * PlaylistEntry.Gap;
            }
            else if (lo.HasValue && hi.HasValue) k.Sort = lo.Value + (hi.Value - lo.Value) / 2;
            else if (lo.HasValue) k.Sort = lo.Value + PlaylistEntry.Gap;
            else if (hi.HasValue) k.Sort = hi.Value - PlaylistEntry.Gap;
            else k.Sort = PlaylistEntry.Gap;
            Notify();
            if (!p.Linked || !k.TrackId.StartsWith("dz:")) return;
            var live = p.Live(); Guid? prev = null; int j = live.FindIndex(e => e.Id == id) - 1;
            while (j >= 0) { if (live[j].TrackId.StartsWith("dz:")) { prev = live[j].Id; break; } j--; }
            SyncEngine.I.Record(new SyncOp { Kind = "move", PlaylistId = pid, EntryIds = new List<Guid> { id }, AfterId = prev });
        }
    }
    public static class PlaylistExt { public static string NameKey(this Playlist p) { return Playlist.Key(p.Name); } }
}
