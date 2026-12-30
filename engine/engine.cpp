// Движок записи Sakura Clip: держит в памяти последние минуты сжатого видео и звука
// и по команде сохраняет их в MP4. Только штатные средства Windows:
// Windows.Graphics.Capture, Direct3D 11, Media Foundation, WASAPI. В игры не внедряется.
#define NOMINMAX
#include <windows.h>
#include <d3d11_4.h>
#include <dxgi1_6.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mferror.h>
#include <mftransform.h>
#include <codecapi.h>
#include <strmif.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <audioclientactivationparams.h>
#include <audiopolicy.h>
#include <tlhelp32.h>
#include <map>
#include <wincodec.h>
#include <avrt.h>
#include <timeapi.h>
#include <winrt/base.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Metadata.h>
#include <winrt/Windows.Graphics.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <winrt/Windows.Security.Authorization.AppCapabilityAccess.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <algorithm>
#include <array>
#include <atomic>
#include <cmath>
#include <condition_variable>
#include <deque>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

using winrt::com_ptr;
using winrt::check_hresult;
namespace wgc = winrt::Windows::Graphics::Capture;
namespace wdx = winrt::Windows::Graphics::DirectX;
using D3DDevice = winrt::Windows::Graphics::DirectX::Direct3D11::IDirect3DDevice;

#pragma pack(push, 8)
struct EngineConfig {
    int32_t width, height, fps, bitrateKbps;
    int32_t codec;            // 0 = H.265, 1 = H.264
    int32_t bufferSeconds;
    int32_t systemAudio, microphone, separateTracks, captureCursor;
    float systemGain, micGain;
    wchar_t micId[256];       // пусто = микрофон по умолчанию
    uint32_t gamePid;         // процесс игры, 0 = пишется экран
    int32_t mixDiscord, mixOther;   // слышны ли в игре Discord и остальные программы в общей дорожке
};
struct EngineStats {
    int32_t running, sourceClosed, lastError, sourceWidth, sourceHeight;
    int32_t codec;
    int64_t framesEncoded, framesDropped, bufferedMs, bufferedBytes;
    int64_t droppedLate, droppedQueue;   // не успел поток / не успела видеокарта
    float systemPeak, micPeak;
    wchar_t encoder[128];
    int32_t gameAudio;        // 1 = пишется звук игры, но пока тишина, 2 = звук слышен, -1 = не получилось, пишется весь звук, 0 = не просили
};
#pragma pack(pop)

static int64_t Now100() {
    static const int64_t f = [] { LARGE_INTEGER l; QueryPerformanceFrequency(&l); return l.QuadPart; }();
    LARGE_INTEGER c; QueryPerformanceCounter(&c);
    return c.QuadPart / f * 10000000 + c.QuadPart % f * 10000000 / f;
}

static void EnsureMf() {
    static std::once_flag once;
    std::call_once(once, [] { check_hresult(MFStartup(MF_VERSION, MFSTARTUP_LITE)); });
}

struct ComInit {
    HRESULT hr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    ~ComInit() { if (SUCCEEDED(hr)) CoUninitialize(); }
};

struct Packet { int64_t t, d; bool key; std::shared_ptr<std::vector<uint8_t>> data; float peak = 0; };
// Из чего складывается дорожка
enum : int { kGame = 1, kDiscord = 2, kOther = 4, kMic = 8, kAll = 16 };   // kAll = весь звук компьютера целиком
struct AudioChunk { int64_t pos; std::shared_ptr<std::vector<int16_t>> pcm; };   // 48 кГц, стерео; pos = номер сэмпла от начала сеанса

constexpr int kRate = 48000;

// ---------------------------------------------------------------- картинки

static void SavePixels(const uint8_t* px, UINT stride, UINT cw, UINT ch, const wchar_t* path, UINT maxWidth, bool jpeg) {
    auto wic = winrt::create_instance<IWICImagingFactory>(CLSID_WICImagingFactory);
    com_ptr<IWICBitmap> bmp;
    check_hresult(wic->CreateBitmapFromMemory(cw, ch, GUID_WICPixelFormat32bppBGR, stride, stride * ch, (BYTE*)px, bmp.put()));
    com_ptr<IWICBitmapSource> src = bmp.as<IWICBitmapSource>();
    if (maxWidth && cw > maxWidth) {
        com_ptr<IWICBitmapScaler> sc; check_hresult(wic->CreateBitmapScaler(sc.put()));
        check_hresult(sc->Initialize(src.get(), maxWidth, std::max(1u, ch * maxWidth / cw), WICBitmapInterpolationModeFant));
        src = sc.as<IWICBitmapSource>();
    }
    com_ptr<IWICFormatConverter> fc; check_hresult(wic->CreateFormatConverter(fc.put()));
    check_hresult(fc->Initialize(src.get(), GUID_WICPixelFormat24bppBGR, WICBitmapDitherTypeNone, nullptr, 0, WICBitmapPaletteTypeCustom));
    com_ptr<IWICStream> s; check_hresult(wic->CreateStream(s.put()));
    check_hresult(s->InitializeFromFilename(path, GENERIC_WRITE));
    com_ptr<IWICBitmapEncoder> enc; check_hresult(wic->CreateEncoder(jpeg ? GUID_ContainerFormatJpeg : GUID_ContainerFormatPng, nullptr, enc.put()));
    check_hresult(enc->Initialize(s.get(), WICBitmapEncoderNoCache));
    com_ptr<IWICBitmapFrameEncode> fr; check_hresult(enc->CreateNewFrame(fr.put(), nullptr));
    check_hresult(fr->Initialize(nullptr));
    check_hresult(fr->WriteSource(fc.get(), nullptr));
    check_hresult(fr->Commit()); check_hresult(enc->Commit());
}

static void SaveTexture(ID3D11Device* dev, ID3D11Texture2D* tex, UINT cw, UINT ch, const wchar_t* path, UINT maxWidth, bool jpeg) {
    D3D11_TEXTURE2D_DESC d; tex->GetDesc(&d);
    cw = std::min(cw, d.Width); ch = std::min(ch, d.Height);
    d.BindFlags = 0; d.MiscFlags = 0; d.Usage = D3D11_USAGE_STAGING; d.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    com_ptr<ID3D11Texture2D> st; check_hresult(dev->CreateTexture2D(&d, nullptr, st.put()));
    com_ptr<ID3D11DeviceContext> ctx; dev->GetImmediateContext(ctx.put());
    std::vector<uint8_t> px(size_t(cw) * ch * 4);
    ctx->CopyResource(st.get(), tex);
    D3D11_MAPPED_SUBRESOURCE m; check_hresult(ctx->Map(st.get(), 0, D3D11_MAP_READ, 0, &m));
    for (UINT y = 0; y < ch; y++) memcpy(&px[size_t(y) * cw * 4], (uint8_t*)m.pData + size_t(y) * m.RowPitch, size_t(cw) * 4);
    ctx->Unmap(st.get(), 0);
    SavePixels(px.data(), cw * 4, cw, ch, path, maxWidth, jpeg);
}

// ---------------------------------------------------------------- захват окна или экрана

struct Capture {
    com_ptr<ID3D11Device> dev;
    D3DDevice rtDev{ nullptr };
    wgc::GraphicsCaptureItem item{ nullptr };
    wgc::Direct3D11CaptureFramePool pool{ nullptr };
    wgc::GraphicsCaptureSession session{ nullptr };
    winrt::event_token arrivedToken{}, closedToken{};
    std::mutex m;
    std::condition_variable cv;
    wgc::Direct3D11CaptureFrame latest{ nullptr };
    winrt::Windows::Graphics::SizeInt32 poolSize{};
    std::atomic<bool> closed{ false };
    std::atomic<int> w{ 0 }, h{ 0 };

    void Start(com_ptr<ID3D11Device> d, HWND hwnd, HMONITOR mon, bool cursor) {
        dev = d;
        auto dxgi = dev.as<IDXGIDevice>();
        winrt::com_ptr<::IInspectable> insp;
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(dxgi.get(), insp.put()));
        rtDev = insp.as<D3DDevice>();
        auto interop = winrt::get_activation_factory<wgc::GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        auto iid = winrt::guid_of<ABI::Windows::Graphics::Capture::IGraphicsCaptureItem>();
        if (hwnd) check_hresult(interop->CreateForWindow(hwnd, iid, winrt::put_abi(item)));
        else      check_hresult(interop->CreateForMonitor(mon, iid, winrt::put_abi(item)));
        closedToken = item.Closed([this](auto&&, auto&&) { closed = true; });
        poolSize = item.Size();
        poolSize.Width = std::max(poolSize.Width, 2); poolSize.Height = std::max(poolSize.Height, 2);
        pool = wgc::Direct3D11CaptureFramePool::CreateFreeThreaded(rtDev, wdx::DirectXPixelFormat::B8G8R8A8UIntNormalized, 4, poolSize);
        arrivedToken = pool.FrameArrived([this](auto&& p, auto&&) { OnFrame(p); });
        session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled(cursor);
        try {   // без жёлтой рамки вокруг записываемого окна (Windows 11)
            wgc::GraphicsCaptureAccess::RequestAccessAsync(wgc::GraphicsCaptureAccessKind::Borderless).get();
            session.IsBorderRequired(false);
        } catch (...) {}
        session.StartCapture();
    }
    void OnFrame(wgc::Direct3D11CaptureFramePool const& p) {
        try {
            wgc::Direct3D11CaptureFrame f{ nullptr };
            while (auto n = p.TryGetNextFrame()) { if (f) f.Close(); f = n; }
            if (!f) return;
            auto cs = f.ContentSize();
            w = cs.Width; h = cs.Height;
            bool resize = cs.Width > 0 && cs.Height > 0 && (cs.Width != poolSize.Width || cs.Height != poolSize.Height);
            { std::lock_guard l(m); latest = f; }
            cv.notify_all();
            if (resize) { poolSize = cs; p.Recreate(rtDev, wdx::DirectXPixelFormat::B8G8R8A8UIntNormalized, 4, cs); }
        } catch (...) {}
    }
    // Последний кадр: текстура и размер полезной области
    bool Latest(com_ptr<ID3D11Texture2D>& tex, UINT& cw, UINT& ch, wgc::Direct3D11CaptureFrame& hold) {
        { std::lock_guard l(m); hold = latest; }
        if (!hold) return false;
        auto access = hold.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
        tex = nullptr;
        check_hresult(access->GetInterface(IID_PPV_ARGS(tex.put())));
        D3D11_TEXTURE2D_DESC d; tex->GetDesc(&d);
        auto cs = hold.ContentSize();
        cw = std::clamp<UINT>(cs.Width, 1, d.Width); ch = std::clamp<UINT>(cs.Height, 1, d.Height);
        return true;
    }
    bool WaitFirst(int ms) {
        std::unique_lock l(m);
        return cv.wait_for(l, std::chrono::milliseconds(ms), [&] { return latest != nullptr; });
    }
    void Stop() {
        try { if (pool) pool.FrameArrived(arrivedToken); } catch (...) {}
        try { if (item) item.Closed(closedToken); } catch (...) {}
        try { if (session) session.Close(); } catch (...) {}
        try { if (pool) pool.Close(); } catch (...) {}
        std::lock_guard l(m);
        latest = nullptr; session = nullptr; pool = nullptr; item = nullptr;
    }
};

// ---------------------------------------------------------------- видеокарта и кодировщик

struct EncoderChoice { com_ptr<IDXGIAdapter1> adapter; com_ptr<IMFActivate> activate; std::wstring name; int codec; };

// Ищем аппаратный кодировщик; дискретная видеокарта в приоритете, H.264 как запасной вариант
static EncoderChoice PickEncoder(int wantCodec) {
    com_ptr<IDXGIFactory1> f; check_hresult(CreateDXGIFactory1(IID_PPV_ARGS(f.put())));
    struct A { com_ptr<IDXGIAdapter1> a; DXGI_ADAPTER_DESC1 d; };
    std::vector<A> as;
    com_ptr<IDXGIAdapter1> a;
    for (UINT i = 0; f->EnumAdapters1(i, a.put()) == S_OK; i++) {
        DXGI_ADAPTER_DESC1 d; a->GetDesc1(&d);
        if (!(d.Flags & DXGI_ADAPTER_FLAG_SOFTWARE)) as.push_back({ a, d });
        a = nullptr;
    }
    std::stable_sort(as.begin(), as.end(), [](auto& x, auto& y) { return x.d.DedicatedVideoMemory > y.d.DedicatedVideoMemory; });
    for (int codec : { wantCodec, 1 - wantCodec })
        for (auto& ad : as) {
            com_ptr<IMFAttributes> at; check_hresult(MFCreateAttributes(at.put(), 1));
            at->SetBlob(MFT_ENUM_ADAPTER_LUID, (UINT8*)&ad.d.AdapterLuid, sizeof(LUID));
            MFT_REGISTER_TYPE_INFO in{ MFMediaType_Video, MFVideoFormat_NV12 }, out{ MFMediaType_Video, codec == 0 ? MFVideoFormat_HEVC : MFVideoFormat_H264 };
            IMFActivate** list = nullptr; UINT32 n = 0;
            if (FAILED(MFTEnum2(MFT_CATEGORY_VIDEO_ENCODER, MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER, &in, &out, at.get(), &list, &n))) continue;
            EncoderChoice c; c.codec = codec;
            for (UINT32 i = 0; i < n; i++) {
                if (!c.activate) {
                    c.activate.copy_from(list[i]); c.adapter = ad.a;
                    WCHAR nm[128]{}; UINT32 len = 0;
                    list[i]->GetString(MFT_FRIENDLY_NAME_Attribute, nm, 128, &len); c.name = nm;
                }
                list[i]->Release();
            }
            CoTaskMemFree(list);
            if (c.activate) return c;
        }
    winrt::throw_hresult(MF_E_TOPO_CODEC_NOT_FOUND);
}

static com_ptr<ID3D11Device> MakeDevice(IDXGIAdapter1* a) {
    com_ptr<ID3D11Device> d;
    check_hresult(D3D11CreateDevice(a, a ? D3D_DRIVER_TYPE_UNKNOWN : D3D_DRIVER_TYPE_HARDWARE, nullptr,
        D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, d.put(), nullptr, nullptr));
    d.as<ID3D11Multithread>()->SetMultithreadProtected(TRUE);
    return d;
}

struct Session;

// ---------------------------------------------------------------- звук

// Звук одной программы вместе с её дочерними процессами. Отдаёт сама Windows, в программу ничего не внедряется
struct ActivateDone : winrt::implements<ActivateDone, IActivateAudioInterfaceCompletionHandler> {
    winrt::handle ev{ CreateEventW(nullptr, TRUE, FALSE, nullptr) };
    HRESULT __stdcall ActivateCompleted(IActivateAudioInterfaceAsyncOperation*) noexcept override { SetEvent(ev.get()); return S_OK; }
};
static com_ptr<IAudioClient> ProcessLoopback(DWORD pid) {
    AUDIOCLIENT_ACTIVATION_PARAMS p{}; p.ActivationType = AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK;
    p.ProcessLoopbackParams.TargetProcessId = pid; p.ProcessLoopbackParams.ProcessLoopbackMode = PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE;
    PROPVARIANT v{}; v.vt = VT_BLOB; v.blob.cbSize = sizeof p; v.blob.pBlobData = (BYTE*)&p;
    auto done = winrt::make_self<ActivateDone>(); com_ptr<IActivateAudioInterfaceAsyncOperation> op;
    check_hresult(ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, __uuidof(IAudioClient), &v, done.get(), op.put()));
    if (WaitForSingleObject(done->ev.get(), 5000) != WAIT_OBJECT_0) winrt::throw_hresult(HRESULT_FROM_WIN32(ERROR_TIMEOUT));
    HRESULT hr = E_FAIL; com_ptr<::IUnknown> u; check_hresult(op->GetActivateResult(&hr, u.put())); check_hresult(hr);
    return u.as<IAudioClient>();
}

struct AudioSource {
    bool loopback; std::wstring id; float gain;
    int64_t epoch;                 // начало сеанса
    int64_t cursor = INT64_MIN;    // где должен начаться следующий кусок
    std::mutex m;
    std::deque<AudioChunk> chunks;
    std::atomic<float> peak{ 0 };
    std::atomic<DWORD> pid{ 0 };       // не 0 = звук только этой программы
    std::atomic<int> game{ 0 };
    int tries = 0;
    bool strict = false;               // не вышло получить звук программы: молчим, а не пишем весь
    std::atomic<bool> stop{ false };
    std::thread th;

    void Start() { th = std::thread([this] { Run(); }); }
    void Stop() { stop = true; if (th.joinable()) th.join(); }

    static std::wstring DeviceId(IMMDevice* d) { LPWSTR s = nullptr; std::wstring r; if (SUCCEEDED(d->GetId(&s))) { r = s; CoTaskMemFree(s); } return r; }

    void Run() {
        ComInit ci;
        DWORD ti = 0; HANDLE av = AvSetMmThreadCharacteristicsW(L"Audio", &ti);
        while (!stop) {
            try { Session_(); } catch (...) { if (pid && game <= 0 && ++tries >= 3) { game = -1; if (strict) return; pid = 0; } }   // не вышло: лучше весь звук, чем тишина
            // устройство отключили или сменили: пробуем снова
            for (int i = 0; i < 20 && !stop; i++) Sleep(50);
        }
        if (av) AvRevertMmThreadCharacteristics(av);
    }
    void Session_() {
        const DWORD only = pid;
        auto en = winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator));
        com_ptr<IMMDevice> dev;
        bool byDefault = id.empty();
        if (!byDefault && FAILED(en->GetDevice(id.c_str(), dev.put()))) byDefault = true;
        auto flow = loopback ? eRender : eCapture;
        com_ptr<IAudioClient> cl; std::wstring cur;
        if (only) { cl = ProcessLoopback(only); byDefault = false; }   // не привязан к устройству: смена наушников не мешает
        else {
            if (byDefault) check_hresult(en->GetDefaultAudioEndpoint(flow, eConsole, dev.put()));
            cur = DeviceId(dev.get());
            check_hresult(dev->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, cl.put_void()));
        }
        WAVEFORMATEX wf{ WAVE_FORMAT_PCM, 2, kRate, kRate * 4, 4, 16, 0 };
        check_hresult(cl->Initialize(AUDCLNT_SHAREMODE_SHARED,
            (loopback ? AUDCLNT_STREAMFLAGS_LOOPBACK : 0) | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
            5000000, 0, &wf, nullptr));
        com_ptr<IAudioCaptureClient> cap; check_hresult(cl->GetService(__uuidof(IAudioCaptureClient), cap.put_void()));
        check_hresult(cl->Start());
        if (only && game != 2) game = 1;
        int64_t lastCheck = Now100();
        while (!stop) {
            Sleep(8);
            UINT32 n = 0;
            check_hresult(cap->GetNextPacketSize(&n));
            while (n) {
                BYTE* data; UINT32 frames; DWORD fl; UINT64 pos, qpc;
                check_hresult(cap->GetBuffer(&data, &frames, &fl, &pos, &qpc));
                auto pcm = std::make_shared<std::vector<int16_t>>(size_t(frames) * 2);
                if (!(fl & AUDCLNT_BUFFERFLAGS_SILENT)) memcpy(pcm->data(), data, size_t(frames) * 4);
                int64_t t = (fl & AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR) || !qpc ? Now100() - int64_t(frames) * 10000000 / kRate : (int64_t)qpc;
                check_hresult(cap->ReleaseBuffer(frames));
                int pk = 0; for (auto v : *pcm) pk = std::max(pk, std::abs((int)v));
                peak = std::max(pk / 32768.f, peak * 0.9f);
                if (only && pk > 30) game = 2;
                // Место куска на общей шкале. Уход часов устройства выравнивается по одному сэмплу, паузы остаются тишиной
                int64_t want = (int64_t)std::llround((t - epoch) * (double)kRate / 1e7), at = want;
                if (cursor != INT64_MIN && std::llabs(want - cursor) < kRate / 25) {
                    at = cursor;
                    if (want - cursor > 96) { int16_t l0 = (*pcm)[0], r0 = (*pcm)[1]; pcm->insert(pcm->begin(), { l0, r0 }); }
                    else if (want - cursor < -96 && frames > 1) pcm->erase(pcm->begin(), pcm->begin() + 2);
                }
                cursor = at + (int64_t)pcm->size() / 2;
                {
                    std::lock_guard l(m);
                    chunks.push_back({ at, pcm });
                    while (!chunks.empty() && chunks.front().pos < at - kRate * 4) chunks.pop_front();   // дальше звук живёт уже сжатым
                }
                check_hresult(cap->GetNextPacketSize(&n));
            }
            if (byDefault && Now100() - lastCheck > 10000000) {   // раз в секунду: не сменилось ли устройство по умолчанию
                lastCheck = Now100();
                com_ptr<IMMDevice> d2;
                if (SUCCEEDED(en->GetDefaultAudioEndpoint(flow, eConsole, d2.put())) && DeviceId(d2.get()) != cur) return;
            }
        }
        cl->Stop();
    }
    // Кусок общей шкалы [from, from + frames); где звука не было, там тишина
    std::vector<int16_t> Render(int64_t from, int64_t frames) {
        std::vector<int16_t> out(size_t(frames) * 2, 0);
        std::lock_guard l(m);
        for (auto& k : chunks) {
            int64_t n = (int64_t)k.pcm->size() / 2, s = std::max(from, k.pos), e = std::min(from + frames, k.pos + n);
            if (e > s) memcpy(&out[size_t(s - from) * 2], &(*k.pcm)[size_t(s - k.pos) * 2], size_t(e - s) * 4);
        }
        return out;
    }
};

// Discord и остальные программы, у которых есть звук (а при записи экрана и сама игра): каждая слушается отдельно, поэтому их можно развести по дорожкам
struct AppAudio {
    int64_t epoch = 0; std::atomic<DWORD> game{ 0 }; bool discord = false, other = false, gameToo = false;   // gameToo: игра появляется и исчезает на ходу
    struct App { DWORD root; int kind; std::unique_ptr<AudioSource> src; int64_t gone = 0; };
    std::mutex m; std::vector<App> apps;
    std::atomic<bool> stop{ false }; std::thread th;

    void Start() { th = std::thread([this] { ComInit ci; while (!stop) { try { Scan(); } catch (...) {} for (int i = 0; i < 12 && !stop; i++) Sleep(50); } }); }
    void Stop() { stop = true; if (th.joinable()) th.join(); std::lock_guard l(m); for (auto& a : apps) a.src->Stop(); apps.clear(); }

    struct Proc { DWORD parent; std::wstring name; };
    static std::map<DWORD, Proc> Processes() {
        std::map<DWORD, Proc> r; winrt::file_handle s{ CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) }; PROCESSENTRY32W e{ sizeof e };
        if (s) for (BOOL ok = Process32FirstW(s.get(), &e); ok; ok = Process32NextW(s.get(), &e)) { _wcslwr_s(e.szExeFile); r[e.th32ProcessID] = { e.th32ParentProcessID, e.szExeFile }; }
        return r;
    }
    void Scan() {
        auto ps = Processes();
        auto above = [&](DWORD a, DWORD b) { for (int i = 0; i < 40; i++) { auto k = ps.find(b); if (k == ps.end() || !k->second.parent) return false; b = k->second.parent; if (b == a) return true; } return false; };
        std::map<DWORD, int> want; const DWORD game = this->game;
        auto en = winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator));
        com_ptr<IMMDeviceCollection> dc; check_hresult(en->EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, dc.put())); UINT dn = 0; dc->GetCount(&dn);
        for (UINT d = 0; d < dn; d++) {
            com_ptr<IMMDevice> dev; com_ptr<IAudioSessionManager2> sm; com_ptr<IAudioSessionEnumerator> se; int n = 0;
            if (FAILED(dc->Item(d, dev.put())) || FAILED(dev->Activate(__uuidof(IAudioSessionManager2), CLSCTX_ALL, nullptr, sm.put_void())) || FAILED(sm->GetSessionEnumerator(se.put())) || FAILED(se->GetCount(&n))) continue;
            for (int i = 0; i < n; i++) {
                com_ptr<IAudioSessionControl> c; if (FAILED(se->GetSession(i, c.put()))) continue;
                AudioSessionState st; if (FAILED(c->GetState(&st)) || st == AudioSessionStateExpired) continue;
                DWORD p = 0; auto c2 = c.try_as<IAudioSessionControl2>(); if (!c2 || FAILED(c2->GetProcessId(&p)) || !p || p == GetCurrentProcessId() || !ps.count(p)) continue;
                // у браузеров и Discord звук издаёт дочерний процесс: берём самый верхний с тем же именем
                for (int k = 0; k < 20; k++) { auto up = ps.find(ps[p].parent); if (up == ps.end() || up->second.name != ps[p].name) break; p = up->first; }
                if (game && (p == game || above(game, p))) { if (gameToo) want[game] = kGame; continue; }
                if (game && above(p, game)) continue;   // лаунчер игры: вместе с ним записалась бы и она
                want[p] = ps[p].name.rfind(L"discord", 0) == 0 || ps[p].name == L"vesktop.exe" ? kDiscord : kOther;
            }
        }
        // если одна программа запустила другую, верхнюю пропускаем, иначе звук задвоится
        for (auto i = want.begin(); i != want.end();) { bool dup = false; for (auto& j : want) if (above(i->first, j.first)) dup = true; i = dup ? want.erase(i) : std::next(i); }

        const int64_t now = Now100(); std::vector<std::unique_ptr<AudioSource>> old;
        {
            std::lock_guard l(m);
            for (auto& [p, kind] : want) {
                if (!(kind == kGame ? gameToo : kind == kDiscord ? discord : other)) continue;
                if (auto a = std::find_if(apps.begin(), apps.end(), [&](auto& a) { return a.root == p; }); a != apps.end()) { a->kind = kind; continue; }   // программа оказалась игрой: её звук просто уходит на другую дорожку
                if (apps.size() >= 16) continue;
                App a{ p, kind, std::make_unique<AudioSource>() }; a.src->loopback = true; a.src->gain = 1; a.src->epoch = epoch; a.src->pid = p; a.src->strict = true; a.src->Start(); apps.push_back(std::move(a));
            }
            for (auto i = apps.begin(); i != apps.end();) {
                if (want.count(i->root)) i->gone = 0; else if (!i->gone) i->gone = now;
                if (i->gone && now - i->gone > 30000000) { old.push_back(std::move(i->src)); i = apps.erase(i); } else ++i;   // ещё 3 с: звук должен дойти до дорожки
            }
        }
        for (auto& o : old) o->Stop();
    }
    void Mix(int kind, int64_t from, int64_t n, std::vector<int16_t>& out) {
        std::lock_guard l(m);
        for (auto& a : apps) if (a.kind == kind) { auto b = a.src->Render(from, n); for (size_t i = 0; i < out.size(); i++) out[i] = (int16_t)std::clamp((int)out[i] + b[i], -32768, 32767); }
    }
};

// Одна звуковая дорожка файла. Сжимается по ходу записи, поэтому сохранение клипа не ждёт кодировщик
struct AacTrack {
    int parts;
    com_ptr<IMFTransform> mft;
    com_ptr<IMFMediaType> type;
    std::deque<Packet> ring;

    void Init() {
        const GUID clsid{ 0x93AF0C51, 0x2275, 0x45d2, { 0xa3, 0x5b, 0xf2, 0xba, 0x21, 0xca, 0xed, 0x00 } };   // CLSID_AACMFTEncoder
        check_hresult(CoCreateInstance(clsid, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(mft.put())));
        com_ptr<IMFMediaType> i, o; check_hresult(MFCreateMediaType(i.put())); check_hresult(MFCreateMediaType(o.put()));
        for (auto* t : { i.get(), o.get() }) {
            t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio); t->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, kRate);
            t->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, 2); t->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
        }
        i->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM); i->SetUINT32(MF_MT_AUDIO_BLOCK_ALIGNMENT, 4); i->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, kRate * 4);
        o->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_AAC); o->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, 24000);
        check_hresult(mft->SetInputType(0, i.get(), 0)); check_hresult(mft->SetOutputType(0, o.get(), 0));
        check_hresult(mft->GetOutputCurrentType(0, type.put()));
        check_hresult(mft->ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0)); check_hresult(mft->ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0));
    }
    std::vector<Packet> Encode(const std::vector<int16_t>& pcm, int64_t t) {
        const DWORD len = DWORD(pcm.size() * 2);
        com_ptr<IMFMediaBuffer> b; check_hresult(MFCreateMemoryBuffer(len, b.put()));
        BYTE* p; check_hresult(b->Lock(&p, nullptr, nullptr)); memcpy(p, pcm.data(), len); b->Unlock(); b->SetCurrentLength(len);
        com_ptr<IMFSample> s; check_hresult(MFCreateSample(s.put())); s->AddBuffer(b.get()); s->SetSampleTime(t); s->SetSampleDuration(int64_t(pcm.size() / 2) * 10000000 / kRate);
        check_hresult(mft->ProcessInput(0, s.get(), 0));
        std::vector<Packet> r;
        for (;;) {
            com_ptr<IMFMediaBuffer> ob; check_hresult(MFCreateMemoryBuffer(8192, ob.put()));
            com_ptr<IMFSample> os; check_hresult(MFCreateSample(os.put())); os->AddBuffer(ob.get());
            MFT_OUTPUT_DATA_BUFFER od{}; od.pSample = os.get(); DWORD st = 0;
            HRESULT hr = mft->ProcessOutput(0, 1, &od, &st);
            if (od.pEvents) od.pEvents->Release();
            if (hr == MF_E_TRANSFORM_NEED_MORE_INPUT) break;
            check_hresult(hr);
            LONGLONG ot = 0; os->GetSampleTime(&ot); DWORD n = 0; BYTE* q; check_hresult(ob->Lock(&q, nullptr, &n));
            r.push_back({ ot, 1024ll * 10000000 / kRate, true, std::make_shared<std::vector<uint8_t>>(q, q + n) }); ob->Unlock();
        }
        return r;
    }
};

// ---------------------------------------------------------------- сеанс записи

struct Session {
    EngineConfig cfg{};
    EncoderChoice enc;
    com_ptr<ID3D11Device> dev;
    com_ptr<ID3D11DeviceContext> ctx;
    com_ptr<ID3D11VideoDevice> vdev;
    com_ptr<ID3D11VideoContext1> vctx;
    com_ptr<ID3D11VideoProcessorEnumerator> vpe;
    com_ptr<ID3D11VideoProcessor> vp;
    UINT vpW = 0, vpH = 0;
    com_ptr<IMFDXGIDeviceManager> mgr;
    com_ptr<IMFTransform> mft;
    com_ptr<IMFMediaEventGenerator> events;
    com_ptr<IMFVideoSampleAllocatorEx> alloc;
    Capture cap;
    std::unique_ptr<AudioSource> all, game, mic;
    std::unique_ptr<AppAudio> apps;
    std::vector<AacTrack> tracks;            // под rm
    bool live = false;                       // пишется экран: игра приходит и уходит, а запись идёт
    int64_t epoch = 0, audioReady = 0;       // до какого момента звук уже сжат

    std::mutex qm; std::condition_variable qcv;
    std::deque<com_ptr<IMFSample>> queue;

    std::mutex rm; std::condition_variable rcv;
    std::deque<Packet> ring; int64_t ringBytes = 0;
    std::vector<uint8_t> seqHeader;

    std::atomic<bool> stop{ false };
    std::atomic<int32_t> error{ 0 };
    std::atomic<int64_t> encoded{ 0 }, late{ 0 }, starved{ 0 };
    std::thread tickTh, encTh, audTh;

    void Start(const EngineConfig& c, HWND hwnd, HMONITOR mon) {
        cfg = c;
        EnsureMf();
        enc = PickEncoder(cfg.codec);
        dev = MakeDevice(enc.adapter.get());
        dev->GetImmediateContext(ctx.put());
        vdev = dev.as<ID3D11VideoDevice>(); vctx = ctx.as<ID3D11VideoContext1>();
        dev.as<IDXGIDevice>()->SetGPUThreadPriority(7);
        RaiseGpuPriority();
        UINT tok; check_hresult(MFCreateDXGIDeviceManager(&tok, mgr.put()));
        check_hresult(mgr->ResetDevice(dev.get(), tok));
        InitEncoder();
        epoch = audioReady = Now100();
        live = hwnd == nullptr; const bool inGame = cfg.gamePid != 0; int mix = 0, sep = 0;
        if (cfg.systemAudio) {
            // весь звук разом берём одним потоком: так в него попадёт вообще всё
            mix = MixFor(inGame);
            if (cfg.separateTracks) sep = (inGame || live ? kGame : 0) | kDiscord | kOther;
        }
        if (cfg.microphone) { mix |= kMic; if (cfg.separateTracks) sep |= kMic; }
        // Первая дорожка общая: её проигрывает любой плеер. Остальные нужны, чтобы убрать лишнее уже в готовом клипе
        if (mix) tracks.push_back({ mix });
        for (int g : { kGame, kDiscord, kOther, kMic }) if (sep & g) tracks.push_back({ g });
        const int need = mix | sep | (live && cfg.systemAudio ? MixFor(true) | MixFor(false) : 0);   // при записи экрана игра может появиться в любой момент
        auto source = [&](bool loop, DWORD pid, float gain) { auto s = std::make_unique<AudioSource>(); s->loopback = loop; s->gain = gain; s->epoch = epoch; s->pid = pid; return s; };
        if (need & kAll) { all = source(true, 0, cfg.systemGain); all->Start(); }
        if ((need & kGame) && !live) { game = source(true, cfg.gamePid, cfg.systemGain); game->Start(); }
        if (need & kMic) { mic = source(false, 0, cfg.micGain); mic->id = cfg.micId; mic->Start(); }
        if (need & (kDiscord | kOther | (live ? kGame : 0))) { apps = std::make_unique<AppAudio>(); apps->epoch = epoch; apps->game = cfg.gamePid; apps->discord = (need & kDiscord) != 0; apps->other = (need & kOther) != 0; apps->gameToo = live && (need & kGame); apps->Start(); }
        for (auto& k : tracks) k.Init();
        if (!tracks.empty()) audTh = std::thread([this] { Guard([this] { AudioLoop(); }); });
        cap.Start(dev, hwnd, mon, cfg.captureCursor != 0);
        encTh = std::thread([this] { Guard([this] { EncodeLoop(); }); });
        tickTh = std::thread([this] { Guard([this] { TickLoop(); }); });
    }
    int MixFor(bool inGame) const { return !inGame || (cfg.mixDiscord && cfg.mixOther) ? kAll : kGame | (cfg.mixDiscord ? kDiscord : 0) | (cfg.mixOther ? kOther : 0); }
    // Запись экрана: игра запустилась или закрылась. Запись не прерывается, меняется только то, чей это звук
    void SetGame(DWORD pid) {
        if (!live) return; std::lock_guard l(rm); cfg.gamePid = pid; if (apps) apps->game = pid;
        if (cfg.systemAudio && !tracks.empty()) tracks[0].parts = (tracks[0].parts & kMic) | MixFor(pid != 0);
    }
    // Чтобы игра, занявшая видеокарту целиком, не вытесняла запись. Не удалось, значит, работаем как обычно
    static void RaiseGpuPriority() {
        using Fn = LONG(WINAPI*)(HANDLE, int);
        if (auto g = GetModuleHandleW(L"gdi32.dll")) if (auto f = (Fn)GetProcAddress(g, "D3DKMTSetProcessSchedulingPriorityClass"))
            if (f(GetCurrentProcess(), 4) < 0) f(GetCurrentProcess(), 3);   // HIGH, иначе ABOVE_NORMAL
    }
    void AudioLoop() {
        int64_t cursor = 0;
        auto mix = [](std::vector<int16_t>& to, const std::vector<int16_t>& from, float g) { for (size_t i = 0; i < to.size(); i++) to[i] = (int16_t)std::clamp(to[i] + from[i] * g, -32768.f, 32767.f); };
        while (!stop) {
            Sleep(40);
            // отстаём на 0,2 с: под нагрузкой звук приходит от системы с задержкой
            int64_t n = (Now100() - epoch - 2000000) * kRate / 10000000 - cursor;
            n = std::min<int64_t>(n, kRate) / 1024 * 1024;
            if (n <= 0) continue;
            const std::vector<int16_t> zero(size_t(n) * 2, 0); std::map<int, std::vector<int16_t>> part;
            if (all) part[kAll] = all->Render(cursor, n);
            if (game) part[kGame] = game->Render(cursor, n);
            if (mic) part[kMic] = mic->Render(cursor, n);
            if (apps) { for (int k : { kDiscord, kOther }) { part[k] = zero; apps->Mix(k, cursor, n, part[k]); } if (live) { part[kGame] = zero; apps->Mix(kGame, cursor, n, part[kGame]); } }
            const int64_t t = epoch + cursor * 10000000 / kRate;
            for (auto& k : tracks) {
                std::vector<int16_t> pcm = zero;
                const int parts = k.parts; for (auto& [g, x] : part) if (parts & g) mix(pcm, x, g == kMic ? cfg.micGain : cfg.systemGain);
                int pk = 0; for (auto v : pcm) pk = std::max(pk, std::abs((int)v));
                auto out = k.Encode(pcm, t);
                std::lock_guard l(rm);
                for (auto& p : out) { p.peak = pk / 32768.f; k.ring.push_back(std::move(p)); }
                while (!k.ring.empty() && k.ring.front().t < t - int64_t(cfg.bufferSeconds + 4) * 10000000) k.ring.pop_front();
            }
            cursor += n;
            { std::lock_guard l(rm); audioReady = epoch + cursor * 10000000 / kRate; }
            rcv.notify_all();
        }
    }
    template <class F> void Guard(F f) {
        ComInit ci;
        try { f(); }
        catch (winrt::hresult_error const& e) { error = e.code(); }
        catch (...) { error = E_FAIL; }
        if (error) { stop = true; qcv.notify_all(); }
    }
    void Stop() {
        stop = true; qcv.notify_all();
        if (tickTh.joinable()) tickTh.join();
        if (mft) mft->ProcessMessage(MFT_MESSAGE_COMMAND_FLUSH, 0);
        if (auto sd = mft.try_as<IMFShutdown>()) sd->Shutdown();
        if (encTh.joinable()) encTh.join();
        if (audTh.joinable()) audTh.join();
        cap.Stop();
        for (auto* s : { &all, &game, &mic }) if (*s) (*s)->Stop();
        if (apps) apps->Stop();
        if (enc.activate) enc.activate->ShutdownObject();
    }
    ~Session() { Stop(); }

    void InitEncoder() {
        check_hresult(enc.activate->ActivateObject(IID_PPV_ARGS(mft.put())));
        com_ptr<IMFAttributes> at; check_hresult(mft->GetAttributes(at.put()));
        at->SetUINT32(MF_TRANSFORM_ASYNC_UNLOCK, TRUE);
        check_hresult(mft->ProcessMessage(MFT_MESSAGE_SET_D3D_MANAGER, (ULONG_PTR)mgr.get()));

        if (auto api = mft.try_as<ICodecAPI>()) {
            auto set = [&](const GUID& g, UINT32 v) { VARIANT x; VariantInit(&x); x.vt = VT_UI4; x.ulVal = v; api->SetValue(&g, &x); };
            set(CODECAPI_AVEncCommonRateControlMode, eAVEncCommonRateControlMode_PeakConstrainedVBR);
            set(CODECAPI_AVEncCommonMeanBitRate, cfg.bitrateKbps * 1000);
            set(CODECAPI_AVEncCommonMaxBitRate, cfg.bitrateKbps * 1500);
            set(CODECAPI_AVEncMPVGOPSize, cfg.fps);          // опорный кадр каждую секунду
            set(CODECAPI_AVEncMPVDefaultBPictureCount, 0);
        }
        auto common = [&](IMFMediaType* t) {
            t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
            MFSetAttributeSize(t, MF_MT_FRAME_SIZE, cfg.width, cfg.height);
            MFSetAttributeRatio(t, MF_MT_FRAME_RATE, cfg.fps, 1);
            MFSetAttributeRatio(t, MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
            t->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
            t->SetUINT32(MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT709);
            t->SetUINT32(MF_MT_TRANSFER_FUNCTION, MFVideoTransFunc_709);
            t->SetUINT32(MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT709);
            t->SetUINT32(MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235);
        };
        com_ptr<IMFMediaType> o, i;
        check_hresult(MFCreateMediaType(o.put())); common(o.get());
        o->SetGUID(MF_MT_SUBTYPE, enc.codec == 0 ? MFVideoFormat_HEVC : MFVideoFormat_H264);
        o->SetUINT32(MF_MT_AVG_BITRATE, cfg.bitrateKbps * 1000);
        o->SetUINT32(MF_MT_MPEG2_PROFILE, enc.codec == 0 ? eAVEncH265VProfile_Main_420_8 : eAVEncH264VProfile_High);
        check_hresult(mft->SetOutputType(0, o.get(), 0));
        check_hresult(MFCreateMediaType(i.put())); common(i.get());
        i->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12);
        check_hresult(mft->SetInputType(0, i.get(), 0));

        check_hresult(MFCreateVideoSampleAllocatorEx(IID_PPV_ARGS(alloc.put())));
        check_hresult(alloc->SetDirectXManager(mgr.get()));
        com_ptr<IMFAttributes> aa; check_hresult(MFCreateAttributes(aa.put(), 2));
        aa->SetUINT32(MF_SA_D3D11_BINDFLAGS, D3D11_BIND_RENDER_TARGET | D3D11_BIND_VIDEO_ENCODER);
        aa->SetUINT32(MF_SA_D3D11_USAGE, D3D11_USAGE_DEFAULT);
        HRESULT hr = alloc->InitializeSampleAllocatorEx(4, 28, aa.get(), i.get());
        if (FAILED(hr)) { aa->SetUINT32(MF_SA_D3D11_BINDFLAGS, D3D11_BIND_RENDER_TARGET); check_hresult(alloc->InitializeSampleAllocatorEx(4, 28, aa.get(), i.get())); }

        events = mft.as<IMFMediaEventGenerator>();
        check_hresult(mft->ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0));
        check_hresult(mft->ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0));
    }

    // Перевод кадра в NV12 с масштабированием и чёрными полями
    void Convert(ID3D11Texture2D* src, UINT cw, UINT ch, ID3D11Texture2D* dst, UINT dstIndex) {
        D3D11_TEXTURE2D_DESC sd; src->GetDesc(&sd);
        if (!vp || vpW != sd.Width || vpH != sd.Height) {
            vp = nullptr; vpe = nullptr;
            D3D11_VIDEO_PROCESSOR_CONTENT_DESC cd{};
            cd.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
            cd.InputFrameRate = cd.OutputFrameRate = { (UINT)cfg.fps, 1 };
            cd.InputWidth = sd.Width; cd.InputHeight = sd.Height; cd.OutputWidth = cfg.width; cd.OutputHeight = cfg.height;
            cd.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;
            check_hresult(vdev->CreateVideoProcessorEnumerator(&cd, vpe.put()));
            check_hresult(vdev->CreateVideoProcessor(vpe.get(), 0, vp.put()));
            vctx->VideoProcessorSetStreamColorSpace1(vp.get(), 0, DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709);
            vctx->VideoProcessorSetOutputColorSpace1(vp.get(), DXGI_COLOR_SPACE_YCBCR_STUDIO_G22_LEFT_P709);
            vctx->VideoProcessorSetStreamAutoProcessingMode(vp.get(), 0, FALSE);
            vpW = sd.Width; vpH = sd.Height;
        }
        double k = std::min(cfg.width / (double)cw, cfg.height / (double)ch);
        LONG dw = std::min<LONG>(cfg.width, (LONG)std::lround(cw * k)) & ~1, dh = std::min<LONG>(cfg.height, (LONG)std::lround(ch * k)) & ~1;
        LONG x = ((cfg.width - dw) / 2) & ~1, y = ((cfg.height - dh) / 2) & ~1;
        RECT sr{ 0, 0, (LONG)cw, (LONG)ch }, dr{ x, y, x + dw, y + dh }, full{ 0, 0, cfg.width, cfg.height };
        vctx->VideoProcessorSetStreamSourceRect(vp.get(), 0, TRUE, &sr);
        vctx->VideoProcessorSetStreamDestRect(vp.get(), 0, TRUE, &dr);
        vctx->VideoProcessorSetOutputTargetRect(vp.get(), TRUE, &full);

        D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC iv{}; iv.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
        com_ptr<ID3D11VideoProcessorInputView> in; check_hresult(vdev->CreateVideoProcessorInputView(src, vpe.get(), &iv, in.put()));
        D3D11_TEXTURE2D_DESC dd; dst->GetDesc(&dd);
        D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC ov{};
        if (dd.ArraySize > 1) { ov.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2DARRAY; ov.Texture2DArray.FirstArraySlice = dstIndex; ov.Texture2DArray.ArraySize = 1; }
        else ov.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
        com_ptr<ID3D11VideoProcessorOutputView> out; check_hresult(vdev->CreateVideoProcessorOutputView(dst, vpe.get(), &ov, out.put()));
        D3D11_VIDEO_PROCESSOR_STREAM st{}; st.Enable = TRUE; st.pInputSurface = in.get();
        check_hresult(vctx->VideoProcessorBlt(vp.get(), out.get(), 0, 1, &st));
    }

    void TickLoop() {
        timeBeginPeriod(1);
        DWORD ti = 0; HANDLE av = AvSetMmThreadCharacteristicsW(L"Capture", &ti);
        if (av) AvSetMmThreadPriority(av, AVRT_PRIORITY_HIGH); else SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_TIME_CRITICAL);
        winrt::handle timer{ CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS) };
        cap.WaitFirst(2000);
        const int64_t t0 = Now100(); int64_t idx = 0;
        const int64_t step = 10000000 / cfg.fps;
        while (!stop) {
            int64_t target = t0 + idx * 10000000 / cfg.fps, now = Now100();
            if (now < target) {
                LARGE_INTEGER due; due.QuadPart = -(target - now);
                if (timer && SetWaitableTimer(timer.get(), &due, 0, nullptr, nullptr, FALSE)) WaitForSingleObject(timer.get(), 100);
                else Sleep(1);
            } else if (now - target > step * 2) {          // не успели: пропускаем кадры, а не копим отставание
                int64_t to = (now - t0) * cfg.fps / 10000000;
                late += to - idx; idx = to; target = t0 + idx * 10000000 / cfg.fps;
            }
            com_ptr<ID3D11Texture2D> tex; UINT cw, ch; wgc::Direct3D11CaptureFrame hold{ nullptr };
            if (cap.Latest(tex, cw, ch, hold)) {
                bool full; { std::lock_guard l(qm); full = queue.size() >= 20; }
                com_ptr<IMFSample> s;
                if (full || FAILED(alloc->AllocateSample(s.put()))) starved++;
                else {
                    com_ptr<IMFMediaBuffer> b; check_hresult(s->GetBufferByIndex(0, b.put()));
                    auto db = b.as<IMFDXGIBuffer>(); com_ptr<ID3D11Texture2D> dst; UINT si = 0;
                    check_hresult(db->GetResource(IID_PPV_ARGS(dst.put()))); db->GetSubresourceIndex(&si);
                    Convert(tex.get(), cw, ch, dst.get(), si);
                    if (auto b2 = b.try_as<IMF2DBuffer>()) { DWORD len = 0; if (SUCCEEDED(b2->GetContiguousLength(&len))) b->SetCurrentLength(len); }
                    s->SetSampleTime(target); s->SetSampleDuration(step);
                    { std::lock_guard l(qm); queue.push_back(s); }
                    qcv.notify_one();
                }
            }
            idx++;
        }
        if (av) AvRevertMmThreadCharacteristics(av);
        timeEndPeriod(1);
    }

    void EncodeLoop() {
        SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_HIGHEST);
        while (!stop) {
            com_ptr<IMFMediaEvent> ev;
            HRESULT hr = events->GetEvent(0, ev.put());
            if (stop) return;
            check_hresult(hr);
            MediaEventType et; ev->GetType(&et);
            if (et == METransformNeedInput) {
                com_ptr<IMFSample> s;
                { std::unique_lock l(qm); qcv.wait(l, [&] { return stop || !queue.empty(); }); if (stop) return; s = queue.front(); queue.pop_front(); }
                check_hresult(mft->ProcessInput(0, s.get(), 0));
            } else if (et == METransformHaveOutput) Output();
            else if (et == MEError) { HRESULT st = E_FAIL; ev->GetStatus(&st); check_hresult(FAILED(st) ? st : E_FAIL); }
        }
    }

    void Output() {
        MFT_OUTPUT_STREAM_INFO si{}; check_hresult(mft->GetOutputStreamInfo(0, &si));
        MFT_OUTPUT_DATA_BUFFER ob{}; com_ptr<IMFSample> own;
        if (!(si.dwFlags & (MFT_OUTPUT_STREAM_PROVIDES_SAMPLES | MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES))) {
            check_hresult(MFCreateSample(own.put())); com_ptr<IMFMediaBuffer> b; check_hresult(MFCreateMemoryBuffer(std::max<DWORD>(si.cbSize, 1 << 20), b.put()));
            own->AddBuffer(b.get()); ob.pSample = own.get();
        }
        DWORD status = 0; HRESULT hr = mft->ProcessOutput(0, 1, &ob, &status);
        if (ob.pEvents) ob.pEvents->Release();
        if (hr == MF_E_TRANSFORM_STREAM_CHANGE) {
            com_ptr<IMFMediaType> t; check_hresult(mft->GetOutputAvailableType(0, 0, t.put())); check_hresult(mft->SetOutputType(0, t.get(), 0)); return;
        }
        check_hresult(hr);
        com_ptr<IMFSample> s; if (own) s = own; else s.attach(ob.pSample);
        Packet p{}; LONGLONG t = 0, d = 0; s->GetSampleTime(&t); s->GetSampleDuration(&d);
        p.t = t; p.d = d ? d : 10000000 / cfg.fps;
        UINT32 kf = 0; s->GetUINT32(MFSampleExtension_CleanPoint, &kf); p.key = kf != 0;
        com_ptr<IMFMediaBuffer> b; check_hresult(s->ConvertToContiguousBuffer(b.put()));
        BYTE* data; DWORD len; check_hresult(b->Lock(&data, nullptr, &len));
        p.data = std::make_shared<std::vector<uint8_t>>(data, data + len); b->Unlock();
        std::lock_guard l(rm);
        if (seqHeader.empty()) {
            com_ptr<IMFMediaType> ot; UINT32 n = 0;
            if (SUCCEEDED(mft->GetOutputCurrentType(0, ot.put())) && SUCCEEDED(ot->GetBlobSize(MF_MT_MPEG_SEQUENCE_HEADER, &n)) && n) {
                seqHeader.resize(n); ot->GetBlob(MF_MT_MPEG_SEQUENCE_HEADER, seqHeader.data(), n, nullptr);
            } else if (p.key) seqHeader = ParamSets(*p.data);
        }
        ringBytes += len; ring.push_back(std::move(p)); encoded++;
        // держим не меньше bufferSeconds, начиная с опорного кадра
        int64_t cut = ring.back().t - int64_t(cfg.bufferSeconds + 2) * 10000000;
        while (ring.size() > 1 && ring.front().t < cut) { ringBytes -= ring.front().data->size(); ring.pop_front(); }
        while (ring.size() > 1 && !ring.front().key) { ringBytes -= ring.front().data->size(); ring.pop_front(); }
        rcv.notify_all();
    }
    // VPS/SPS/PPS из начала опорного кадра
    std::vector<uint8_t> ParamSets(const std::vector<uint8_t>& d) {
        std::vector<uint8_t> r; size_t i = 0, n = d.size();
        auto sc = [&](size_t k) { return k + 3 < n && !d[k] && !d[k + 1] && (d[k + 2] == 1 || (!d[k + 2] && d[k + 3] == 1)); };
        while (i < n && sc(i)) {
            size_t h = d[i + 2] == 1 ? i + 3 : i + 4, e = h;
            while (e < n && !sc(e)) e++;
            int type = enc.codec == 0 ? (d[h] >> 1) & 63 : d[h] & 31;
            bool ps = enc.codec == 0 ? (type >= 32 && type <= 34) : (type == 7 || type == 8);
            if (ps) r.insert(r.end(), d.begin() + i, d.begin() + e);
            else if (enc.codec == 0 ? type < 32 : type <= 5) break;
            i = e;
        }
        return r;
    }

    // layout: из чего состоит каждая дорожка файла, числа через запятую
    // cutEnd: сколько последних секунд не брать (автоклип сохраняется чуть позже самого момента).
    // startedAgo: за сколько до вызова начинается клип, в единицах по 100 нс
    void Save(const wchar_t* path, int seconds, double cutEnd, std::wstring& layout, int64_t& startedAgo) {
        const int64_t pressed = Now100();
        std::vector<Packet> v; std::vector<uint8_t> hdr; std::vector<std::vector<Packet>> av; std::vector<size_t> used;
        {
            std::unique_lock l(rm);
            // ждём, пока момент нажатия дойдёт до буфера
            rcv.wait_for(l, std::chrono::milliseconds(700), [&] { return !ring.empty() && ring.back().t >= pressed; });
            if (ring.empty()) winrt::throw_hresult(HRESULT_FROM_WIN32(ERROR_NO_DATA));
            const int64_t last = ring.back().t + ring.back().d - int64_t(cutEnd * 1e7), from = last - int64_t(seconds) * 10000000;
            size_t s = 0;
            for (size_t i = 0; i < ring.size(); i++) if (ring[i].key) { if (ring[i].t <= from) s = i; else break; }
            while (s < ring.size() && !ring[s].key) s++;
            if (s >= ring.size()) winrt::throw_hresult(HRESULT_FROM_WIN32(ERROR_NO_DATA));
            size_t e = ring.size(); while (e > s + 2 && ring[e - 1].t >= last) e--;
            v.assign(ring.begin() + s, ring.begin() + e); hdr = seqHeader; startedAgo = pressed - v.front().t;
            const int64_t from2 = v.front().t, to = v.back().t + v.back().d;
            if (!tracks.empty()) rcv.wait_for(l, std::chrono::milliseconds(1200), [&] { return audioReady >= to || stop; });
            for (size_t i = 0; i < tracks.size(); i++) {
                auto& k = tracks[i]; std::vector<Packet> x; float pk = 0;
                for (auto& p : k.ring) if (p.t + p.d / 2 >= from2 && p.t < to) { x.push_back(p); pk = std::max(pk, p.peak); }
                if (i && pk < 0.0008f) continue;   // эта программа за весь клип молчала: пустая дорожка ни к чему
                av.push_back(std::move(x)); used.push_back(i);
            }
            auto parts = [&](size_t i) { int p = tracks[i].parts; return (p & kAll) ? (p & kMic) | kDiscord | kOther | (cfg.gamePid || live ? kGame : 0) : p; };
            if (used.size() == 2 && tracks[used[1]].parts == (parts(used[0]) & tracks[used[1]].parts) && (parts(used[0]) == tracks[used[1]].parts)) { av.pop_back(); used.pop_back(); }
            for (size_t i : used) layout += (layout.empty() ? L"" : L",") + std::to_wstring(parts(i));
        }
        const int64_t t0 = v.front().t;

        com_ptr<IMFAttributes> at; check_hresult(MFCreateAttributes(at.put(), 2));
        at->SetUINT32(MF_SINK_WRITER_DISABLE_THROTTLING, TRUE);
        at->SetGUID(MF_TRANSCODE_CONTAINERTYPE, MFTranscodeContainerType_MPEG4);
        com_ptr<IMFSinkWriter> w; check_hresult(MFCreateSinkWriterFromURL(path, nullptr, at.get(), w.put()));
        com_ptr<IMFMediaType> vt; check_hresult(MFCreateMediaType(vt.put()));
        vt->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
        vt->SetGUID(MF_MT_SUBTYPE, enc.codec == 0 ? MFVideoFormat_HEVC : MFVideoFormat_H264);
        MFSetAttributeSize(vt.get(), MF_MT_FRAME_SIZE, cfg.width, cfg.height);
        MFSetAttributeRatio(vt.get(), MF_MT_FRAME_RATE, cfg.fps, 1);
        MFSetAttributeRatio(vt.get(), MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
        vt->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
        vt->SetUINT32(MF_MT_AVG_BITRATE, cfg.bitrateKbps * 1000);
        vt->SetUINT32(MF_MT_MPEG2_PROFILE, enc.codec == 0 ? eAVEncH265VProfile_Main_420_8 : eAVEncH264VProfile_High);
        vt->SetUINT32(MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT709);
        vt->SetUINT32(MF_MT_TRANSFER_FUNCTION, MFVideoTransFunc_709);
        vt->SetUINT32(MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT709);
        vt->SetUINT32(MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235);
        if (!hdr.empty()) vt->SetBlob(MF_MT_MPEG_SEQUENCE_HEADER, hdr.data(), (UINT32)hdr.size());
        DWORD vs; check_hresult(w->AddStream(vt.get(), &vs)); check_hresult(w->SetInputMediaType(vs, vt.get(), nullptr));

        std::vector<DWORD> as;
        for (size_t i : used) { auto& k = tracks[i]; DWORD s; check_hresult(w->AddStream(k.type.get(), &s)); check_hresult(w->SetInputMediaType(s, k.type.get(), nullptr)); as.push_back(s); }
        check_hresult(w->BeginWriting());
        auto put = [&](DWORD stream, const void* src, size_t len, int64_t t, int64_t d, bool key) {
            com_ptr<IMFMediaBuffer> mb; check_hresult(MFCreateMemoryBuffer((DWORD)len, mb.put()));
            BYTE* p; check_hresult(mb->Lock(&p, nullptr, nullptr)); memcpy(p, src, len); mb->Unlock(); mb->SetCurrentLength((DWORD)len);
            com_ptr<IMFSample> s; check_hresult(MFCreateSample(s.put())); s->AddBuffer(mb.get()); s->SetSampleTime(t); s->SetSampleDuration(d);
            if (key) s->SetUINT32(MFSampleExtension_CleanPoint, TRUE);
            check_hresult(w->WriteSample(stream, s.get()));
        };
        std::vector<size_t> ap(av.size(), 0);
        for (size_t i = 0; i < v.size(); i++) {
            const int64_t rel = v[i].t - t0;
            for (size_t k = 0; k < av.size(); k++)
                for (; ap[k] < av[k].size() && (av[k][ap[k]].t - t0 <= rel || i + 1 == v.size()); ap[k]++) {
                    auto& p = av[k][ap[k]]; put(as[k], p.data->data(), p.data->size(), std::max<int64_t>(0, p.t - t0), p.d, true);
                }
            int64_t d = i + 1 < v.size() ? v[i + 1].t - v[i].t : v[i].d;
            put(vs, v[i].data->data(), v[i].data->size(), rel, d, v[i].key);
        }
        check_hresult(w->Finalize());
    }
};

// ---------------------------------------------------------------- внешний интерфейс

static std::mutex g_m;                       // запуск и остановка
static std::mutex g_pm;                      // только указатель
static std::shared_ptr<Session> g_s;
static std::shared_ptr<Session> Cur() { std::lock_guard l(g_pm); return g_s; }

template <class F> static int32_t Api(F f) {
    ComInit ci;
    try { f(); return S_OK; }
    catch (winrt::hresult_error const& e) { return e.code(); }
    catch (std::bad_alloc const&) { return E_OUTOFMEMORY; }
    catch (...) { return E_FAIL; }
}
#define API extern "C" __declspec(dllexport) int32_t __stdcall

API EngineStop() {
    return Api([] {
        std::lock_guard l(g_m);
        std::shared_ptr<Session> old; { std::lock_guard p(g_pm); old = std::move(g_s); g_s = nullptr; }
        if (old) old->Stop();
    });
}
API EngineStart(const EngineConfig* cfg, HWND hwnd, HMONITOR mon) {
    EngineStop();
    return Api([&] {
        std::lock_guard l(g_m);
        auto s = std::make_shared<Session>();
        s->Start(*cfg, hwnd, mon);
        std::lock_guard p(g_pm); g_s = s;
    });
}
API EngineGame(uint32_t pid) { return Api([&] { if (auto s = Cur()) s->SetGame(pid); }); }
// Экран переключил режим, и захват закрылся: подключаемся к нему заново, накопленная запись остаётся
API EngineSwap(HMONITOR mon) {
    return Api([&] {
        std::lock_guard l(g_m); auto s = Cur(); if (!s || !s->live) winrt::throw_hresult(HRESULT_FROM_WIN32(ERROR_NOT_READY));
        s->cap.Stop(); s->cap.closed = false; try { s->cap.Start(s->dev, nullptr, mon, s->cfg.captureCursor != 0); } catch (...) { s->cap.closed = true; throw; }
    });
}
API EngineSave(const wchar_t* path, int32_t seconds, double cutEnd, wchar_t* layout, int32_t cch, int64_t* startedAgo) {
    return Api([&] { auto s = Cur(); if (!s) winrt::throw_hresult(HRESULT_FROM_WIN32(ERROR_NOT_READY)); std::wstring l; int64_t ago = 0; s->Save(path, seconds, cutEnd, l, ago); if (startedAgo) *startedAgo = ago; if (layout) wcsncpy_s(layout, cch, l.c_str(), _TRUNCATE); });
}
// Снимок: из текущей записи, а если её нет, то разово с указанного экрана. maxWidth 0 = полный размер
static void MonitorShot(const wchar_t* path, HMONITOR mon, int maxWidth, bool jpeg) {
    com_ptr<ID3D11Texture2D> tex; UINT w, h; wgc::Direct3D11CaptureFrame hold{ nullptr };
    Capture c; auto dev = MakeDevice(nullptr);
    c.Start(dev, nullptr, mon, false);
    bool ok = c.WaitFirst(1500) && c.Latest(tex, w, h, hold);
    HRESULT hr = S_OK; if (ok) try { SaveTexture(dev.get(), tex.get(), w, h, path, maxWidth, jpeg); } catch (winrt::hresult_error const& e) { hr = e.code(); }
    hold = nullptr; c.Stop(); check_hresult(hr);
    if (!ok) winrt::throw_hresult(HRESULT_FROM_WIN32(ERROR_TIMEOUT));
}
// Превью экрана для настроек, независимо от того, что сейчас записывается
API EngineMonitorShot(const wchar_t* path, HMONITOR mon, int32_t maxWidth) { return Api([&] { MonitorShot(path, mon, maxWidth, true); }); }
API EngineScreenshot(const wchar_t* path, HMONITOR mon, int32_t maxWidth, int32_t jpeg) {
    return Api([&] {
        com_ptr<ID3D11Texture2D> tex; UINT w, h; wgc::Direct3D11CaptureFrame hold{ nullptr };
        if (auto s = Cur(); s && s->cap.Latest(tex, w, h, hold)) { SaveTexture(s->dev.get(), tex.get(), w, h, path, maxWidth, jpeg != 0); return; }
        MonitorShot(path, mon, maxWidth, jpeg != 0);
    });
}
// Три маленьких кусочка последнего кадра (BGR), по которым программа узнаёт события в Valorant.
// Запись не ждёт: копия снимается на видеокарте, а чтение повторяется, пока она не готова. S_FALSE = сейчас нечего смотреть
struct LookPart { UINT x0, y0, x1, y1; int w, h; };
static void Shrink(const uint8_t* src, UINT pitch, UINT sw, UINT sh, uint8_t* dst, int w, int h) {   // среднее по площади
    std::vector<float> row(size_t(w) * 3), acc(size_t(w) * 3); const float kx = sw / (float)w, ky = sh / (float)h;
    int have = -1;
    auto line = [&](int y) {
        if (y == have) return; have = y; const uint8_t* s = src + size_t(y) * pitch;
        for (int i = 0; i < w; i++) {
            float a = i * kx, b = std::min<float>((i + 1) * kx, (float)sw), c[3]{}; 
            for (int x = (int)a; x < (int)std::ceil(b) && x < (int)sw; x++) { float q = std::min<float>(b, x + 1.f) - std::max<float>(a, (float)x); for (int k = 0; k < 3; k++) c[k] += q * s[x * 4 + k]; }
            for (int k = 0; k < 3; k++) row[i * 3 + k] = c[k] / (b - a);
        }
    };
    for (int j = 0; j < h; j++) {
        float a = j * ky, b = std::min<float>((j + 1) * ky, (float)sh); std::fill(acc.begin(), acc.end(), 0.f);
        for (int y = (int)a; y < (int)std::ceil(b) && y < (int)sh; y++) { line(y); float q = std::min<float>(b, y + 1.f) - std::max<float>(a, (float)y); for (size_t k = 0; k < acc.size(); k++) acc[k] += q * row[k]; }
        for (size_t k = 0; k < acc.size(); k++) dst[size_t(j) * w * 3 + k] = (uint8_t)std::clamp(acc[k] / (b - a) + .5f, 0.f, 255.f);
    }
}
// fx, fy, fw, fh: где на записываемой картинке находится игра, в долях
API EngineLook(uint8_t* out, int32_t cb, float fx, float fy, float fw, float fh) {
    HRESULT res = S_OK;
    int32_t hr = Api([&] {
        static std::mutex lm; std::lock_guard one(lm); static com_ptr<ID3D11Texture2D> st; static com_ptr<ID3D11Device> dev; static UINT sw = 0, sh = 0;
        auto s = Cur(); if (!s) { st = nullptr; dev = nullptr; res = S_FALSE; return; }
        com_ptr<ID3D11DeviceContext> ctx; s->dev->GetImmediateContext(ctx.put()); LookPart p[3];
        {
            com_ptr<ID3D11Texture2D> tex; UINT W, H; wgc::Direct3D11CaptureFrame hold{ nullptr }; if (!s->cap.Latest(tex, W, H, hold)) { res = S_FALSE; return; }
            const UINT X = UINT(std::clamp(fx, 0.f, 1.f) * W + .5f), Y = UINT(std::clamp(fy, 0.f, 1.f) * H + .5f); W = std::min(W - X, UINT(fw * W + .5f)); H = std::min(H - Y, UINT(fh * H + .5f)); if (H < 360 || W < H) { res = S_FALSE; return; }
            UINT a = UINT(.16 * H), x = W / 2 - a, y = UINT(.8 * H) - a, side = UINT(.6 * H);
            p[0] = { x, y, x + 2 * a, y + 2 * a, 64, 64 }; p[1] = { W - side, UINT(.24 * H), W, UINT(.66 * H), 60, 40 }; p[2] = { 0, UINT(.66 * H), side, UINT(.86 * H), 96, 32 }; for (auto& q : p) { q.x0 += X; q.x1 += X; q.y0 += Y; q.y1 += Y; }
            UINT nw = 0, nh = 0; for (auto& q : p) { nw = std::max(nw, q.x1 - q.x0); nh += q.y1 - q.y0; } if (cb < 64 * 64 * 3 + 60 * 40 * 3 + 96 * 32 * 3) winrt::throw_hresult(E_INVALIDARG);
            if (!st || dev != s->dev || sw != nw || sh != nh) {
                D3D11_TEXTURE2D_DESC d; tex->GetDesc(&d); d.Width = sw = nw; d.Height = sh = nh; d.MipLevels = d.ArraySize = 1; d.BindFlags = 0; d.MiscFlags = 0; d.Usage = D3D11_USAGE_STAGING; d.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
                st = nullptr; dev = s->dev; check_hresult(dev->CreateTexture2D(&d, nullptr, st.put()));
            }
            UINT at = 0; for (auto& q : p) { D3D11_BOX b{ q.x0, q.y0, 0, q.x1, q.y1, 1 }; ctx->CopySubresourceRegion(st.get(), 0, 0, at, 0, tex.get(), 0, &b); at += q.y1 - q.y0; }
            ctx->Flush();
        }
        D3D11_MAPPED_SUBRESOURCE m{}; HRESULT mr = DXGI_ERROR_WAS_STILL_DRAWING;
        for (int i = 0; i < 30 && mr == DXGI_ERROR_WAS_STILL_DRAWING; i++) { Sleep(4); mr = ctx->Map(st.get(), 0, D3D11_MAP_READ, D3D11_MAP_FLAG_DO_NOT_WAIT, &m); }
        if (mr == DXGI_ERROR_WAS_STILL_DRAWING) { res = S_FALSE; return; } check_hresult(mr);
        UINT at = 0; for (auto& q : p) { Shrink((uint8_t*)m.pData + size_t(at) * m.RowPitch, m.RowPitch, q.x1 - q.x0, q.y1 - q.y0, out, q.w, q.h); out += q.w * q.h * 3; at += q.y1 - q.y0; }
        ctx->Unmap(st.get(), 0);
    });
    return hr < 0 ? hr : res;
}
API EngineGetStats(EngineStats* st) {
    *st = {};
    auto s = Cur(); if (!s) return S_FALSE;
    st->running = !s->stop; st->sourceClosed = s->cap.closed; st->lastError = s->error;
    st->sourceWidth = s->cap.w; st->sourceHeight = s->cap.h; st->codec = s->enc.codec;
    st->framesEncoded = s->encoded; st->droppedLate = s->late; st->droppedQueue = s->starved; st->framesDropped = s->late + s->starved;
    if (s->all) st->systemPeak = s->all->peak;
    if (s->game) { st->systemPeak = s->game->peak; st->gameAudio = s->game->game; } if (s->mic) st->micPeak = s->mic->peak;
    wcsncpy_s(st->encoder, s->enc.name.c_str(), _TRUNCATE);
    std::lock_guard l(s->rm);
    st->bufferedBytes = s->ringBytes;
    st->bufferedMs = s->ring.empty() ? 0 : (s->ring.back().t + s->ring.back().d - s->ring.front().t) / 10000;
    return S_OK;
}
// Первый кадр файла в JPEG: превью для вырезанного клипа
static void FirstFrame(const wchar_t* path, const wchar_t* jpg, UINT maxWidth, int64_t from = 0) {
    com_ptr<IMFAttributes> at; check_hresult(MFCreateAttributes(at.put(), 1)); at->SetUINT32(MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, TRUE);
    com_ptr<IMFSourceReader> r; check_hresult(MFCreateSourceReaderFromURL(path, at.get(), r.put()));
    const DWORD vs = (DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM;
    com_ptr<IMFMediaType> nt, o, cur; check_hresult(r->GetNativeMediaType(vs, 0, nt.put()));
    check_hresult(MFCreateMediaType(o.put())); o->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video); o->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_RGB32);
    check_hresult(r->SetCurrentMediaType(vs, nullptr, o.get())); check_hresult(r->GetCurrentMediaType(vs, cur.put()));
    UINT32 w, h; check_hresult(MFGetAttributeSize(cur.get(), MF_MT_FRAME_SIZE, &w, &h));
    UINT32 cw = w, ch = h; MFVideoArea area{};
    if (SUCCEEDED(nt->GetBlob(MF_MT_MINIMUM_DISPLAY_APERTURE, (UINT8*)&area, sizeof area, nullptr)) && area.Area.cx > 0 && area.Area.cy > 0) { cw = std::min<UINT32>(w, area.Area.cx); ch = std::min<UINT32>(h, area.Area.cy); }
    if (from > 0) { PROPVARIANT p; PropVariantInit(&p); p.vt = VT_I8; p.hVal.QuadPart = from; r->SetCurrentPosition(GUID_NULL, p); }
    for (int i = 0; i < 200; i++) {
        DWORD si, fl; LONGLONG ts; com_ptr<IMFSample> s; check_hresult(r->ReadSample(vs, 0, &si, &fl, &ts, s.put()));
        if (fl & MF_SOURCE_READERF_ENDOFSTREAM) break;
        if (!s || (ts < from && i < 150)) continue;   // перемотка встаёт на опорный кадр, нужный чуть дальше
        com_ptr<IMFMediaBuffer> b; check_hresult(s->ConvertToContiguousBuffer(b.put())); BYTE* p; DWORD len; check_hresult(b->Lock(&p, nullptr, &len));
        HRESULT hr = S_OK; try { if (len >= w * h * 4) SavePixels(p, w * 4, cw, ch, jpg, maxWidth, true); } catch (winrt::hresult_error const& e) { hr = e.code(); }
        b->Unlock(); check_hresult(hr); return;
    }
    winrt::throw_hresult(MF_E_END_OF_STREAM);
}
// Дорожки файла в том порядке, в котором они в нём записаны (Media Foundation отдаёт их в обратном)
struct FileStream { DWORD id, in, out = 0; bool video; com_ptr<IMFMediaType> type; };
static std::vector<FileStream> Streams(IMFSourceReader* r) {
    com_ptr<IMFMediaSource> ms; check_hresult(r->GetServiceForStream((DWORD)MF_SOURCE_READER_MEDIASOURCE, GUID_NULL, IID_PPV_ARGS(ms.put())));
    com_ptr<IMFPresentationDescriptor> pd; check_hresult(ms->CreatePresentationDescriptor(pd.put()));
    std::vector<FileStream> st; DWORD n = 0; pd->GetStreamDescriptorCount(&n);
    for (DWORD i = 0; i < n; i++) {
        BOOL sel; com_ptr<IMFStreamDescriptor> sd; check_hresult(pd->GetStreamDescriptorByIndex(i, &sel, sd.put()));
        FileStream s; sd->GetStreamIdentifier(&s.id); s.in = i; check_hresult(r->GetNativeMediaType(i, 0, s.type.put()));
        GUID mj; s.type->GetGUID(MF_MT_MAJOR_TYPE, &mj); s.video = mj == MFMediaType_Video;
        if (s.video || mj == MFMediaType_Audio) st.push_back(s);
    }
    // Media Foundation нумерует дорожки MP4 с конца; видно по видео, которое в наших файлах всегда первое
    if (!st.empty() && st.back().video) std::reverse(st.begin(), st.end());
    return st;
}
static com_ptr<IMFMediaType> PcmType() {
    com_ptr<IMFMediaType> t; check_hresult(MFCreateMediaType(t.put()));
    t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio); t->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM); t->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, kRate); t->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, 2);
    t->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16); t->SetUINT32(MF_MT_AUDIO_BLOCK_ALIGNMENT, 4); t->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, kRate * 4);
    return t;
}
// Читает звуковые дорожки файла и складывает их, каждую со своей громкостью (1 = как записано, 0 = выключена)
constexpr size_t kMaxTracks = 8;
using Gains = std::array<float, kMaxTracks>;
static Gains ToGains(const float* g, int32_t n) { Gains r{}; for (int i = 0; g && i < n && i < (int)kMaxTracks; i++) r[i] = std::clamp(g[i], 0.f, 2.f); return r; }
struct MixReader {
    struct In { DWORD in; std::vector<int16_t> buf; int64_t pos = 0; bool eof = false; float gain = 0, peak = 0; };
    com_ptr<IMFSourceReader> r; std::vector<In> ins; int64_t cursor = 0;
    void Open(const wchar_t* path) {
        EnsureMf(); check_hresult(MFCreateSourceReaderFromURL(path, nullptr, r.put()));
        check_hresult(r->SetStreamSelection((DWORD)MF_SOURCE_READER_ALL_STREAMS, FALSE)); auto pcm = PcmType();
        for (auto& s : Streams(r.get())) if (!s.video) { check_hresult(r->SetStreamSelection(s.in, TRUE)); check_hresult(r->SetCurrentMediaType(s.in, nullptr, pcm.get())); ins.push_back({ s.in }); }
    }
    void Seek(int64_t frame) {
        cursor = std::max<int64_t>(0, frame); PROPVARIANT p; PropVariantInit(&p); p.vt = VT_I8; p.hVal.QuadPart = cursor * 10000000 / kRate;
        r->Flush((DWORD)MF_SOURCE_READER_ALL_STREAMS); check_hresult(r->SetCurrentPosition(GUID_NULL, p));
        for (auto& i : ins) { i.buf.clear(); i.pos = cursor; i.eof = false; }
    }
    std::vector<int16_t> Read(int64_t n, const Gains& gains) {
        std::vector<float> sum(size_t(n) * 2, 0.f);
        for (size_t k = 0; k < ins.size(); k++) {
            auto& i = ins[k];
            while (!i.eof && i.pos + (int64_t)i.buf.size() / 2 < cursor + n) {
                DWORD si, fl; LONGLONG t; com_ptr<IMFSample> s; if (FAILED(r->ReadSample(i.in, 0, &si, &fl, &t, s.put()))) { i.eof = true; break; }
                if (fl & MF_SOURCE_READERF_ENDOFSTREAM) { i.eof = true; break; }
                if (!s) continue;
                com_ptr<IMFMediaBuffer> b; check_hresult(s->ConvertToContiguousBuffer(b.put())); BYTE* p; DWORD len; check_hresult(b->Lock(&p, nullptr, &len));
                int64_t at = std::llround(t * (double)kRate / 1e7), end = i.pos + (int64_t)i.buf.size() / 2;
                if (at > end + 48) i.buf.resize(i.buf.size() + size_t(std::min<int64_t>(at - end, kRate * 20)) * 2, 0);   // разрыв
                size_t skip = at < end - 48 ? size_t(std::min<int64_t>(end - at, len / 4)) * 2 : 0;                      // раньше места перемотки
                auto q = (int16_t*)p; i.buf.insert(i.buf.end(), q + skip, q + len / 2); b->Unlock();
            }
            const float to = k < kMaxTracks ? gains[k] : 0.f; int pk = 0; const int64_t off = cursor - i.pos; const float step = (to - i.gain) / std::max<int64_t>(1, std::min<int64_t>(n, 480));
            for (int64_t f = 0; f < n; f++) {
                if (f < 480) i.gain += step; else i.gain = to;
                size_t x = size_t(off + f) * 2; if (x + 1 < i.buf.size()) { pk = std::max(pk, std::max(std::abs((int)i.buf[x]), std::abs((int)i.buf[x + 1]))); sum[f * 2] += i.buf[x] * i.gain; sum[f * 2 + 1] += i.buf[x + 1] * i.gain; }
            }
            i.gain = to; i.peak = pk / 32768.f;
            size_t used = std::min(i.buf.size(), size_t(off + n) * 2); i.buf.erase(i.buf.begin(), i.buf.begin() + used); i.pos = cursor + n;
        }
        cursor += n; std::vector<int16_t> out(sum.size()); for (size_t f = 0; f < out.size(); f++) out[f] = (int16_t)std::clamp(sum[f], -32768.f, 32767.f);
        return out;
    }
};

// Звук просмотра: дорожки включаются и выключаются на ходу. Ведущий здесь видеоплеер, звук подстраивается под него
struct Player {
    MixReader mr; std::thread th; std::mutex m; std::condition_variable cv;
    bool quit = false, playing = false, seek = false; int64_t seekTo = 0; std::array<std::atomic<float>, kMaxTracks> gain{}, level{}; std::atomic<float> vol{ 1 }; std::atomic<int64_t> pos{ 0 }; std::atomic<int> slew{ 0 };
    void Start(const wchar_t* p) { mr.Open(p); th = std::thread([this] { ComInit ci; while (true) { try { Run(); } catch (...) {} std::unique_lock l(m); if (cv.wait_for(l, std::chrono::milliseconds(400), [&] { return quit; })) return; seek = true; seekTo = pos; } }); }
    ~Player() { { std::lock_guard l(m); quit = true; } cv.notify_all(); if (th.joinable()) th.join(); }
    void Play(int64_t t) { { std::lock_guard l(m); playing = true; seek = true; seekTo = t * kRate / 10000000; pos = seekTo; slew = 0; } cv.notify_all(); }
    void Pause() { std::lock_guard l(m); playing = false; }
    void Sync(int64_t t) {
        int64_t e = t * kRate / 10000000 - pos;
        if (std::llabs(e) > kRate * 15 / 100) { std::lock_guard l(m); if (playing && !seek) { seek = true; seekTo = t * kRate / 10000000 + kRate / 50; } slew = 0; }
        else slew = e > kRate / 40 ? 1 : e < -kRate / 40 ? -1 : 0;
    }
    void Run() {
        auto en = winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator)); com_ptr<IMMDevice> d; check_hresult(en->GetDefaultAudioEndpoint(eRender, eConsole, d.put()));
        com_ptr<IAudioClient> c; check_hresult(d->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, c.put_void())); WAVEFORMATEX f{ WAVE_FORMAT_PCM, 2, kRate, kRate * 4, 4, 16, 0 };
        check_hresult(c->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY, 1000000, 0, &f, nullptr));
        com_ptr<IAudioRenderClient> r; check_hresult(c->GetService(__uuidof(IAudioRenderClient), r.put_void())); UINT32 size; check_hresult(c->GetBufferSize(&size)); bool on = false; const UINT32 B = 480;
        while (true) {
            bool go; { std::unique_lock l(m); if (quit) return; if (!playing && !on) { cv.wait(l, [&] { return quit || playing; }); continue; } go = playing; if (go && seek) { seek = false; int64_t to = seekTo; l.unlock(); if (on) c->Stop(); c->Reset(); mr.Seek(to); on = false; } }
            if (!go) { c->Stop(); c->Reset(); on = false; for (auto& l : level) l = 0; continue; }
            UINT32 pad; check_hresult(c->GetCurrentPadding(&pad));
            while (size - pad >= B) {
                int s = slew; Gains g; for (size_t k = 0; k < kMaxTracks; k++) g[k] = gain[k]; auto x = mr.Read(B + s * 4, g); for (size_t k = 0; k < mr.ins.size() && k < kMaxTracks; k++) level[k] = std::max(mr.ins[k].peak, level[k] * 0.93f); BYTE* p; check_hresult(r->GetBuffer(B, &p)); auto o = (int16_t*)p; float v = vol;
                for (UINT32 i = 0; i < B; i++) { size_t k = std::min<size_t>(i + s * int(i / 120), x.size() / 2 - 1); o[i * 2] = int16_t(x[k * 2] * v); o[i * 2 + 1] = int16_t(x[k * 2 + 1] * v); }
                check_hresult(r->ReleaseBuffer(B, 0)); pad += B;
            }
            if (!on) { check_hresult(c->Start()); on = true; }
            check_hresult(c->GetCurrentPadding(&pad)); pos = mr.cursor - pad; Sleep(6);
        }
    }
};
static std::mutex g_plm; static std::unique_ptr<Player> g_pl;
API EnginePlayerClose() { return Api([] { std::unique_ptr<Player> p; { std::lock_guard l(g_plm); p = std::move(g_pl); } }); }
API EnginePlayerOpen(const wchar_t* path) { EnginePlayerClose(); return Api([&] { auto p = std::make_unique<Player>(); p->Start(path); std::lock_guard l(g_plm); g_pl = std::move(p); }); }
API EnginePlayerSet(const float* gains, int32_t n, float volume) { auto g = ToGains(gains, n); std::lock_guard l(g_plm); if (g_pl) { for (size_t k = 0; k < kMaxTracks; k++) g_pl->gain[k] = g[k]; g_pl->vol = volume; } return S_OK; }
// Насколько громко каждая дорожка записана в этом месте, 0..1, без учёта громкости
API EnginePlayerLevels(float* out, int32_t n) { std::lock_guard l(g_plm); for (int i = 0; i < n; i++) out[i] = g_pl && i < (int)kMaxTracks ? g_pl->level[i].load() : 0; return S_OK; }
API EnginePlayerPlay(int64_t t) { std::lock_guard l(g_plm); if (g_pl) g_pl->Play(t); return S_OK; }
API EnginePlayerPause() { std::lock_guard l(g_plm); if (g_pl) g_pl->Pause(); return S_OK; }
API EnginePlayerSync(int64_t t, int64_t* audio) { std::lock_guard l(g_plm); if (g_pl) { g_pl->Sync(t); if (audio) *audio = g_pl->pos * 10000000 / kRate; } return S_OK; }

// Кадр как текстура. Если видеокарта этот формат не раскодирует, его раскодировал процессор: тогда кадр переносится на неё отсюда
static com_ptr<ID3D11Texture2D> FrameTexture(ID3D11Device* dev, ID3D11DeviceContext* ctx, IMFSample* s, UINT w, UINT h, UINT& idx) {
    com_ptr<IMFMediaBuffer> b; check_hresult(s->GetBufferByIndex(0, b.put())); com_ptr<ID3D11Texture2D> tex; idx = 0;
    if (auto db = b.try_as<IMFDXGIBuffer>()) { check_hresult(db->GetResource(IID_PPV_ARGS(tex.put()))); db->GetSubresourceIndex(&idx); return tex; }
    b = nullptr; check_hresult(s->ConvertToContiguousBuffer(b.put())); w = (w + 1) & ~1u; h = (h + 1) & ~1u;
    D3D11_TEXTURE2D_DESC d{}; d.Width = w; d.Height = h; d.MipLevels = d.ArraySize = 1; d.Format = DXGI_FORMAT_NV12; d.SampleDesc.Count = 1; d.BindFlags = D3D11_BIND_DECODER; check_hresult(dev->CreateTexture2D(&d, nullptr, tex.put()));
    if (auto b2 = b.try_as<IMF2DBuffer>()) { BYTE* p; LONG pitch; check_hresult(b2->Lock2D(&p, &pitch)); ctx->UpdateSubresource(tex.get(), 0, nullptr, p, UINT(std::abs(pitch)), 0); b2->Unlock2D(); }
    else { BYTE* p; DWORD len; check_hresult(b->Lock(&p, nullptr, &len)); if (len >= w * h * 3 / 2) ctx->UpdateSubresource(tex.get(), 0, nullptr, p, w, 0); b->Unlock(); }
    return tex;
}
// Видео с телефона бывает записано боком: в файле отмечено, на сколько его повернуть
static int RotationOf(IMFMediaType* t) { UINT32 r = 0; t->GetUINT32(MF_MT_VIDEO_ROTATION, &r); return int(r / 90 % 4); }   // четверти оборота
static void SetRotation(ID3D11VideoContext* c, ID3D11VideoProcessor* vp, int q) { c->VideoProcessorSetStreamRotation(vp, 0, q != 0, D3D11_VIDEO_PROCESSOR_ROTATION(q)); }

// ---------------------------------------------------------------- показ видео
// Свой, потому что плеер Windows выполняет каждую перемотку по очереди: пока тянешь ползунок, их копятся десятки.
// Здесь важна только последняя. Кадр уже уменьшен под окно, программе остаётся его скопировать. Звук (g_pl) идёт следом за видео
static void SoundAt(int64_t t, bool go) { std::lock_guard l(g_plm); if (!g_pl) return; if (!go) { if (g_pl->playing) g_pl->Pause(); } else if (!g_pl->playing) g_pl->Play(t); else g_pl->Sync(t); }
struct Video {
    com_ptr<ID3D11Device> dev; com_ptr<ID3D11DeviceContext> ctx; com_ptr<ID3D11VideoDevice> vdev; com_ptr<ID3D11VideoContext1> vctx; com_ptr<IMFDXGIDeviceManager> mgr; com_ptr<IMFSourceReader> r; DWORD vs = 0;
    com_ptr<ID3D11VideoProcessorEnumerator> vpe; com_ptr<ID3D11VideoProcessor> vp; com_ptr<ID3D11Texture2D> rt, st; UINT vpW = 0, vpH = 0; int rw = 0, rh = 0;
    int w = 0, h = 0, cw = 0, ch = 0, rot = 0; UINT32 fullW = 0, fullH = 0; int64_t dur = 0;   // w, h: как видно; cw, ch: как лежит в файле
    std::thread th; std::mutex m; std::condition_variable cv; bool quit = false, play = false, seek = false, resize = false; int64_t seekTo = 0; int vw = 0, vh = 0;
    std::atomic<int64_t> pos{ 0 }; std::atomic<bool> ended{ false }; std::atomic<int> fail{ 0 };
    std::mutex fm; std::vector<uint8_t> front; int fw = 0, fh = 0; int serial = 0;
    struct Pic { com_ptr<IMFSample> s; int64_t t = 0, d = 0; explicit operator bool() const { return s != nullptr; } }; Pic shown;

    void Open(const wchar_t* path, IDXGIAdapter1* a) {
        EnsureMf(); dev = MakeDevice(a); dev->GetImmediateContext(ctx.put()); vdev = dev.as<ID3D11VideoDevice>(); vctx = ctx.as<ID3D11VideoContext1>(); UINT tok; check_hresult(MFCreateDXGIDeviceManager(&tok, mgr.put())); check_hresult(mgr->ResetDevice(dev.get(), tok));
        com_ptr<IMFAttributes> at; check_hresult(MFCreateAttributes(at.put(), 3)); at->SetUnknown(MF_SOURCE_READER_D3D_MANAGER, mgr.get()); at->SetUINT32(MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, TRUE); at->SetUINT32(MF_LOW_LATENCY, FALSE);
        check_hresult(MFCreateSourceReaderFromURL(path, at.get(), r.put())); check_hresult(r->SetStreamSelection((DWORD)MF_SOURCE_READER_ALL_STREAMS, FALSE)); com_ptr<IMFMediaType> nt;
        for (auto& s : Streams(r.get())) if (s.video) { vs = s.in; nt = s.type; } if (!nt) winrt::throw_hresult(MF_E_INVALIDMEDIATYPE);
        check_hresult(r->SetStreamSelection(vs, TRUE)); com_ptr<IMFMediaType> o; check_hresult(MFCreateMediaType(o.put())); o->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video); o->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12); check_hresult(r->SetCurrentMediaType(vs, nullptr, o.get()));
        UINT32 fw0, fh0; check_hresult(MFGetAttributeSize(nt.get(), MF_MT_FRAME_SIZE, &fw0, &fh0)); w = fw0; h = fh0; MFVideoArea area{};
        if (SUCCEEDED(nt->GetBlob(MF_MT_MINIMUM_DISPLAY_APERTURE, (UINT8*)&area, sizeof area, nullptr)) && area.Area.cx > 0 && area.Area.cy > 0) { w = std::min<int>(w, area.Area.cx); h = std::min<int>(h, area.Area.cy); }
        PROPVARIANT v; PropVariantInit(&v); if (SUCCEEDED(r->GetPresentationAttribute((DWORD)MF_SOURCE_READER_MEDIASOURCE, MF_PD_DURATION, &v))) dur = (int64_t)v.uhVal.QuadPart; PropVariantClear(&v);
        cw = w; ch = h; rot = RotationOf(nt.get()); if (rot & 1) std::swap(w, h); fullW = fw0; fullH = fh0; { com_ptr<IMFMediaType> now; if (SUCCEEDED(r->GetCurrentMediaType(vs, now.put()))) MFGetAttributeSize(now.get(), MF_MT_FRAME_SIZE, &fullW, &fullH); }
        vw = w; vh = h; Go(0);   // первый кадр сразу: заодно видно, справляется ли эта видеокарта
    }
    void Start() { th = std::thread([this] { ComInit ci; try { Run(); } catch (winrt::hresult_error const& e) { fail = e.code(); } catch (...) { fail = E_FAIL; } if (fail) SoundAt(0, false); }); }
    ~Video() { { std::lock_guard l(m); quit = true; } cv.notify_all(); if (th.joinable()) th.join(); }

    Pic Next() {
        for (;;) {
            DWORD si, fl; LONGLONG t; com_ptr<IMFSample> s; check_hresult(r->ReadSample(vs, 0, &si, &fl, &t, s.put()));
            if (fl & MF_SOURCE_READERF_ERROR) winrt::throw_hresult(E_FAIL); if (fl & MF_SOURCE_READERF_ENDOFSTREAM) return {}; if (!s) continue;
            LONGLONG d = 0; if (FAILED(s->GetSampleDuration(&d)) || d <= 0) d = 166667; return { s, t, d };
        }
    }
    void Go(int64_t to) {
        to = std::clamp<int64_t>(to, 0, std::max<int64_t>(0, dur - 1)); check_hresult(r->Flush(vs)); PROPVARIANT p; PropVariantInit(&p); p.vt = VT_I8; p.hVal.QuadPart = to; check_hresult(r->SetCurrentPosition(GUID_NULL, p));
        Pic best; while (Pic n = Next()) { best = n; if (n.t + n.d > to) break; }
        if (best) { shown = best; Show(); } else if (!shown) winrt::throw_hresult(MF_E_END_OF_STREAM);
    }
    void Show() {   // показать кадр shown в нужном размере
        int tw, thh; { std::lock_guard l(m); tw = vw; thh = vh; resize = false; } if (!shown) return;
        UINT idx = 0; auto tex = FrameTexture(dev.get(), ctx.get(), shown.s.get(), fullW, fullH, idx); D3D11_TEXTURE2D_DESC sd; tex->GetDesc(&sd);
        if (!vp || vpW != sd.Width || vpH != sd.Height || rw != tw || rh != thh) {
            vp = nullptr; vpe = nullptr; rt = nullptr; st = nullptr; D3D11_VIDEO_PROCESSOR_CONTENT_DESC cd{}; cd.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE; cd.InputFrameRate = cd.OutputFrameRate = { 60, 1 }; cd.InputWidth = sd.Width; cd.InputHeight = sd.Height; cd.OutputWidth = tw; cd.OutputHeight = thh; cd.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;
            check_hresult(vdev->CreateVideoProcessorEnumerator(&cd, vpe.put())); check_hresult(vdev->CreateVideoProcessor(vpe.get(), 0, vp.put()));
            vctx->VideoProcessorSetStreamColorSpace1(vp.get(), 0, DXGI_COLOR_SPACE_YCBCR_STUDIO_G22_LEFT_P709); vctx->VideoProcessorSetOutputColorSpace1(vp.get(), DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709); vctx->VideoProcessorSetStreamAutoProcessingMode(vp.get(), 0, FALSE);
            D3D11_TEXTURE2D_DESC d{}; d.Width = tw; d.Height = thh; d.MipLevels = d.ArraySize = 1; d.Format = DXGI_FORMAT_B8G8R8A8_UNORM; d.SampleDesc.Count = 1; d.BindFlags = D3D11_BIND_RENDER_TARGET; check_hresult(dev->CreateTexture2D(&d, nullptr, rt.put()));
            d.BindFlags = 0; d.Usage = D3D11_USAGE_STAGING; d.CPUAccessFlags = D3D11_CPU_ACCESS_READ; check_hresult(dev->CreateTexture2D(&d, nullptr, st.put())); vpW = sd.Width; vpH = sd.Height; rw = tw; rh = thh;
        }
        RECT sr{ 0, 0, cw, ch }, dr{ 0, 0, tw, thh }; SetRotation(vctx.get(), vp.get(), rot); vctx->VideoProcessorSetStreamSourceRect(vp.get(), 0, TRUE, &sr); vctx->VideoProcessorSetStreamDestRect(vp.get(), 0, TRUE, &dr); vctx->VideoProcessorSetOutputTargetRect(vp.get(), TRUE, &dr);
        D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC iv{}; iv.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D; iv.Texture2D.ArraySlice = idx; com_ptr<ID3D11VideoProcessorInputView> in; check_hresult(vdev->CreateVideoProcessorInputView(tex.get(), vpe.get(), &iv, in.put()));
        D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC ov{}; ov.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D; com_ptr<ID3D11VideoProcessorOutputView> out; check_hresult(vdev->CreateVideoProcessorOutputView(rt.get(), vpe.get(), &ov, out.put()));
        D3D11_VIDEO_PROCESSOR_STREAM ps{}; ps.Enable = TRUE; ps.pInputSurface = in.get(); check_hresult(vctx->VideoProcessorBlt(vp.get(), out.get(), 0, 1, &ps)); ctx->CopyResource(st.get(), rt.get());
        D3D11_MAPPED_SUBRESOURCE mp; check_hresult(ctx->Map(st.get(), 0, D3D11_MAP_READ, 0, &mp));
        { std::lock_guard l(fm); front.resize(size_t(tw) * thh * 4); for (int y = 0; y < thh; y++) memcpy(&front[size_t(y) * tw * 4], (uint8_t*)mp.pData + size_t(y) * mp.RowPitch, size_t(tw) * 4); fw = tw; fh = thh; serial++; } ctx->Unmap(st.get(), 0);
    }
    void Run() {
        timeBeginPeriod(1); struct End { ~End() { timeEndPeriod(1); } } end; Pic next; bool run = false; int64_t base = 0, t0 = 0, synced = 0, painted = 0;
        for (;;) {
            bool again = false; int64_t to = 0;
            {
                std::unique_lock l(m); if (quit) return;
                if (seek) { seek = false; to = seekTo; again = true; }
                else if (resize) { l.unlock(); Show(); continue; }
                else if (!play || ended) { l.unlock(); if (run) { run = false; SoundAt(0, false); } l.lock(); cv.wait(l, [&] { return quit || seek || resize || (play && !ended); }); continue; }
            }
            if (again) { SoundAt(0, false); run = false; next = {}; ended = false; Go(to); bool more; { std::lock_guard l(m); more = seek; } if (!more) pos = std::min(to, dur); continue; }
            if (!run) { run = true; base = pos; t0 = Now100(); synced = 0; }
            if (!next) { next = Next(); if (!next) { pos = dur; ended = true; continue; } }
            int64_t now = base + Now100() - t0;
            if (now - next.t > 3000000) { base = next.t; t0 = Now100(); now = base; }   // компьютер задумался: продолжаем с этого места, а не догоняем
            if (Now100() - synced > 600000) { synced = Now100(); SoundAt(now, true); }
            if (next.t > now + 5000) { std::unique_lock l(m); cv.wait_for(l, std::chrono::microseconds(std::min<int64_t>(next.t - now, 300000) / 10), [&] { return quit || seek || resize || !play; }); continue; }
            shown = next; next = {}; { std::lock_guard l(m); if (seek) continue; } pos = std::max<int64_t>(shown.t, base);
            if (now - shown.t < 400000 || Now100() - painted > 1000000) { Show(); painted = Now100(); }   // опоздавшие кадры пропускаем
        }
    }
};
static std::mutex g_vm; static std::shared_ptr<Video> g_v;
static std::shared_ptr<Video> CurV() { std::lock_guard l(g_vm); return g_v; }
API EngineVideoClose() { return Api([] { std::shared_ptr<Video> v; { std::lock_guard l(g_vm); v = std::move(g_v); g_v = nullptr; } }); }
API EngineVideoOpen(const wchar_t* path, int32_t* w, int32_t* h, int64_t* dur) {
    EngineVideoClose();
    return Api([&] {
        std::shared_ptr<Video> v; HRESULT first = E_FAIL; com_ptr<IDXGIFactory1> f; check_hresult(CreateDXGIFactory1(IID_PPV_ARGS(f.put())));
        for (UINT i = 0; i < 4 && !v; i++) { com_ptr<IDXGIAdapter1> a; if (f->EnumAdapters1(i, a.put()) != S_OK) break; try { auto q = std::make_shared<Video>(); q->Open(path, a.get()); v = q; } catch (winrt::hresult_error const& e) { if (!i) first = e.code(); } }
        if (!v) winrt::throw_hresult(first);
        *w = v->w; *h = v->h; *dur = v->dur; v->Start(); std::lock_guard l(g_vm); g_v = v;
    });
}
API EngineVideoPlay(int32_t on) { if (auto v = CurV()) { { std::lock_guard l(v->m); v->play = on != 0; } v->cv.notify_all(); } return S_OK; }
API EngineVideoSeek(int64_t t) { if (auto v = CurV()) { { std::lock_guard l(v->m); v->seek = true; v->seekTo = t; v->pos = std::clamp<int64_t>(t, 0, v->dur); } v->cv.notify_all(); } return S_OK; }
API EngineVideoSize(int32_t w, int32_t h) { if (auto v = CurV()) { { std::lock_guard l(v->m); if (w >= 16 && h >= 16 && (w != v->vw || h != v->vh)) { v->vw = w; v->vh = h; v->resize = true; } } v->cv.notify_all(); } return S_OK; }
API EngineVideoState(int64_t* pos, int32_t* ended, int32_t* serial, int32_t* w, int32_t* h) { auto v = CurV(); if (!v) return S_FALSE; *pos = v->pos; *ended = v->ended; { std::lock_guard l(v->fm); *serial = v->serial; *w = v->fw; *h = v->fh; } return v->fail; }
API EngineVideoFrame(uint8_t* dst, int32_t stride, int32_t w, int32_t h) { auto v = CurV(); if (!v) return S_FALSE; std::lock_guard l(v->fm); if (w != v->fw || h != v->fh) return S_FALSE; for (int y = 0; y < h; y++) memcpy(dst + size_t(y) * stride, &v->front[size_t(y) * w * 4], size_t(w) * 4); return S_OK; }

// Новый клип из кусков [from, to) по порядку; что между ними, выпадает. Видео копируется без пережатия, каждый кусок начинается с опорного кадра.
// Звук: одна дорожка, сложенная с заданными громкостями. Если нужна одна дорожка без изменений, она копируется как есть.
// Выключенные дорожки в новый файл не попадают. gn < 0: оставить все дорожки как есть. Время в единицах по 100 нс
API EngineCut(const wchar_t* src, const wchar_t* dst, const int64_t* ranges, int32_t parts, const float* gains, int32_t gn, const wchar_t* thumb) {
    return Api([&] {
        EnsureMf(); const bool keep = gn < 0; const Gains g = ToGains(gains, gn); uint32_t mask = 0; bool plain = true;
        for (size_t k = 0; k < kMaxTracks; k++) if (g[k] > 0.004f) { mask |= 1u << k; plain &= std::abs(g[k] - 1.f) < 0.005f; }
        com_ptr<IMFSourceReader> r; check_hresult(MFCreateSourceReaderFromURL(src, nullptr, r.put()));
        check_hresult(r->SetStreamSelection((DWORD)MF_SOURCE_READER_ALL_STREAMS, FALSE));
        const bool blend = mask && ((mask & (mask - 1)) || !plain); std::vector<FileStream> st; DWORD audio = 0, n = 0;
        for (auto& s : Streams(r.get())) {
            n = std::max(n, s.in + 1);
            if (!s.video) { bool take = mask >> audio++ & 1; if (!keep && (blend || !take)) continue; }
            check_hresult(r->SetStreamSelection(s.in, TRUE)); check_hresult(r->SetCurrentMediaType(s.in, nullptr, s.type.get())); st.push_back(s);
        }
        com_ptr<IMFAttributes> at; check_hresult(MFCreateAttributes(at.put(), 2)); at->SetUINT32(MF_SINK_WRITER_DISABLE_THROTTLING, TRUE); at->SetGUID(MF_TRANSCODE_CONTAINERTYPE, MFTranscodeContainerType_MPEG4);
        com_ptr<IMFSinkWriter> w; check_hresult(MFCreateSinkWriterFromURL(dst, nullptr, at.get(), w.put()));
        for (auto& s : st) { check_hresult(w->AddStream(s.type.get(), &s.out)); check_hresult(w->SetInputMediaType(s.out, s.type.get(), nullptr)); }
        MixReader mr; DWORD mixOut = 0; int64_t mixed = 0;
        if (blend) {
            mr.Open(src); com_ptr<IMFMediaType> ao; check_hresult(MFCreateMediaType(ao.put()));
            ao->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio); ao->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_AAC); ao->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, kRate); ao->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, 2); ao->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16); ao->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, 24000);
            check_hresult(w->AddStream(ao.get(), &mixOut)); check_hresult(w->SetInputMediaType(mixOut, PcmType().get(), nullptr));
        }
        check_hresult(w->BeginWriting());
        int64_t base = 0;   // сколько уже записано прошлыми кусками
        struct Track { int64_t next = -1, shift = 0, dts = INT64_MIN; bool fresh = true; }; std::vector<Track> tracks(n);
        auto sound = [&](int64_t until) {   // дописать общий звук до этого места нового файла
            for (int64_t end = until * kRate / 10000000; blend && mixed < end;) {
                int64_t k = std::min<int64_t>(4800, end - mixed); auto x = mr.Read(k, g);
                com_ptr<IMFMediaBuffer> b; check_hresult(MFCreateMemoryBuffer(DWORD(k * 4), b.put())); BYTE* p; check_hresult(b->Lock(&p, nullptr, nullptr)); memcpy(p, x.data(), size_t(k) * 4); b->Unlock(); b->SetCurrentLength(DWORD(k * 4));
                com_ptr<IMFSample> s; check_hresult(MFCreateSample(s.put())); s->AddBuffer(b.get()); s->SetSampleTime(mixed * 10000000 / kRate); s->SetSampleDuration(k * 10000000 / kRate); check_hresult(w->WriteSample(mixOut, s.get())); mixed += k;
            }
        };
        for (int part = 0; part < parts; part++) {
            const int64_t from = std::max<int64_t>(0, ranges[part * 2]), to = ranges[part * 2 + 1], slack = part ? 1200000 : 10000;   // время опорного кадра снаружи известно с точностью до пары кадров
            if (part) check_hresult(r->Flush((DWORD)MF_SOURCE_READER_ALL_STREAMS)); PROPVARIANT pos; PropVariantInit(&pos); pos.vt = VT_I8; pos.hVal.QuadPart = from + (part ? slack : 0); check_hresult(r->SetCurrentPosition(GUID_NULL, pos));
            int64_t t0 = -1, key = -1, keyDts = 0, last = 0; size_t left = st.size(); std::vector<bool> done(n, false); for (auto& t : tracks) t.fresh = true;
            std::vector<std::pair<FileStream*, com_ptr<IMFSample>>> wait;   // прочитано до того, как выбрано начало
            auto write = [&](FileStream* s, IMFSample* x) {
                LONGLONG t = 0, d = 0; x->GetSampleTime(&t); x->GetSampleDuration(&d); auto& q = tracks[s->in]; int64_t o = t - t0 + base;
                if (s->video ? t < t0 : t + d / 2 < t0) return;
                if (s->video) { last = std::max<int64_t>(last, t - t0 + d); sound(o); }
                else if (part) {   // на стыке звук идёт пакет за пакетом: расхождение с картинкой не больше половины пакета и не накапливается
                    if (q.fresh) { if (q.next >= 0 && o + d / 2 < q.next) return; q.shift = q.next >= 0 && std::llabs(q.next - o) <= d ? q.next - o : 0; q.fresh = false; } o += q.shift;
                }
                // чистая копия: в исходном сэмпле остаётся старое время, и запись посчитала бы по нему длину файла
                com_ptr<IMFSample> y; check_hresult(MFCreateSample(y.put())); com_ptr<IMFMediaBuffer> b; check_hresult(x->ConvertToContiguousBuffer(b.put())); y->AddBuffer(b.get());
                UINT32 k = 0; x->GetUINT32(MFSampleExtension_CleanPoint, &k); if (k || !s->video) y->SetUINT32(MFSampleExtension_CleanPoint, TRUE);
                // у записей с B-кадрами порядок раскодирования отличается от порядка показа
                if (s->video) { UINT64 u = 0; int64_t v = (SUCCEEDED(x->GetUINT64(MFSampleExtension_DecodeTimestamp, &u)) ? (int64_t)u : t) - t0 + base; if (q.dts != INT64_MIN) v = std::max(v, q.dts + 1); q.dts = v; if (v != o) y->SetUINT64(MFSampleExtension_DecodeTimestamp, (UINT64)v); }
                o = std::max<int64_t>(0, o); if (!s->video) q.next = o + d; y->SetSampleTime(o); y->SetSampleDuration(d); check_hresult(w->WriteSample(s->out, y.get()));
            };
            auto begin = [&](int64_t t) { t0 = t; if (!part && keyDts < t0) base = t0 - keyDts;   // первый кадр раскодируется раньше, чем показывается: начинаем чуть позже нуля, чтобы время не стало отрицательным
                if (blend) { mr.Seek((t0 - base) * kRate / 10000000 + mixed); if (part) for (auto& i : mr.ins) i.gain = 0; } for (auto& p : wait) write(p.first, p.second.get()); wait.clear(); };
            while (left) {
                DWORD si, fl; LONGLONG t; com_ptr<IMFSample> x; check_hresult(r->ReadSample((DWORD)MF_SOURCE_READER_ANY_STREAM, 0, &si, &fl, &t, x.put()));
                if (si >= n) break;
                if (done[si]) continue;
                auto s = std::find_if(st.begin(), st.end(), [&](auto& q) { return q.in == si; }); if (s == st.end()) continue;
                if ((fl & MF_SOURCE_READERF_ENDOFSTREAM) || (x && t >= to)) { if (s->video && t0 < 0 && key >= 0) begin(key); done[si] = true; left--; continue; }   // дорожку не отключаем: от этого чтение начинается заново, и короткий кусок мог не закончиться никогда
                if (!x) continue;
                if (t0 < 0) {
                    if (s->video) {
                        UINT32 k = 0; x->GetUINT32(MFSampleExtension_CleanPoint, &k);
                        if (k && (key < 0 || t <= from + slack)) { UINT64 u = 0; key = t; keyDts = SUCCEEDED(x->GetUINT64(MFSampleExtension_DecodeTimestamp, &u)) ? (int64_t)u : t; }
                        if (key >= 0 && t > from + slack) begin(key);
                    }
                    if (t0 < 0) { wait.push_back({ &*s, x }); continue; }
                }
                write(&*s, x.get());
            }
            if (t0 < 0) winrt::throw_hresult(HRESULT_FROM_WIN32(ERROR_NO_DATA));
            base += last; sound(base);
        }
        check_hresult(w->Finalize()); w = nullptr; r = nullptr;
        if (thumb && *thumb) try { FirstFrame(dst, thumb, 480); } catch (...) {}
    });
}
API EngineTrim(const wchar_t* src, const wchar_t* dst, int64_t from, int64_t to, const float* gains, int32_t gn, const wchar_t* thumb) { const int64_t r[]{ from, to }; return EngineCut(src, dst, r, 1, gains, gn, thumb); }
// ---------------------------------------------------------------- монтаж
// Склеивает куски разных файлов в одно видео: каждый кадр приводится к общему размеру и частоте, звук к одной дорожке.
// Раскодирует, масштабирует и сжимает видеокарта
struct MontagePiece { const wchar_t* path; int64_t from, to; int32_t image; float gains[8]; };   // image: картинка, показывается (to - from)
struct MontageConfig { int32_t width, height, fps, bitrateKbps, codec; };
static std::atomic<int64_t> g_mDone{ 0 }, g_mTotal{ 0 }; static std::atomic<bool> g_mStop{ false }; static std::atomic<int> g_mPiece{ 0 }; static std::mutex g_mm;

// Картинка в BGRA, повёрнутая как снято, не больше заданного размера
static std::vector<uint8_t> LoadImage32(const wchar_t* path, UINT maxW, UINT maxH, UINT& w, UINT& h) {
    auto wic = winrt::create_instance<IWICImagingFactory>(CLSID_WICImagingFactory); com_ptr<IWICBitmapDecoder> d; check_hresult(wic->CreateDecoderFromFilename(path, nullptr, GENERIC_READ, WICDecodeMetadataCacheOnDemand, d.put()));
    com_ptr<IWICBitmapFrameDecode> f; check_hresult(d->GetFrame(0, f.put())); com_ptr<IWICBitmapSource> src = f.as<IWICBitmapSource>(); int turn = 0;
    com_ptr<IWICMetadataQueryReader> q; if (SUCCEEDED(f->GetMetadataQueryReader(q.put()))) { PROPVARIANT v; PropVariantInit(&v); if (SUCCEEDED(q->GetMetadataByName(L"/app1/ifd/{ushort=274}", &v)) && v.vt == VT_UI2) turn = v.uiVal == 3 ? 2 : v.uiVal == 6 ? 1 : v.uiVal == 8 ? 3 : 0; PropVariantClear(&v); }
    if (turn & 1) std::swap(maxW, maxH);
    check_hresult(src->GetSize(&w, &h)); if (double k = std::min(maxW / (double)w, maxH / (double)h); k < 1) { com_ptr<IWICBitmapScaler> sc; check_hresult(wic->CreateBitmapScaler(sc.put())); check_hresult(sc->Initialize(src.get(), std::max(2u, UINT(w * k)), std::max(2u, UINT(h * k)), WICBitmapInterpolationModeFant)); src = sc.as<IWICBitmapSource>(); }
    com_ptr<IWICFormatConverter> fc; check_hresult(wic->CreateFormatConverter(fc.put())); check_hresult(fc->Initialize(src.get(), GUID_WICPixelFormat32bppPBGRA, WICBitmapDitherTypeNone, nullptr, 0, WICBitmapPaletteTypeCustom)); src = fc.as<IWICBitmapSource>();
    if (turn) { com_ptr<IWICBitmap> bm; check_hresult(wic->CreateBitmapFromSource(src.get(), WICBitmapCacheOnLoad, bm.put())); com_ptr<IWICBitmapFlipRotator> fr; check_hresult(wic->CreateBitmapFlipRotator(fr.put())); check_hresult(fr->Initialize(bm.get(), WICBitmapTransformOptions(turn))); src = fr.as<IWICBitmapSource>(); }
    check_hresult(src->GetSize(&w, &h)); std::vector<uint8_t> px(size_t(w) * h * 4); check_hresult(src->CopyPixels(nullptr, w * 4, (UINT)px.size(), px.data())); return px;
}
struct MontageJob {
    MontageConfig c; com_ptr<ID3D11Device> dev; com_ptr<ID3D11DeviceContext> ctx; com_ptr<ID3D11VideoDevice> vdev; com_ptr<ID3D11VideoContext1> vctx; com_ptr<IMFDXGIDeviceManager> mgr;
    com_ptr<ID3D11VideoProcessorEnumerator> vpe; com_ptr<ID3D11VideoProcessor> vp; UINT vpW = 0, vpH = 0; int vpRgb = -1, vpRot = -1;
    com_ptr<IMFSinkWriter> w; com_ptr<IMFVideoSampleAllocatorEx> alloc; DWORD vo = 0, ao = 0; int64_t frame = 0, sound = 0;

    struct Pic { com_ptr<IMFSample> s; int64_t t = 0; };
    struct Source { com_ptr<IMFSourceReader> r; DWORD vs = 0; UINT32 fullW = 0, fullH = 0; int cw = 0, ch = 0, rot = 0; int64_t dur = 0; Pic cur, next; bool eof = false; };

    void Init(const wchar_t* dst) {
        EnsureMf(); auto e = PickEncoder(c.codec); dev = MakeDevice(e.adapter.get()); dev->GetImmediateContext(ctx.put()); vdev = dev.as<ID3D11VideoDevice>(); vctx = ctx.as<ID3D11VideoContext1>(); UINT tok; check_hresult(MFCreateDXGIDeviceManager(&tok, mgr.put())); check_hresult(mgr->ResetDevice(dev.get(), tok));
        com_ptr<IMFAttributes> at; check_hresult(MFCreateAttributes(at.put(), 4)); at->SetUINT32(MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, TRUE); at->SetUnknown(MF_SINK_WRITER_D3D_MANAGER, mgr.get()); at->SetGUID(MF_TRANSCODE_CONTAINERTYPE, MFTranscodeContainerType_MPEG4);
        check_hresult(MFCreateSinkWriterFromURL(dst, nullptr, at.get(), w.put()));
        auto common = [&](IMFMediaType* t) {
            t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video); MFSetAttributeSize(t, MF_MT_FRAME_SIZE, c.width, c.height); MFSetAttributeRatio(t, MF_MT_FRAME_RATE, c.fps, 1); MFSetAttributeRatio(t, MF_MT_PIXEL_ASPECT_RATIO, 1, 1); t->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
            t->SetUINT32(MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT709); t->SetUINT32(MF_MT_TRANSFER_FUNCTION, MFVideoTransFunc_709); t->SetUINT32(MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT709); t->SetUINT32(MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235);
        };
        com_ptr<IMFMediaType> o, i, a; check_hresult(MFCreateMediaType(o.put())); common(o.get()); o->SetGUID(MF_MT_SUBTYPE, e.codec == 0 ? MFVideoFormat_HEVC : MFVideoFormat_H264); o->SetUINT32(MF_MT_AVG_BITRATE, c.bitrateKbps * 1000); o->SetUINT32(MF_MT_MPEG2_PROFILE, e.codec == 0 ? eAVEncH265VProfile_Main_420_8 : eAVEncH264VProfile_High);
        check_hresult(w->AddStream(o.get(), &vo)); check_hresult(MFCreateMediaType(i.put())); common(i.get()); i->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12);
        com_ptr<IMFAttributes> ep; check_hresult(MFCreateAttributes(ep.put(), 4)); ep->SetUINT32(CODECAPI_AVEncCommonRateControlMode, eAVEncCommonRateControlMode_PeakConstrainedVBR); ep->SetUINT32(CODECAPI_AVEncCommonMeanBitRate, c.bitrateKbps * 1000); ep->SetUINT32(CODECAPI_AVEncCommonMaxBitRate, c.bitrateKbps * 1500); ep->SetUINT32(CODECAPI_AVEncMPVGOPSize, c.fps * 2);
        if (FAILED(w->SetInputMediaType(vo, i.get(), ep.get()))) check_hresult(w->SetInputMediaType(vo, i.get(), nullptr));
        check_hresult(MFCreateMediaType(a.put())); a->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio); a->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_AAC); a->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, kRate); a->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, 2); a->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16); a->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, 24000);
        check_hresult(w->AddStream(a.get(), &ao)); check_hresult(w->SetInputMediaType(ao, PcmType().get(), nullptr)); check_hresult(w->BeginWriting());
        check_hresult(MFCreateVideoSampleAllocatorEx(IID_PPV_ARGS(alloc.put()))); check_hresult(alloc->SetDirectXManager(mgr.get())); com_ptr<IMFAttributes> aa; check_hresult(MFCreateAttributes(aa.put(), 2)); aa->SetUINT32(MF_SA_D3D11_USAGE, D3D11_USAGE_DEFAULT); aa->SetUINT32(MF_SA_D3D11_BINDFLAGS, D3D11_BIND_RENDER_TARGET | D3D11_BIND_VIDEO_ENCODER);
        if (FAILED(alloc->InitializeSampleAllocatorEx(4, 24, aa.get(), i.get()))) { aa->SetUINT32(MF_SA_D3D11_BINDFLAGS, D3D11_BIND_RENDER_TARGET); check_hresult(alloc->InitializeSampleAllocatorEx(4, 24, aa.get(), i.get())); }
    }
    void Open(Source& s, const wchar_t* path, int64_t from) {
        com_ptr<IMFAttributes> at; check_hresult(MFCreateAttributes(at.put(), 2)); at->SetUnknown(MF_SOURCE_READER_D3D_MANAGER, mgr.get()); at->SetUINT32(MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, TRUE);
        check_hresult(MFCreateSourceReaderFromURL(path, at.get(), s.r.put())); check_hresult(s.r->SetStreamSelection((DWORD)MF_SOURCE_READER_ALL_STREAMS, FALSE)); com_ptr<IMFMediaType> nt, o, now;
        for (auto& x : Streams(s.r.get())) if (x.video && !nt) { s.vs = x.in; nt = x.type; } if (!nt) winrt::throw_hresult(MF_E_INVALIDMEDIATYPE);
        check_hresult(s.r->SetStreamSelection(s.vs, TRUE)); check_hresult(MFCreateMediaType(o.put())); o->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video); o->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12); check_hresult(s.r->SetCurrentMediaType(s.vs, nullptr, o.get()));
        UINT32 fw, fh; check_hresult(MFGetAttributeSize(nt.get(), MF_MT_FRAME_SIZE, &fw, &fh)); s.cw = fw; s.ch = fh; s.fullW = fw; s.fullH = fh; if (SUCCEEDED(s.r->GetCurrentMediaType(s.vs, now.put()))) MFGetAttributeSize(now.get(), MF_MT_FRAME_SIZE, &s.fullW, &s.fullH); MFVideoArea area{};
        if (SUCCEEDED(nt->GetBlob(MF_MT_MINIMUM_DISPLAY_APERTURE, (UINT8*)&area, sizeof area, nullptr)) && area.Area.cx > 0 && area.Area.cy > 0) { s.cw = std::min<int>(s.cw, area.Area.cx); s.ch = std::min<int>(s.ch, area.Area.cy); }
        s.rot = RotationOf(nt.get()); PROPVARIANT p; PropVariantInit(&p); if (from > 0) { p.vt = VT_I8; p.hVal.QuadPart = from; check_hresult(s.r->SetCurrentPosition(GUID_NULL, p)); }
        s.cur = Read(s); if (!s.cur.s) winrt::throw_hresult(MF_E_END_OF_STREAM); s.next = Read(s);
    }
    Pic Read(Source& s) {
        while (!s.eof) { DWORD si, fl; LONGLONG t; com_ptr<IMFSample> x; check_hresult(s.r->ReadSample(s.vs, 0, &si, &fl, &t, x.put())); if (fl & MF_SOURCE_READERF_ERROR) winrt::throw_hresult(E_FAIL); if (fl & MF_SOURCE_READERF_ENDOFSTREAM) { s.eof = true; break; } if (x) return { x, t }; }
        return {};
    }
    // Кадр в общий размер; лишнее место остаётся чёрным
    void Blit(ID3D11Texture2D* src, UINT idx, int cw, int ch, int rot, bool rgb, ID3D11Texture2D* dst, UINT di) {
        D3D11_TEXTURE2D_DESC sd; src->GetDesc(&sd);
        if (!vp || vpW != sd.Width || vpH != sd.Height || vpRgb != (int)rgb || vpRot != rot) {
            vp = nullptr; vpe = nullptr; D3D11_VIDEO_PROCESSOR_CONTENT_DESC cd{}; cd.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE; cd.InputFrameRate = cd.OutputFrameRate = { (UINT)c.fps, 1 }; cd.InputWidth = sd.Width; cd.InputHeight = sd.Height; cd.OutputWidth = c.width; cd.OutputHeight = c.height; cd.Usage = D3D11_VIDEO_USAGE_OPTIMAL_QUALITY;
            check_hresult(vdev->CreateVideoProcessorEnumerator(&cd, vpe.put())); check_hresult(vdev->CreateVideoProcessor(vpe.get(), 0, vp.put())); vctx->VideoProcessorSetStreamColorSpace1(vp.get(), 0, rgb ? DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709 : DXGI_COLOR_SPACE_YCBCR_STUDIO_G22_LEFT_P709); vctx->VideoProcessorSetOutputColorSpace1(vp.get(), DXGI_COLOR_SPACE_YCBCR_STUDIO_G22_LEFT_P709);
            vctx->VideoProcessorSetStreamAutoProcessingMode(vp.get(), 0, FALSE); D3D11_VIDEO_COLOR black{}; black.YCbCr = { 16 / 255.f, 0.5f, 0.5f, 1.f }; vctx->VideoProcessorSetOutputBackgroundColor(vp.get(), TRUE, &black); SetRotation(vctx.get(), vp.get(), rot); vpW = sd.Width; vpH = sd.Height; vpRgb = rgb; vpRot = rot;
        }
        int sw = rot & 1 ? ch : cw, sh = rot & 1 ? cw : ch; double k = std::min(c.width / (double)sw, c.height / (double)sh); LONG dw = std::min<LONG>(c.width, (LONG)std::lround(sw * k)) & ~1, dh = std::min<LONG>(c.height, (LONG)std::lround(sh * k)) & ~1; if (c.width - dw < 8) dw = c.width; if (c.height - dh < 8) dh = c.height; LONG x = ((c.width - dw) / 2) & ~1, y = ((c.height - dh) / 2) & ~1;
        RECT sr{ 0, 0, cw, ch }, dr{ x, y, x + dw, y + dh }, full{ 0, 0, c.width, c.height }; vctx->VideoProcessorSetStreamSourceRect(vp.get(), 0, TRUE, &sr); vctx->VideoProcessorSetStreamDestRect(vp.get(), 0, TRUE, &dr); vctx->VideoProcessorSetOutputTargetRect(vp.get(), TRUE, &full);
        D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC iv{}; iv.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D; iv.Texture2D.ArraySlice = idx; com_ptr<ID3D11VideoProcessorInputView> in; check_hresult(vdev->CreateVideoProcessorInputView(src, vpe.get(), &iv, in.put()));
        D3D11_TEXTURE2D_DESC dd; dst->GetDesc(&dd); D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC ov{}; if (dd.ArraySize > 1) { ov.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2DARRAY; ov.Texture2DArray.FirstArraySlice = di; ov.Texture2DArray.ArraySize = 1; } else ov.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
        com_ptr<ID3D11VideoProcessorOutputView> out; check_hresult(vdev->CreateVideoProcessorOutputView(dst, vpe.get(), &ov, out.put())); D3D11_VIDEO_PROCESSOR_STREAM st{}; st.Enable = TRUE; st.pInputSurface = in.get(); check_hresult(vctx->VideoProcessorBlt(vp.get(), out.get(), 0, 1, &st));
    }
    void Put(ID3D11Texture2D* src, UINT idx, int cw, int ch, int rot, bool rgb) {
        com_ptr<IMFSample> s; for (int i = 0;; i++) { HRESULT hr = alloc->AllocateSample(s.put()); if (hr == S_OK) break; if (hr != MF_E_SAMPLEALLOCATOR_EMPTY || i > 20000 || g_mStop) check_hresult(FAILED(hr) ? hr : E_FAIL); Sleep(1); }   // кодировщик ещё держит прошлые кадры
        com_ptr<IMFMediaBuffer> b; check_hresult(s->GetBufferByIndex(0, b.put())); auto db = b.as<IMFDXGIBuffer>(); com_ptr<ID3D11Texture2D> dst; check_hresult(db->GetResource(IID_PPV_ARGS(dst.put()))); UINT di = 0; db->GetSubresourceIndex(&di); Blit(src, idx, cw, ch, rot, rgb, dst.get(), di);
        if (auto b2 = b.try_as<IMF2DBuffer>()) { DWORD len; if (SUCCEEDED(b2->GetContiguousLength(&len))) b->SetCurrentLength(len); }
        int64_t t = frame * 10000000 / c.fps; s->SetSampleTime(t); s->SetSampleDuration((frame + 1) * 10000000 / c.fps - t); check_hresult(w->WriteSample(vo, s.get())); frame++;
    }
    void Sound(MixReader* mr, const Gains& g, int64_t until, int64_t end) {   // звук до этого сэмпла; в самом конце куска быстро стихает, чтобы не щёлкало
        while (sound < until) {
            int64_t k = std::min<int64_t>(kRate / 10, until - sound); std::vector<int16_t> x = mr ? mr->Read(k, g) : std::vector<int16_t>(size_t(k) * 2, 0);
            for (int64_t f = std::max<int64_t>(0, end - 480 - sound); f < k; f++) { float q = std::clamp((end - sound - f) / 480.f, 0.f, 1.f); x[f * 2] = int16_t(x[f * 2] * q); x[f * 2 + 1] = int16_t(x[f * 2 + 1] * q); }
            com_ptr<IMFMediaBuffer> b; check_hresult(MFCreateMemoryBuffer(DWORD(k * 4), b.put())); BYTE* p; check_hresult(b->Lock(&p, nullptr, nullptr)); memcpy(p, x.data(), size_t(k) * 4); b->Unlock(); b->SetCurrentLength(DWORD(k * 4));
            com_ptr<IMFSample> s; check_hresult(MFCreateSample(s.put())); s->AddBuffer(b.get()); s->SetSampleTime(sound * 10000000 / kRate); s->SetSampleDuration(k * 10000000 / kRate); check_hresult(w->WriteSample(ao, s.get())); sound += k;
        }
    }
    void Run(const MontagePiece* ps, int n) {
        for (int i = 0; i < n; i++) {
            const auto& p = ps[i]; g_mPiece = i; const int64_t count = std::max<int64_t>(1, std::llround((p.to - p.from) * (double)c.fps / 1e7)), first = frame, endSound = (first + count) * kRate / c.fps; const Gains g = ToGains(p.gains, 8);
            Source s; com_ptr<ID3D11Texture2D> pic; UINT pw = 0, ph = 0; std::unique_ptr<MixReader> mr;
            if (p.image) {
                auto px = LoadImage32(p.path, 4096, 4096, pw, ph); D3D11_TEXTURE2D_DESC d{}; d.Width = pw; d.Height = ph; d.MipLevels = d.ArraySize = 1; d.Format = DXGI_FORMAT_B8G8R8A8_UNORM; d.SampleDesc.Count = 1; d.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE; D3D11_SUBRESOURCE_DATA sd{ px.data(), pw * 4, 0 }; check_hresult(dev->CreateTexture2D(&d, &sd, pic.put()));
            } else {
                Open(s, p.path, p.from); bool heard = false; for (float q : g) heard |= q > 0.004f;
                if (heard) try { mr = std::make_unique<MixReader>(); mr->Open(p.path); if (mr->ins.empty()) mr = nullptr; else mr->Seek(p.from * kRate / 10000000); } catch (winrt::hresult_error const&) { mr = nullptr; }   // звука нет или он в неизвестном формате: кусок останется без него
            }
            for (int64_t k = 0; k < count; k++) {
                if (g_mStop) winrt::throw_hresult(E_ABORT);
                if (pic) Put(pic.get(), 0, pw, ph, 0, true);
                else {
                    int64_t t = p.from + k * 10000000 / c.fps + 40000; while (s.next.s && s.next.t <= t) { s.cur = std::move(s.next); s.next = Read(s); }
                    UINT idx; auto tex = FrameTexture(dev.get(), ctx.get(), s.cur.s.get(), s.fullW, s.fullH, idx); Put(tex.get(), idx, s.cw, s.ch, s.rot, false);
                }
                Sound(mr.get(), g, frame * kRate / c.fps, endSound); g_mDone = frame;
            }
        }
    }
};
API EngineMontage(const MontagePiece* ps, int32_t n, const MontageConfig* cfg, const wchar_t* dst, const wchar_t* thumb) {
    return Api([&] {
        std::unique_lock one(g_mm, std::try_to_lock); if (!one) winrt::throw_hresult(HRESULT_FROM_WIN32(ERROR_BUSY)); g_mStop = false; g_mDone = 0; int64_t total = 0; for (int i = 0; i < n; i++) total += std::max<int64_t>(1, std::llround((ps[i].to - ps[i].from) * (double)cfg->fps / 1e7)); g_mTotal = total; if (!total) winrt::throw_hresult(E_INVALIDARG);
        SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_BELOW_NORMAL); struct Back { ~Back() { SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_NORMAL); } } back;
        { MontageJob j{ *cfg }; j.Init(dst); j.Run(ps, n); check_hresult(j.w->Finalize()); }
        if (thumb && *thumb) try { FirstFrame(dst, thumb, 480); } catch (...) {}
    });
}
API EngineMontageState(int64_t* done, int64_t* total, int32_t* piece) { *done = g_mDone; *total = g_mTotal; *piece = g_mPiece; return S_OK; }
API EngineMontageCancel() { g_mStop = true; return S_OK; }
// Что это за файл: размер, длина, есть ли звук. Заодно превью с середины, если указан путь
API EngineProbe(const wchar_t* path, int32_t image, const wchar_t* jpg, int32_t* w, int32_t* h, int64_t* dur, int32_t* audio) {
    return Api([&] {
        *w = *h = *audio = 0; *dur = 0;
        if (image) { UINT a, b; auto px = LoadImage32(path, 960, 960, a, b); *w = a; *h = b; if (jpg && *jpg) SavePixels(px.data(), a * 4, a, b, jpg, 480, true); return; }
        EnsureMf(); com_ptr<IMFSourceReader> r; check_hresult(MFCreateSourceReaderFromURL(path, nullptr, r.put())); com_ptr<IMFMediaType> v; for (auto& s : Streams(r.get())) if (!s.video) ++*audio; else if (!v) v = s.type; if (!v) winrt::throw_hresult(MF_E_INVALIDMEDIATYPE);
        UINT32 a, b; check_hresult(MFGetAttributeSize(v.get(), MF_MT_FRAME_SIZE, &a, &b)); MFVideoArea area{}; if (SUCCEEDED(v->GetBlob(MF_MT_MINIMUM_DISPLAY_APERTURE, (UINT8*)&area, sizeof area, nullptr)) && area.Area.cx > 0 && area.Area.cy > 0) { a = std::min<UINT32>(a, area.Area.cx); b = std::min<UINT32>(b, area.Area.cy); } if (RotationOf(v.get()) & 1) std::swap(a, b); *w = a; *h = b; PROPVARIANT p; PropVariantInit(&p); if (SUCCEEDED(r->GetPresentationAttribute((DWORD)MF_SOURCE_READER_MEDIASOURCE, MF_PD_DURATION, &p))) *dur = (int64_t)p.uhVal.QuadPart; PropVariantClear(&p); r = nullptr;
        if (jpg && *jpg) FirstFrame(path, jpg, 480, *dur / 3);
    });
}
// Список микрофонов: строки "id\tимя\n"
API EngineListMics(wchar_t* buf, int32_t cch) {
    return Api([&] {
        std::wstring r;
        auto en = winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator));
        com_ptr<IMMDeviceCollection> c; check_hresult(en->EnumAudioEndpoints(eCapture, DEVICE_STATE_ACTIVE, c.put()));
        UINT n = 0; c->GetCount(&n);
        const PROPERTYKEY nameKey{ { 0xa45c254e, 0xdf1c, 0x4efd, { 0x80, 0x20, 0x67, 0xd1, 0x46, 0xa8, 0x50, 0xe0 } }, 14 };
        for (UINT i = 0; i < n; i++) {
            com_ptr<IMMDevice> d; if (FAILED(c->Item(i, d.put()))) continue;
            com_ptr<IPropertyStore> ps; PROPVARIANT v; PropVariantInit(&v);
            if (SUCCEEDED(d->OpenPropertyStore(STGM_READ, ps.put()))) ps->GetValue(nameKey, &v);
            r += AudioSource::DeviceId(d.get()) + L"\t" + (v.vt == VT_LPWSTR ? v.pwszVal : L"?") + L"\n"; PropVariantClear(&v);
        }
        wcsncpy_s(buf, cch, r.c_str(), _TRUNCATE);
    });
}
