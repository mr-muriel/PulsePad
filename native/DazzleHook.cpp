// DazzleHook — встраивается в выбранные приложения (Discord, игры) и подмешивает звуки DazzlePad
// прямо в то, что приложение получает с микрофона. Как Soundpad: драйверы и модули Windows не нужны.
//
// Как работает:
//   * DazzlePad загружает эту DLL в процесс приложения (CreateRemoteThread + LoadLibraryW).
//   * DLL подменяет в таблицах виртуальных методов WASAPI (AudioSes.dll):
//       IAudioClient::Initialize / IAudioClient3::InitializeSharedAudioStream — запоминаем формат потока,
//       IAudioClient::GetService(IAudioCaptureClient) — связываем поток захвата с форматом,
//       IAudioCaptureClient::GetBuffer — отдаём приложению блок микрофона с подмешанным звуком.
//   * Звук берётся из общей памяти "Local\DazzlePad.Feed.v1" (её пишет DazzlePad, раскладка — dzcore.h).
//   * Потоки «звук ПК» (loopback) не трогаем — только настоящие микрофоны.
//
// Сборка: native/build.sh (MinGW-w64, x64).

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <mmreg.h>
#include <cstdio>
#include <cstdarg>
#include <cstring>
#include <memory>
#include <unordered_map>
#include <unordered_set>
#include "dzhook.h"

// ----------------------------------------------------------------------------- GUID'ы и интерфейсы
static const CLSID CLSID_MMDeviceEnumerator_ = {0xbcde0395, 0xe52f, 0x467c, {0x8e, 0x3d, 0xc4, 0x57, 0x92, 0x91, 0x69, 0x2e}};
static const IID IID_IMMDeviceEnumerator_ = {0xa95664d2, 0x9614, 0x4f35, {0xa7, 0x46, 0xde, 0x8d, 0xb6, 0x36, 0x17, 0xe6}};
static const IID IID_IAudioClient_ = {0x1cb9ad4c, 0xdbfa, 0x4c32, {0xb1, 0x78, 0xc2, 0xf5, 0x68, 0xa7, 0x03, 0xb2}};
static const IID IID_IAudioClient3_ = {0x7ed4ee07, 0x8e67, 0x4cd4, {0x8c, 0x1a, 0x2b, 0x7a, 0x59, 0x87, 0xad, 0x42}};
static const IID IID_IAudioCaptureClient_ = {0xc8adbd64, 0xe71e, 0x48a0, {0xa4, 0xde, 0x18, 0x5c, 0x39, 0x5c, 0xd3, 0x17}};

// Только то, что нужно: порядок методов как в Windows SDK.
struct IMMDevice_ : public IUnknown {
    virtual HRESULT STDMETHODCALLTYPE Activate(REFIID iid, DWORD ctx, PROPVARIANT* params, void** out) = 0;
};
struct IMMDeviceEnumerator_ : public IUnknown {
    virtual HRESULT STDMETHODCALLTYPE EnumAudioEndpoints(int flow, DWORD mask, void** devices) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetDefaultAudioEndpoint(int flow, int role, IMMDevice_** endpoint) = 0;
};
struct IAudioClient_ : public IUnknown {
    virtual HRESULT STDMETHODCALLTYPE Initialize(int shareMode, DWORD flags, LONGLONG bufferDuration, LONGLONG period,
                                                 const WAVEFORMATEX* format, LPCGUID session) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetBufferSize(UINT32*) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetStreamLatency(LONGLONG*) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetCurrentPadding(UINT32*) = 0;
    virtual HRESULT STDMETHODCALLTYPE IsFormatSupported(int, const WAVEFORMATEX*, WAVEFORMATEX**) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetMixFormat(WAVEFORMATEX** format) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetDevicePeriod(LONGLONG*, LONGLONG*) = 0;
    virtual HRESULT STDMETHODCALLTYPE Start() = 0;
    virtual HRESULT STDMETHODCALLTYPE Stop() = 0;
    virtual HRESULT STDMETHODCALLTYPE Reset() = 0;
    virtual HRESULT STDMETHODCALLTYPE SetEventHandle(HANDLE) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetService(REFIID riid, void** out) = 0;
};

enum { eRender_ = 0, eCapture_ = 1, eConsole_ = 0 };
enum { VT_INITIALIZE = 3, VT_GETSERVICE = 14, VT_INIT_SHARED3 = 20, VT_GETBUFFER = 3 };
constexpr DWORD STREAMFLAGS_LOOPBACK = 0x00020000;

typedef HRESULT(STDMETHODCALLTYPE* Initialize_t)(void* self, int shareMode, DWORD flags, LONGLONG dur, LONGLONG period,
                                                 const WAVEFORMATEX* fmt, LPCGUID session);
typedef HRESULT(STDMETHODCALLTYPE* InitShared3_t)(void* self, DWORD flags, UINT32 periodFrames, const WAVEFORMATEX* fmt, LPCGUID session);
typedef HRESULT(STDMETHODCALLTYPE* GetService_t)(void* self, REFIID riid, void** out);
typedef HRESULT(STDMETHODCALLTYPE* GetBuffer_t)(void* self, BYTE** data, UINT32* frames, DWORD* flags, UINT64* devPos, UINT64* qpcPos);

// Исходные методы храним по таблице методов (vtable): у микрофона и у «звука ПК» классы могут отличаться.
struct Slot { void** vt; void* orig; };
struct SlotSet {
    Slot s[8];
    volatile LONG n = 0;
    void* Orig(void* self) const {
        void** vt = *(void***)self;
        LONG cnt = n;
        for (LONG i = 0; i < cnt; i++) if (s[i].vt == vt) return s[i].orig;
        return cnt > 0 ? s[0].orig : nullptr;
    }
};
static SlotSet g_init, g_init3, g_svc, g_gb;
static SRWLOCK g_patchLock = SRWLOCK_INIT;

// ----------------------------------------------------------------------------- журнал
static void Log(const char* fmt, ...)
{
    wchar_t dir[MAX_PATH] = L"C:\\ProgramData";
    DWORD n = GetEnvironmentVariableW(L"ProgramData", dir, MAX_PATH);
    if (n == 0 || n >= MAX_PATH) wcscpy(dir, L"C:\\ProgramData");
    wcscat(dir, L"\\DazzlePad");
    CreateDirectoryW(dir, nullptr);
    wchar_t path[MAX_PATH + 32];
    _snwprintf(path, MAX_PATH + 32, L"%ls\\hook.log", dir);
    HANDLE f = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (f == INVALID_HANDLE_VALUE) return;
    LARGE_INTEGER size;
    if (GetFileSizeEx(f, &size) && size.QuadPart > 512 * 1024) {
        CloseHandle(f);
        f = CreateFileW(path, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (f == INVALID_HANDLE_VALUE) return;
    }
    static char exe[64] = "";
    if (!exe[0]) {
        wchar_t w[MAX_PATH] = L"";
        GetModuleFileNameW(nullptr, w, MAX_PATH);
        const wchar_t* b = wcsrchr(w, L'\\');
        WideCharToMultiByte(CP_UTF8, 0, b ? b + 1 : w, -1, exe, sizeof(exe), nullptr, nullptr);
    }
    char buf[1024];
    SYSTEMTIME st;
    GetLocalTime(&st);
    int len = snprintf(buf, sizeof(buf), "%04d-%02d-%02d %02d:%02d:%02d.%03d [%s %lu] ", st.wYear, st.wMonth, st.wDay, st.wHour,
                       st.wMinute, st.wSecond, st.wMilliseconds, exe, GetCurrentProcessId());
    va_list ap;
    va_start(ap, fmt);
    len += vsnprintf(buf + len, sizeof(buf) - len - 2, fmt, ap);
    va_end(ap);
    if (len > (int)sizeof(buf) - 3) len = sizeof(buf) - 3;
    buf[len++] = '\r';
    buf[len++] = '\n';
    DWORD w;
    WriteFile(f, buf, (DWORD)len, &w, nullptr);
    CloseHandle(f);
}

static volatile LONG c_unknown = 0, c_mixlog = 0;
static bool Often(volatile LONG* c) { LONG n = InterlockedIncrement(c); return n <= 20 || n % 5000 == 0; }

// ----------------------------------------------------------------------------- общая память DazzlePad
static SRWLOCK g_feedLock = SRWLOCK_INIT;
static HANDLE g_feedMap = nullptr;
static uint8_t* g_feedView = nullptr;
static volatile LONGLONG g_feedRetryAt = 0;

static dz::Header* Feed()
{
    if (g_feedView) return (dz::Header*)g_feedView;
    LONGLONG now = (LONGLONG)GetTickCount64();
    if (now < g_feedRetryAt) return nullptr;
    AcquireSRWLockExclusive(&g_feedLock);
    if (!g_feedView) {
        g_feedRetryAt = now + 1000;
        HANDLE m = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, L"Local\\DazzlePad.Feed.v1");
        if (m) {
            void* v = MapViewOfFile(m, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, dz::FILE_SIZE);
            if (v) {
                g_feedMap = m;
                g_feedView = (uint8_t*)v;
                Log("связь с DazzlePad открыта");
            } else CloseHandle(m);
        }
    }
    ReleaseSRWLockExclusive(&g_feedLock);
    return (dz::Header*)g_feedView;
}

static dz::RouteTable* volatile g_route = nullptr;
static volatile LONGLONG g_routeRetryAt = 0;

/// В DazzlePad это приложение отключено от звуков: микрофон отдаём как есть, голос не глушим.
static bool RouteOff()
{
    if (!g_route) {
        LONGLONG now = (LONGLONG)GetTickCount64();
        if (now < g_routeRetryAt) return false;
        AcquireSRWLockExclusive(&g_feedLock);
        if (!g_route) {
            g_routeRetryAt = now + 1000;
            HANDLE m = OpenFileMappingW(FILE_MAP_READ, FALSE, L"Local\\DazzlePad.Route.v1");
            if (m) {
                void* v = MapViewOfFile(m, FILE_MAP_READ, 0, 0, sizeof(dz::RouteTable));
                if (v) g_route = (dz::RouteTable*)v;   // отображение держим до конца процесса
                CloseHandle(m);
            }
        }
        ReleaseSRWLockExclusive(&g_feedLock);
    }
    return dz::RouteMuted(g_route, GetCurrentProcessId());
}

// ----------------------------------------------------------------------------- подмена методов в таблице
static bool Patch(SlotSet& set, void** vtbl, int index, void* hook)
{
    if (!vtbl) return false;
    AcquireSRWLockExclusive(&g_patchLock);
    bool ok = true;
    if (vtbl[index] != hook) {   // ещё не стоит
        DWORD old;
        if (set.n >= 8 || !VirtualProtect(&vtbl[index], sizeof(void*), PAGE_EXECUTE_READWRITE, &old)) ok = false;
        else {
            set.s[set.n] = Slot{vtbl, vtbl[index]};   // сначала запоминаем оригинал…
            InterlockedIncrement(&set.n);
            InterlockedExchangePointer(&vtbl[index], hook);   // …потом подменяем
            DWORD tmp;
            VirtualProtect(&vtbl[index], sizeof(void*), old, &tmp);
            FlushInstructionCache(GetCurrentProcess(), &vtbl[index], sizeof(void*));
        }
    }
    ReleaseSRWLockExclusive(&g_patchLock);
    return ok;
}

static HRESULT STDMETHODCALLTYPE HookGetBuffer(void* self, BYTE** data, UINT32* frames, DWORD* flags, UINT64* devPos, UINT64* qpcPos);

// ----------------------------------------------------------------------------- потоки приложения
struct ClientInfo {
    dz::StreamFormat fmt;
    bool loopback = false;
};

static SRWLOCK g_mapLock = SRWLOCK_INIT;
static std::unordered_map<void*, ClientInfo>* g_clients;                           // IAudioClient -> формат
static std::unordered_map<void*, std::shared_ptr<dz::HookStream>>* g_streams;     // IAudioCaptureClient -> поток (null — не наш)
static std::unordered_set<void*>* g_unknown;                                       // захват, открытый до нас

static void RememberClient(void* client, const WAVEFORMATEX* fmt, DWORD flags)
{
    ClientInfo ci;
    ci.fmt = dz::ParseWaveFormat((const uint8_t*)fmt);
    ci.loopback = (flags & STREAMFLAGS_LOOPBACK) != 0;
    AcquireSRWLockExclusive(&g_mapLock);
    (*g_clients)[client] = ci;
    ReleaseSRWLockExclusive(&g_mapLock);
}

static HRESULT STDMETHODCALLTYPE HookInitialize(void* self, int shareMode, DWORD flags, LONGLONG dur, LONGLONG period,
                                                const WAVEFORMATEX* fmt, LPCGUID session)
{
    HRESULT hr = ((Initialize_t)g_init.Orig(self))(self, shareMode, flags, dur, period, fmt, session);
    if (SUCCEEDED(hr) && fmt) RememberClient(self, fmt, flags);
    return hr;
}

static HRESULT STDMETHODCALLTYPE HookInitShared3(void* self, DWORD flags, UINT32 periodFrames, const WAVEFORMATEX* fmt, LPCGUID session)
{
    HRESULT hr = ((InitShared3_t)g_init3.Orig(self))(self, flags, periodFrames, fmt, session);
    if (SUCCEEDED(hr) && fmt) RememberClient(self, fmt, flags);
    return hr;
}

static HRESULT STDMETHODCALLTYPE HookGetService(void* self, REFIID riid, void** out)
{
    HRESULT hr = ((GetService_t)g_svc.Orig(self))(self, riid, out);
    if (SUCCEEDED(hr) && out && *out && IsEqualIID(riid, IID_IAudioCaptureClient_)) {
        AcquireSRWLockExclusive(&g_mapLock);
        auto it = g_clients->find(self);
        std::shared_ptr<dz::HookStream> st;
        if (it != g_clients->end() && !it->second.loopback && it->second.fmt.Valid())
            st = std::make_shared<dz::HookStream>(it->second.fmt);
        (*g_streams)[*out] = st;
        g_unknown->erase(*out);
        ReleaseSRWLockExclusive(&g_mapLock);
        // захват микрофона может быть другого класса, чем пробный — ставим перехват и на его таблицу
        if (st) Patch(g_gb, *(void***)*out, VT_GETBUFFER, (void*)&HookGetBuffer);
        if (it != g_clients->end()) {
            const auto& f = it->second.fmt;
            Log("захват микрофона: %u кан., %u Гц, тип %d%s%s", f.channels, f.rate, (int)f.kind,
                it->second.loopback ? " — это звук ПК (loopback), пропускаем" : "", f.Valid() || it->second.loopback ? "" : " — формат не поддержан");
        }
    }
    return hr;
}

static HRESULT STDMETHODCALLTYPE HookGetBuffer(void* self, BYTE** data, UINT32* frames, DWORD* flags, UINT64* devPos, UINT64* qpcPos)
{
    HRESULT hr = ((GetBuffer_t)g_gb.Orig(self))(self, data, frames, flags, devPos, qpcPos);
    if (hr != S_OK || !data || !*data || !frames || !*frames || !flags) return hr;

    std::shared_ptr<dz::HookStream> st;
    bool known = false;
    AcquireSRWLockShared(&g_mapLock);
    auto it = g_streams->find(self);
    if (it != g_streams->end()) { known = true; st = it->second; }
    ReleaseSRWLockShared(&g_mapLock);

    if (!known) {
        bool first = false;
        AcquireSRWLockExclusive(&g_mapLock);
        first = g_unknown->insert(self).second;
        ReleaseSRWLockExclusive(&g_mapLock);
        if (first && Often(&c_unknown)) Log("микрофон был открыт ещё до подключения DazzlePad — перезайдите в голосовой канал / перезапустите микрофон в приложении");
        // подсказка для DazzlePad: «приложение слушает микрофон, но открыло его до нас»
        if (dz::Header* hh = Feed()) __atomic_store_n(&hh->apoInstances, 1, __ATOMIC_RELAXED);
        return hr;
    }
    if (!st) return hr;

    dz::Header* h = Feed();
    if (!h || !dz::HeaderValid(h)) return hr;
    if (RouteOff()) return hr;
    const int64_t now = (int64_t)GetTickCount64();
    uint32_t fl = *flags;
    bool mixed = false;
    float peak = 0;
    const uint8_t* out = st->Process(h, (const float*)(g_feedView + dz::HEADER_SIZE), *data, *frames, fl, now, mixed, peak);
    __atomic_store_n(&h->apoTick, now, __ATOMIC_RELAXED);
    __atomic_store_n(&h->apoInstances, 0, __ATOMIC_RELAXED);
    if (out != *data) {
        *data = (BYTE*)out;
        *flags = fl;
    }
    if (mixed) {
        __atomic_add_fetch(&h->reserved[0], 1u, __ATOMIC_RELAXED);
        uint32_t bits;
        memcpy(&bits, &peak, 4);
        __atomic_store_n(&h->reserved[1], bits, __ATOMIC_RELAXED);
        if (Often(&c_mixlog)) Log("звук подмешан (пик %.2f)", peak);
    }
    return hr;
}

// ----------------------------------------------------------------------------- установка перехвата
static DWORD WINAPI Setup(LPVOID)
{
    HRESULT hrCo = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    IMMDeviceEnumerator_* en = nullptr;
    IMMDevice_* dev = nullptr;
    IAudioClient_* ac = nullptr;
    void* cap = nullptr;
    WAVEFORMATEX* mix = nullptr;
    bool ok = false;
    do {
        if (FAILED(CoCreateInstance(CLSID_MMDeviceEnumerator_, nullptr, CLSCTX_ALL, IID_IMMDeviceEnumerator_, (void**)&en)) || !en) {
            Log("нет MMDeviceEnumerator");
            break;
        }
        // пробный поток: звук ПК (loopback) — так не загорается значок «микрофон используется»
        bool loop = SUCCEEDED(en->GetDefaultAudioEndpoint(eRender_, eConsole_, &dev)) && dev;
        if (!loop && (FAILED(en->GetDefaultAudioEndpoint(eCapture_, eConsole_, &dev)) || !dev)) { Log("нет звуковых устройств"); break; }
        if (FAILED(dev->Activate(IID_IAudioClient_, CLSCTX_ALL, nullptr, (void**)&ac)) || !ac) { Log("Activate IAudioClient не удался"); break; }
        if (FAILED(ac->GetMixFormat(&mix)) || !mix) { Log("GetMixFormat не удался"); break; }
        HRESULT hr = ac->Initialize(0 /*shared*/, loop ? STREAMFLAGS_LOOPBACK : 0, 10000000, 0, mix, nullptr);
        if (FAILED(hr)) { Log("пробный Initialize: 0x%08lX", (unsigned long)hr); break; }
        if (FAILED(ac->GetService(IID_IAudioCaptureClient_, &cap)) || !cap) { Log("пробный GetService не удался"); break; }

        bool p3 = Patch(g_gb, *(void***)cap, VT_GETBUFFER, (void*)&HookGetBuffer);
        auto hookClient = [](IAudioClient_* c, bool& p1, bool& p2, bool& p4) {
            void** vt = *(void***)c;
            p1 = Patch(g_init, vt, VT_INITIALIZE, (void*)&HookInitialize);
            p2 = Patch(g_svc, vt, VT_GETSERVICE, (void*)&HookGetService);
            void* c3 = nullptr;
            if (SUCCEEDED(c->QueryInterface(IID_IAudioClient3_, &c3)) && c3) {
                if (*(void***)c3 == vt) p4 = Patch(g_init3, vt, VT_INIT_SHARED3, (void*)&HookInitShared3);
                ((IUnknown*)c3)->Release();
            }
        };
        bool p1 = false, p2 = false, p4 = false;
        hookClient(ac, p1, p2, p4);
        // клиент настоящего микрофона — вдруг у него своя таблица методов (Initialize не вызываем: значок микрофона не загорится)
        IMMDevice_* capDev = nullptr;
        IAudioClient_* capAc = nullptr;
        if (loop && SUCCEEDED(en->GetDefaultAudioEndpoint(eCapture_, eConsole_, &capDev)) && capDev &&
            SUCCEEDED(capDev->Activate(IID_IAudioClient_, CLSCTX_ALL, nullptr, (void**)&capAc)) && capAc) {
            bool q1 = false, q2 = false, q4 = false;
            hookClient(capAc, q1, q2, q4);
            p1 = p1 && q1;
            p2 = p2 && q2;
        }
        if (capAc) capAc->Release();
        if (capDev) capDev->Release();
        ok = p1 && p2 && p3;
        Log("перехват %s (Initialize %d, GetService %d, GetBuffer %d, IAudioClient3 %d, таблиц: %ld/%ld/%ld)", ok ? "установлен" : "НЕ установлен",
            p1, p2, p3, p4, (long)g_init.n, (long)g_svc.n, (long)g_gb.n);
    } while (false);
    if (cap) ((IUnknown*)cap)->Release();
    if (mix) CoTaskMemFree(mix);
    if (ac) ac->Release();
    if (dev) dev->Release();
    if (en) en->Release();
    Feed();
    if (SUCCEEDED(hrCo)) CoUninitialize();
    return ok ? 0 : 1;
}

extern "C" BOOL WINAPI DllMain(HINSTANCE h, DWORD reason, LPVOID)
{
    if (reason != DLL_PROCESS_ATTACH) return TRUE;
    DisableThreadLibraryCalls(h);
    // один перехватчик на процесс (даже если DazzlePad перезапускали или обновляли)
    wchar_t name[64];
    _snwprintf(name, 64, L"Local\\DazzleHook.v1.%lu", GetCurrentProcessId());
    HANDLE mtx = CreateMutexW(nullptr, FALSE, name);
    if (!mtx) return TRUE;
    if (GetLastError() == ERROR_ALREADY_EXISTS) { CloseHandle(mtx); return TRUE; }
    // не выгружаемся никогда: таблицы методов WASAPI указывают на наш код
    HMODULE self;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)&DllMain, &self);
    g_clients = new std::unordered_map<void*, ClientInfo>();
    g_streams = new std::unordered_map<void*, std::shared_ptr<dz::HookStream>>();
    g_unknown = new std::unordered_set<void*>();
    HANDLE t = CreateThread(nullptr, 0, Setup, nullptr, 0, nullptr);
    if (t) CloseHandle(t);
    return TRUE;
}
