using System;
using System.IO;
using Windows.Storage;
namespace BlueBerry
{
    public sealed class UwpPlatform : IPlatform
    {
        readonly string dir = ApplicationData.Current.LocalFolder.Path;
        ApplicationDataContainer S { get { return ApplicationData.Current.LocalSettings; } }
        public string GetSecret(string k) { return GetSetting("secret." + k); }
        public void SetSecret(string k, string v) { SetSetting("secret." + k, v); }
        public void DeleteSecret(string k) { S.Values.Remove("secret." + k); }
        public string ReadText(string f) { var p = Path.Combine(dir, f); return File.Exists(p) ? File.ReadAllText(p) : null; }
        public void WriteText(string f, string t) { var p = Path.Combine(dir, f); File.WriteAllText(p + ".tmp", t); if (File.Exists(p)) File.Delete(p); File.Move(p + ".tmp", p); }
        public string GetSetting(string k) { object v; return S.Values.TryGetValue(k, out v) ? v as string : null; }
        public void SetSetting(string k, string v) { if (v == null) S.Values.Remove(k); else S.Values[k] = v; }
    }
}
