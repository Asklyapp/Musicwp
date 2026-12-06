using System;
using System.Runtime.InteropServices;
namespace BlueBerry
{
    /// The Automix engine (C++, built into AutomixCore.dll by the workflow). Flat functions only: handles, ints, doubles, float arrays.
    static class Nx
    {
        const string D = "AutomixCore.dll";
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern int wp_version();
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern int wp_init(byte[] model, long size);
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr wp_cancel_new();
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern void wp_cancel_set(IntPtr c);
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern void wp_cancel_free(IntPtr c);
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr wp_analyze(float[] mono22, long n22, float[] mono44, long n44, int nets, IntPtr cancel, [In, Out] double[] stats);
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern void wp_song_free(IntPtr h);
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern double wp_song_bpm(IntPtr h);
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern long wp_song_write(IntPtr h, [In, Out] byte[] dst);
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr wp_song_read(byte[] src, long n);
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr wp_plan(IntPtr a, IntPtr b, double aDur, double bDur, double notBefore, uint excludeMask, int lastStyle, int albumSequential, uint albumKeyA, uint albumKeyB, int spokenA, int spokenB);
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern void wp_plan_info(IntPtr h, [In, Out] double[] out8);
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern void wp_plan_text(IntPtr h, [In, Out] byte[] buf, int cap);
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern void wp_plan_free(IntPtr h);
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr wp_render(IntPtr plan, float[] aL, float[] aR, long aN, double aSr, double aStart, float[] bL, float[] bR, long bN, double bSr, double bStart, [In, Out] double[] info8);
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern void wp_render_copy(IntPtr h, [In, Out] float[] l, [In, Out] float[] r);
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern int wp_render_knot(IntPtr h, int i, out double fileTime, out double songTime);
        [DllImport(D, CallingConvention = CallingConvention.Cdecl)] public static extern void wp_render_free(IntPtr h);
    }
}
