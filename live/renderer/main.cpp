// Loopscape live renderer (experiment): draws a wallpaper with Direct3D 11 into a window it is given.
//
// Step 2 of the code-rain trial: the empty renderer. It proves the parts every live style needs: a hardware Direct3D 11
// device (feature level 11_0 or better, never the software rasterizer), a flip-model swap chain on someone else's
// window (the tray app's desktop host, like mpv's --wid), following that window's size, and a steady capped frame
// rate (24 fps by default) that costs nothing between frames.
//
//   loopscape-live.exe --hwnd <number>   draw into that window (it belongs to another process)
//   loopscape-live.exe --window          open a test window of its own
//   options: --fps N (1-60, default 24)   --seconds S (quit after S seconds)   --stats (print timings at the end)
//            --require-level 11_0|11_1|12_0|12_1|12_2 (refuse devices below it; tests the fallback path)
//
// Exit codes: 0 done, 2 bad arguments, 3 no suitable graphics device (the tray then keeps the video),
//             4 the window is gone or could not be used, 5 the device was lost.

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <shellapi.h>
#include <d3d11.h>
#include <dxgi1_3.h>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <cwchar>
#include <vector>
#include <algorithm>

#include "out/test_vs.h"
#include "out/test_ps.h"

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

static bool ParseArgs(Options& o)
{
    int argc; wchar_t** argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    for (int i = 1; i < argc; i++) {
        const wchar_t* a = argv[i];
        const wchar_t* v = i + 1 < argc ? argv[i + 1] : nullptr;
        if (!wcscmp(a, L"--hwnd") && v) { o.target = (HWND)(INT_PTR)_wcstoi64(v, nullptr, 10); i++; }
        else if (!wcscmp(a, L"--window")) o.ownWindow = true;
        else if (!wcscmp(a, L"--fps") && v) { o.fps = _wtoi(v); i++; }
        else if (!wcscmp(a, L"--seconds") && v) { o.seconds = _wtof(v); i++; }
        else if (!wcscmp(a, L"--stats")) o.stats = true;
        else if (!wcscmp(a, L"--require-level") && v) { if (!ParseLevel(v, o.require)) return false; i++; }
        else return false;
    }
    LocalFree(argv);
    if (o.fps < 1 || o.fps > 60 || o.seconds < 0) return false;
    return o.ownWindow != (o.target != nullptr);
}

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
    ID3D11PixelShader* ps = nullptr;
    ID3D11Buffer* cb = nullptr;
    UINT w = 0, h = 0;
    D3D_FEATURE_LEVEL level = D3D_FEATURE_LEVEL_11_0;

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
            FAILED(dev->CreatePixelShader(g_test_ps, sizeof g_test_ps, nullptr, &ps))) return 3;
        D3D11_BUFFER_DESC bd = { 16, D3D11_USAGE_DYNAMIC, D3D11_BIND_CONSTANT_BUFFER, D3D11_CPU_ACCESS_WRITE, 0, 0 };
        if (FAILED(dev->CreateBuffer(&bd, nullptr, &cb))) return 3;
        return 0;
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

    // false: the device was lost
    bool Draw(float seconds)
    {
        D3D11_MAPPED_SUBRESOURCE m;
        if (SUCCEEDED(ctx->Map(cb, 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) {
            float* f = (float*)m.pData;
            f[0] = seconds; f[1] = float(w); f[2] = float(h); f[3] = 0;
            ctx->Unmap(cb, 0);
        }
        D3D11_VIEWPORT vp = { 0, 0, float(w), float(h), 0, 1 };
        ctx->RSSetViewports(1, &vp);
        ctx->OMSetRenderTargets(1, &rtv, nullptr);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->VSSetShader(vs, nullptr, 0);
        ctx->PSSetShader(ps, nullptr, 0);
        ctx->PSSetConstantBuffers(0, 1, &cb);
        ctx->Draw(3, 0);
        HRESULT hr = chain->Present(1, 0);
        return hr != DXGI_ERROR_DEVICE_REMOVED && hr != DXGI_ERROR_DEVICE_RESET;
    }

    ~Renderer()
    {
        if (ctx) ctx->ClearState();
        Release(rtv); Release(cb); Release(ps); Release(vs);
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
        fprintf(stderr, "usage: loopscape-live.exe (--hwnd N | --window) [--fps 1-60] [--seconds S] [--stats] "
                        "[--require-level 11_0|11_1|12_0|12_1|12_2]\n");
        return 2;
    }
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);   // sizes in physical pixels
    HWND target = o.ownWindow ? MakeTestWindow() : o.target;
    if (!target || !IsWindow(target)) { fprintf(stderr, "no such window\n"); return 4; }

    Renderer r;
    int rc = r.CreateDevice(o.require);
    if (rc) return rc;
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
            SetWaitableTimer(timer, &due, 0, nullptr, nullptr, FALSE);
            WaitForSingleObject(timer, INFINITE);
        }
        now = Now();
        if (now - next > period) {                      // fell behind: skip the missed moments instead of rushing
            missed += LONGLONG((now - next) / period);
            next = now;
        }
        next += period;

        if (!r.Draw(float(now - start))) { exitCode = 5; break; }
        double t = Now();
        if (frames == 0) firstPresent = t - start;
        else intervals.push_back(t - last);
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
    }
    if (timer) CloseHandle(timer);
    return exitCode;
}
