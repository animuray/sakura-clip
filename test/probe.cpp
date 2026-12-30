// Проверка движка.
//   probe record <файл.mp4> <секунд записи> <секунд клипа> [codec] [separate] [mic]
//   probe check  <файл.mp4> [кадр.png]
#define NOMINMAX
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mferror.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <wincodec.h>
#include <winrt/base.h>
#include <atomic>
#include <cmath>
#include <cstdio>
#include <string>
#include <thread>
#include <vector>
using winrt::com_ptr; using winrt::check_hresult;

#pragma pack(push, 8)
struct EngineConfig { int32_t width, height, fps, bitrateKbps, codec, bufferSeconds, systemAudio, microphone, separateTracks, captureCursor; float systemGain, micGain; wchar_t micId[256]; uint32_t gamePid; int32_t mixDiscord, mixOther; };
struct EngineStats { int32_t running, sourceClosed, lastError, sourceWidth, sourceHeight, codec; int64_t framesEncoded, framesDropped, bufferedMs, bufferedBytes, droppedLate, droppedQueue; float systemPeak, micPeak; wchar_t encoder[128]; int32_t gameAudio; };
#pragma pack(pop)

std::atomic<bool> g_flash{ false }, g_quit{ false };
HWND g_wnd = nullptr;

LRESULT CALLBACK Proc(HWND h, UINT m, WPARAM w, LPARAM l) {
    if (m == WM_PAINT) {
        PAINTSTRUCT p; HDC dc = BeginPaint(h, &p); RECT r; GetClientRect(h, &r);
        COLORREF c[4] = { RGB(200, 40, 40), RGB(40, 180, 60), RGB(40, 70, 200), RGB(128, 128, 128) };
        for (int i = 0; i < 4; i++) { RECT q{ r.right * i / 4, r.bottom / 2, r.right * (i + 1) / 4, r.bottom }; HBRUSH b = CreateSolidBrush(c[i]); FillRect(dc, &q, b); DeleteObject(b); }
        RECT t{ 0, 0, r.right, r.bottom / 2 }; FillRect(dc, &t, (HBRUSH)GetStockObject(g_flash ? WHITE_BRUSH : BLACK_BRUSH));
        if (GetEnvironmentVariableW(L"PROBE_NOISE", nullptr, 0)) {   // шум: тяжёлая для сжатия картинка
            static std::vector<uint32_t> n(640 * 180); static uint32_t x = 1;
            for (auto& v : n) { x ^= x << 13; x ^= x >> 17; x ^= x << 5; v = x; }
            BITMAPINFO bi{}; bi.bmiHeader = { sizeof(BITMAPINFOHEADER), 640, 180, 1, 32, BI_RGB };
            StretchDIBits(dc, 0, r.bottom / 2, r.right, r.bottom / 2, 0, 0, 640, 180, n.data(), &bi, DIB_RGB_COLORS, SRCCOPY);
        }
        EndPaint(h, &p); return 0;
    }
    if (m == WM_TIMER) { InvalidateRect(h, nullptr, FALSE); return 0; }
    if (m == WM_DESTROY) PostQuitMessage(0);
    return DefWindowProcW(h, m, w, l);
}

// Обычное окно, которое притворяется игрой: probe window <секунд>
int FakeGame(int secs) {
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    WNDCLASSW wc{}; wc.lpfnWndProc = Proc; wc.hInstance = GetModuleHandleW(nullptr); wc.lpszClassName = L"OtmotkaFake"; RegisterClassW(&wc);
    g_wnd = CreateWindowExW(WS_EX_NOACTIVATE, wc.lpszClassName, L"Тестовая игра", WS_POPUP, 200, 100, 1280, 720, nullptr, nullptr, wc.hInstance, nullptr);
    SetWindowPos(g_wnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE); ShowWindow(g_wnd, SW_SHOWNOACTIVATE); SetTimer(g_wnd, 1, 16, nullptr);
    if (GetEnvironmentVariableW(L"PROBE_BEEP", nullptr, 0)) std::thread([] { winrt::init_apartment(); auto en = winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator)); com_ptr<IMMDevice> d; en->GetDefaultAudioEndpoint(eRender, eConsole, d.put()); com_ptr<IAudioClient> c; d->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, c.put_void()); WAVEFORMATEX f{ WAVE_FORMAT_PCM, 2, 48000, 192000, 4, 16, 0 }; c->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY, 200000, 0, &f, nullptr); com_ptr<IAudioRenderClient> r; c->GetService(__uuidof(IAudioRenderClient), r.put_void()); c->Start(); double ph = 0; for (;;) { UINT32 pad = 0; c->GetCurrentPadding(&pad); UINT32 n = pad < 960 ? 960 - pad : 0; BYTE* p; if (n && SUCCEEDED(r->GetBuffer(n, &p))) { auto s = (int16_t*)p; for (UINT32 i = 0; i < n; i++) { int16_t v = g_flash ? (int16_t)(500 * sin(ph)) : 0; ph += 6.2831853 * 880 / 48000; s[i * 2] = s[i * 2 + 1] = v; } r->ReleaseBuffer(n, 0); } Sleep(2); } }).detach();
    ULONGLONG end = GetTickCount64() + secs * 1000ull; MSG m;
    while (GetTickCount64() < end && GetMessageW(&m, nullptr, 0, 0)) { bool f = GetTickCount64() % 1000 < 100; if (f != g_flash) { g_flash = f; InvalidateRect(g_wnd, nullptr, FALSE); } DispatchMessageW(&m); }
    return 0;
}

int Record(int argc, wchar_t** a) {
    HMODULE dll = LoadLibraryW(L"sakura_clip_engine.dll"); if (!dll) { puts("no dll"); return 1; }
    auto start = (int32_t(__stdcall*)(const EngineConfig*, HWND, HMONITOR))GetProcAddress(dll, "EngineStart");
    auto save = (int32_t(__stdcall*)(const wchar_t*, int32_t, double, wchar_t*, int32_t, int64_t*))GetProcAddress(dll, "EngineSave");
    auto shot = (int32_t(__stdcall*)(const wchar_t*, HMONITOR, int32_t, int32_t))GetProcAddress(dll, "EngineScreenshot");
    auto stats = (int32_t(__stdcall*)(EngineStats*))GetProcAddress(dll, "EngineGetStats");
    auto stop = (int32_t(__stdcall*)())GetProcAddress(dll, "EngineStop");
    int secs = _wtoi(a[3]), clip = _wtoi(a[4]);

    std::thread ui([] {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        WNDCLASSW wc{}; wc.lpfnWndProc = Proc; wc.hInstance = GetModuleHandleW(nullptr); wc.lpszClassName = L"OtmotkaProbe"; RegisterClassW(&wc);
        g_wnd = CreateWindowExW(WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, wc.lpszClassName, L"probe", WS_POPUP, 300, 200, 1280, 720, nullptr, nullptr, wc.hInstance, nullptr);
        SetWindowPos(g_wnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE); ShowWindow(g_wnd, SW_SHOWNOACTIVATE);
        if (GetEnvironmentVariableW(L"PROBE_NOISE", nullptr, 0)) SetTimer(g_wnd, 1, 16, nullptr);
        MSG m; while (GetMessageW(&m, nullptr, 0, 0)) DispatchMessageW(&m);
    });
    while (!g_wnd) Sleep(10); Sleep(300);

    // раз в секунду вспышка на 100 мс и одновременно тихий сигнал
    std::thread snd([] {
        winrt::init_apartment();
        auto en = winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator)); com_ptr<IMMDevice> d; check_hresult(en->GetDefaultAudioEndpoint(eRender, eConsole, d.put()));
        com_ptr<IAudioClient> c; check_hresult(d->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, c.put_void()));
        WAVEFORMATEX f{ WAVE_FORMAT_PCM, 2, 48000, 192000, 4, 16, 0 };
        check_hresult(c->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY, 200000, 0, &f, nullptr));
        com_ptr<IAudioRenderClient> r; check_hresult(c->GetService(__uuidof(IAudioRenderClient), r.put_void())); UINT32 size; c->GetBufferSize(&size); c->Start();
        ULONGLONG next = GetTickCount64() + 1000; int left = 0; double ph = 0; ULONGLONG off = 0;
        while (!g_quit) {
            ULONGLONG now = GetTickCount64();
            if (now >= next) { next += 1000; left = 4800; g_flash = true; off = now + 100; InvalidateRect(g_wnd, nullptr, FALSE); }
            if (off && now >= off) { off = 0; g_flash = false; InvalidateRect(g_wnd, nullptr, FALSE); }
            UINT32 pad = 0; c->GetCurrentPadding(&pad); UINT32 n = pad < 960 ? 960 - pad : 0; BYTE* p;
            if (n && SUCCEEDED(r->GetBuffer(n, &p))) { auto s = (int16_t*)p; for (UINT32 i = 0; i < n; i++) { int16_t v = 0; if (left > 0) { left--; static const bool mute = GetEnvironmentVariableW(L"PROBE_SILENT", nullptr, 0) > 0; v = mute ? 0 : (int16_t)(500 * sin(ph)); ph += 6.2831853 * 880 / 48000; } s[i * 2] = s[i * 2 + 1] = v; } r->ReleaseBuffer(n, 0); }
            Sleep(2);
        }
        c->Stop();
    });

    EngineConfig cfg{ 1920, 1080, 60, 10000, argc > 5 ? _wtoi(a[5]) : 0, 300, 1, argc > 7 ? _wtoi(a[7]) : 0, argc > 6 ? _wtoi(a[6]) : 0, 0, 1.f, .65f, {}, _wgetenv(L"PROBE_GAMEPID") ? wcstoul(_wgetenv(L"PROBE_GAMEPID"), nullptr, 10) : GetEnvironmentVariableW(L"PROBE_GAMEAUDIO", nullptr, 0) ? GetCurrentProcessId() : 0 };
    if (cfg.microphone) {   // настоящий микрофон в тесте не включаем: даём устройство вывода, получится пустая дорожка
        winrt::init_apartment(); auto en = winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator)); com_ptr<IMMDevice> d; en->GetDefaultAudioEndpoint(eRender, eConsole, d.put()); LPWSTR id; d->GetId(&id); wcscpy_s(cfg.micId, id); CoTaskMemFree(id);
    }
    FILETIME c0, e0, k0, u0; GetProcessTimes(GetCurrentProcess(), &c0, &e0, &k0, &u0); ULONGLONG w0 = GetTickCount64();
    printf("start hr=0x%08X\n", start(&cfg, g_wnd, nullptr));
    Sleep(secs * 1000);
    EngineStats s; stats(&s);
    printf("encoder=%ls codec=%d running=%d err=0x%08X src=%dx%d encoded=%lld dropped=%lld buffered=%lldms %.1fMB sysPeak=%.4f\n", s.encoder, s.codec, s.running, s.lastError, s.sourceWidth, s.sourceHeight, s.framesEncoded, s.framesDropped, s.bufferedMs, s.bufferedBytes / 1e6, s.systemPeak);
    FILETIME k1, u1; GetProcessTimes(GetCurrentProcess(), &c0, &e0, &k1, &u1); auto q = [](FILETIME f) { return (ULONGLONG(f.dwHighDateTime) << 32 | f.dwLowDateTime) / 10000.; };
    printf("gameAudio=%d\n", s.gameAudio);
    printf("cpu = %.1f%% of one core\n", (q(k1) + q(u1) - q(k0) - q(u0)) / (GetTickCount64() - w0) * 100);
    ULONGLONG t = GetTickCount64(); wchar_t lay[64]{}; int32_t hr = save(a[2], clip, 0, lay, 64, nullptr); printf("save hr=0x%08X in %llu ms, tracks=%ls\n", hr, GetTickCount64() - t, lay); stats(&s); printf("lost: late=%lld queue=%lld\n", s.droppedLate, s.droppedQueue);
    std::wstring png = std::wstring(a[2]) + L".shot.png"; t = GetTickCount64(); hr = shot(png.c_str(), nullptr, 0, 0); printf("screenshot hr=0x%08X in %llu ms\n", hr, GetTickCount64() - t);
    t = GetTickCount64(); stop(); printf("stop in %llu ms\n", GetTickCount64() - t);
    g_quit = true; snd.join(); PostMessageW(g_wnd, WM_CLOSE, 0, 0); ui.join();
    return 0;
}

// Посторонний звук: probe tone <секунд> [частота], тихий непрерывный тон
int Tone(int secs, int hz) {
    winrt::init_apartment();
    auto en = winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator)); com_ptr<IMMDevice> d; check_hresult(en->GetDefaultAudioEndpoint(eRender, eConsole, d.put()));
    com_ptr<IAudioClient> c; check_hresult(d->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, c.put_void())); WAVEFORMATEX f{ WAVE_FORMAT_PCM, 2, 48000, 192000, 4, 16, 0 };
    check_hresult(c->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY, 1000000, 0, &f, nullptr));
    com_ptr<IAudioRenderClient> r; check_hresult(c->GetService(__uuidof(IAudioRenderClient), r.put_void())); UINT32 size; c->GetBufferSize(&size); c->Start(); double ph = 0; ULONGLONG end = GetTickCount64() + secs * 1000ull;
    while (GetTickCount64() < end) { UINT32 pad = 0; c->GetCurrentPadding(&pad); UINT32 n = size - pad; BYTE* p; if (n && SUCCEEDED(r->GetBuffer(n, &p))) { auto s = (int16_t*)p; for (UINT32 i = 0; i < n; i++) { s[i * 2] = s[i * 2 + 1] = (int16_t)(400 * sin(ph)); ph += 6.2831853 * hz / 48000; } r->ReleaseBuffer(n, 0); } Sleep(10); }
    return 0;
}

// Только опорные кадры, без пережатия: probe keys <из> <в>. Для разбора клипов при обучении
int Keys(const wchar_t* src, const wchar_t* dst) {
    winrt::init_apartment(); try {
        check_hresult(MFStartup(MF_VERSION)); com_ptr<IMFSourceReader> r; check_hresult(MFCreateSourceReaderFromURL(src, nullptr, r.put())); const DWORD v = (DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM;
        r->SetStreamSelection((DWORD)MF_SOURCE_READER_ALL_STREAMS, FALSE); r->SetStreamSelection(v, TRUE); com_ptr<IMFMediaType> t; check_hresult(r->GetNativeMediaType(v, 0, t.put())); check_hresult(r->SetCurrentMediaType(v, nullptr, t.get()));
        com_ptr<IMFAttributes> at; MFCreateAttributes(at.put(), 1); at->SetUINT32(MF_SINK_WRITER_DISABLE_THROTTLING, TRUE); com_ptr<IMFSinkWriter> w; check_hresult(MFCreateSinkWriterFromURL(dst, nullptr, at.get(), w.put())); DWORD s; check_hresult(w->AddStream(t.get(), &s)); check_hresult(w->SetInputMediaType(s, t.get(), nullptr)); check_hresult(w->BeginWriting()); int n = 0;
        for (;;) { DWORD si, fl; LONGLONG ts; com_ptr<IMFSample> x; check_hresult(r->ReadSample(v, 0, &si, &fl, &ts, x.put())); if (fl & MF_SOURCE_READERF_ENDOFSTREAM) break; UINT32 k = 0; if (!x || FAILED(x->GetUINT32(MFSampleExtension_CleanPoint, &k)) || !k) continue; check_hresult(w->WriteSample(s, x.get())); n++; }
        check_hresult(w->Finalize()); printf("keys %d\n", n); return 0;
    } catch (winrt::hresult_error const& e) { printf("ERROR 0x%08X\n", (unsigned)e.code()); return 2; }
}

int Check(int argc, wchar_t** a) {
    winrt::init_apartment(); check_hresult(MFStartup(MF_VERSION));
    com_ptr<IMFAttributes> at; MFCreateAttributes(at.put(), 1); at->SetUINT32(MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, TRUE);
    com_ptr<IMFSourceReader> r; check_hresult(MFCreateSourceReaderFromURL(a[2], at.get(), r.put()));
    PROPVARIANT v; r->GetPresentationAttribute((DWORD)MF_SOURCE_READER_MEDIASOURCE, MF_PD_DURATION, &v); printf("duration %.3f s\n", v.uhVal.QuadPart / 1e7);
    int vs = -1; std::vector<DWORD> as;
    for (DWORD i = 0;; i++) {
        com_ptr<IMFMediaType> t; HRESULT hr = r->GetNativeMediaType(i, 0, t.put()); if (hr == MF_E_INVALIDSTREAMNUMBER) break; check_hresult(hr);
        GUID mj, sb; t->GetGUID(MF_MT_MAJOR_TYPE, &mj); t->GetGUID(MF_MT_SUBTYPE, &sb); char cc[5]{}; memcpy(cc, &sb.Data1, 4);
        if (mj == MFMediaType_Video) { UINT32 w, h, n, d; MFGetAttributeSize(t.get(), MF_MT_FRAME_SIZE, &w, &h); MFGetAttributeRatio(t.get(), MF_MT_FRAME_RATE, &n, &d); printf("stream %u video %s %ux%u %.2f fps\n", i, cc, w, h, n / (double)d); vs = i; }
        else { UINT32 sr = 0, ch = 0; t->GetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, &sr); t->GetUINT32(MF_MT_AUDIO_NUM_CHANNELS, &ch); DWORD id = 0; { com_ptr<IMFMediaSource> ms; r->GetServiceForStream((DWORD)MF_SOURCE_READER_MEDIASOURCE, GUID_NULL, IID_PPV_ARGS(ms.put())); com_ptr<IMFPresentationDescriptor> pd; ms->CreatePresentationDescriptor(pd.put()); BOOL sel; com_ptr<IMFStreamDescriptor> sd; pd->GetStreamDescriptorByIndex(i, &sel, sd.put()); sd->GetStreamIdentifier(&id); } printf("stream %u audio 0x%X %u Hz %u ch, id %u\n", i, sb.Data1, sr, ch, id); as.push_back(i); }
    }
    r->SetStreamSelection((DWORD)MF_SOURCE_READER_ALL_STREAMS, FALSE);
    std::vector<double> flashes; long frames = 0; double prev = -1, maxGap = 0; bool on = false; int saved = 0;
    if (vs >= 0) {
        r->SetStreamSelection(vs, TRUE);
        com_ptr<IMFMediaType> o; MFCreateMediaType(o.put()); o->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video); o->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_RGB32); check_hresult(r->SetCurrentMediaType(vs, nullptr, o.get()));
        UINT32 w, h; com_ptr<IMFMediaType> cur; r->GetCurrentMediaType(vs, cur.put()); MFGetAttributeSize(cur.get(), MF_MT_FRAME_SIZE, &w, &h);
        for (;;) {
            DWORD si, fl; LONGLONG t; com_ptr<IMFSample> s; check_hresult(r->ReadSample(vs, 0, &si, &fl, &t, s.put())); if (fl & MF_SOURCE_READERF_ENDOFSTREAM) break; if (!s) continue;
            double ts = t / 1e7; if (prev >= 0) maxGap = std::max(maxGap, ts - prev); prev = ts; frames++;
            com_ptr<IMFMediaBuffer> b; s->ConvertToContiguousBuffer(b.put()); BYTE* p; DWORD len; b->Lock(&p, nullptr, &len);
            const DWORD st = w * 4; auto px = [&](UINT x, UINT y) { return p + size_t(y) * st + x * 4; };
            bool f = px(w / 2, h / 4)[1] > 128; if (f && !on) flashes.push_back(ts); on = f;
            if (frames == 90) for (int i = 0; i < 4; i++) { auto c = px(w * (2 * i + 1) / 8, h * 3 / 4); printf("colour %d: %d,%d,%d\n", i, c[2], c[1], c[0]); }
            if (argc > 3 && f && !saved++) {
                auto wic = winrt::create_instance<IWICImagingFactory>(CLSID_WICImagingFactory); com_ptr<IWICStream> ws; wic->CreateStream(ws.put()); check_hresult(ws->InitializeFromFilename(a[3], GENERIC_WRITE));
                com_ptr<IWICBitmapEncoder> e; wic->CreateEncoder(GUID_ContainerFormatPng, nullptr, e.put()); e->Initialize(ws.get(), WICBitmapEncoderNoCache); com_ptr<IWICBitmapFrameEncode> fe; e->CreateNewFrame(fe.put(), nullptr); fe->Initialize(nullptr); fe->SetSize(w, h);
                GUID pf = GUID_WICPixelFormat32bppBGR; com_ptr<IWICBitmap> bm; wic->CreateBitmapFromMemory(w, h, pf, st, len, p, bm.put()); fe->WriteSource(bm.get(), nullptr); fe->Commit(); e->Commit();
            }
            b->Unlock();
        }
        printf("frames %ld, max gap %.1f ms, flashes %zu\n", frames, maxGap * 1000, flashes.size());
    }
    for (DWORD i : as) {
        r->SetStreamSelection((DWORD)MF_SOURCE_READER_ALL_STREAMS, FALSE); r->SetStreamSelection(i, TRUE); PROPVARIANT z; PropVariantInit(&z); z.vt = VT_I8; z.hVal.QuadPart = 0; r->SetCurrentPosition(GUID_NULL, z);
        com_ptr<IMFMediaType> o; MFCreateMediaType(o.put()); o->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio); o->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM); o->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16); check_hresult(r->SetCurrentMediaType(i, nullptr, o.get()));
        // энергия сигнала 880 Гц по окнам 5 мс
        std::vector<double> beeps; double last = -9, peak = 0, end = 0; std::vector<int16_t> win; double winT = 0; double tone[2]{}; long wins = 0;
        for (;;) {
            DWORD si, fl; LONGLONG t; com_ptr<IMFSample> s; check_hresult(r->ReadSample(i, 0, &si, &fl, &t, s.put())); if (fl & MF_SOURCE_READERF_ENDOFSTREAM) break; if (!s) continue;
            com_ptr<IMFMediaBuffer> b; s->ConvertToContiguousBuffer(b.put()); BYTE* p; DWORD len; b->Lock(&p, nullptr, &len); auto q = (int16_t*)p; size_t n = len / 4;
            for (size_t k = 0; k < n; k++) {
                if (win.empty()) winT = t / 1e7 + k / 48000.; win.push_back(q[k * 2]); peak = std::max(peak, std::abs(q[k * 2]) / 32768.);
                if (win.size() == 240) { double re = 0, im = 0; for (int j = 0; j < 240; j++) { re += win[j] * cos(6.2831853 * 880 * j / 48000); im += win[j] * sin(6.2831853 * 880 * j / 48000); } double e = sqrt(re * re + im * im) / 120; if (e < 20) { wins++; for (int q2 = 0; q2 < 2; q2++) { double r2 = 0, i2 = 0, w2 = 6.2831853 * (q2 ? 2200 : 1500) / 48000; for (int j = 0; j < 240; j++) { r2 += win[j] * cos(w2 * j); i2 += win[j] * sin(w2 * j); } tone[q2] += sqrt(r2 * r2 + i2 * i2) / 120; } } if (e > 100) { if (winT - last > .5) beeps.push_back(winT); last = winT; } win.clear(); }
            }
            end = t / 1e7 + n / 48000.; b->Unlock();
        }
        printf("audio %u: length %.3f s, peak %.4f, beeps %zu\n", i, end, peak, beeps.size());
        printf("audio %u: 1500 Hz %.0f, 2200 Hz %.0f (of 400)\n", i, wins ? tone[0] / wins : 0, wins ? tone[1] / wins : 0);
        double sum = 0, mn = 9, mx = -9; int c = 0; for (double f : flashes) for (double q : beeps) if (fabs(f - q) < .4) { double d = (q - f) * 1000; sum += d; mn = std::min(mn, d); mx = std::max(mx, d); c++; }
        if (c) printf("audio minus video: avg %.0f ms, min %.0f, max %.0f over %d events\n", sum / c, mn, mx, c);
    }
    return 0;
}

// Звук дорожки (номер в Media Foundation) как есть: 48 кГц, стерео, 16 бит, каждый сэмпл на своём месте по времени
int Pcm(const wchar_t* path, const wchar_t* out, int which) {
    CoInitializeEx(nullptr, COINIT_MULTITHREADED); check_hresult(MFStartup(MF_VERSION)); com_ptr<IMFSourceReader> r; check_hresult(MFCreateSourceReaderFromURL(path, nullptr, r.put())); check_hresult(r->SetStreamSelection((DWORD)MF_SOURCE_READER_ALL_STREAMS, FALSE)); int st = -1;
    for (DWORD i = 0, k = 0; st < 0; i++) { com_ptr<IMFMediaType> n; if (FAILED(r->GetNativeMediaType(i, 0, n.put()))) return 1; GUID g; n->GetMajorType(&g); if (g == MFMediaType_Audio && (int)k++ == which) st = i; }
    com_ptr<IMFMediaType> t; check_hresult(MFCreateMediaType(t.put())); t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio); t->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM); t->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, 48000); t->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, 2); t->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
    check_hresult(r->SetStreamSelection(st, TRUE)); check_hresult(r->SetCurrentMediaType(st, nullptr, t.get())); std::vector<int16_t> x;
    for (;;) { DWORD si, fl; LONGLONG ts; com_ptr<IMFSample> s; check_hresult(r->ReadSample(st, 0, &si, &fl, &ts, s.put())); if (fl & MF_SOURCE_READERF_ENDOFSTREAM) break; if (!s) continue; com_ptr<IMFMediaBuffer> b; s->ConvertToContiguousBuffer(b.put()); BYTE* p; DWORD len; b->Lock(&p, nullptr, &len); size_t at = size_t(std::llround(std::max<LONGLONG>(0, ts) * 48000 / 1e7)) * 2; x.resize(std::max(x.size(), at + len / 2)); memcpy(&x[at], p, len); b->Unlock(); }
    FILE* f; _wfopen_s(&f, out, L"wb"); fwrite(x.data(), 2, x.size(), f); fclose(f); return 0;
}

// Сжатые кадры видео в порядке записи: время показа, время раскодирования, опорный ли
int Packets(const wchar_t* path) {
    CoInitializeEx(nullptr, COINIT_MULTITHREADED); check_hresult(MFStartup(MF_VERSION)); com_ptr<IMFSourceReader> r; check_hresult(MFCreateSourceReaderFromURL(path, nullptr, r.put())); const DWORD v = (DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM; check_hresult(r->SetStreamSelection((DWORD)MF_SOURCE_READER_ALL_STREAMS, FALSE)); check_hresult(r->SetStreamSelection(v, TRUE));
    for (;;) { DWORD si, fl; LONGLONG ts; com_ptr<IMFSample> s; check_hresult(r->ReadSample(v, 0, &si, &fl, &ts, s.put())); if (fl & MF_SOURCE_READERF_ENDOFSTREAM) return 0; if (!s) continue; UINT64 d = 0; HRESULT h = s->GetUINT64(MFSampleExtension_DecodeTimestamp, &d); UINT32 k = 0; s->GetUINT32(MFSampleExtension_CleanPoint, &k); printf("%lld %lld %u\n", ts, FAILED(h) ? -1 : (long long)d, k); }
}

int wmain(int argc, wchar_t** a) {
    setvbuf(stdout, nullptr, _IONBF, 0);
    if (argc > 5 && !wcscmp(a[1], L"trim")) {   // probe trim <из> <в> <с, сек> <по, сек> [громкости дорожек: 0,1,0.5] [превью.jpg]
        auto f = (int32_t(__stdcall*)(const wchar_t*, const wchar_t*, int64_t, int64_t, const float*, int32_t, const wchar_t*))GetProcAddress(LoadLibraryW(L"sakura_clip_engine.dll"), "EngineTrim");
        float g[8]{ 1 }; if (argc > 6) { memset(g, 0, sizeof g); int k = 0; for (wchar_t* p = a[6]; *p && k < 8;) { g[k++] = (float)wcstod(p, &p); if (*p == L',') p++; } }
        ULONGLONG t = GetTickCount64(); int32_t hr = f(a[2], a[3], int64_t(_wtof(a[4]) * 1e7), int64_t(_wtof(a[5]) * 1e7), g, 8, argc > 7 ? a[7] : L""); printf("trim hr=0x%08X in %llu ms\n", hr, GetTickCount64() - t); return hr < 0;
    }
    if (argc > 2 && !wcscmp(a[1], L"packets")) return Packets(a[2]);
    if (argc > 4 && !wcscmp(a[1], L"pcm")) return Pcm(a[2], a[3], _wtoi(a[4]));
    if (argc > 3 && !wcscmp(a[1], L"keys")) return Keys(a[2], a[3]);
    if (argc > 2 && !wcscmp(a[1], L"tone")) return Tone(_wtoi(a[2]), argc > 3 ? _wtoi(a[3]) : 1500);
    if (argc > 2 && !wcscmp(a[1], L"window")) return FakeGame(_wtoi(a[2]));
    try { if (argc > 4 && !wcscmp(a[1], L"record")) return Record(argc, a); if (argc > 2 && !wcscmp(a[1], L"check")) return Check(argc, a); }
    catch (winrt::hresult_error const& e) { printf("ERROR 0x%08X\n", (unsigned)e.code()); return 2; }
    puts("usage"); return 1;
}
