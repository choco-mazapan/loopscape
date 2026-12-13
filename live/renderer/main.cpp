// Loopscape live renderer (experiment): draws a wallpaper with Direct3D 11 into a window it is given.
//
// Step 2 of the code-rain trial built the empty renderer: a hardware Direct3D 11 device (feature level 11_0 or better,
// never the software rasterizer), a flip-model swap chain on someone else's window (the tray app's desktop host, like
// mpv's --wid), following that window's size, and a steady capped frame rate that costs nothing between frames.
// Step 3 draws code-rain from the style data the answer-key exporter writes (live/reference/export_reference.py).
//
//   loopscape-live.exe --hwnd <number>   draw into that window (it belongs to another process)
//   loopscape-live.exe --window          open a test window of its own
//   options: --style DIR (code-rain data; without it, a test pattern)
//            --fps N (1-60, default 24)   --seconds S (quit after S seconds)   --stats (print timings at the end)
//            --speed X (0.05-8, default 1)   --speed-change-at S X (switch speed S seconds in; tests smoothness)
//            --require-level 11_0|11_1|12_0|12_1|12_2 (refuse devices below it; tests the fallback path)
//            --snapshot-at S FILE.bmp (save the frame shown S seconds in, exactly as sent to the window)
//            --pipe NAME (take commands from the tray app, see Control)   --parent PID (exit when that process ends)
//            --hang-after S (test only: freeze S seconds in, to test the tray app's fallback)
//            --lose-device-after S (test only: end S seconds in as if the graphics device were lost, exit code 5)
//            --no-frames-after S (test only: S seconds in, stop showing frames but keep answering the tray app)
//            --lut FILE.cube (recolour through a colour table, as mpv's --image-lut; Loopscape's colour options)
//            --fade-from IMAGE (start showing that picture over the rain, until a "fade" command fades it away: the
//              tray app passes a still of what the window showed before, so a switch to live is a crossfade)
//   loopscape-live.exe --style DIR --capture OUT --frames 0,1,960
//            draws those loop frames off-screen at the style's own size and saves them as raw RGB
//            (OUT\frame-NNN.rgb), for comparing with the answer key; no window
//
// Exit codes: 0 done, 2 bad arguments, 3 no suitable graphics device (the tray then keeps the video),
//             4 the window is gone or could not be used, 5 the device was lost, 6 the style data is missing or bad,
//             7 the control pipe could not be made (or its name is taken), 8 the tray app is gone,
//             9 the window exists but refused the swap chain (usually: an earlier renderer was killed in it; Windows
//               then refuses every later swap chain on that window, so the tray app retries in a fresh window).

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <shellapi.h>
#include <d3d11.h>
#include <dxgi1_3.h>
#include <cctype>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <cwchar>
#include <optional>
#include <string>
#include <vector>
#include <deque>
#include <mutex>
#include <thread>
#include <algorithm>
#include <sddl.h>
#include <wincodec.h>

#include "out/test_vs.h"
#include "out/test_ps.h"
#include "out/rain_ps.h"

#pragma comment(lib, "d3d11.lib")
#pragma comment(lib, "dxgi.lib")
#pragma comment(lib, "advapi32.lib")
#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "windowscodecs.lib")

template <class T> static void Release(T*& p) { if (p) { p->Release(); p = nullptr; } }

static LARGE_INTEGER g_freq;
static double Now() { LARGE_INTEGER t; QueryPerformanceCounter(&t); return double(t.QuadPart) / double(g_freq.QuadPart); }

struct Options {
    HWND target = nullptr;
    bool ownWindow = false;
    int fps = 24;
    double seconds = 0;
    bool stats = false;
    D3D_FEATURE_LEVEL require = D3D_FEATURE_LEVEL_11_0;
    std::wstring style, capture;
    std::vector<int> frames;
    double speed = 1, changeAt = -1, changeTo = 1;
    double snapshotAt = -1;
    std::wstring snapshot;
    std::wstring pipe;          // control pipe name (see Control)
    DWORD parent = 0;           // process id of the tray app: exit when it is gone
    double hangAfter = -1;      // test only: stop drawing and answering S seconds in, as a frozen renderer would
    double loseAfter = -1;      // test only: end S seconds in as a lost graphics device would (exit 5)
    double noFramesAfter = -1;  // test only: S seconds in, stop showing frames but keep answering (a screen gone stale)
    std::wstring lut;           // colour table (.cube)
    std::wstring fadeFrom;      // a picture shown over the rain until it is faded away
};

static bool ParseLevel(const wchar_t* s, D3D_FEATURE_LEVEL& out)
{
    struct { const wchar_t* name; D3D_FEATURE_LEVEL level; } levels[] = {
        { L"11_0", D3D_FEATURE_LEVEL_11_0 }, { L"11_1", D3D_FEATURE_LEVEL_11_1 },
        { L"12_0", D3D_FEATURE_LEVEL_12_0 }, { L"12_1", D3D_FEATURE_LEVEL_12_1 },
        { L"12_2", D3D_FEATURE_LEVEL_12_2 } };  // 12_2 is never asked for, so requiring it forces the "no device" path
    for (auto& l : levels) if (wcscmp(s, l.name) == 0) { out = l.level; return true; }
    return false;
}

static bool ParseFrames(const wchar_t* s, std::vector<int>& out)
{
    for (const wchar_t* p = s; *p;) {
        wchar_t* e;
        long v = wcstol(p, &e, 10);
        if (e == p || v < 0) return false;
        out.push_back(int(v));
        p = *e == L',' ? e + 1 : e;
        if (*e && *e != L',') return false;
    }
    return !out.empty();
}

static bool ParseArgs(Options& o)
{
    int argc; wchar_t** argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    bool ok = true;
    for (int i = 1; i < argc && ok; i++) {
        const wchar_t* a = argv[i];
        const wchar_t* v = i + 1 < argc ? argv[i + 1] : nullptr;
        const wchar_t* v2 = i + 2 < argc ? argv[i + 2] : nullptr;
        if (!wcscmp(a, L"--hwnd") && v) { o.target = (HWND)(INT_PTR)_wcstoi64(v, nullptr, 10); i++; }
        else if (!wcscmp(a, L"--window")) o.ownWindow = true;
        else if (!wcscmp(a, L"--fps") && v) { o.fps = _wtoi(v); i++; }
        else if (!wcscmp(a, L"--seconds") && v) { o.seconds = _wtof(v); i++; }
        else if (!wcscmp(a, L"--stats")) o.stats = true;
        else if (!wcscmp(a, L"--require-level") && v) { ok = ParseLevel(v, o.require); i++; }
        else if (!wcscmp(a, L"--style") && v) { o.style = v; i++; }
        else if (!wcscmp(a, L"--capture") && v) { o.capture = v; i++; }
        else if (!wcscmp(a, L"--frames") && v) { ok = ParseFrames(v, o.frames); i++; }
        else if (!wcscmp(a, L"--speed") && v) { o.speed = _wtof(v); i++; }
        else if (!wcscmp(a, L"--speed-change-at") && v && v2) { o.changeAt = _wtof(v); o.changeTo = _wtof(v2); i += 2; }
        else if (!wcscmp(a, L"--snapshot-at") && v && v2) { o.snapshotAt = _wtof(v); o.snapshot = v2; i += 2; }
        else if (!wcscmp(a, L"--pipe") && v) { o.pipe = v; i++; }
        else if (!wcscmp(a, L"--parent") && v) { o.parent = DWORD(wcstoul(v, nullptr, 10)); ok = o.parent != 0; i++; }
        else if (!wcscmp(a, L"--hang-after") && v) { o.hangAfter = _wtof(v); i++; }
        else if (!wcscmp(a, L"--lose-device-after") && v) { o.loseAfter = _wtof(v); i++; }
        else if (!wcscmp(a, L"--no-frames-after") && v) { o.noFramesAfter = _wtof(v); i++; }
        else if (!wcscmp(a, L"--lut") && v) { o.lut = v; i++; }
        else if (!wcscmp(a, L"--fade-from") && v) { o.fadeFrom = v; i++; }
        else ok = false;
    }
    LocalFree(argv);
    if (!ok || o.fps < 1 || o.fps > 60 || o.seconds < 0) return false;
    if (o.speed < 0.05 || o.speed > 8 || (o.changeAt >= 0 && (o.changeTo < 0.05 || o.changeTo > 8))) return false;
    if (!o.capture.empty()) return !o.style.empty() && !o.frames.empty() && !o.ownWindow && !o.target;
    return o.frames.empty() && o.ownWindow != (o.target != nullptr);
}

// ---- style data -------------------------------------------------------------------------------------------------

static bool ReadWhole(const std::wstring& path, std::vector<char>& out)
{
    FILE* f = nullptr;
    if (_wfopen_s(&f, path.c_str(), L"rb") || !f) return false;
    fseek(f, 0, SEEK_END);
    long n = ftell(f);
    fseek(f, 0, SEEK_SET);
    out.resize(size_t(std::max(0L, n)));
    bool ok = n >= 0 && fread(out.data(), 1, out.size(), f) == out.size();
    fclose(f);
    return ok;
}

// the number, or list of numbers, stored under "key" in meta.json (enough JSON for the exporter's own file)
static bool JsonNums(const std::string& j, const char* key, std::vector<double>& out)
{
    std::string k = std::string("\"") + key + "\"";
    size_t p = j.find(k);
    if (p == std::string::npos) return false;
    p = j.find(':', p + k.size());
    if (p == std::string::npos) return false;
    p++;
    while (p < j.size() && isspace((unsigned char)j[p])) p++;
    bool list = p < j.size() && j[p] == '[';
    if (list) p++;
    out.clear();
    for (;;) {
        while (p < j.size() && (isspace((unsigned char)j[p]) || j[p] == ',')) p++;
        if (p >= j.size()) return false;
        if (list && j[p] == ']') break;
        char* e;
        double v = strtod(j.c_str() + p, &e);
        if (e == j.c_str() + p) return false;
        out.push_back(v);
        p = size_t(e - j.c_str());
        if (!list) break;
    }
    return !out.empty();
}

struct Style {
    int width = 0, height = 0, frames = 0, fps = 0, laps = 1;
    float strength = 1;
    int crop[2] = {}, cell[2] = {}, grid[2] = {};
    int letters = 0;
    std::vector<char> brightness, photo, code, atlas;   // handed to the GPU as bytes
    std::vector<double> streams;                          // 5 per stream: column, track, phase, tail, amp
    std::vector<float> palette;                           // 256 x RGB

    int StreamCount() const { return int(streams.size() / 5); }
    const double* Stream(int i) const { return streams.data() + 5 * i; }

    // empty string when fine, otherwise what is wrong
    std::string Load(const std::wstring& dir)
    {
        std::vector<char> m;
        if (!ReadWhole(dir + L"\\meta.json", m)) return "no meta.json";
        std::string j(m.begin(), m.end());
        std::vector<double> v;
        auto one = [&](const char* k, double& out) { if (!JsonNums(j, k, v) || v.size() != 1) return false; out = v[0]; return true; };
        // whole numbers in a sane range, checked before converting (a NaN or huge value must not reach int())
        auto whole = [](double x, double lo, double hi) { return std::isfinite(x) && x == std::floor(x) && x >= lo && x <= hi; };
        bool ranges = true;
        auto two = [&](const char* k, int* out, double lo, double hi) {
            if (!JsonNums(j, k, v) || v.size() != 2) return false;
            ranges = ranges && whole(v[0], lo, hi) && whole(v[1], lo, hi);
            if (ranges) { out[0] = int(v[0]); out[1] = int(v[1]); }
            return true;
        };
        double dw, dh, dn, df, dl, ds;
        if (!one("width", dw) || !one("height", dh) || !one("frames_per_loop", dn) || !one("fps", df) ||
            !one("laps", dl) || !one("strength", ds) || !two("crop", crop, 0, 16384) || !two("cell", cell, 1, 256) ||
            !two("grid", grid, 1, 16384))
            return "meta.json is missing a value";
        if (!ranges || !whole(dw, 1, 16384) || !whole(dh, 1, 16384) || !whole(dn, 1, 1e6) || !whole(df, 1, 240) ||
            !whole(dl, 1, 16) || !std::isfinite(ds) || ds < 0 || ds > 4)
            return "meta.json has a value out of range";
        width = int(dw); height = int(dh); frames = int(dn); fps = int(df); laps = int(dl); strength = float(ds);
        // the letter grid must fit a Direct3D 11_0 texture and hold the picture
        if (grid[0] * cell[0] > 16384 || grid[1] * cell[1] > 16384 ||
            crop[0] + width > grid[0] * cell[0] || crop[1] + height > grid[1] * cell[1])
            return "meta.json values don't fit together";

        size_t cells = size_t(grid[0]) * grid[1];
        if (!ReadWhole(dir + L"\\brightness.f32", brightness) || brightness.size() != cells * 4) return "bad brightness.f32";
        if (!ReadWhole(dir + L"\\photo_letter.u8", photo) || photo.size() != cells) return "bad photo_letter.u8";
        if (!ReadWhole(dir + L"\\code_letter.u8", code) || code.size() != cells) return "bad code_letter.u8";
        size_t glyph = size_t(cell[0]) * cell[1] * 4;
        if (!ReadWhole(dir + L"\\atlas.f32", atlas) || atlas.empty() || atlas.size() % glyph) return "bad atlas.f32";
        letters = int(atlas.size() / glyph);
        if (letters > 256) return "too many letters in atlas.f32";
        for (size_t i = 0; i < cells; i++)
            if ((uint8_t)photo[i] >= letters || (uint8_t)code[i] >= letters) return "a letter index is outside the atlas";
        std::vector<char> raw;
        if (!ReadWhole(dir + L"\\palette.f32", raw) || raw.size() != 256 * 3 * sizeof(float)) return "bad palette.f32";
        palette.resize(256 * 3);
        memcpy(palette.data(), raw.data(), raw.size());
        for (float x : palette) if (!std::isfinite(x)) return "bad palette.f32";
        if (!ReadWhole(dir + L"\\streams.f64", raw) || raw.size() % (5 * sizeof(double))) return "bad streams.f64";
        streams.resize(raw.size() / sizeof(double));
        if (!raw.empty()) memcpy(streams.data(), raw.data(), raw.size());
        std::vector<int> perColumn(grid[0], 0);
        for (int i = 0; i < StreamCount(); i++) {
            const double* s = Stream(i);   // column, track, phase, tail, amp
            // a track at least as long as the column keeps the shader's row distances positive
            if (!whole(s[0], 0, grid[0] - 1) || !whole(s[1], grid[1], 1e6) || !std::isfinite(s[2]) ||
                !std::isfinite(s[3]) || s[3] <= 0 || !std::isfinite(s[4]) || s[4] < 0 || s[4] > 4)
                return "a stream has bad values";
            if (++perColumn[int(s[0])] > 2) return "more than two streams in a column";
        }
        return "";
    }
};

// what the pixel shader reads per stream; matches struct Stream in rain.hlsl
struct GpuStream { int32_t track, k0; float f, tail, amp, unused[3]; };
// matches cbuffer Rain in rain.hlsl
struct RainConstants { float offset[2], scale, strength; int32_t crop[2], cell[2], view[2], useLut; float cover, target[2], unused[2]; };

// ---- device, window, drawing ------------------------------------------------------------------------------------

static LRESULT CALLBACK TestWindowProc(HWND h, UINT m, WPARAM w, LPARAM l)
{
    if (m == WM_DESTROY) { PostQuitMessage(0); return 0; }
    return DefWindowProcW(h, m, w, l);
}

static HWND MakeTestWindow()
{
    WNDCLASSW wc = {};
    wc.lpfnWndProc = TestWindowProc;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.hCursor = LoadCursor(nullptr, IDC_ARROW);
    wc.lpszClassName = L"LoopscapeLiveTest";
    RegisterClassW(&wc);
    HWND h = CreateWindowExW(0, wc.lpszClassName, L"Loopscape live renderer (test)", WS_OVERLAPPEDWINDOW | WS_VISIBLE,
                             CW_USEDEFAULT, CW_USEDEFAULT, 1280, 760, nullptr, nullptr, wc.hInstance, nullptr);
    return h;
}

struct Renderer {
    ID3D11Device* dev = nullptr;
    ID3D11DeviceContext* ctx = nullptr;
    IDXGISwapChain2* chain = nullptr;
    HANDLE waitable = nullptr;
    ID3D11RenderTargetView* rtv = nullptr;
    ID3D11VertexShader* vs = nullptr;
    ID3D11PixelShader* testPs = nullptr;
    ID3D11PixelShader* rainPs = nullptr;
    ID3D11Buffer* cb = nullptr;
    UINT w = 0, h = 0;
    D3D_FEATURE_LEVEL level = D3D_FEATURE_LEVEL_11_0;

    // code-rain (only when a style is loaded)
    const Style* style = nullptr;
    ID3D11ShaderResourceView* srv[8] = {};   // 6: colour table (or none), 7: cover picture (or none)
    ID3D11SamplerState* sampler = nullptr;
    float cover = 0;                          // how much of the cover picture shows, 1..0
    ID3D11Buffer* streamBuf = nullptr;
    std::vector<GpuStream> slots;
    std::vector<size_t> streamSlot;           // which slot each stream draws in (fixed when the style loads)
    RainConstants lastK = {};                 // what the constant buffer holds, so an unchanged frame skips the upload
    bool lastKValid = false;

    // 0 ok, 3 no suitable hardware device
    int CreateDevice(D3D_FEATURE_LEVEL require)
    {
        D3D_FEATURE_LEVEL want[] = { D3D_FEATURE_LEVEL_12_1, D3D_FEATURE_LEVEL_12_0, D3D_FEATURE_LEVEL_11_1,
                                     D3D_FEATURE_LEVEL_11_0 };
        UINT flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT;
        HRESULT hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, flags, want, ARRAYSIZE(want),
                                       D3D11_SDK_VERSION, &dev, &level, &ctx);
        if (hr == E_INVALIDARG)   // Windows without 12_x levels in D3D11: ask again without them
            hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, flags, want + 2, 2,
                                   D3D11_SDK_VERSION, &dev, &level, &ctx);
        if (FAILED(hr)) { fprintf(stderr, "no Direct3D 11 hardware device (0x%08lx)\n", hr); return 3; }
        if (level < require) {
            fprintf(stderr, "the graphics device is feature level %d_%d, below the required %d_%d\n",
                    level >> 12, (level >> 8) & 0xf, require >> 12, (require >> 8) & 0xf);
            return 3;
        }
        if (FAILED(dev->CreateVertexShader(g_test_vs, sizeof g_test_vs, nullptr, &vs)) ||
            FAILED(dev->CreatePixelShader(g_test_ps, sizeof g_test_ps, nullptr, &testPs)) ||
            FAILED(dev->CreatePixelShader(g_rain_ps, sizeof g_rain_ps, nullptr, &rainPs))) return 3;
        D3D11_BUFFER_DESC bd = { sizeof(RainConstants), D3D11_USAGE_DYNAMIC, D3D11_BIND_CONSTANT_BUFFER,
                                 D3D11_CPU_ACCESS_WRITE, 0, 0 };
        if (FAILED(dev->CreateBuffer(&bd, nullptr, &cb))) return 3;
        lastKValid = false;
        D3D11_SAMPLER_DESC sd = {};
        sd.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
        sd.AddressU = sd.AddressV = sd.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
        sd.MaxLOD = D3D11_FLOAT32_MAX;
        if (FAILED(dev->CreateSamplerState(&sd, &sampler))) return 3;
        return 0;
    }

    // A colour table in the .cube format ColorVariants.cs writes (and most tools do): LUT_3D_SIZE N, then N^3 lines of
    // "r g b", red changing fastest. An empty path drops the table. false: no such file or not a table (the old one
    // is dropped either way, so a failure shows the style's own colours rather than stale ones).
    bool LoadLut(const std::wstring& path)
    {
        Release(srv[6]);
        if (path.empty()) return true;
        std::vector<char> raw;
        if (!ReadWhole(path, raw)) return false;
        raw.push_back(0);
        int n = 0;
        std::vector<float> rgba;
        for (char* line = raw.data(); line;) {
            char* end = strchr(line, '\n');
            if (end) *end = 0;
            while (isspace((unsigned char)*line)) line++;
            if (!strncmp(line, "LUT_3D_SIZE", 11)) n = atoi(line + 11);
            else if (*line && *line != '#' && !isalpha((unsigned char)*line)) {
                char* p = line;
                for (int k = 0; k < 3; k++) {
                    char* q;
                    float v = strtof(p, &q);
                    if (q == p || !std::isfinite(v)) return false;
                    rgba.push_back(v); p = q;
                }
                rgba.push_back(1.0f);
            }
            line = end ? end + 1 : nullptr;
        }
        if (n < 2 || n > 256 || rgba.size() != size_t(n) * n * n * 4) return false;
        D3D11_TEXTURE3D_DESC d = { UINT(n), UINT(n), UINT(n), 1, DXGI_FORMAT_R32G32B32A32_FLOAT, D3D11_USAGE_IMMUTABLE,
                                   D3D11_BIND_SHADER_RESOURCE, 0, 0 };
        D3D11_SUBRESOURCE_DATA init = { rgba.data(), UINT(n) * 16, UINT(n) * UINT(n) * 16 };
        ID3D11Texture3D* tex = nullptr;
        if (FAILED(dev->CreateTexture3D(&d, &init, &tex))) return false;
        HRESULT hr = dev->CreateShaderResourceView(tex, nullptr, &srv[6]);
        Release(tex);
        return SUCCEEDED(hr);
    }

    // The picture to fade from (any format Windows reads: PNG, BMP, JPEG), shown fully over the rain until the fade
    bool LoadCover(const std::wstring& path)
    {
        Release(srv[7]);
        cover = 0;
        IWICImagingFactory* f = nullptr; IWICBitmapDecoder* dec = nullptr; IWICBitmapFrameDecode* frame = nullptr;
        IWICFormatConverter* conv = nullptr;
        bool ok = false;
        if (SUCCEEDED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&f))) &&
            SUCCEEDED(f->CreateDecoderFromFilename(path.c_str(), nullptr, GENERIC_READ, WICDecodeMetadataCacheOnLoad, &dec)) &&
            SUCCEEDED(dec->GetFrame(0, &frame)) && SUCCEEDED(f->CreateFormatConverter(&conv)) &&
            SUCCEEDED(conv->Initialize(frame, GUID_WICPixelFormat32bppBGRA, WICBitmapDitherTypeNone, nullptr, 0,
                                       WICBitmapPaletteTypeCustom))) {
            UINT cw = 0, chh = 0;
            conv->GetSize(&cw, &chh);
            if (cw && chh && cw <= 16384 && chh <= 16384) {
                std::vector<uint8_t> px(size_t(cw) * chh * 4);
                if (SUCCEEDED(conv->CopyPixels(nullptr, cw * 4, UINT(px.size()), px.data()))) {
                    D3D11_TEXTURE2D_DESC d = { cw, chh, 1, 1, DXGI_FORMAT_B8G8R8A8_UNORM, { 1, 0 }, D3D11_USAGE_IMMUTABLE,
                                               D3D11_BIND_SHADER_RESOURCE, 0, 0 };
                    D3D11_SUBRESOURCE_DATA init = { px.data(), cw * 4, 0 };
                    ID3D11Texture2D* tex = nullptr;
                    if (SUCCEEDED(dev->CreateTexture2D(&d, &init, &tex)))
                        ok = SUCCEEDED(dev->CreateShaderResourceView(tex, nullptr, &srv[7]));
                    Release(tex);
                }
            }
        }
        Release(conv); Release(frame); Release(dec); Release(f);
        if (ok) cover = 1;
        return ok;
    }
    void DropCover() { Release(srv[7]); cover = 0; }

    bool Texture(int slot, UINT tw, UINT th, UINT layers, DXGI_FORMAT fmt, UINT bytesPerTexel, const void* data,
                 bool oneD = false, bool asArray = false)
    {
        std::vector<D3D11_SUBRESOURCE_DATA> init(layers);
        for (UINT i = 0; i < layers; i++)
            init[i] = { (const char*)data + size_t(i) * tw * th * bytesPerTexel, tw * bytesPerTexel, tw * th * bytesPerTexel };
        ID3D11Resource* res = nullptr;
        D3D11_SHADER_RESOURCE_VIEW_DESC sd = {};
        sd.Format = fmt;
        HRESULT hr;
        if (oneD) {
            D3D11_TEXTURE1D_DESC d = { tw, 1, 1, fmt, D3D11_USAGE_IMMUTABLE, D3D11_BIND_SHADER_RESOURCE, 0, 0 };
            ID3D11Texture1D* t = nullptr;
            hr = dev->CreateTexture1D(&d, init.data(), &t); res = t;
            sd.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE1D; sd.Texture1D.MipLevels = 1;
        } else {
            D3D11_TEXTURE2D_DESC d = { tw, th, 1, layers, fmt, { 1, 0 }, D3D11_USAGE_IMMUTABLE,
                                       D3D11_BIND_SHADER_RESOURCE, 0, 0 };
            ID3D11Texture2D* t = nullptr;
            hr = dev->CreateTexture2D(&d, init.data(), &t); res = t;
            if (layers > 1 || asArray) {
                sd.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2DARRAY;
                sd.Texture2DArray.MipLevels = 1; sd.Texture2DArray.ArraySize = layers;
            } else {
                sd.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D; sd.Texture2D.MipLevels = 1;
            }
        }
        if (SUCCEEDED(hr)) hr = dev->CreateShaderResourceView(res, &sd, &srv[slot]);
        Release(res);
        return SUCCEEDED(hr);
    }

    bool LoadStyle(const Style& s)
    {
        style = &s;
        std::vector<float> pal(256 * 4, 1.0f);
        for (int i = 0; i < 256; i++) for (int k = 0; k < 3; k++) pal[i * 4 + k] = s.palette[i * 3 + k];
        UINT gw = UINT(s.grid[0]), gh = UINT(s.grid[1]);
        if (!Texture(0, gw, gh, 1, DXGI_FORMAT_R32_FLOAT, 4, s.brightness.data()) ||
            !Texture(1, gw, gh, 1, DXGI_FORMAT_R8_UINT, 1, s.photo.data()) ||
            !Texture(2, gw, gh, 1, DXGI_FORMAT_R8_UINT, 1, s.code.data()) ||
            !Texture(3, UINT(s.cell[0]), UINT(s.cell[1]), UINT(s.letters), DXGI_FORMAT_R32_FLOAT, 4, s.atlas.data(),
                     false, true) ||
            !Texture(4, 256, 1, 1, DXGI_FORMAT_R32G32B32A32_FLOAT, 16, pal.data(), true))
            return false;
        // Each stream's slot (two per column, in file order) and its fixed fields; PlaceStreams only moves the heads
        slots.assign(size_t(gw) * 2, GpuStream{ 1, 0, 0, 1, 0, {} });
        streamSlot.assign(size_t(s.StreamCount()), 0);
        std::vector<int> used(s.grid[0], 0);
        for (int i = 0; i < s.StreamCount(); i++) {
            const double* d = s.Stream(i);   // column, track, phase, tail, amp
            int c = int(d[0]);
            size_t at = size_t(c) * 2 + used[c]++;
            streamSlot[size_t(i)] = at;
            GpuStream& g = slots[at];
            g.track = int32_t(d[1]); g.tail = float(d[3]); g.amp = float(d[4]);
        }
        D3D11_BUFFER_DESC bd = { UINT(slots.size() * sizeof(GpuStream)), D3D11_USAGE_DYNAMIC,
                                 D3D11_BIND_SHADER_RESOURCE, D3D11_CPU_ACCESS_WRITE,
                                 D3D11_RESOURCE_MISC_BUFFER_STRUCTURED, sizeof(GpuStream) };
        if (FAILED(dev->CreateBuffer(&bd, nullptr, &streamBuf))) return false;
        D3D11_SHADER_RESOURCE_VIEW_DESC sd = {};
        sd.Format = DXGI_FORMAT_UNKNOWN;
        sd.ViewDimension = D3D11_SRV_DIMENSION_BUFFER;
        sd.Buffer.NumElements = UINT(slots.size());
        return SUCCEEDED(dev->CreateShaderResourceView(streamBuf, &sd, &srv[5]));
    }

    // Moves the stream heads to loop frame `frame` (fractional between frames) exactly as the style maker does:
    // h = track * ((phase + laps * frame / frames) % 1). Done on the CPU in double precision, so the shader's float
    // maths never has to hold a large time value. Gives stream 0's head row, for the smoothness check (--stats).
    // false: the upload failed (the device is gone), so the frame must not be drawn.
    bool PlaceStreams(double frame, double* head0 = nullptr)
    {
        const Style& s = *style;
        for (int i = 0; i < s.StreamCount(); i++) {
            const double* d = s.Stream(i);   // column, track, phase, tail, amp
            double u = d[2] + s.laps * frame / s.frames;
            double hRow = d[1] * (u - std::floor(u));   // Python's u % 1: never negative
            double k0 = std::floor(hRow);
            GpuStream& g = slots[streamSlot[size_t(i)]];
            g.k0 = int32_t(k0); g.f = float(hRow - k0);
            if (i == 0 && head0) *head0 = hRow;
        }
        D3D11_MAPPED_SUBRESOURCE m;
        if (FAILED(ctx->Map(streamBuf, 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) return false;
        memcpy(m.pData, slots.data(), slots.size() * sizeof(GpuStream));
        ctx->Unmap(streamBuf, 0);
        return true;
    }

    // 0 ok, 9 the window can't take a swap chain (4 if it is gone by now)
    int CreateChain(HWND target, UINT cw, UINT chh)
    {
        IDXGIDevice* dxgiDev = nullptr; IDXGIAdapter* adapter = nullptr; IDXGIFactory2* factory = nullptr;
        dev->QueryInterface(&dxgiDev);
        dxgiDev->GetAdapter(&adapter);
        adapter->GetParent(IID_PPV_ARGS(&factory));
        DXGI_SWAP_CHAIN_DESC1 d = {};
        d.Width = cw; d.Height = chh;
        d.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        d.SampleDesc.Count = 1;
        d.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        d.BufferCount = 2;
        d.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
        d.Flags = DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT;
        IDXGISwapChain1* c1 = nullptr;
        HRESULT hr = factory->CreateSwapChainForHwnd(dev, target, &d, nullptr, nullptr, &c1);
        if (SUCCEEDED(hr)) {
            factory->MakeWindowAssociation(target, DXGI_MWA_NO_ALT_ENTER | DXGI_MWA_NO_WINDOW_CHANGES);
            hr = c1->QueryInterface(&chain);
            Release(c1);
        }
        Release(factory); Release(adapter); Release(dxgiDev);
        if (FAILED(hr)) { fprintf(stderr, "could not attach to the window (0x%08lx)\n", hr); return IsWindow(target) ? 9 : 4; }
        chain->SetMaximumFrameLatency(1);
        waitable = chain->GetFrameLatencyWaitableObject();
        w = cw; h = chh;
        return MakeTarget() ? 0 : IsWindow(target) ? 9 : 4;
    }

    bool MakeTarget()
    {
        ID3D11Texture2D* back = nullptr;
        if (FAILED(chain->GetBuffer(0, IID_PPV_ARGS(&back)))) return false;
        HRESULT hr = dev->CreateRenderTargetView(back, nullptr, &rtv);
        Release(back);
        return SUCCEEDED(hr);
    }

    bool Resize(UINT cw, UINT chh)
    {
        ctx->OMSetRenderTargets(0, nullptr, nullptr);
        Release(rtv);
        if (FAILED(chain->ResizeBuffers(0, cw, chh, DXGI_FORMAT_UNKNOWN,
                                        DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT))) return false;
        w = cw; h = chh;
        return MakeTarget();
    }

    // Records one frame into `target` (tw x th). With a style, the picture covers the target (cropping the longer
    // side, never stretching); with none, the test pattern.
    void Encode(ID3D11RenderTargetView* target, UINT tw, UINT th, float seconds)
    {
        D3D11_MAPPED_SUBRESOURCE m;
        if (style) {
            // the same from frame to frame unless the size, colour table or fade changes: upload only then
            const Style& s = *style;
            RainConstants k = {};
            k.scale = std::max(float(tw) / s.width, float(th) / s.height);
            k.offset[0] = (tw - s.width * k.scale) / 2; k.offset[1] = (th - s.height * k.scale) / 2;
            k.strength = s.strength;
            k.crop[0] = s.crop[0]; k.crop[1] = s.crop[1];
            k.cell[0] = s.cell[0]; k.cell[1] = s.cell[1];
            k.view[0] = s.width; k.view[1] = s.height;
            k.useLut = srv[6] ? 1 : 0;
            k.cover = srv[7] ? cover : 0;
            k.target[0] = float(tw); k.target[1] = float(th);
            if ((!lastKValid || memcmp(&k, &lastK, sizeof k) != 0) && SUCCEEDED(ctx->Map(cb, 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) {
                memcpy(m.pData, &k, sizeof k);
                ctx->Unmap(cb, 0);
                lastK = k; lastKValid = true;
            }
        } else if (SUCCEEDED(ctx->Map(cb, 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) {
            float* f = (float*)m.pData;
            f[0] = seconds; f[1] = float(tw); f[2] = float(th); f[3] = 0;
            ctx->Unmap(cb, 0);
            lastKValid = false;
        }
        D3D11_VIEWPORT vp = { 0, 0, float(tw), float(th), 0, 1 };
        ctx->RSSetViewports(1, &vp);
        ctx->OMSetRenderTargets(1, &target, nullptr);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->VSSetShader(vs, nullptr, 0);
        ctx->PSSetShader(style ? rainPs : testPs, nullptr, 0);
        ctx->PSSetConstantBuffers(0, 1, &cb);
        if (style) { ctx->PSSetShaderResources(0, 8, srv); ctx->PSSetSamplers(0, 1, &sampler); }
        ctx->Draw(3, 0);
    }

    // Saves the frame just drawn into the window (before it is shown) as a 24-bit BMP. Loopscape will need the same
    // to take stills of a live wallpaper, for widget colours.
    bool Snapshot(const std::wstring& path)
    {
        ID3D11Texture2D* back = nullptr; ID3D11Texture2D* staging = nullptr;
        if (FAILED(chain->GetBuffer(0, IID_PPV_ARGS(&back)))) return false;
        D3D11_TEXTURE2D_DESC d;
        back->GetDesc(&d);
        d.Usage = D3D11_USAGE_STAGING; d.BindFlags = 0; d.CPUAccessFlags = D3D11_CPU_ACCESS_READ; d.MiscFlags = 0;
        bool ok = SUCCEEDED(dev->CreateTexture2D(&d, nullptr, &staging));
        D3D11_MAPPED_SUBRESOURCE m = {};
        if (ok) { ctx->CopyResource(staging, back); ok = SUCCEEDED(ctx->Map(staging, 0, D3D11_MAP_READ, 0, &m)); }
        FILE* f = nullptr;
        if (ok && !_wfopen_s(&f, path.c_str(), L"wb") && f) {
            UINT stride = (d.Width * 3 + 3) & ~3u;
            BITMAPFILEHEADER fh = { 0x4D42, DWORD(sizeof(BITMAPFILEHEADER) + sizeof(BITMAPINFOHEADER) + stride * d.Height),
                                    0, 0, DWORD(sizeof(BITMAPFILEHEADER) + sizeof(BITMAPINFOHEADER)) };
            BITMAPINFOHEADER ih = { sizeof ih, LONG(d.Width), LONG(d.Height), 1, 24, BI_RGB };
            fwrite(&fh, sizeof fh, 1, f); fwrite(&ih, sizeof ih, 1, f);
            std::vector<uint8_t> row(stride, 0);
            for (UINT y = d.Height; y-- > 0;) {        // BMP rows go bottom to top; the back buffer is BGRA
                const uint8_t* src = (const uint8_t*)m.pData + size_t(y) * m.RowPitch;
                for (UINT x = 0; x < d.Width; x++) memcpy(&row[x * 3], src + x * 4, 3);
                fwrite(row.data(), 1, stride, f);
            }
            ok = !ferror(f);
            ok = fclose(f) == 0 && ok;
        } else ok = false;
        if (m.pData) ctx->Unmap(staging, 0);
        Release(staging); Release(back);
        return ok;
    }

    // false: the device was lost
    bool Present()
    {
        return SUCCEEDED(chain->Present(1, 0));   // "occluded" counts as success
    }

    // Draws loop frames off-screen at the style's own size and saves each as raw RGB. 0 ok, 6 could not save.
    int Capture(const std::wstring& dir, const std::vector<int>& frames)
    {
        const Style& s = *style;
        D3D11_TEXTURE2D_DESC d = { UINT(s.width), UINT(s.height), 1, 1, DXGI_FORMAT_R8G8B8A8_UNORM, { 1, 0 },
                                   D3D11_USAGE_DEFAULT, D3D11_BIND_RENDER_TARGET, 0, 0 };
        ID3D11Texture2D* tex = nullptr; ID3D11Texture2D* staging = nullptr; ID3D11RenderTargetView* view = nullptr;
        int rc = 0;
        if (FAILED(dev->CreateTexture2D(&d, nullptr, &tex)) || FAILED(dev->CreateRenderTargetView(tex, nullptr, &view)))
            rc = 3;
        d.Usage = D3D11_USAGE_STAGING; d.BindFlags = 0; d.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        if (!rc && FAILED(dev->CreateTexture2D(&d, nullptr, &staging))) rc = 3;
        CreateDirectoryW(dir.c_str(), nullptr);
        std::vector<uint8_t> rgb(size_t(s.width) * s.height * 3);
        for (size_t n = 0; n < frames.size() && !rc; n++) {
            if (!PlaceStreams(frames[n])) { rc = 5; break; }
            Encode(view, d.Width, d.Height, 0);
            ctx->CopyResource(staging, tex);
            D3D11_MAPPED_SUBRESOURCE m;
            if (FAILED(ctx->Map(staging, 0, D3D11_MAP_READ, 0, &m))) { rc = 5; break; }
            for (int y = 0; y < s.height; y++) {
                const uint8_t* row = (const uint8_t*)m.pData + size_t(y) * m.RowPitch;
                for (int x = 0; x < s.width; x++)
                    memcpy(&rgb[(size_t(y) * s.width + x) * 3], row + x * 4, 3);
            }
            ctx->Unmap(staging, 0);
            wchar_t name[32];
            swprintf(name, 32, L"\\frame-%03d.rgb", frames[n]);
            FILE* f = nullptr;
            if (_wfopen_s(&f, (dir + name).c_str(), L"wb") || !f) { fprintf(stderr, "could not save a frame\n"); rc = 6; break; }
            bool ok = fwrite(rgb.data(), 1, rgb.size(), f) == rgb.size();
            ok = fclose(f) == 0 && ok;
            if (!ok) { rc = 6; break; }
        }
        Release(view); Release(staging); Release(tex);
        if (!rc) printf("saved %zu frames (%dx%d raw RGB) to %ls\n", frames.size(), s.width, s.height, dir.c_str());
        return rc;
    }

    ~Renderer()
    {
        if (ctx) ctx->ClearState();
        for (auto*& v : srv) Release(v);
        Release(streamBuf); Release(sampler);
        Release(rtv); Release(cb); Release(rainPs); Release(testPs); Release(vs);
        if (waitable) CloseHandle(waitable);
        Release(chain); Release(ctx); Release(dev);
    }
};

// ---- control pipe -----------------------------------------------------------------------------------------------
// With --pipe NAME the renderer takes commands from the tray app on \\.\pipe\NAME: one JSON object per line, one
// reply line per command, in order. The pipe has its own thread, but every command is carried out by the render loop
// between frames and only then answered, so an answered "ping" proves the drawing itself is alive, not just the pipe.
// Only the user running the renderer can open the pipe, only from this PC, and the name must be new (a pipe of that
// name already open elsewhere makes the renderer exit with code 7). The tray app makes a fresh name for each launch.
//
//   {"id":1,"cmd":"ping"}    -> {"id":1,"ok":true,"presented":96,"paused":false,"frame":123.4,"speed":1,
//                                "sincePresent":0.1,"waitTimeouts":0}
//                               presented = frames shown so far; 0 means nothing is on screen yet. sincePresent =
//                               seconds since the last frame was presented (grows while paused); waitTimeouts = times
//                               the swap chain wasn't ready for a frame within a second (that frame was skipped)
//   {"id":2,"cmd":"pause"}   -> {"id":2,"ok":true}   paused: no frames, no GPU work (after the first frame is shown)
//   {"id":3,"cmd":"resume"}  -> {"id":3,"ok":true}
//   {"id":4,"cmd":"set","name":"speed","value":2} -> {"id":4,"ok":true}   (speed 0.05-8)
//   {"id":6,"cmd":"set","name":"lut","value":"C:/Users/me/Loopscape/colors/code-rain-ice.cube"} -> ok, or ok:false
//                               if the table can't be read (then no table); "" drops it. Forward slashes: JSON escapes
//                               aren't read, so a value with a backslash is refused.
//   {"id":7,"cmd":"fade","ms":1000} -> {"id":7,"ok":true}   fades the --fade-from picture away over that long;
//                               an invalid duration drops the picture at once and gets ok:false.
//   {"id":8,"cmd":"freeze","path":"C:/.../still.bmp"} -> draws one more frame, saves it there (BMP), then pauses;
//                               answered once saved. The tray app shows that picture while mpv takes over, so a switch
//                               from live is a crossfade too.
//   {"id":5,"cmd":"quit"}    -> {"id":5,"ok":true}, then the renderer exits with code 0
// Anything else gets {"id":n,"ok":false,"error":"..."}, so a newer tray app can tell what an older renderer can do.

struct Command {
    std::string line, reply;
    HANDLE done = nullptr;
};

struct Control {
    std::wstring name;
    HANDLE event = nullptr;          // set when commands are waiting
    std::mutex lock;
    std::deque<Command*> queue;

    HANDLE pipe = INVALID_HANDLE_VALUE;

    // false: the pipe could not be made (or the name is taken)
    bool Start(const std::wstring& pipeName)
    {
        name = L"\\\\.\\pipe\\" + pipeName;
        event = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        if (!event) return false;
        // only this user (and the system) may open it
        std::wstring sddl = L"D:P(A;;GA;;;SY)";
        bool user = false;
        HANDLE token = nullptr;
        if (OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) {
            DWORD n = 0;
            GetTokenInformation(token, TokenUser, nullptr, 0, &n);
            std::vector<char> buf(n);
            LPWSTR sid = nullptr;
            if (n && GetTokenInformation(token, TokenUser, buf.data(), n, &n) &&
                ConvertSidToStringSidW(((TOKEN_USER*)buf.data())->User.Sid, &sid)) {
                sddl += L"(A;;GA;;;" + std::wstring(sid) + L")";
                LocalFree(sid);
                user = true;
            }
            CloseHandle(token);
        }
        if (!user) return false;   // a pipe only the system could open would be no use
        SECURITY_ATTRIBUTES sa = { sizeof sa, nullptr, FALSE };
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl.c_str(), SDDL_REVISION_1,
                                                                  &sa.lpSecurityDescriptor, nullptr)) return false;
        pipe = CreateNamedPipeW(name.c_str(), PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE,
                                PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
                                1, 4096, 4096, 0, &sa);
        LocalFree(sa.lpSecurityDescriptor);
        if (pipe == INVALID_HANDLE_VALUE) return false;
        std::thread([this] { Serve(); }).detach();
        return true;
    }

    Command* Take()
    {
        std::lock_guard<std::mutex> g(lock);
        if (queue.empty()) return nullptr;
        Command* c = queue.front();
        queue.pop_front();
        return c;
    }

    static void Answer(Command* c, const std::string& reply) { c->reply = reply; SetEvent(c->done); }

private:
    // One client at a time on the same pipe instance (kept, so nobody else can take the name in between)
    void Serve()
    {
        for (;;) {
            bool ok = ConnectNamedPipe(pipe, nullptr) || GetLastError() == ERROR_PIPE_CONNECTED;
            std::string buf;
            while (ok) {
                char tmp[1024];
                DWORD n = 0;
                if (!::ReadFile(pipe, tmp, sizeof tmp, &n, nullptr) || n == 0) break;
                buf.append(tmp, n);
                size_t nl;
                while (ok && (nl = buf.find('\n')) != std::string::npos) {
                    std::string line = buf.substr(0, nl);
                    buf.erase(0, nl + 1);
                    if (!line.empty() && line.back() == '\r') line.pop_back();
                    if (line.empty()) continue;
                    Command c;
                    c.line = line;
                    c.done = CreateEventW(nullptr, TRUE, FALSE, nullptr);
                    if (!c.done) { ok = false; break; }
                    { std::lock_guard<std::mutex> g(lock); queue.push_back(&c); }
                    SetEvent(event);
                    WaitForSingleObject(c.done, INFINITE);   // the render loop answers (or the process ends)
                    CloseHandle(c.done);
                    c.reply += "\n";
                    DWORD wrote = 0;
                    ok = WriteFile(pipe, c.reply.data(), DWORD(c.reply.size()), &wrote, nullptr) && wrote == c.reply.size();
                }
                if (buf.size() > 4096) break;              // an unfinished line that long is no command: a confused client
            }
            DisconnectNamedPipe(pipe);
        }
    }
};

static size_t JsonValueStart(const std::string& j, const char* key)
{
    int depth = 0;
    for (size_t p = 0; (p = j.find_first_of("\"{}[]", p)) != std::string::npos; p++) {
        if (j[p] == '{' || j[p] == '[') depth++;
        else if (j[p] == '}' || j[p] == ']') depth--;
        else {
            size_t first = ++p;
            while (p < j.size() && j[p] != '"') p += j[p] == '\\' ? 2 : 1;
            if (p >= j.size()) break;
            if (depth != 1 || j.compare(first, p - first, key) != 0) continue;
            size_t colon = j.find_first_not_of(" \t\r", p + 1);
            if (colon != std::string::npos && j[colon] == ':') return j.find_first_not_of(" \t\r", colon + 1);
        }
    }
    return std::string::npos;
}

static bool JsonValueEnds(const std::string& j, size_t p)
{
    p = j.find_first_not_of(" \t\r", p);
    return p != std::string::npos && (j[p] == ',' || j[p] == '}');
}

// A plain JSON string value under "key" (no escapes); an empty string is still a value.
static std::optional<std::string> JsonWord(const std::string& j, const char* key)
{
    size_t p = JsonValueStart(j, key);
    if (p == std::string::npos || j[p] != '"') return std::nullopt;
    size_t e = j.find('"', p + 1);
    if (e == std::string::npos || !JsonValueEnds(j, e + 1)) return std::nullopt;
    std::string w = j.substr(p + 1, e - p - 1);
    for (unsigned char c : w)
        if (c == '\\' || c < 0x20) return std::nullopt;
    return w;
}

static bool JsonNumber(const std::string& j, const char* key, double& out)
{
    size_t p = JsonValueStart(j, key);
    if (p == std::string::npos) return false;
    // strtod also accepts non-JSON numbers; check the whole token before using it.
    const char* digits = "0123456789";
    size_t first = p + (j[p] == '-');
    size_t end = j.find_first_not_of(digits, first);
    if (end == std::string::npos || end == first || (j[first] == '0' && end != first + 1)) return false;
    if (j[end] == '.') {
        size_t fraction = end + 1;
        end = j.find_first_not_of(digits, fraction);
        if (end == std::string::npos || end == fraction) return false;
    }
    char* e;
    double v = strtod(j.c_str() + p, &e);
    size_t numberEnd = size_t(e - j.c_str());
    if (numberEnd < end || (numberEnd > end && j[end] != 'e' && j[end] != 'E')) return false;
    if (!std::isfinite(v) || !JsonValueEnds(j, numberEnd)) return false;
    out = v;
    return true;
}

static std::string Quote(const std::string& s)
{
    std::string q = "\"";
    for (char c : s) {
        if (c == '"' || c == '\\') { q += '\\'; q += c; }
        else if ((unsigned char)c < 0x20) { char b[8]; sprintf_s(b, "\\u%04x", c); q += b; }
        else q += c;
    }
    return q + "\"";
}

static std::wstring Wide(const std::string& s)
{
    if (s.empty()) return L"";
    int n = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, s.data(), int(s.size()), nullptr, 0);
    if (n <= 0) return L"";
    std::wstring w(size_t(n), L'\0');
    MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, s.data(), int(s.size()), &w[0], n);
    return w;
}

static bool ClientSize(HWND h, UINT& w, UINT& hh)
{
    RECT r;
    if (!GetClientRect(h, &r)) return false;
    w = UINT(std::max<LONG>(1, r.right - r.left)); hh = UINT(std::max<LONG>(1, r.bottom - r.top));
    return true;
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int)
{
    QueryPerformanceFrequency(&g_freq);
    double start = Now();
    // output goes to the pipe or file it was started with (the tray app reads a pipe); failing that, to the console
    // it was started from, if any; otherwise nowhere
    if (!GetStdHandle(STD_OUTPUT_HANDLE) && AttachConsole(ATTACH_PARENT_PROCESS)) {
        FILE* f; freopen_s(&f, "CONOUT$", "w", stdout); freopen_s(&f, "CONOUT$", "w", stderr);
    }
    setvbuf(stdout, nullptr, _IONBF, 0);

    Options o;
    if (!ParseArgs(o)) {
        fprintf(stderr, "usage: loopscape-live.exe (--hwnd N | --window) [--style DIR] [--fps 1-60] [--seconds S] "
                        "[--stats] [--speed X] [--speed-change-at S X] [--snapshot-at S FILE.bmp]\n"
                        "       [--require-level 11_0|11_1|12_0|12_1|12_2] [--pipe NAME] [--parent PID] [--hang-after S] [--lose-device-after S] [--no-frames-after S]\n"
                        "       [--lut FILE.cube] [--fade-from IMAGE]\n"
                        "       loopscape-live.exe --style DIR --capture OUT --frames 0,1,960\n");
        return 2;
    }
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);   // sizes in physical pixels

    // the tray app's process, held open so a reused process id can't keep us alive
    HANDLE parent = nullptr;
    if (o.parent) {
        parent = OpenProcess(SYNCHRONIZE, FALSE, o.parent);
        if (!parent || WaitForSingleObject(parent, 0) == WAIT_OBJECT_0) { fprintf(stderr, "the tray app is gone\n"); return 8; }
    }
    // the pipe first, so the tray app can already tell "starting" from "not there"
    // never freed: its pipe thread may still be blocked in pipe I/O when we return; it ends with the process
    Control& control = *new Control;
    if (!o.pipe.empty() && !control.Start(o.pipe)) { fprintf(stderr, "could not make the control pipe\n"); return 7; }

    Style style;
    if (!o.style.empty()) {
        std::string err = style.Load(o.style);
        if (!err.empty()) { fprintf(stderr, "style data: %s\n", err.c_str()); return 6; }
    }

    Renderer r;
    int rc = r.CreateDevice(o.require);
    if (rc) return rc;
    if (!o.style.empty() && !r.LoadStyle(style)) { fprintf(stderr, "could not upload the style data\n"); return 6; }
    if (!o.lut.empty() && !r.LoadLut(o.lut)) fprintf(stderr, "could not read the colour table; drawing in the style's own colours\n");
    if (!o.fadeFrom.empty()) {
        CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        if (!r.LoadCover(o.fadeFrom)) fprintf(stderr, "could not read the picture to fade from\n");
    }
    if (!o.capture.empty()) return r.Capture(o.capture, o.frames);

    HWND target = o.ownWindow ? MakeTestWindow() : o.target;
    if (!target || !IsWindow(target)) { fprintf(stderr, "no such window\n"); return 4; }
    UINT w, h;
    if (!ClientSize(target, w, h)) return 4;
    rc = r.CreateChain(target, w, h);
    if (rc) return rc;

    // a high-resolution timer so waiting for the next frame is a sleep, not a busy loop
    HANDLE timer = CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
    if (!timer) timer = CreateWaitableTimerW(nullptr, TRUE, nullptr);
    const double period = 1.0 / o.fps;
    double next = Now(), firstPresent = 0;
    long long frames = 0, missed = 0, resizes = 0, waitTimeouts = 0;
    std::vector<double> intervals;
    double last = 0;
    int exitCode = 0;

    // The loop clock, in the style's own frames. It moves by speed x elapsed time, so changing speed changes how fast
    // it moves from here on and never where it is: nothing jumps. Wraps at the loop length, where frame N = frame 0.
    double speed = o.speed, clock = 0, prevNow = -1, prevHead = 0, worstJump = 0;
    bool changed = false, paused = false;
    double fadeStart = -1, fadeLength = 0;   // the cover picture's fade, once asked for
    Command* freeze = nullptr;               // a "freeze" waiting for the next frame
    std::wstring freezePath;

    for (;;) {
        // the test window's messages; an external window's belong to its own process
        MSG m;
        bool quit = false;
        while (PeekMessageW(&m, nullptr, 0, 0, PM_REMOVE)) {
            if (m.message == WM_QUIT) quit = true;
            TranslateMessage(&m); DispatchMessageW(&m);
        }
        if (quit) break;
        if (!IsWindow(target)) { exitCode = 4; break; }
        if (parent && WaitForSingleObject(parent, 0) == WAIT_OBJECT_0) { exitCode = 8; break; }
        if (o.seconds > 0 && Now() - start >= o.seconds) break;
        if (o.hangAfter >= 0 && Now() - start >= o.hangAfter) Sleep(INFINITE);   // test: a frozen renderer
        if (o.loseAfter >= 0 && Now() - start >= o.loseAfter) { exitCode = 5; break; }   // test: a lost device

        // the tray app's commands, carried out here between frames, then answered
        bool quitCommand = false, redraw = false;
        while (Command* c = control.Take()) {
            double id = 0;
            bool hasId = JsonNumber(c->line, "id", id);
            std::string head = std::string("{") + (hasId ? "\"id\":" + std::to_string((long long)id) + "," : "");
            std::string cmd = JsonWord(c->line, "cmd").value_or("");
            char extra[160];
            if (cmd == "ping") {
                // sincePresent: seconds since the last frame went to the screen (0 before the first)
                snprintf(extra, sizeof extra, ",\"presented\":%lld,\"paused\":%s,\"frame\":%.2f,\"speed\":%.3f,"
                         "\"sincePresent\":%.1f,\"waitTimeouts\":%lld",
                         frames, paused ? "true" : "false", clock, speed, frames > 0 ? Now() - last : 0.0, waitTimeouts);
                Control::Answer(c, head + "\"ok\":true" + extra + "}");
            } else if (cmd == "pause") {
                paused = true;
                Control::Answer(c, head + "\"ok\":true}");
            } else if (cmd == "resume") {
                if (paused) { paused = false; prevNow = -1; next = Now(); }   // carry on from where it stood
                Control::Answer(c, head + "\"ok\":true}");
            } else if (cmd == "set") {
                double v = 0;
                std::string name = JsonWord(c->line, "name").value_or("");
                if (name == "speed" && JsonNumber(c->line, "value", v) && v >= 0.05 && v <= 8) {
                    speed = v;
                    Control::Answer(c, head + "\"ok\":true}");
                } else if (name == "lut" && style.frames) {
                    auto value = JsonWord(c->line, "value");
                    std::wstring path = value ? Wide(*value) : L"";
                    if (!value || (!value->empty() && path.empty()))
                        Control::Answer(c, head + "\"ok\":false,\"error\":\"invalid colour table path\"}");
                    else {
                        bool ok = r.LoadLut(path);
                        if (ok) redraw = true;
                        Control::Answer(c, head + (ok ? "\"ok\":true}" : "\"ok\":false,\"error\":\"could not read the colour table\"}"));
                    }
                } else Control::Answer(c, head + "\"ok\":false,\"error\":\"unknown setting or value out of range\"}");
            } else if (cmd == "fade") {
                double ms = 0;
                bool ok = JsonNumber(c->line, "ms", ms) && ms >= 0 && ms <= 60000;
                if (!ok || ms == 0) { r.DropCover(); fadeStart = -1; redraw = true; }
                else { fadeStart = Now(); fadeLength = ms / 1000; }
                Control::Answer(c, head + (ok ? "\"ok\":true}" : "\"ok\":false,\"error\":\"ms out of range\"}"));
            } else if (cmd == "freeze") {
                freezePath = Wide(JsonWord(c->line, "path").value_or(""));
                if (freezePath.empty() || freeze) Control::Answer(c, head + "\"ok\":false,\"error\":\"no path, or a freeze is under way\"}");
                else {
                    c->reply = head;      // answered after the next frame
                    freeze = c;
                    if (paused) prevNow = -1;   // the same moment again: the clock doesn't move
                }
            } else if (cmd == "quit") {
                Control::Answer(c, head + "\"ok\":true}");
                quitCommand = true;
            } else Control::Answer(c, head + "\"ok\":false,\"error\":" + Quote("unknown command " + cmd) + "}");
        }
        if (quitCommand) break;

        // paused (once something is on screen): sleep until a command, the tray app ending, or a periodic check
        if (paused && frames > 0 && !freeze && !redraw && fadeStart < 0) {
            HANDLE waits[2]; DWORD n = 0;
            if (control.event) waits[n++] = control.event;
            if (parent) waits[n++] = parent;
            MsgWaitForMultipleObjects(n, waits, FALSE, 250, QS_ALLINPUT);
            continue;
        }

        UINT cw, chh;
        if (ClientSize(target, cw, chh) && (cw != r.w || chh != r.h)) {
            if (!r.Resize(cw, chh)) { exitCode = IsWindow(target) ? 9 : 4; break; }
            resizes++;
        }

        // wait until the swap chain can take a frame, then until this frame's moment. Not ready within a second: the
        // screen isn't taking frames (seen once after unlocking the PC, for two minutes). Skip the frame and carry on
        // answering commands; the ping's "sincePresent" lets the tray app see it and start a fresh renderer.
        DWORD ready = WaitForSingleObjectEx(r.waitable, 1000, FALSE);
        if (ready == WAIT_TIMEOUT) { waitTimeouts++; continue; }
        if (o.noFramesAfter >= 0 && Now() - start >= o.noFramesAfter) { Sleep(100); continue; }   // test: no frames
        double now = Now();
        if (now < next) {
            LARGE_INTEGER due; due.QuadPart = -LONGLONG((next - now) * 1e7);   // 100 ns units, relative
            if (timer && SetWaitableTimer(timer, &due, 0, nullptr, nullptr, FALSE))
                WaitForSingleObject(timer, 1000);
            else
                Sleep(DWORD((next - now) * 1000));
        }
        now = Now();
        if (now - next > period) {                      // fell behind: skip the missed moments instead of rushing
            missed += LONGLONG((now - next) / period);
            next = now;
        }
        next += period;

        if (style.frames) {
            if (!changed && o.changeAt >= 0 && now - start >= o.changeAt) { speed = o.changeTo; changed = true; }
            double step = paused || prevNow < 0 ? 0 : speed * (now - prevNow) * style.fps;
            clock = std::fmod(clock + step, double(style.frames));
            prevNow = now;
            double head = 0;
            if (!r.PlaceStreams(clock, o.stats ? &head : nullptr)) { exitCode = IsWindow(target) ? 5 : 4; break; }   // gone: Explorer restarted
            if (o.stats && frames > 0 && style.StreamCount() > 0) {
                // how far stream 0's head moved against how far this frame's clock step says it should have, both
                // taken around the track (a long stall can carry it more than once around)
                double track = style.Stream(0)[1];
                double expected = track * style.laps * step / style.frames;
                double off = head - prevHead - expected;
                off -= track * std::floor(off / track + 0.5);
                worstJump = std::max(worstJump, std::fabs(off));
            }
            prevHead = head;
        }
        if (fadeStart >= 0) {
            // When paused, show the incoming style before going to sleep.
            double u = paused ? 1.0 : std::min(1.0, (now - fadeStart) / fadeLength);
            r.cover = float(1 - u * u * (3 - 2 * u));   // ease in and out, as the tray app's own fades
            if (u >= 1) { r.DropCover(); fadeStart = -1; }
        }
        r.Encode(r.rtv, r.w, r.h, float(now - start));
        if (freeze) {
            bool ok = r.Snapshot(freezePath);
            Control::Answer(freeze, freeze->reply + (ok ? "\"ok\":true}" : "\"ok\":false,\"error\":\"could not save the frame\"}"));
            freeze = nullptr;
            paused = true;
        }
        if (o.snapshotAt >= 0 && now - start >= o.snapshotAt) {
            printf(r.Snapshot(o.snapshot) ? "saved the frame shown at %.1f s\n" : "could not save the frame at %.1f s\n",
                   now - start);
            o.snapshotAt = -1;
        }
        if (!r.Present()) { exitCode = IsWindow(target) ? 5 : 4; break; }
        double t = Now();
        if (frames == 0) firstPresent = t - start;
        else if (o.stats) intervals.push_back(t - last);   // only kept when asked for, so long runs don't grow
        last = t;
        frames++;
    }

    if (o.stats) {
        double total = Now() - start, mean = 0;
        for (double d : intervals) mean += d;
        if (!intervals.empty()) mean /= intervals.size();
        std::vector<double> s = intervals;
        std::sort(s.begin(), s.end());
        double p99 = s.empty() ? 0 : s[size_t(0.99 * (s.size() - 1))];
        double worst = s.empty() ? 0 : s.back();
        printf("device feature level %d_%d, size %ux%u\n", r.level >> 12, (r.level >> 8) & 0xf, r.w, r.h);
        printf("first frame after %.0f ms; %lld frames in %.1f s = %.2f fps (target %d)\n",
               firstPresent * 1000, frames, total, frames / std::max(total - firstPresent, 1e-9), o.fps);
        printf("frame interval mean %.1f ms, p99 %.1f ms, worst %.1f ms; skipped %lld; resizes %lld\n",
               mean * 1000, p99 * 1000, worst * 1000, missed, resizes);
        if (style.frames)
            printf("loop position %.2f of %d frames; speed %.2f%s; largest head jump %.6f rows\n", clock, style.frames,
                   speed, changed ? " (changed during the run)" : "", worstJump);
    }
    if (freeze) Control::Answer(freeze, freeze->reply + "\"ok\":false,\"error\":\"ending\"}");
    if (timer) CloseHandle(timer);
    if (parent) CloseHandle(parent);
    return exitCode;
}
