using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
namespace BlueBerry
{
    public class OpEntry
    {
        public Guid Id; public string TrackId = "", Title = "", Artist = "", Album = ""; public int Year; public double Duration; public string Cover;
        public Dictionary<string, object> ToDict() { return new Dictionary<string, object> { { "id", Id }, { "t", TrackId }, { "title", Title }, { "artist", Artist }, { "album", Album }, { "year", Year }, { "dur", Duration }, { "cover", Cover } }; }
        public static OpEntry From(Dictionary<string, object> d) { return new OpEntry { Id = Guid.Parse(d.S("id")), TrackId = d.S("t") ?? "", Title = d.S("title") ?? "", Artist = d.S("artist") ?? "", Album = d.S("album") ?? "", Year = d.I("year") ?? 0, Duration = d.D("dur") ?? 0, Cover = d.S("cover") }; }
    }
    public class SyncOp
    {
        public Guid Id = Guid.NewGuid(); public string Kind = ""; public Guid PlaylistId; public string Name;
        public List<OpEntry> Entries; public List<Guid> EntryIds; public Guid? AfterId; public bool Initial;
        public Dictionary<string, object> ToDict()
        {
            return new Dictionary<string, object> { { "id", Id }, { "kind", Kind }, { "pid", PlaylistId }, { "name", Name }, { "initial", Initial }, { "after", AfterId.HasValue ? (object)AfterId.Value.ToString() : null },
                { "entries", Entries == null ? null : Entries.Select(e => e.ToDict()).ToList() }, { "eids", EntryIds == null ? null : EntryIds.Select(g => g.ToString()).ToList() } };
        }
        public static SyncOp From(Dictionary<string, object> d)
        {
            var o = new SyncOp { Id = Guid.Parse(d.S("id")), Kind = d.S("kind"), PlaylistId = Guid.Parse(d.S("pid")), Name = d.S("name"), Initial = d.B("initial") ?? false };
            if (d.S("after") != null) o.AfterId = Guid.Parse(d.S("after"));
            if (d.Raw("entries") != null) o.Entries = d.A("entries").Select(OpEntry.From).ToList();
            if (d.Raw("eids") != null) o.EntryIds = d.Raw("eids").Select(x => Guid.Parse((string)x)).ToList();
            return o;
        }
    }

    /// Keeps this device's playlists and the account's playlists in step (port of SyncEngine.swift).
    public sealed class SyncEngine
    {
        public static readonly SyncEngine I = new SyncEngine();
        public const string EnabledKey = "syncEnabled";
        public int Used, MaxSongs = 500, PlaylistCount, Pending; public bool Busy; public DateTime? LastSync; public string LastError; public long LibraryVersion;
        public event Action Changed; public event Action<string, string> Alert;

        string userId; List<SyncOp> ops = new List<SyncOp>();
        bool flushing, syncing, retryScheduled, topUpNeeded, rerun; int activity; Guid? inflight;
        Library lib { get { return Library.I; } }

        public bool WantsSync { get { return Plat.I.GetSetting(EnabledKey) == "1"; } }
        public bool IsActive { get { return WantsSync && Account.I.IsSignedIn; } }
        void Raise() { var c = Changed; if (c != null) c(); }
        void Warn(string t, string m) { var a = Alert; if (a != null) a(t, m); }

        SyncEngine() { }
        public void Load()
        {
            try
            {
                var t = Plat.I.ReadText("sync-state.json");
                if (t != null)
                {
                    var d = (Dictionary<string, object>)Json.Parse(t);
                    userId = d.S("user"); LibraryVersion = d.L("lib") ?? 0; ops = d.A("ops").Select(SyncOp.From).ToList();
                    if (d.L("last").HasValue) LastSync = new DateTime(d.L("last").Value, DateTimeKind.Utc);
                }
            }
            catch { }
            Pending = ops.Count;
            Used = int.Parse(Plat.I.GetSetting("sync.used") ?? "0"); MaxSongs = int.Parse(Plat.I.GetSetting("sync.max") ?? "500"); PlaylistCount = int.Parse(Plat.I.GetSetting("sync.playlists") ?? "0");
        }
        void Commit()
        {
            Pending = ops.Count;
            try { Plat.I.WriteText("sync-state.json", Json.Write(new Dictionary<string, object> { { "user", userId }, { "lib", LibraryVersion }, { "last", LastSync.HasValue ? (object)LastSync.Value.Ticks : null }, { "ops", ops.Select(o => o.ToDict()).ToList() } })); } catch { }
            Raise();
        }
        void Begin() { activity++; Busy = true; Raise(); }
        void End() { activity = Math.Max(0, activity - 1); Busy = activity > 0; Raise(); }

        public void AccountDidChange()
        {
            var uid = Account.I.UserId;
            if (uid != null)
            {
                if (userId != null && userId != uid) ResetLinks();
                userId = uid; Commit();
                if (IsActive) { var _ = SyncNow(); }
            }
        }
        void ResetLinks() { ops.Clear(); LibraryVersion = 0; LastSync = null; lib.UnlinkAll(); Commit(); }

        public async Task SetEnabled(bool on) { Plat.I.SetSetting(EnabledKey, on ? "1" : "0"); Raise(); if (on) await SyncNow(); }

        public void Record(SyncOp op) { ops.Add(op); Commit(); if (IsActive) { var _ = Flush(); } }

        public static OpEntry OpEntryFor(PlaylistEntry e)
        {
            if (!e.TrackId.StartsWith("dz:")) return null; var t = OnlineStore.Lookup(e.TrackId); if (t == null) return null;
            return new OpEntry { Id = e.Id, TrackId = e.TrackId, Title = t.Title, Artist = t.Artist, Album = t.Album, Year = t.Year, Duration = t.Duration, Cover = t.Cover };
        }

        public HashSet<Guid> CancelPendingAdds(Guid pid, HashSet<Guid> ids)
        {
            var cancelled = new HashSet<Guid>(); if (ids.Count == 0) return cancelled;
            for (int i = ops.Count - 1; i >= 0; i--)
            {
                var op = ops[i];
                if (op.Kind != "add" || op.PlaylistId != pid || (inflight.HasValue && op.Id == inflight.Value) || op.Entries == null) continue;
                var hit = op.Entries.Where(e => ids.Contains(e.Id)).Select(e => e.Id).ToList(); if (hit.Count == 0) continue;
                op.Entries.RemoveAll(e => ids.Contains(e.Id)); foreach (var h in hit) cancelled.Add(h);
                if (op.Entries.Count == 0) ops.RemoveAt(i);
            }
            if (cancelled.Count > 0) { ops.RemoveAll(op => op.Kind == "move" && op.PlaylistId == pid && op.EntryIds != null && op.EntryIds.Any(g => cancelled.Contains(g))); Commit(); }
            return cancelled;
        }

        public string LimitMessage(int adding)
        {
            if (!IsActive) return null;
            int adds = ops.Where(o => o.Kind == "add").Sum(o => o.Entries == null ? 0 : o.Entries.Count);
            int rem = ops.Where(o => o.Kind == "remove").Sum(o => o.EntryIds == null ? 0 : o.EntryIds.Count);
            if (Used + adds - rem + adding > MaxSongs) return "Your synced library can hold " + MaxSongs + " songs on your current membership. Remove some songs from your playlists to add more.";
            return null;
        }
        HashSet<Guid> PendingRemoveIds(Guid pid) { var s = new HashSet<Guid>(); foreach (var o in ops) if (o.Kind == "remove" && o.PlaylistId == pid && o.EntryIds != null) foreach (var g in o.EntryIds) s.Add(g); return s; }
        bool HasPending(string kind, Guid pid) { return ops.Any(o => o.Kind == kind && o.PlaylistId == pid); }

        // ---------- pushing ----------
        public async Task Flush()
        {
            if (!IsActive || flushing) return;
            flushing = true; Begin();
            try
            {
                while (true)
                {
                    while (ops.Count > 0)
                    {
                        if (!IsActive) return;
                        var op = ops[0]; inflight = op.Id;
                        try { await Send(op); inflight = null; ops.RemoveAll(o => o.Id == op.Id); Commit(); }
                        catch (BackendException e)
                        {
                            inflight = null;
                            if (e.Kind == BackendException.K.Offline) { LastError = "Offline"; ScheduleRetry(); return; }
                            if (e.Kind == BackendException.K.NotSignedIn) { LastError = "Sign in again to keep syncing."; return; }
                            LastError = e.Message;
                            if (e.IsPermanent) { ops.RemoveAll(o => o.Id == op.Id); Commit(); lib.Update(op.PlaylistId, p => p.SongsVersion = 0); }
                            else { ScheduleRetry(); return; }
                        }
                        catch (Exception e) { inflight = null; LastError = e.Message; ScheduleRetry(); return; }
                    }
                    if (topUpNeeded) { topUpNeeded = false; if (QueueMissing()) continue; }
                    break;
                }
                LastError = null;
            }
            finally { flushing = false; End(); }
        }
        void ScheduleRetry()
        {
            if (retryScheduled) return; retryScheduled = true;
            var _ = Task.Run(async () => { await Task.Delay(30000); retryScheduled = false; await Flush(); });
        }

        async Task Send(SyncOp op)
        {
            var a = Account.I; var pid = op.PlaylistId.ToString(); Dictionary<string, object> r;
            switch (op.Kind)
            {
                case "create": r = await a.Rpc("create_playlist", new Dictionary<string, object> { { "p_id", pid }, { "p_name", op.Name ?? "" } }); break;
                case "rename": r = await a.Rpc("rename_playlist", new Dictionary<string, object> { { "p_id", pid }, { "p_name", op.Name ?? "" } }); break;
                case "delete": r = await a.Rpc("delete_playlist", new Dictionary<string, object> { { "p_id", pid } }); break;
                case "add":
                    var list = (op.Entries ?? new List<OpEntry>()).Select(e => new Dictionary<string, object> { { "entry_id", e.Id.ToString() }, { "track_key", e.TrackId }, { "title", e.Title }, { "artist", e.Artist }, { "album", e.Album }, { "year", e.Year }, { "duration", e.Duration }, { "cover_url", e.Cover ?? "" } }).ToList();
                    r = await a.Rpc("add_songs", new Dictionary<string, object> { { "p_playlist_id", pid }, { "p_songs", list } }); break;
                case "remove": r = await a.Rpc("remove_songs", new Dictionary<string, object> { { "p_playlist_id", pid }, { "p_entry_ids", (op.EntryIds ?? new List<Guid>()).Select(g => g.ToString()).ToList() } }); break;
                case "move":
                    if (op.EntryIds == null || op.EntryIds.Count == 0) return;
                    r = await a.Rpc("move_song", new Dictionary<string, object> { { "p_playlist_id", pid }, { "p_entry_id", op.EntryIds[0].ToString() }, { "p_after_entry_id", op.AfterId.HasValue ? (object)op.AfterId.Value.ToString() : null } }); break;
                default: return;
            }
            IngestStatus(r);
            if (r.B("ok") == true) await HandleSuccess(op, r); else await HandleFailure(op, r);
        }

        async Task HandleSuccess(SyncOp op, Dictionary<string, object> r)
        {
            var v = r.L("library_version"); if (v.HasValue && v.Value == LibraryVersion + 1) LibraryVersion = v.Value;
            var header = r.O("playlist");
            switch (op.Kind)
            {
                case "create": if (header != null) ApplyHeader(header); if (op.Initial) await FinishInitial(op.PlaylistId, header != null ? (header.I("song_count") ?? 0) : 0); break;
                case "rename": if (header != null) ApplyHeader(header); break;
                case "delete": topUpNeeded = true; break;
                case "add":
                    ApplySongs(r.A("songs"), op.PlaylistId, header);
                    var rej = new List<Guid>(); var rr = r.Raw("rejected");
                    if (rr != null) foreach (var x in rr) { Guid g; if (Guid.TryParse(x as string, out g)) rej.Add(g); }
                    if (rej.Count > 0) HandleRejected(rej, op);
                    break;
                case "remove": ApplySongs(r.A("songs"), op.PlaylistId, header); topUpNeeded = true; break;
                case "move": ApplySongs(r.A("songs"), op.PlaylistId, header); break;
            }
        }
        async Task HandleFailure(SyncOp op, Dictionary<string, object> r)
        {
            var err = r.S("error") ?? "unknown";
            switch (err)
            {
                case "name_taken":
                    Guid rid;
                    if (op.Kind == "create" && Guid.TryParse(r.S("existing_id"), out rid)) await Adopt(op.PlaylistId, rid, op.Initial);
                    else if (op.Kind == "rename") { var cur = r.S("current_name"); if (cur != null) lib.Update(op.PlaylistId, p => p.Name = cur); Warn("Name Already Used", "You already have a playlist with that name."); }
                    break;
                case "not_found": if (op.Kind != "delete") await ResolveMissing(op.PlaylistId); break;
                case "playlist_limit": lib.Unlink(op.PlaylistId); Warn("Playlist Limit", "You can\u2019t sync more playlists on your current membership. This playlist stays on this device."); break;
                case "not_signed_in": LastError = "Sign in again to keep syncing."; break;
                default: LastError = "Couldn\u2019t sync a change (" + err + ")."; break;
            }
        }
        void HandleRejected(List<Guid> ids, SyncOp op)
        {
            var set = new HashSet<Guid>(ids);
            if (op.Initial) Warn("Library Full", "Your synced library can hold " + MaxSongs + " songs. Some songs weren\u2019t synced and stay on this device only.");
            else { lib.Update(op.PlaylistId, p => p.Entries.RemoveAll(e => set.Contains(e.Id))); Warn("Library Full", "Your synced library can hold " + MaxSongs + " songs on your current membership. Remove some songs to add more."); }
        }
        async Task ResolveMissing(Guid pid)
        {
            var r = await Account.I.Rpc("get_playlist_changes", new Dictionary<string, object> { { "p_playlist_id", pid.ToString() }, { "p_info_version", 0 }, { "p_songs_version", 0 } });
            if (r.B("deleted") == true) { lib.RemoveLocally(pid); ops.RemoveAll(o => o.PlaylistId == pid); }
            else if (r.S("error") == "not_found") { lib.Unlink(pid); ops.RemoveAll(o => o.PlaylistId == pid); }
            Commit();
        }

        // ---------- first upload / merge ----------
        void QueueUnlinked()
        {
            foreach (var p in lib.Playlists.ToList().Where(x => !x.Linked))
            {
                lib.Update(p.Id, x => { x.Linked = true; x.SongsVersion = 0; x.InfoVersion = 0; x.BigVersion = 0; });
                ops.Add(new SyncOp { Kind = "create", PlaylistId = p.Id, Name = p.Name, Initial = true });
            }
            Commit();
        }
        async Task Adopt(Guid lid, Guid rid, bool initial)
        {
            if (lib.Find(lid) == null) return;
            foreach (var o in ops) if (o.PlaylistId == lid) o.PlaylistId = rid;
            lib.Reassign(lid, rid); lib.Update(rid, p => { p.Linked = true; p.SongsVersion = 0; p.InfoVersion = 0; }); Commit();
            if (initial) await FinishInitial(rid, 1);
        }
        async Task FinishInitial(Guid pid, int serverCount)
        {
            if (lib.Find(pid) == null) return;
            if (serverCount > 0)
            {
                var r = await Account.I.Rpc("get_playlist_changes", new Dictionary<string, object> { { "p_playlist_id", pid.ToString() }, { "p_info_version", 0 }, { "p_songs_version", 0 } });
                if (r.B("ok") == true)
                {
                    var songs = r.A("songs"); IngestTracks(songs);
                    var counts = new Dictionary<string, int>();
                    foreach (var s in songs) if (s.B("is_deleted") != true && s.S("track_key") != null) { int c; counts.TryGetValue(s.S("track_key"), out c); counts[s.S("track_key")] = c + 1; }
                    lib.Update(pid, p =>
                    {
                        p.Entries.RemoveAll(e => { if (e.Deleted || e.Version != 0 || !e.TrackId.StartsWith("dz:")) return false; int c; if (counts.TryGetValue(e.TrackId, out c) && c > 0) { counts[e.TrackId] = c - 1; return true; } return false; });
                        Merge(songs, p, new HashSet<Guid>());
                        var h = r.O("playlist");
                        if (h != null)
                        {
                            p.SongsVersion = h.L("songs_version") ?? p.SongsVersion; p.InfoVersion = Math.Max(p.InfoVersion, h.L("info_version") ?? 0); p.BigVersion = Math.Max(p.BigVersion, h.L("big_version") ?? 0);
                            p.RemoteSongsVersion = h.L("songs_version") ?? 0; p.RemoteCount = h.I("song_count"); if (!string.IsNullOrEmpty(h.S("name"))) p.Name = h.S("name");
                        }
                        long top = p.Entries.Where(e => e.Version > 0).Select(e => e.Sort).DefaultIfEmpty(0).Max(); long k = 0;
                        foreach (var e in p.Entries.Where(e => e.Version == 0 && !e.Deleted).OrderBy(e => e.Sort).ToList()) { k++; e.Sort = top + k * PlaylistEntry.Gap; }
                    });
                }
            }
            EnqueueInitialAdds(pid);
        }
        bool QueueMissing()
        {
            var covered = new HashSet<Guid>(); int pa = 0, pr = 0;
            foreach (var o in ops) { if (o.Kind == "add" && o.Entries != null) { foreach (var e in o.Entries) covered.Add(e.Id); pa += o.Entries.Count; } else if (o.Kind == "remove" && o.EntryIds != null) pr += o.EntryIds.Count; }
            int room = MaxSongs - Used - pa + pr; bool queued = false;
            foreach (var p in lib.Playlists.ToList())
            {
                if (!p.Linked || room <= 0) continue;
                var oes = p.Live().Where(e => e.Version == 0 && e.TrackId.StartsWith("dz:") && !covered.Contains(e.Id)).Select(OpEntryFor).Where(x => x != null).Take(room).ToList();
                for (int i = 0; i < oes.Count; i += 100) { ops.Add(new SyncOp { Kind = "add", PlaylistId = p.Id, Entries = oes.Skip(i).Take(100).ToList(), Initial = true }); queued = true; }
                room -= oes.Count;
            }
            if (queued) Commit(); return queued;
        }
        public int WaitingForRoom
        {
            get { if (!IsActive || ops.Count > 0) return 0; return lib.Playlists.Where(p => p.Linked).Sum(p => p.Live().Count(e => e.Version == 0 && e.TrackId.StartsWith("dz:"))); }
        }
        void EnqueueInitialAdds(Guid pid)
        {
            var p = lib.Find(pid); if (p == null) return;
            var covered = new HashSet<Guid>(); foreach (var o in ops) if (o.Kind == "add" && o.PlaylistId == pid && o.Entries != null) foreach (var e in o.Entries) covered.Add(e.Id);
            var oes = p.Live().Where(e => e.Version == 0 && e.TrackId.StartsWith("dz:") && !covered.Contains(e.Id)).Select(OpEntryFor).Where(x => x != null).ToList();
            for (int i = 0; i < oes.Count; i += 100) ops.Add(new SyncOp { Kind = "add", PlaylistId = pid, Entries = oes.Skip(i).Take(100).ToList(), Initial = true });
            Commit();
        }

        // ---------- pulling ----------
        public async Task SyncNow()
        {
            if (!IsActive) return;
            if (syncing) { rerun = true; return; }
            syncing = true; Begin();
            try
            {
                QueueUnlinked(); await Flush();
                if (QueueMissing()) await Flush();
                int w = 0; while (flushing && w < 50) { await Task.Delay(200); w++; }
                if (ops.Count > 0) return;
                try
                {
                    var r = await Account.I.Rpc("get_library_changes", new Dictionary<string, object> { { "p_since", LibraryVersion } });
                    IngestStatus(r);
                    if (r.B("ok") != true) { LastError = "Couldn\u2019t sync (" + (r.S("error") ?? "error") + ")."; return; }
                    ApplyLibrary(r); LastError = null;
                }
                catch (BackendException e) { Report(e); }
                catch (Exception e) { LastError = e.Message; }
            }
            finally { syncing = false; End(); if (rerun) { rerun = false; var _ = SyncNow(); } }
        }
        void Report(BackendException e)
        {
            if (e.Kind == BackendException.K.Offline) LastError = "Offline"; else if (e.Kind == BackendException.K.NotSignedIn) LastError = "Sign in again to keep syncing."; else LastError = e.Message;
        }
        void ApplyLibrary(Dictionary<string, object> r)
        {
            foreach (var h in r.A("playlists"))
            {
                Guid id; if (!Guid.TryParse(h.S("id"), out id)) continue;
                if (h.B("is_deleted") == true) { if (lib.Find(id) != null) lib.RemoveLocally(id); continue; }
                var name = h.S("name") ?? ""; long info = h.L("info_version") ?? 0, big = h.L("big_version") ?? 0, sv = h.L("songs_version") ?? 0; int? count = h.I("song_count");
                if (lib.Find(id) != null)
                {
                    bool renamePending = HasPending("rename", id);
                    lib.Update(id, p => { p.Linked = true; if (info > p.InfoVersion && name.Length > 0 && !renamePending) p.Name = name; p.InfoVersion = Math.Max(p.InfoVersion, info); p.BigVersion = Math.Max(p.BigVersion, big); p.RemoteSongsVersion = sv; p.RemoteCount = count; });
                }
                else lib.InsertRemote(new Playlist { Id = id, Name = name, Linked = true, InfoVersion = info, BigVersion = big, RemoteSongsVersion = sv, RemoteCount = count });
            }
            LibraryVersion = r.L("library_version") ?? LibraryVersion; LastSync = DateTime.UtcNow; Commit();
        }

        public async Task PullPlaylist(Guid id)
        {
            var p0 = lib.Find(id); if (!IsActive || p0 == null || !p0.Linked) return;
            await Flush();
            if (ops.Any(o => o.PlaylistId == id)) return;
            var p = lib.Find(id); if (p == null) return;
            try
            {
                var r = await Account.I.Rpc("get_playlist_changes", new Dictionary<string, object> { { "p_playlist_id", id.ToString() }, { "p_info_version", p.InfoVersion }, { "p_songs_version", p.SongsVersion } });
                if (r.B("ok") != true) { if (r.S("error") == "not_found") await ResolveMissing(id); return; }
                if (r.B("deleted") == true) { lib.RemoveLocally(id); return; }
                var songs = r.A("songs"); IngestTracks(songs); bool reset = r.B("reset") == true; var prot = PendingRemoveIds(id);
                lib.Update(id, pl =>
                {
                    if (reset) pl.Entries.RemoveAll(e => e.Version > 0);
                    var info = r.O("info"); if (info != null && !string.IsNullOrEmpty(info.S("name"))) pl.Name = info.S("name");
                    Merge(songs, pl, prot);
                    var h = r.O("playlist");
                    if (h != null) { pl.SongsVersion = h.L("songs_version") ?? pl.SongsVersion; pl.InfoVersion = Math.Max(pl.InfoVersion, h.L("info_version") ?? 0); pl.BigVersion = Math.Max(pl.BigVersion, h.L("big_version") ?? 0); pl.RemoteSongsVersion = h.L("songs_version") ?? 0; pl.RemoteCount = h.I("song_count"); }
                });
                LastError = null; Raise();
            }
            catch (BackendException e) { Report(e); Raise(); }
            catch (Exception e) { LastError = e.Message; Raise(); }
        }

        static void Merge(List<Dictionary<string, object>> songs, Playlist p, HashSet<Guid> prot)
        {
            var index = new Dictionary<Guid, int>(); for (int i = 0; i < p.Entries.Count; i++) index[p.Entries[i].Id] = i;
            foreach (var s in songs)
            {
                Guid id; if (!Guid.TryParse(s.S("id"), out id)) continue;
                long version = s.L("version") ?? 0, sort = s.L("sort_order") ?? 0; bool del = s.B("is_deleted") ?? false; int i;
                if (index.TryGetValue(id, out i))
                {
                    var e = p.Entries[i];
                    if (del) { e.Deleted = true; e.TrackId = ""; }
                    else { if (e.Deleted && prot.Contains(id)) continue; e.Deleted = false; if (s.S("track_key") != null) e.TrackId = s.S("track_key"); if (s.I("dup_index").HasValue) e.Dup = s.I("dup_index").Value; }
                    e.Sort = sort; e.Version = version;
                }
                else { index[id] = p.Entries.Count; p.Entries.Add(new PlaylistEntry { Id = id, TrackId = del ? "" : (s.S("track_key") ?? ""), Sort = sort, Dup = s.I("dup_index") ?? 0, Version = version, Deleted = del }); }
            }
        }
        void ApplySongs(List<Dictionary<string, object>> songs, Guid pid, Dictionary<string, object> header)
        {
            if (lib.Find(pid) == null) return; IngestTracks(songs); var prot = PendingRemoveIds(pid);
            lib.Update(pid, p => { Merge(songs, p, prot); if (header != null) { long sv = header.L("songs_version") ?? 0; if (sv == p.SongsVersion + 1 || sv == p.SongsVersion) p.SongsVersion = sv; } });
            if (header != null) ApplyHeader(header);
        }
        void ApplyHeader(Dictionary<string, object> h)
        {
            Guid id; if (!Guid.TryParse(h.S("id"), out id)) return;
            lib.Update(id, p => { p.BigVersion = Math.Max(p.BigVersion, h.L("big_version") ?? 0); p.InfoVersion = Math.Max(p.InfoVersion, h.L("info_version") ?? 0); p.RemoteSongsVersion = h.L("songs_version") ?? p.RemoteSongsVersion; p.RemoteCount = h.I("song_count"); });
        }
        void IngestTracks(List<Dictionary<string, object>> songs)
        {
            var items = new List<Track>();
            foreach (var s in songs) { if (s.B("is_deleted") == true) continue; var k = s.S("track_key"); if (string.IsNullOrEmpty(k)) continue; items.Add(new Track { Id = k, Title = s.S("title") ?? "", Artist = s.S("artist") ?? "", Album = s.S("album") ?? "", Year = s.I("year") ?? 0, Duration = s.D("duration") ?? 0, Cover = string.IsNullOrEmpty(s.S("cover_url")) ? null : s.S("cover_url") }); }
            if (items.Count > 0) OnlineStore.RememberRemote(items);
        }
        void IngestStatus(Dictionary<string, object> r)
        {
            var st = r.O("status"); if (st == null) return;
            Used = st.I("used_songs") ?? Used; MaxSongs = st.I("max_songs") ?? MaxSongs; PlaylistCount = st.I("playlists") ?? PlaylistCount;
            Plat.I.SetSetting("sync.used", Used.ToString()); Plat.I.SetSetting("sync.max", MaxSongs.ToString()); Plat.I.SetSetting("sync.playlists", PlaylistCount.ToString());
        }
    }
}
