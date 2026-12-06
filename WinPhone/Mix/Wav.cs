using System;
using System.IO;
namespace BlueBerry
{
    public sealed class WavInfo
    {
        public int Rate, Channels, Bits, BlockAlign; public bool IsFloat; public long DataOffset, Frames;
        public double Seconds { get { return Rate > 0 ? (double)Frames / Rate : 0; } }
    }
    public sealed class WavWindow { public float[] L, R; public long Frames; public int Rate; public double Start; }

    /// Reads, cuts and writes PCM WAV files. Every cut is made on a whole sample, so pieces join without a click.
    public static class Wav
    {
        public static long F(double t, int rate) { return (long)Math.Round(t * rate, MidpointRounding.AwayFromZero); }

        public static WavInfo Open(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var br = new BinaryReader(fs);
                if (fs.Length < 44 || new string(br.ReadChars(4)) != "RIFF") throw new Exception("not a WAV file");
                br.ReadUInt32(); if (new string(br.ReadChars(4)) != "WAVE") throw new Exception("not a WAV file");
                var w = new WavInfo(); bool fmt = false;
                while (fs.Position + 8 <= fs.Length)
                {
                    string id = new string(br.ReadChars(4)); uint size = br.ReadUInt32(); long body = fs.Position;
                    if (id == "fmt ")
                    {
                        int tag = br.ReadUInt16(); w.Channels = br.ReadUInt16(); w.Rate = (int)br.ReadUInt32(); br.ReadUInt32(); w.BlockAlign = br.ReadUInt16(); w.Bits = br.ReadUInt16();
                        if (tag == 0xFFFE && size >= 40) { br.ReadUInt16(); br.ReadUInt16(); br.ReadUInt32(); tag = br.ReadUInt16(); }
                        w.IsFloat = tag == 3; fmt = true;
                    }
                    else if (id == "data")
                    {
                        if (!fmt || w.BlockAlign <= 0 || w.Rate <= 0) throw new Exception("bad WAV header");
                        long len = size; if (len == 0 || len == 0xFFFFFFFFL || body + len > fs.Length) len = fs.Length - body;
                        w.DataOffset = body; w.Frames = len / w.BlockAlign; return w;
                    }
                    fs.Position = body + size + (size & 1);
                }
                throw new Exception("no audio in the WAV file");
            }
        }

        static void Decode(byte[] b, int frames, WavInfo w, float[] L, float[] R, int dst)
        {
            int bps = w.Bits / 8, ch = w.Channels;
            for (int i = 0; i < frames; i++)
            {
                int o = i * w.BlockAlign;
                float l = Sample(b, o, w), r = ch > 1 ? Sample(b, o + bps, w) : l;
                L[dst + i] = l; if (R != null) R[dst + i] = r;
            }
        }
        static float Sample(byte[] b, int o, WavInfo w)
        {
            if (w.IsFloat && w.Bits == 32) return BitConverter.ToSingle(b, o);
            if (w.Bits == 16) return (short)(b[o] | (b[o + 1] << 8)) / 32768f;
            if (w.Bits == 24) return ((b[o] << 8 | b[o + 1] << 16 | b[o + 2] << 24) >> 8) / 8388608f;
            if (w.Bits == 32) return (b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24) / 2147483648f;
            throw new Exception("unsupported WAV format (" + w.Bits + " bit)");
        }

        /// The whole song as mono floats at the file's own rate.
        public static float[] LoadMono(string path, WavInfo w)
        {
            var mono = new float[w.Frames];
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                fs.Position = w.DataOffset; const int Block = 32768; var buf = new byte[Block * w.BlockAlign]; var tmp = new float[Block]; var right = new float[Block]; long done = 0;
                while (done < w.Frames)
                {
                    int want = (int)Math.Min(Block, w.Frames - done), got = ReadFully(fs, buf, want * w.BlockAlign) / w.BlockAlign;
                    if (got <= 0) break;
                    if (w.Channels > 1) { Decode(buf, got, w, tmp, right, 0); for (int i = 0; i < got; i++) mono[done + i] = 0.5f * (tmp[i] + right[i]); }   // mono = average of the first two channels
                    else { Decode(buf, got, w, tmp, null, 0); Array.Copy(tmp, 0, mono, (int)done, got); }
                    done += got;
                }
            }
            return mono;
        }
        static int ReadFully(Stream s, byte[] buf, int n) { int t = 0; while (t < n) { int r = s.Read(buf, t, n - t); if (r <= 0) break; t += r; } return t; }

        /// Linear-interpolating resampler (a plain halving average when going 44.1 -> 22.05 kHz, which is the common case).
        public static float[] Resample(float[] x, int from, int to)
        {
            if (from == to) return x;
            if (from == 2 * to) { var h = new float[x.Length / 2]; for (int i = 0; i < h.Length; i++) h[i] = 0.5f * (x[2 * i] + x[2 * i + 1]); return h; }
            int n = (int)((long)x.Length * to / from); var y = new float[n]; double step = (double)from / to;
            for (int i = 0; i < n; i++) { double p = i * step; int k = (int)p; double f = p - k; float a = x[Math.Min(k, x.Length - 1)], b = x[Math.Min(k + 1, x.Length - 1)]; y[i] = (float)(a + (b - a) * f); }
            return y;
        }

        public static WavWindow ReadWindow(string path, WavInfo w, double from, double to)
        {
            long s = Math.Max(0, (long)Math.Floor(from * w.Rate)), e = Math.Min(w.Frames, (long)Math.Ceiling(to * w.Rate)); long n = e - s;
            if (n < 4096) throw new Exception("audio window out of range");
            var win = new WavWindow { L = new float[n], R = new float[n], Frames = n, Rate = w.Rate, Start = (double)s / w.Rate };
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                fs.Position = w.DataOffset + s * w.BlockAlign; const int Block = 32768; var buf = new byte[Block * w.BlockAlign]; long done = 0;
                while (done < n)
                {
                    int want = (int)Math.Min(Block, n - done), got = ReadFully(fs, buf, want * w.BlockAlign) / w.BlockAlign;
                    if (got <= 0) break; Decode(buf, got, w, win.L, win.R, (int)done); done += got;
                }
            }
            return win;
        }

        static void Header(BinaryWriter bw, int channels, int rate, int bits, bool isFloat, long dataBytes)
        {
            int block = channels * bits / 8;
            bw.Write(new[] { 'R', 'I', 'F', 'F' }); bw.Write((uint)(36 + dataBytes)); bw.Write(new[] { 'W', 'A', 'V', 'E' });
            bw.Write(new[] { 'f', 'm', 't', ' ' }); bw.Write((uint)16); bw.Write((ushort)(isFloat ? 3 : 1)); bw.Write((ushort)channels); bw.Write((uint)rate);
            bw.Write((uint)(rate * block)); bw.Write((ushort)block); bw.Write((ushort)bits);
            bw.Write(new[] { 'd', 'a', 't', 'a' }); bw.Write((uint)dataBytes);
        }

        /// Copies frames [f0, f1) of a WAV file into a new WAV file.
        public static void Slice(string src, WavInfo w, long f0, long f1, string dst)
        {
            f0 = Math.Max(0, f0); f1 = Math.Min(w.Frames, f1); if (f1 <= f0) throw new Exception("empty cut");
            var tmp = dst + ".part";
            using (var inp = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var o = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var bw = new BinaryWriter(o); Header(bw, w.Channels, w.Rate, w.Bits, w.IsFloat, (f1 - f0) * w.BlockAlign); bw.Flush();
                inp.Position = w.DataOffset + f0 * w.BlockAlign; long left = (f1 - f0) * w.BlockAlign; var buf = new byte[256 * 1024];
                while (left > 0) { int r = inp.Read(buf, 0, (int)Math.Min(buf.Length, left)); if (r <= 0) break; o.Write(buf, 0, r); left -= r; }
            }
            if (File.Exists(dst)) File.Delete(dst);
            File.Move(tmp, dst);
        }

        public static void WriteStereo16(string dst, float[] L, float[] R, long frames, int rate)
        {
            using (var o = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var bw = new BinaryWriter(o); Header(bw, 2, rate, 16, false, frames * 4);
                const int Block = 16384; var buf = new byte[Block * 4];
                for (long p = 0; p < frames; p += Block)
                {
                    int n = (int)Math.Min(Block, frames - p);
                    for (int i = 0; i < n; i++)
                    {
                        short l = Clip(L[p + i]), r = Clip(R[p + i]);
                        buf[4 * i] = (byte)l; buf[4 * i + 1] = (byte)(l >> 8); buf[4 * i + 2] = (byte)r; buf[4 * i + 3] = (byte)(r >> 8);
                    }
                    o.Write(buf, 0, n * 4);
                }
            }
        }
        static short Clip(float v) { int s = (int)Math.Round(v * 32767f); return (short)(s > 32767 ? 32767 : s < -32768 ? -32768 : s); }
    }
}
