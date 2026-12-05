using System;
namespace BlueBerry
{
    /// Everything the shared code needs from the device. The app (UWP) fills this in at start-up.
    public interface IPlatform
    {
        string GetSecret(string key); void SetSecret(string key, string value); void DeleteSecret(string key);
        string ReadText(string file); void WriteText(string file, string text);
        string GetSetting(string key); void SetSetting(string key, string value);
    }
    public static class Plat { public static IPlatform I; }
}
