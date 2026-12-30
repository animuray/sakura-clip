// Полноэкранная «игра» для проверки уведомлений: держит экран монопольно, как Valorant, и пишет, когда её из него выбило.
// fullscreen.exe <секунд> <ширина> <высота> <журнал>. Esc закрывает
#include <windows.h>
#include <shellapi.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <cstdio>
#include <cstdlib>
#include <cwchar>
static bool quit; static FILE* out; static ULONGLONG t0;
static void Say(const char* s) { SYSTEMTIME t; GetLocalTime(&t); fprintf(out, "%02d:%02d:%02d.%03d  %s\n", t.wHour, t.wMinute, t.wSecond, t.wMilliseconds, s); fflush(out); }
static LRESULT CALLBACK Proc(HWND h, UINT m, WPARAM w, LPARAM l) {
    if (m == WM_KILLFOCUS) Say("focus lost"); if (m == WM_SETFOCUS) Say("focus got");
    if (m == WM_ACTIVATEAPP) { char b[64]; sprintf_s(b, "activateapp %d", (int)w); Say(b); }
    if ((m == WM_KEYDOWN && w == VK_ESCAPE) || m == WM_DESTROY) quit = true;
    return DefWindowProcW(h, m, w, l);
}
int wmain(int c, wchar_t** a) {
    int sec = _wtoi(a[1]), W = _wtoi(a[2]), H = _wtoi(a[3]); _wfopen_s(&out, a[4], L"w");
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    WNDCLASSW k{}; k.lpfnWndProc = Proc; k.hInstance = GetModuleHandleW(nullptr); k.lpszClassName = L"SakuraFullscreenTest"; RegisterClassW(&k);
    HWND h = CreateWindowExW(0, k.lpszClassName, L"Sakura fullscreen test", WS_POPUP | WS_VISIBLE, 0, 0, W, H, nullptr, nullptr, k.hInstance, nullptr); SetForegroundWindow(h);
    DXGI_SWAP_CHAIN_DESC d{}; d.BufferCount = 3; d.BufferDesc.Width = W; d.BufferDesc.Height = H; d.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM; d.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT; d.OutputWindow = h; d.SampleDesc.Count = 1; d.Windowed = TRUE; d.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD; d.Flags = DXGI_SWAP_CHAIN_FLAG_ALLOW_MODE_SWITCH;
    IDXGISwapChain* sc; ID3D11Device* dev; ID3D11DeviceContext* ctx; HRESULT hr = D3D11CreateDeviceAndSwapChain(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION, &d, &sc, &dev, nullptr, &ctx);
    if (FAILED(hr)) { Say("no device"); return 1; }
    auto full = [&] { DXGI_MODE_DESC m{}; m.Width = W; m.Height = H; m.Format = d.BufferDesc.Format; sc->ResizeTarget(&m); HRESULT r = sc->SetFullscreenState(TRUE, nullptr); if (SUCCEEDED(r)) sc->ResizeBuffers(0, W, H, DXGI_FORMAT_UNKNOWN, d.Flags); char b[64]; sprintf_s(b, "enter fullscreen 0x%08X", (unsigned)r); Say(b); };
    full(); t0 = GetTickCount64(); int was = 1, kicks = 0, fr = 0; ULONGLONG lost = 0; int q0 = -1;
    while (!quit && GetTickCount64() - t0 < sec * 1000ull) {
        MSG m; while (PeekMessageW(&m, nullptr, 0, 0, PM_REMOVE)) { TranslateMessage(&m); DispatchMessageW(&m); }
        ID3D11Texture2D* bb; if (SUCCEEDED(sc->GetBuffer(0, IID_PPV_ARGS(&bb)))) { ID3D11RenderTargetView* v; if (SUCCEEDED(dev->CreateRenderTargetView(bb, nullptr, &v))) { float g = (fr++ % 240) / 600.f, col[4] = { g, .1f, .25f, 1 }; ctx->ClearRenderTargetView(v, col); v->Release(); } bb->Release(); }
        HRESULT p = sc->Present(1, 0); if (p != S_OK) Sleep(5);
        static HWND fg0; if (HWND fg = GetForegroundWindow(); fg != fg0) { fg0 = fg; DWORD pid = 0; GetWindowThreadProcessId(fg, &pid); wchar_t cl[64] = L"-"; GetClassNameW(fg, cl, 64); char x[200]; sprintf_s(x, "foreground: %ls, pid %lu%s", cl, pid, fg == h ? " (me)" : ""); Say(x); }
        BOOL f = FALSE; sc->GetFullscreenState(&f, nullptr); int q = 0; QUERY_USER_NOTIFICATION_STATE qs; if (SUCCEEDED(SHQueryUserNotificationState(&qs))) q = qs;
        if (q != q0) { char b[64]; sprintf_s(b, "windows state %d", q); Say(b); q0 = q; }
        if (!f && was) { char b[96]; sprintf_s(b, "KICKED, minimized %d", IsIconic(h)); Say(b); kicks++; lost = GetTickCount64(); }
        was = f; if (!f && lost && GetTickCount64() - lost > 1200) { ShowWindow(h, SW_RESTORE); SetForegroundWindow(h); full(); lost = GetTickCount64(); sc->GetFullscreenState(&f, nullptr); was = f; }
    }
    char b[64]; sprintf_s(b, "end, kicks %d, frames %d", kicks, fr); Say(b); sc->SetFullscreenState(FALSE, nullptr); return 0;
}
