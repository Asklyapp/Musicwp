using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
namespace BlueBerry
{
    public static class Backend
    {
        public const string BaseUrl = "https://bzlbyagjpblzgeiixyud.supabase.co";
        public const string AnonKey = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpc3MiOiJzdXBhYmFzZSIsInJlZiI6ImJ6bGJ5YWdqcGJsemdlaWl4eXVkIiwicm9sZSI6ImFub24iLCJpYXQiOjE3NzMzMDEwMTYsImV4cCI6MjA4ODg3NzAxNn0.HJp0_O2jf286nFwaQwecn0M1OIuNu9TDz_S3RBwXDZM";
    }

    public class BackendException : Exception
    {
        public enum K { Offline, NotSignedIn, Message, Server }
        public K Kind; public int Status; public string Code = "";
        public BackendException(K k, string m, int status = 0, string code = "") : base(m) { Kind = k; Status = status; Code = code; }
        public bool IsPermanent { get { return Kind == K.Server && Status >= 400 && Status <= 499 && (Code.StartsWith("22") || Code.StartsWith("23")); } }
    }

    public class Session { public string AccessToken, RefreshToken, UserId, Email; public DateTime ExpiresAt; }

    public sealed class Account
    {
        public static readonly Account I = new Account();
        public static HttpMessageHandler TestHandler;
        static HttpClient http;
        public Session S; public string Name = ""; public bool LyricsWriter;
        public event Action Changed;
        Task refreshTask;
        public bool IsSignedIn { get { return S != null; } }
        public string Email { get { return S != null ? S.Email : ""; } }
        public string UserId { get { return S != null ? S.UserId : null; } }

        Account() { }
        public void Load()
        {
            Name = Plat.I.GetSetting("acct.name") ?? "";
            try
            {
                var t = Plat.I.GetSecret("session");
                if (t != null)
                {
                    var d = (Dictionary<string, object>)Json.Parse(t);
                    S = new Session { AccessToken = d.S("at"), RefreshToken = d.S("rt"), UserId = d.S("uid"), Email = d.S("email"), ExpiresAt = new DateTime(d.L("exp") ?? 0, DateTimeKind.Utc) };
                }
            }
            catch { S = null; }
        }
        void Raise() { var c = Changed; if (c != null) c(); }

        static HttpClient Http() { if (http == null) { http = TestHandler != null ? new HttpClient(TestHandler) : new HttpClient(); http.Timeout = TimeSpan.FromSeconds(20); } return http; }

        async Task<Tuple<string, int>> Send(string path, string method, object body, string token)
        {
            var req = new HttpRequestMessage(new HttpMethod(method), Backend.BaseUrl + path);
            req.Headers.TryAddWithoutValidation("apikey", Backend.AnonKey);
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + (token ?? Backend.AnonKey));
            if (body != null) req.Content = new StringContent(Json.Write(body), Encoding.UTF8, "application/json");
            try
            {
                var r = await Http().SendAsync(req).ConfigureAwait(false);
                var s = await r.Content.ReadAsStringAsync().ConfigureAwait(false);
                return Tuple.Create(s, (int)r.StatusCode);
            }
            catch (HttpRequestException) { throw new BackendException(BackendException.K.Offline, "You\u2019re offline. Try again when you\u2019re connected."); }
            catch (TaskCanceledException) { throw new BackendException(BackendException.K.Offline, "You\u2019re offline. Try again when you\u2019re connected."); }
        }

        static Dictionary<string, object> Obj(string s) { try { return Json.Parse(s) as Dictionary<string, object>; } catch { return null; } }

        static string ErrorText(string s)
        {
            var o = Obj(s);
            if (o != null) foreach (var k in new[] { "msg", "error_description", "message", "error" }) { var v = o.S(k); if (!string.IsNullOrEmpty(v)) return Friendly(v); }
            return "Something went wrong. Please try again.";
        }
        static string Friendly(string s)
        {
            var l = s.ToLowerInvariant();
            if (l.Contains("invalid login")) return "Incorrect email or password.";
            if (l.Contains("already registered") || l.Contains("already been registered")) return "An account with this email already exists.";
            if (l.Contains("email not confirmed")) return "Please confirm your email first. Check your inbox.";
            if (l.Contains("password") && l.Contains("at least")) return "Your password is too short.";
            if (l.Contains("rate limit") || l.Contains("too many")) return "Too many attempts. Please wait a moment.";
            if (l.Contains("at least 13") || l.Contains("database error saving new user")) return "You must be at least 13 years old to create an account.";
            return s;
        }

        Session Parse(Dictionary<string, object> o)
        {
            var at = o.S("access_token"); var rt = o.S("refresh_token"); var u = o.O("user");
            if (at == null || rt == null || u == null || u.S("id") == null) return null;
            DateTime exp;
            if (o.L("expires_at").HasValue) exp = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(o.L("expires_at").Value);
            else if (o.L("expires_in").HasValue) exp = DateTime.UtcNow.AddSeconds(o.L("expires_in").Value);
            else exp = DateTime.UtcNow.AddSeconds(3000);
            return new Session { AccessToken = at, RefreshToken = rt, UserId = u.S("id"), Email = u.S("email") ?? "", ExpiresAt = exp };
        }

        /// true = signed in, false = the server wants the email confirmed first.
        public async Task<bool> SignUp(string email, string password, string name, DateTime birth)
        {
            var body = new Dictionary<string, object> { { "email", email }, { "password", password }, { "data", new Dictionary<string, object> { { "display_name", name }, { "birth_date", birth.ToString("yyyy-MM-dd") } } } };
            var r = await Send("/auth/v1/signup", "POST", body, null);
            var o = Obj(r.Item1);
            if (r.Item2 < 200 || r.Item2 > 299 || o == null) throw new BackendException(BackendException.K.Message, ErrorText(r.Item1));
            var s = Parse(o); if (s != null) { await Adopt(s); return true; }
            return false;
        }
        public async Task SignIn(string email, string password)
        {
            var r = await Send("/auth/v1/token?grant_type=password", "POST", new Dictionary<string, object> { { "email", email }, { "password", password } }, null);
            var o = Obj(r.Item1); var s = (r.Item2 == 200 && o != null) ? Parse(o) : null;
            if (s == null) throw new BackendException(BackendException.K.Message, ErrorText(r.Item1));
            await Adopt(s);
        }
        public async Task SignOut()
        {
            if (S != null) { try { await Send("/auth/v1/logout", "POST", new Dictionary<string, object>(), S.AccessToken); } catch { } }
            Clear();
        }
        public async Task ChangePassword(string pw)
        {
            var t = await ValidToken();
            var r = await Send("/auth/v1/user", "PUT", new Dictionary<string, object> { { "password", pw } }, t);
            if (r.Item2 < 200 || r.Item2 > 299) throw new BackendException(BackendException.K.Message, ErrorText(r.Item1));
        }
        public async Task DeleteAccount()
        {
            var r = await Rpc("delete_my_account", null);
            if (r.B("ok") != true) throw new BackendException(BackendException.K.Message, "Couldn\u2019t delete the account. Please try again.");
            Clear();
        }
        async Task Adopt(Session s)
        {
            SetSession(s); await RefreshProfile();
            SyncEngine.I.AccountDidChange(); Raise();
        }
        void SetSession(Session s)
        {
            S = s;
            Plat.I.SetSecret("session", Json.Write(new Dictionary<string, object> { { "at", s.AccessToken }, { "rt", s.RefreshToken }, { "uid", s.UserId }, { "email", s.Email }, { "exp", s.ExpiresAt.Ticks } }));
        }
        void Clear()
        {
            S = null; Name = ""; LyricsWriter = false; Plat.I.DeleteSecret("session"); Plat.I.SetSetting("acct.name", "");
            SyncEngine.I.AccountDidChange(); Raise();
        }

        public async Task<string> ValidToken()
        {
            if (S == null) throw new BackendException(BackendException.K.NotSignedIn, "Please sign in again.");
            if ((S.ExpiresAt - DateTime.UtcNow).TotalSeconds < 60) await Refresh();
            if (S == null) throw new BackendException(BackendException.K.NotSignedIn, "Please sign in again.");
            return S.AccessToken;
        }
        Task Refresh() { if (refreshTask == null) refreshTask = DoRefresh(); return refreshTask; }
        async Task DoRefresh()
        {
            try
            {
                if (S == null) throw new BackendException(BackendException.K.NotSignedIn, "Please sign in again.");
                var r = await Send("/auth/v1/token?grant_type=refresh_token", "POST", new Dictionary<string, object> { { "refresh_token", S.RefreshToken } }, null);
                var o = Obj(r.Item1); var n = (r.Item2 == 200 && o != null) ? Parse(o) : null;
                if (n != null) SetSession(n);
                else if (r.Item2 == 400 || r.Item2 == 401 || r.Item2 == 403) { Clear(); throw new BackendException(BackendException.K.NotSignedIn, "Please sign in again."); }
                else throw new BackendException(BackendException.K.Message, ErrorText(r.Item1));
            }
            finally { refreshTask = null; }
        }

        public async Task<Dictionary<string, object>> Rpc(string fn, Dictionary<string, object> body)
        {
            body = body ?? new Dictionary<string, object>();
            var token = await ValidToken();
            var r = await Send("/rest/v1/rpc/" + fn, "POST", body, token);
            if (r.Item2 == 401)
            {
                await Refresh(); token = await ValidToken();
                r = await Send("/rest/v1/rpc/" + fn, "POST", body, token);
                if (r.Item2 == 401) throw new BackendException(BackendException.K.NotSignedIn, "Please sign in again.");
            }
            if (r.Item2 < 200 || r.Item2 > 299)
            {
                var o = Obj(r.Item1);
                throw new BackendException(BackendException.K.Server, o.S("message") ?? ("Server error (" + r.Item2 + ")."), r.Item2, o.S("code") ?? "");
            }
            return Obj(r.Item1) ?? new Dictionary<string, object>();
        }

        public async Task RefreshProfile()
        {
            if (!IsSignedIn) return;
            try
            {
                var o = await Rpc("get_my_profile", null);
                if (o.B("ok") != true) return;
                if (o.S("display_name") != null) Name = o.S("display_name");
                LyricsWriter = o.B("lyrics_writer") ?? false;
                Plat.I.SetSetting("acct.name", Name);
            }
            catch { }
        }
        public async Task UpdateName(string name)
        {
            var n = (name ?? "").Trim(); if (n.Length == 0) throw new BackendException(BackendException.K.Message, "Please enter a name.");
            var o = await Rpc("update_my_profile", new Dictionary<string, object> { { "p_name", n } });
            if (o.B("ok") != true) throw new BackendException(BackendException.K.Message, "Couldn\u2019t save your name. Please try again.");
            Name = o.S("display_name") ?? n; Plat.I.SetSetting("acct.name", Name); Raise();
        }
    }
}
