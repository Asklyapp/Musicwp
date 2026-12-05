using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
namespace BlueBerry
{
    public static class Json
    {
        public static object Parse(string s) { int i = 0; return Val(s, ref i); }
        static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
        static object Val(string s, ref int i)
        {
            Ws(s, ref i); char c = s[i];
            if (c == '{')
            {
                var d = new Dictionary<string, object>(); i++; Ws(s, ref i);
                if (s[i] == '}') { i++; return d; }
                while (true) { Ws(s, ref i); var k = Str(s, ref i); Ws(s, ref i); i++; d[k] = Val(s, ref i); Ws(s, ref i); if (s[i] == ',') { i++; continue; } i++; return d; }
            }
            if (c == '[')
            {
                var l = new List<object>(); i++; Ws(s, ref i);
                if (s[i] == ']') { i++; return l; }
                while (true) { l.Add(Val(s, ref i)); Ws(s, ref i); if (s[i] == ',') { i++; continue; } i++; return l; }
            }
            if (c == '"') return Str(s, ref i);
            if (string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
            int st = i; bool dbl = false;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) { if (s[i] == '.' || s[i] == 'e' || s[i] == 'E') dbl = true; i++; }
            var t = s.Substring(st, i - st);
            if (!dbl) { long l; if (long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out l)) return l; }
            return double.Parse(t, CultureInfo.InvariantCulture);
        }
        static string Str(string s, ref int i)
        {
            var sb = new StringBuilder(); i++;
            while (s[i] != '"')
            {
                if (s[i] == '\\')
                {
                    i++; char e = s[i];
                    if (e == 'n') sb.Append('\n'); else if (e == 't') sb.Append('\t'); else if (e == 'r') sb.Append('\r');
                    else if (e == 'b') sb.Append('\b'); else if (e == 'f') sb.Append('\f');
                    else if (e == 'u') { sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16)); i += 4; }
                    else sb.Append(e);
                }
                else sb.Append(s[i]);
                i++;
            }
            i++; return sb.ToString();
        }
        public static string Write(object o) { var sb = new StringBuilder(); W(o, sb); return sb.ToString(); }
        static void W(object o, StringBuilder sb)
        {
            if (o == null) sb.Append("null");
            else if (o is bool) sb.Append((bool)o ? "true" : "false");
            else if (o is string) Q((string)o, sb);
            else if (o is Guid) Q(o.ToString(), sb);
            else if (o is double) sb.Append(((double)o).ToString("R", CultureInfo.InvariantCulture));
            else if (o is float) sb.Append(((float)o).ToString("R", CultureInfo.InvariantCulture));
            else if (o is int || o is long || o is short || o is byte) sb.Append(Convert.ToString(o, CultureInfo.InvariantCulture));
            else if (o is IDictionary)
            {
                sb.Append('{'); bool f = true;
                foreach (DictionaryEntry e in (IDictionary)o) { if (!f) sb.Append(','); f = false; Q((string)e.Key, sb); sb.Append(':'); W(e.Value, sb); }
                sb.Append('}');
            }
            else if (o is IEnumerable)
            {
                sb.Append('['); bool f = true;
                foreach (var e in (IEnumerable)o) { if (!f) sb.Append(','); f = false; W(e, sb); }
                sb.Append(']');
            }
            else Q(o.ToString(), sb);
        }
        static void Q(string s, StringBuilder sb)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                if (c == '"') sb.Append("\\\""); else if (c == '\\') sb.Append("\\\\");
                else if (c == '\n') sb.Append("\\n"); else if (c == '\r') sb.Append("\\r"); else if (c == '\t') sb.Append("\\t");
                else if (c < 32) sb.Append("\\u" + ((int)c).ToString("x4")); else sb.Append(c);
            }
            sb.Append('"');
        }
    }
    public static class J
    {
        public static string S(this Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v as string : null; }
        public static long? L(this Dictionary<string, object> d, string k) { object v; if (d != null && d.TryGetValue(k, out v)) { if (v is long) return (long)v; if (v is double) return (long)(double)v; var str = v as string; long parsed; if (str != null && long.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)) return parsed; } return null; }
        public static int? I(this Dictionary<string, object> d, string k) { var l = d.L(k); return l.HasValue ? (int?)l.Value : null; }
        public static double? D(this Dictionary<string, object> d, string k) { object v; if (d != null && d.TryGetValue(k, out v)) { if (v is long) return (double)(long)v; if (v is double) return (double)v; } return null; }
        public static bool? B(this Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) && v is bool ? (bool?)(bool)v : null; }
        public static Dictionary<string, object> O(this Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v as Dictionary<string, object> : null; }
        public static List<Dictionary<string, object>> A(this Dictionary<string, object> d, string k)
        {
            var r = new List<Dictionary<string, object>>(); object v;
            if (d != null && d.TryGetValue(k, out v) && v is List<object>) foreach (var x in (List<object>)v) { var m = x as Dictionary<string, object>; if (m != null) r.Add(m); }
            return r;
        }
        public static List<object> Raw(this Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v as List<object> : null; }
    }
}
