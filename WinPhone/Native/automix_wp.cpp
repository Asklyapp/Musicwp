// Flat C interface to the Automix engine for the Windows phone app (C# P/Invoke). The C# side only ever handles opaque handles, ints, doubles and
// float arrays, so it never has to mirror the engine's structs. Built into AutomixCore.dll together with the engine, madmom and Rubber Band.
#include "automix_core.h"
#include "madmom/mm_beats.h"

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <vector>

#if defined(_WIN32)
#define WP_API extern "C" __attribute__((dllexport))
#else
#define WP_API extern "C" __attribute__((visibility("default")))
#endif

namespace {
MMModel* g_mm = nullptr;
std::vector<uint8_t> g_modelBytes;

struct Song {
    AMAnalysisInfo info;
    std::vector<double> beats;
    std::vector<int32_t> bars;
    std::vector<uint8_t> curves;      // 6 curves of n bytes
    int32_t n = 0;
    std::vector<double> sections;     // 6 per section
    Song() { std::memset(&info, 0, sizeof(info)); }
};
struct Plan { AMPlan p; };
struct Render { void* h = nullptr; AMRenderInfo info; };

const uint32_t kMagic = 0x31535057;   // "WPS1"
const uint32_t kVersion = 1;

void applyOptions(int albumSequential) {
    am_set_option(AM_OPT_ADVANCED, 1);
    am_set_option(AM_OPT_PHRASE_BARS, 0);
    am_set_option(AM_OPT_LOOP_MIX, 1);
    am_set_option(AM_OPT_ECHO_RIDE, 1);
    am_set_option(AM_OPT_ALBUM_SEQUENTIAL, albumSequential ? 1 : 0);
}

Song* fromAnalysis(void* h) {
    AMAnalysisInfo info; am_analysis_info(h, &info);
    if (info.nBeats < 40 || info.nBars < 10 || info.nCurve <= 8) return nullptr;
    Song* s = new Song();
    s->info = info;
    s->beats.resize(info.nBeats); am_analysis_beats(h, s->beats.data());
    s->bars.resize(info.nBars); am_analysis_bars(h, s->bars.data());
    s->n = info.nCurve;
    s->curves.resize((size_t)AM_NCURVES * s->n);
    for (int c = 0; c < AM_NCURVES; c++) am_analysis_curve(h, c, s->curves.data() + (size_t)c * s->n);
    if (info.nSections > 0) { s->sections.resize((size_t)info.nSections * 6); am_analysis_sections(h, s->sections.data()); }
    return s;
}

void toAMSong(const Song* s, double duration, uint32_t albumKey, int spoken, AMSong* o) {
    std::memset(o, 0, sizeof(*o));
    o->beats = s->beats.data(); o->nBeats = (int32_t)s->beats.size();
    o->bars = s->bars.data(); o->nBars = (int32_t)s->bars.size();
    o->duration = duration; o->musicStart = s->info.musicStart; o->musicEnd = std::min(s->info.musicEnd, duration);
    o->key = s->info.key; o->keyConf = s->info.keyConf; o->clarity = s->info.clarity; o->tempoConf = s->info.tempoConf;
    o->curveStep = s->info.curveStep; o->nCurve = s->n;
    const uint8_t* b = s->curves.data();
    o->full = b; o->low = b + s->n; o->mid = b + 2 * (size_t)s->n; o->high = b + 3 * (size_t)s->n; o->perc = b + 4 * (size_t)s->n; o->vocal = b + 5 * (size_t)s->n;
    o->sections = s->sections.data(); o->nSections = (int32_t)(s->sections.size() / 6);
    o->refDb = s->info.refDb; o->albumKey = albumKey; o->spokenOrLive = spoken;
}

template <class T> void put(std::vector<uint8_t>& v, const T& x) { const uint8_t* p = (const uint8_t*)&x; v.insert(v.end(), p, p + sizeof(T)); }
template <class T> void putv(std::vector<uint8_t>& v, const std::vector<T>& x) { int64_t n = (int64_t)x.size(); put(v, n); const uint8_t* p = (const uint8_t*)x.data(); v.insert(v.end(), p, p + x.size() * sizeof(T)); }
struct Rd {
    const uint8_t* p; int64_t n; bool ok = true;
    template <class T> T get() { T x; if (n < (int64_t)sizeof(T)) { ok = false; std::memset(&x, 0, sizeof(T)); return x; } std::memcpy(&x, p, sizeof(T)); p += sizeof(T); n -= sizeof(T); return x; }
    template <class T> void getv(std::vector<T>& v) { int64_t c = get<int64_t>(); if (!ok || c < 0 || c * (int64_t)sizeof(T) > n) { ok = false; return; } v.resize((size_t)c); std::memcpy(v.data(), p, (size_t)c * sizeof(T)); p += c * sizeof(T); n -= c * sizeof(T); }
};
}  // namespace

// ---------------------------------------------------------------- setup
// Loads Models/MadmomBeats.bin (the beat tracker's weights). Returns 1 when madmom is available, 0 when only the engine's own tracker is.
WP_API int32_t wp_init(const uint8_t* model, int64_t size) {
    applyOptions(0);
    am_set_stems_enabled(0);
    if (g_mm) return 1;
    if (!model || size <= 0) return 0;
    g_modelBytes.assign(model, model + size);
    g_mm = mm_model_load(g_modelBytes.data(), (int64_t)g_modelBytes.size());
    return g_mm ? 1 : 0;
}
WP_API int32_t wp_version() { return 1; }

WP_API volatile int32_t* wp_cancel_new() { return new volatile int32_t(0); }
WP_API void wp_cancel_set(volatile int32_t* c) { if (c) *c = 1; }
WP_API void wp_cancel_free(volatile int32_t* c) { delete c; }

// ---------------------------------------------------------------- analysis
// mono22: the song as mono at 22050 Hz (what the engine is tuned for). mono44: the same at 44100 Hz for madmom (may be NULL: the engine's own tracker is used).
// stats (may be NULL, 6 doubles): beats found by madmom, features s, networks s, decoder s, 1 if madmom's grid was used, 0.
// Returns a song handle, or NULL (too short / cancelled / no usable beat grid).
WP_API void* wp_analyze(const float* mono22, int64_t n22, const float* mono44, int64_t n44, int32_t nets, volatile int32_t* cancel, double* stats) {
    if (stats) for (int i = 0; i < 6; i++) stats[i] = 0;
    if (!mono22 || n22 < 22050 * 20) return nullptr;
    std::vector<double> mm;
    if (g_mm && mono44 && n44 > 44100 * 20) {
        const int32_t cap = (int32_t)((double)n44 / 44100.0 * 4 + 64);
        std::vector<double> out((size_t)cap);
        MMStats st; std::memset(&st, 0, sizeof(st));
        int32_t c = mm_beats(g_mm, mono44, n44, std::max(1, std::min(8, nets)), 0, cancel, out.data(), cap, &st);
        if (c == -2) return nullptr;                    // cancelled
        if (stats) { stats[0] = c; stats[1] = st.featSec; stats[2] = st.netSec; stats[3] = st.dbnSec; }
        if (c >= 40) {
            out.resize((size_t)c);
            std::vector<double> gaps;
            for (size_t i = 1; i < out.size(); i++) gaps.push_back(out[i] - out[i - 1]);
            std::vector<double> sorted = gaps; std::sort(sorted.begin(), sorted.end());
            const double med = sorted[sorted.size() / 2];
            size_t odd = 0; for (double g : gaps) if (med > 0 && std::fabs(g / med - 1) > 0.08) odd++;
            if (med > 0 && (double)odd <= 0.25 * (double)gaps.size()) { mm = out; if (stats) stats[4] = 1; }   // steady grid: use it (otherwise the DSP tracker)
        }
    }
    if (cancel && *cancel) return nullptr;
    void* h = mm.empty() ? am_analyze(mono22, n22, 22050.0) : am_analyze_ex(mono22, n22, 22050.0, mm.data(), (int32_t)mm.size(), nullptr, 0);
    if (!h) return nullptr;
    Song* s = fromAnalysis(h);
    am_analysis_free(h);
    return s;
}
WP_API void wp_song_free(void* h) { delete (Song*)h; }
WP_API double wp_song_bpm(void* h) { Song* s = (Song*)h; return s && s->info.period > 0 ? 60.0 / s->info.period : 0; }
WP_API double wp_song_music_end(void* h) { Song* s = (Song*)h; return s ? s->info.musicEnd : 0; }

// Cache support: the analysis as bytes (so the app can keep it between runs). write: call with dst = NULL to get the size.
WP_API int64_t wp_song_write(void* h, uint8_t* dst) {
    Song* s = (Song*)h; if (!s) return 0;
    std::vector<uint8_t> v; put(v, kMagic); put(v, kVersion); put(v, s->info); put(v, s->n);
    putv(v, s->beats); putv(v, s->bars); putv(v, s->curves); putv(v, s->sections);
    if (dst) std::memcpy(dst, v.data(), v.size());
    return (int64_t)v.size();
}
WP_API void* wp_song_read(const uint8_t* src, int64_t n) {
    Rd r{src, n};
    if (r.get<uint32_t>() != kMagic || r.get<uint32_t>() != kVersion) return nullptr;
    Song* s = new Song();
    s->info = r.get<AMAnalysisInfo>(); s->n = r.get<int32_t>();
    r.getv(s->beats); r.getv(s->bars); r.getv(s->curves); r.getv(s->sections);
    if (!r.ok || s->n <= 8 || s->curves.size() < (size_t)AM_NCURVES * s->n || s->beats.size() < 40 || s->bars.size() < 10) { delete s; return nullptr; }
    return s;
}

// ---------------------------------------------------------------- planning
// Chooses the transition from song a to song b. Returns a plan handle or NULL (no transition possible: the songs just play one after the other).
WP_API void* wp_plan(void* a, void* b, double aDur, double bDur, double notBefore, uint32_t excludeMask, int32_t lastStyle,
                     int32_t albumSequential, uint32_t albumKeyA, uint32_t albumKeyB, int32_t spokenA, int32_t spokenB) {
    Song* sa = (Song*)a; Song* sb = (Song*)b; if (!sa || !sb) return nullptr;
    applyOptions(albumSequential);
    AMSong x, y; toAMSong(sa, aDur, albumKeyA, spokenA, &x); toAMSong(sb, bDur, albumKeyB, spokenB, &y);
    Plan* p = new Plan(); std::memset(&p->p, 0, sizeof(p->p));
    if (am_plan_ex(&x, &y, notBefore, excludeMask, lastStyle, &p->p) != 1 || p->p.ok != 1) { delete p; return nullptr; }
    return p;
}
// out (8 doubles): style, aFrom, aTo, bFrom, bTo, fileStart (planned), fadeSeconds, tier
WP_API void wp_plan_info(void* h, double* out) {
    Plan* p = (Plan*)h; if (!p || !out) return;
    out[0] = p->p.style; out[1] = p->p.aFrom; out[2] = p->p.aTo; out[3] = p->p.bFrom; out[4] = p->p.bTo; out[5] = p->p.fileStart; out[6] = p->p.fadeSeconds; out[7] = p->p.tier;
}
WP_API void wp_plan_text(void* h, char* buf, int32_t cap) {
    Plan* p = (Plan*)h; if (!buf || cap <= 0) return; buf[0] = 0; if (!p) return;
    const char* name = am_style_name(p->p.style);
    char d[300]; am_plan_describe(&p->p, d, (int32_t)sizeof(d));
    std::snprintf(buf, (size_t)cap, "%s | %s", name ? name : "?", d);
}
WP_API void wp_plan_free(void* h) { delete (Plan*)h; }

// ---------------------------------------------------------------- rendering
// The two audio windows are what plan info asked for (aFrom..aTo of the outgoing song, bFrom..bTo of the incoming one), as float stereo.
// info (8 doubles): status, sampleRate, frames, fileStart, cueTime, blendEnd, spliceTime, spliceSong. Returns a render handle or NULL.
WP_API void* wp_render(void* plan, const float* aL, const float* aR, int64_t aN, double aSr, double aStart,
                       const float* bL, const float* bR, int64_t bN, double bSr, double bStart, double* info) {
    Plan* p = (Plan*)plan; if (info) for (int i = 0; i < 8; i++) info[i] = 0;
    if (!p) return nullptr;
    AMAudio a; a.left = aL; a.right = aR; a.frames = aN; a.sampleRate = aSr; a.startTime = aStart;
    AMAudio b; b.left = bL; b.right = bR; b.frames = bN; b.sampleRate = bSr; b.startTime = bStart;
    Render* r = new Render(); std::memset(&r->info, 0, sizeof(r->info));
    AMPlan copy = p->p;
    r->h = am_render(&copy, &a, &b, 0, &r->info);
    if (info) { info[0] = r->info.status; info[1] = r->info.sampleRate; info[2] = (double)r->info.frames; info[3] = r->info.fileStart; info[4] = r->info.cueTime; info[5] = r->info.blendEnd; info[6] = r->info.spliceTime; info[7] = r->info.spliceSong; }
    if (!r->h || r->info.status != 0 || r->info.frames <= 4096) { if (r->h) am_render_free(r->h); delete r; return nullptr; }
    return r;
}
WP_API void wp_render_copy(void* h, float* l, float* r) { Render* x = (Render*)h; if (x) am_render_copy(x->h, l, r); }
WP_API int32_t wp_render_knot(void* h, int32_t i, double* fileTime, double* songTime) { Render* x = (Render*)h; return x ? am_render_knot(x->h, i, fileTime, songTime) : 0; }
WP_API void wp_render_free(void* h) { Render* x = (Render*)h; if (!x) return; if (x->h) am_render_free(x->h); delete x; }
