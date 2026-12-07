// Stand-in for the tray app while testing the live renderer: opens a window with a child "host" window inside it, the
// way Loopscape's Surface puts a host window inside the desktop's WorkerW, prints the host's handle, and keeps it alive
// for a while. The renderer, a separate process, is then pointed at it with --hwnd.
//
//   loopscape-live-testhost.exe [--seconds S] [--size W H] [--resize-after S W H]

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <cstdio>
#include <cwchar>

static HWND g_host;

static LRESULT CALLBACK Proc(HWND h, UINT m, WPARAM w, LPARAM l)
{
    if (m == WM_SIZE && g_host) MoveWindow(g_host, 0, 0, LOWORD(l), HIWORD(l), TRUE);
    if (m == WM_DESTROY) { PostQuitMessage(0); return 0; }
    return DefWindowProcW(h, m, w, l);
}

int WINAPI wWinMain(HINSTANCE inst, HINSTANCE, PWSTR, int)
{
    if (!GetStdHandle(STD_OUTPUT_HANDLE) && AttachConsole(ATTACH_PARENT_PROCESS)) { FILE* f; freopen_s(&f, "CONOUT$", "w", stdout); }
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    int argc; wchar_t** argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    double seconds = 30, resizeAt = -1;
    int w = 1280, h = 720, rw = 0, rh = 0;
    for (int i = 1; i < argc; i++) {
        if (!wcscmp(argv[i], L"--seconds") && i + 1 < argc) seconds = _wtof(argv[++i]);
        else if (!wcscmp(argv[i], L"--size") && i + 2 < argc) { w = _wtoi(argv[++i]); h = _wtoi(argv[++i]); }
        else if (!wcscmp(argv[i], L"--resize-after") && i + 3 < argc) {
            resizeAt = _wtof(argv[++i]); rw = _wtoi(argv[++i]); rh = _wtoi(argv[++i]);
        }
    }
    WNDCLASSW wc = {};
    wc.lpfnWndProc = Proc; wc.hInstance = inst; wc.lpszClassName = L"LoopscapeLiveTestHost";
    wc.hCursor = LoadCursor(nullptr, IDC_ARROW);
    RegisterClassW(&wc);
    RECT r = { 0, 0, w, h };
    AdjustWindowRect(&r, WS_OVERLAPPEDWINDOW, FALSE);
    HWND top = CreateWindowExW(0, wc.lpszClassName, L"Loopscape live: test host", WS_OVERLAPPEDWINDOW | WS_VISIBLE,
                               60, 60, r.right - r.left, r.bottom - r.top, nullptr, nullptr, inst, nullptr);
    WNDCLASSW hc = {};
    hc.lpfnWndProc = DefWindowProcW; hc.hInstance = inst; hc.lpszClassName = L"LoopscapeLiveTestChild";
    RegisterClassW(&hc);
    g_host = CreateWindowExW(0, hc.lpszClassName, L"", WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS, 0, 0, w, h, top,
                             nullptr, inst, nullptr);
    printf("%lld\n", (long long)(INT_PTR)g_host);
    fflush(stdout);
    ULONGLONG t0 = GetTickCount64();
    bool resized = false;
    MSG m;
    for (;;) {
        while (PeekMessageW(&m, nullptr, 0, 0, PM_REMOVE)) {
            if (m.message == WM_QUIT) return 0;
            TranslateMessage(&m); DispatchMessageW(&m);
        }
        double t = (GetTickCount64() - t0) / 1000.0;
        if (!resized && resizeAt >= 0 && t >= resizeAt) {
            RECT nr = { 0, 0, rw, rh };
            AdjustWindowRect(&nr, WS_OVERLAPPEDWINDOW, FALSE);
            SetWindowPos(top, nullptr, 0, 0, nr.right - nr.left, nr.bottom - nr.top, SWP_NOMOVE | SWP_NOZORDER);
            resized = true;
        }
        if (t >= seconds) { DestroyWindow(top); }
        MsgWaitForMultipleObjects(0, nullptr, FALSE, 20, QS_ALLINPUT);
    }
}
