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
//   loopscape-live.exe --style DIR --capture OUT --frames 0,1,960
//            draws those loop frames off-screen at the style's own size and saves them as raw RGB
//            (OUT\frame-NNN.rgb), for comparing with the answer key; no window
//
// Exit codes: 0 done, 2 bad arguments, 3 no suitable graphics device (the tray then keeps the video),
//             4 the window is gone or could not be used, 5 the device was lost, 6 the style data is missing or bad.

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
#include <string>
#include <vector>
#include <algorithm>

#include "out/test_vs.h"
#include "out/test_ps.h"
#include "out/rain_ps.h"

#pragma comment(lib, "d3d11.lib")
#pragma comment(lib, "dxgi.lib")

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
        else ok = false;
    }
    LocalFree(argv);
    if (!ok || o.fps < 1 || o.fps > 60 || o.seconds < 0) return false;
    if (o.speed < 0.05 || o.speed > 8 || (o.changeAt >= 0 && (o.changeTo < 0.05 || o.changeTo > 8))) return false;
    if (!o.capture.empty()) return !o.style.empty() && !o.frames.empty() && !o.ownWindow && !o.target;
    return o.frames.empty() && o.ownWindow != (o.target != nullptr);
}

// ---- style data -------------------------------------------------------------------------------------------------

static bool ReadFile(const std::wstring& path, std::vector<char>& out)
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
        if (!ReadFile(dir + L"\\meta.json", m)) return "no meta.json";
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
        if (!ReadFile(dir + L"\\brightness.f32", brightness) || brightness.size() != cells * 4) return "bad brightness.f32";
        if (!ReadFile(dir + L"\\photo_letter.u8", photo) || photo.size() != cells) return "bad photo_letter.u8";
        if (!ReadFile(dir + L"\\code_letter.u8", code) || code.size() != cells) return "bad code_letter.u8";
        size_t glyph = size_t(cell[0]) * cell[1] * 4;
        if (!ReadFile(dir + L"\\atlas.f32", atlas) || atlas.empty() || atlas.size() % glyph) return "bad atlas.f32";
        letters = int(atlas.size() / glyph);
        if (letters > 256) return "too many letters in atlas.f32";
        for (size_t i = 0; i < cells; i++)
            if ((uint8_t)photo[i] >= letters || (uint8_t)code[i] >= letters) return "a letter index is outside the atlas";
        std::vector<char> raw;
        if (!ReadFile(dir + L"\\palette.f32", raw) || raw.size() != 256 * 3 * sizeof(float)) return "bad palette.f32";
        palette.resize(256 * 3);
        memcpy(palette.data(), raw.data(), raw.size());
        for (float x : palette) if (!std::isfinite(x)) return "bad palette.f32";
        if (!ReadFile(dir + L"\\streams.f64", raw) || raw.size() % (5 * sizeof(double))) return "bad streams.f64";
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
struct RainConstants { float offset[2], scale, strength; int32_t crop[2], cell[2], view[2], unused[2]; };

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
    ID3D11ShaderResourceView* srv[6] = {};
    ID3D11Buffer* streamBuf = nullptr;
    std::vector<GpuStream> slots;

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
        return 0;
    }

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
        slots.assign(size_t(gw) * 2, GpuStream{ 1, 0, 0, 1, 0, {} });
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
    // maths never has to hold a large time value. Gives stream 0's head row, for the smoothness check.
    // false: the upload failed (the device is gone), so the frame must not be drawn.
    bool PlaceStreams(double frame, double* head0 = nullptr)
    {
        const Style& s = *style;
        std::vector<int> used(s.grid[0], 0);
        for (auto& g : slots) g.amp = 0;
        for (int i = 0; i < s.StreamCount(); i++) {
            const double* d = s.Stream(i);   // column, track, phase, tail, amp
            double u = d[2] + s.laps * frame / s.frames;
            double hRow = d[1] * (u - std::floor(u));   // Python's u % 1: never negative
            double k0 = std::floor(hRow);
            int c = int(d[0]);
            GpuStream& g = slots[size_t(c) * 2 + used[c]++];
            g.track = int32_t(d[1]); g.k0 = int32_t(k0); g.f = float(hRow - k0);
            g.tail = float(d[3]); g.amp = float(d[4]);
            if (i == 0 && head0) *head0 = hRow;
        }
        D3D11_MAPPED_SUBRESOURCE m;
        if (FAILED(ctx->Map(streamBuf, 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) return false;
        memcpy(m.pData, slots.data(), slots.size() * sizeof(GpuStream));
        ctx->Unmap(streamBuf, 0);
        return true;
    }

    // 0 ok, 4 the window can't take a swap chain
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
        if (FAILED(hr)) { fprintf(stderr, "could not attach to the window (0x%08lx)\n", hr); return 4; }
        chain->SetMaximumFrameLatency(1);
        waitable = chain->GetFrameLatencyWaitableObject();
        w = cw; h = chh;
        return MakeTarget() ? 0 : 4;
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
        if (SUCCEEDED(ctx->Map(cb, 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) {
            if (style) {
                const Style& s = *style;
                RainConstants k = {};
                k.scale = std::max(float(tw) / s.width, float(th) / s.height);
                k.offset[0] = (tw - s.width * k.scale) / 2; k.offset[1] = (th - s.height * k.scale) / 2;
                k.strength = s.strength;
                k.crop[0] = s.crop[0]; k.crop[1] = s.crop[1];
                k.cell[0] = s.cell[0]; k.cell[1] = s.cell[1];
                k.view[0] = s.width; k.view[1] = s.height;
                memcpy(m.pData, &k, sizeof k);
            } else {
                float* f = (float*)m.pData;
                f[0] = seconds; f[1] = float(tw); f[2] = float(th); f[3] = 0;
            }
            ctx->Unmap(cb, 0);
        }
        D3D11_VIEWPORT vp = { 0, 0, float(tw), float(th), 0, 1 };
        ctx->RSSetViewports(1, &vp);
        ctx->OMSetRenderTargets(1, &target, nullptr);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->VSSetShader(vs, nullptr, 0);
        ctx->PSSetShader(style ? rainPs : testPs, nullptr, 0);
        ctx->PSSetConstantBuffers(0, 1, &cb);
        if (style) ctx->PSSetShaderResources(0, 6, srv);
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
        Release(streamBuf);
        Release(rtv); Release(cb); Release(rainPs); Release(testPs); Release(vs);
        if (waitable) CloseHandle(waitable);
        Release(chain); Release(ctx); Release(dev);
    }
};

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
                        "       [--require-level 11_0|11_1|12_0|12_1|12_2]\n"
                        "       loopscape-live.exe --style DIR --capture OUT --frames 0,1,960\n");
        return 2;
    }
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);   // sizes in physical pixels

    Style style;
    if (!o.style.empty()) {
        std::string err = style.Load(o.style);
        if (!err.empty()) { fprintf(stderr, "style data: %s\n", err.c_str()); return 6; }
    }

    Renderer r;
    int rc = r.CreateDevice(o.require);
    if (rc) return rc;
    if (!o.style.empty() && !r.LoadStyle(style)) { fprintf(stderr, "could not upload the style data\n"); return 6; }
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
    long long frames = 0, missed = 0, resizes = 0;
    std::vector<double> intervals;
    double last = 0;
    int exitCode = 0;

    // The loop clock, in the style's own frames. It moves by speed x elapsed time, so changing speed changes how fast
    // it moves from here on and never where it is: nothing jumps. Wraps at the loop length, where frame N = frame 0.
    double speed = o.speed, clock = 0, prevNow = -1, prevHead = 0, worstJump = 0;
    bool changed = false;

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
        if (o.seconds > 0 && Now() - start >= o.seconds) break;

        UINT cw, chh;
        if (ClientSize(target, cw, chh) && (cw != r.w || chh != r.h)) {
            if (!r.Resize(cw, chh)) { exitCode = 4; break; }
            resizes++;
        }

        // wait until the swap chain can take a frame, then until this frame's moment
        WaitForSingleObjectEx(r.waitable, 1000, TRUE);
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
            double step = prevNow < 0 ? 0 : speed * (now - prevNow) * style.fps;
            clock = std::fmod(clock + step, double(style.frames));
            prevNow = now;
            double head = 0;
            if (!r.PlaceStreams(clock, &head)) { exitCode = 5; break; }
            if (frames > 0 && style.StreamCount() > 0) {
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
        r.Encode(r.rtv, r.w, r.h, float(now - start));
        if (o.snapshotAt >= 0 && now - start >= o.snapshotAt) {
            printf(r.Snapshot(o.snapshot) ? "saved the frame shown at %.1f s\n" : "could not save the frame at %.1f s\n",
                   now - start);
            o.snapshotAt = -1;
        }
        if (!r.Present()) { exitCode = 5; break; }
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
    if (timer) CloseHandle(timer);
    return exitCode;
}
