// DazzlePad Mic Feed — модуль обработки звука (APO) для записывающих устройств.
// Загружается аудиослужбой Windows (audiodg.exe) в выбранные микрофоны и подмешивает в них
// звуки DazzlePad. Голос с микрофона проходит как есть (или глушится по флагу).
//
// Сборка: native/build.sh (MinGW-w64) — или любой компилятор C++17 под Windows x64.
// Интерфейсы аудиодвижка объявлены вручную (раскладка как в audioenginebaseapo.h Windows SDK).

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <shlobj.h>
#include <mmreg.h>
#include <cstdio>
#include <cstdarg>
#include <new>
#include <cwchar>
#include <cstring>
#include "dzcore.h"

// ----------------------------------------------------------------------------- GUID'ы
// {C270D633-A3FB-4072-B04B-6B4EF8B10A3F} — CLSID модуля DazzlePad
static const CLSID CLSID_DazzleApo = {0xc270d633, 0xa3fb, 0x4072, {0xb0, 0x4b, 0x6b, 0x4e, 0xf8, 0xb1, 0x0a, 0x3f}};
static const IID IID_IAudioProcessingObject_ = {0xfd7f2b29, 0x24d0, 0x4b5c, {0xb1, 0x77, 0x59, 0x2c, 0x39, 0xf9, 0xca, 0x10}};
static const IID IID_IAudioProcessingObjectRT_ = {0x9e1d6a6d, 0xddbc, 0x4e95, {0xa4, 0xc7, 0xad, 0x64, 0xba, 0x37, 0x84, 0x6c}};
static const IID IID_IAudioProcessingObjectConfiguration_ = {0x0e5ed805, 0xaba6, 0x49c3, {0x8f, 0x9a, 0x2b, 0x8c, 0x88, 0x9c, 0x4f, 0xa8}};
static const IID IID_IAudioSystemEffects_ = {0x5fa00f27, 0xadd6, 0x499a, {0x8a, 0x9d, 0x6b, 0x98, 0x52, 0x1f, 0xa7, 0x5b}};
static const IID IID_IAudioSystemEffects2_ = {0xbafe99d2, 0x7436, 0x44ce, {0x9e, 0x0e, 0x4d, 0x89, 0xaf, 0xbf, 0xff, 0x56}};
static const IID IID_IAudioSystemEffects3_ = {0xc58b31cd, 0xfc6a, 0x4255, {0xbc, 0x1f, 0xad, 0x29, 0xbb, 0x0a, 0x4a, 0x17}};
static const GUID SUBTYPE_IEEE_FLOAT_ = {0x00000003, 0x0000, 0x0010, {0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71}};

#define E_NOTFOUND_ HRESULT_FROM_WIN32(ERROR_NOT_FOUND)
#define APOERR_FORMAT_NOT_SUPPORTED_ ((HRESULT)0x887D0003L)
#define APOERR_ALREADY_INITIALIZED_  ((HRESULT)0x887D0001L)
#define APOERR_NOT_INITIALIZED_      ((HRESULT)0x887D0002L)
#define APOERR_INVALID_CONNECTION_FORMAT_ ((HRESULT)0x887D0004L)

// ----------------------------------------------------------------------------- типы аудиодвижка
typedef LONGLONG HNSTIME_;

struct UNCOMPRESSEDAUDIOFORMAT_ {
    GUID guidFormatType;
    UINT32 dwSamplesPerFrame;
    UINT32 dwBytesPerSampleContainer;
    UINT32 dwValidBitsPerSample;
    FLOAT fFramesPerSecond;
    DWORD dwChannelMask;
};

struct IAudioMediaType_ : public IUnknown {
    virtual HRESULT STDMETHODCALLTYPE IsCompressedFormat(BOOL* pfCompressed) = 0;
    virtual HRESULT STDMETHODCALLTYPE IsEqual(IAudioMediaType_* pIAudioType, DWORD* pdwFlags) = 0;
    virtual const WAVEFORMATEX* STDMETHODCALLTYPE GetAudioFormat() = 0;
    virtual HRESULT STDMETHODCALLTYPE GetUncompressedAudioFormat(UNCOMPRESSEDAUDIOFORMAT_* pUncompressedAudioFormat) = 0;
};

enum APO_CONNECTION_BUFFER_TYPE_ { APO_CONNECTION_BUFFER_TYPE_ALLOCATED = 0, APO_CONNECTION_BUFFER_TYPE_EXTERNAL = 1, APO_CONNECTION_BUFFER_TYPE_DEPENDANT = 2 };
enum APO_BUFFER_FLAGS_ { BUFFER_INVALID_ = 0, BUFFER_VALID_ = 1, BUFFER_SILENT_ = 2 };

struct APO_CONNECTION_DESCRIPTOR_ {
    APO_CONNECTION_BUFFER_TYPE_ Type;
    UINT_PTR pBuffer;
    UINT32 u32MaxFrameCount;
    IAudioMediaType_* pFormat;
    UINT32 u32Signature;
};

struct APO_CONNECTION_PROPERTY_ {
    UINT_PTR pBuffer;
    UINT32 u32ValidFrameCount;
    APO_BUFFER_FLAGS_ u32BufferFlags;
    UINT32 u32Signature;
};

enum APO_FLAG_ : int { APO_FLAG_DEFAULT_ = 0x0F };   // INPLACE | SAMPLESPERFRAME | FRAMESPERSECOND | BITSPERSAMPLE — must match

struct APO_REG_PROPERTIES_ {
    CLSID clsid;
    APO_FLAG_ Flags;
    WCHAR szFriendlyName[256];
    WCHAR szCopyrightInfo[256];
    UINT32 u32MajorVersion;
    UINT32 u32MinorVersion;
    UINT32 u32MinInputConnections;
    UINT32 u32MaxInputConnections;
    UINT32 u32MinOutputConnections;
    UINT32 u32MaxOutputConnections;
    UINT32 u32MaxInstances;
    UINT32 u32NumAPOInterfaces;
    IID iidAPOInterfaceList[1];
};

struct IAudioProcessingObject_ : public IUnknown {
    virtual HRESULT STDMETHODCALLTYPE Reset() = 0;
    virtual HRESULT STDMETHODCALLTYPE GetLatency(HNSTIME_* pTime) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetRegistrationProperties(APO_REG_PROPERTIES_** ppRegProps) = 0;
    virtual HRESULT STDMETHODCALLTYPE Initialize(UINT32 cbDataSize, BYTE* pbyData) = 0;
    virtual HRESULT STDMETHODCALLTYPE IsInputFormatSupported(IAudioMediaType_* pOppositeFormat, IAudioMediaType_* pRequestedInputFormat, IAudioMediaType_** ppSupportedInputFormat) = 0;
    virtual HRESULT STDMETHODCALLTYPE IsOutputFormatSupported(IAudioMediaType_* pOppositeFormat, IAudioMediaType_* pRequestedOutputFormat, IAudioMediaType_** ppSupportedOutputFormat) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetInputChannelCount(UINT32* pu32ChannelCount) = 0;
};

struct IAudioProcessingObjectRT_ : public IUnknown {
    virtual void STDMETHODCALLTYPE APOProcess(UINT32 u32NumInputConnections, APO_CONNECTION_PROPERTY_** ppInputConnections,
                                              UINT32 u32NumOutputConnections, APO_CONNECTION_PROPERTY_** ppOutputConnections) = 0;
    virtual UINT32 STDMETHODCALLTYPE CalcInputFrames(UINT32 u32OutputFrameCount) = 0;
    virtual UINT32 STDMETHODCALLTYPE CalcOutputFrames(UINT32 u32InputFrameCount) = 0;
};

struct IAudioProcessingObjectConfiguration_ : public IUnknown {
    virtual HRESULT STDMETHODCALLTYPE LockForProcess(UINT32 u32NumInputConnections, APO_CONNECTION_DESCRIPTOR_** ppInputConnections,
                                                     UINT32 u32NumOutputConnections, APO_CONNECTION_DESCRIPTOR_** ppOutputConnections) = 0;
    virtual HRESULT STDMETHODCALLTYPE UnlockForProcess() = 0;
};

struct IAudioSystemEffects_ : public IUnknown {};

struct IAudioSystemEffects2_ : public IAudioSystemEffects_ {
    virtual HRESULT STDMETHODCALLTYPE GetEffectsList(LPGUID* ppEffectsIds, UINT* pcEffects, HANDLE Event) = 0;
};

struct AUDIO_SYSTEMEFFECT_ { GUID id; BOOL canSetState; int state; };

struct IAudioSystemEffects3_ : public IAudioSystemEffects2_ {
    virtual HRESULT STDMETHODCALLTYPE GetControllableSystemEffectsList(AUDIO_SYSTEMEFFECT_** effects, UINT* numEffects, HANDLE event) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetAudioSystemEffectState(GUID effectId, int state) = 0;
};

// ----------------------------------------------------------------------------- журнал
static LONG g_objects = 0, g_locks = 0;
static HMODULE g_module = nullptr;

static void DataPath(wchar_t* out, size_t cch, const wchar_t* file)
{
    out[0] = 0;
    PWSTR pd = nullptr;
    if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_ProgramData, 0, nullptr, &pd)) && pd) {
        _snwprintf(out, cch, L"%ls\\DazzlePad\\%ls", pd, file);
        CoTaskMemFree(pd);
    } else {
        wchar_t base[MAX_PATH] = L"C:\\ProgramData";
        DWORD n = GetEnvironmentVariableW(L"ProgramData", base, MAX_PATH);
        if (n == 0 || n >= MAX_PATH) wcscpy(base, L"C:\\ProgramData");
        _snwprintf(out, cch, L"%ls\\DazzlePad\\%ls", base, file);
    }
    out[cch - 1] = 0;
}

// Пишется только вне потока реального времени (загрузка, LockForProcess, ошибки).
static void Log(const char* fmt, ...)
{
    wchar_t path[MAX_PATH];
    DataPath(path, MAX_PATH, L"apo.log");
    HANDLE f = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (f == INVALID_HANDLE_VALUE) return;
    LARGE_INTEGER size;
    if (GetFileSizeEx(f, &size) && size.QuadPart > 512 * 1024) {   // не разрастаемся
        CloseHandle(f);
        f = CreateFileW(path, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (f == INVALID_HANDLE_VALUE) return;
    }
    char buf[1024];
    SYSTEMTIME st;
    GetLocalTime(&st);
    int n = snprintf(buf, sizeof(buf), "%04d-%02d-%02d %02d:%02d:%02d.%03d [pid %lu] ", st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute,
                     st.wSecond, st.wMilliseconds, GetCurrentProcessId());
    va_list ap;
    va_start(ap, fmt);
    n += vsnprintf(buf + n, sizeof(buf) - n - 2, fmt, ap);
    va_end(ap);
    if (n > (int)sizeof(buf) - 3) n = sizeof(buf) - 3;
    buf[n++] = '\r';
    buf[n++] = '\n';
    DWORD w;
    WriteFile(f, buf, (DWORD)n, &w, nullptr);
    CloseHandle(f);
}

// Повторяющиеся сообщения: первые 40, потом каждое 2000-е — чтобы журнал не забивался.
static bool Often(volatile LONG* counter)
{
    LONG n = InterlockedIncrement(counter);
    return n <= 40 || n % 2000 == 0;
}

static const char* Guid(REFGUID g, char* buf)
{
    snprintf(buf, 40, "{%08lX-%04X-%04X-%02X%02X-%02X%02X%02X%02X%02X%02X}", (unsigned long)g.Data1, g.Data2, g.Data3,
             g.Data4[0], g.Data4[1], g.Data4[2], g.Data4[3], g.Data4[4], g.Data4[5], g.Data4[6], g.Data4[7]);
    return buf;
}

static void LogFormat(const char* what, IAudioMediaType_* t)
{
    if (!t) { Log("  %s: (null)", what); return; }
    UNCOMPRESSEDAUDIOFORMAT_ f{};
    HRESULT hr = t->GetUncompressedAudioFormat(&f);
    char g[40];
    if (FAILED(hr)) { Log("  %s: GetUncompressedAudioFormat hr=0x%08lX", what, (unsigned long)hr); return; }
    Log("  %s: %s ch=%u bytes=%u bits=%u rate=%.0f mask=0x%lX", what, Guid(f.guidFormatType, g), f.dwSamplesPerFrame,
        f.dwBytesPerSampleContainer, f.dwValidBitsPerSample, f.fFramesPerSecond, (unsigned long)f.dwChannelMask);
}

static void LogProcessOnce()
{
    static volatile LONG once = 0;
    if (InterlockedExchange(&once, 1)) return;
    wchar_t exe[MAX_PATH] = L"";
    GetModuleFileNameW(nullptr, exe, MAX_PATH);
    char a[MAX_PATH * 3] = "";
    WideCharToMultiByte(CP_UTF8, 0, exe, -1, a, sizeof(a), nullptr, nullptr);
    OSVERSIONINFOW v{}; v.dwOSVersionInfoSize = sizeof(v);
    typedef LONG (WINAPI *RtlGetVersion_t)(OSVERSIONINFOW*);
    if (auto f = (RtlGetVersion_t)(void*)GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "RtlGetVersion")) f(&v);
    Log("=== DazzleApo build 3.1.3 loaded into %s (Windows %lu.%lu.%lu)", a, v.dwMajorVersion, v.dwMinorVersion, v.dwBuildNumber);
}

static volatile LONG c_getclass = 0, c_create = 0, c_qi = 0, c_reg = 0, c_fmt = 0, c_misc = 0;

// ----------------------------------------------------------------------------- общая память
class Feed {
public:
    ~Feed() { Close(); }

    bool Open()
    {
        if (view_) return true;
        wchar_t path[MAX_PATH];
        DataPath(path, MAX_PATH, L"micfeed.v1");
        file_ = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr,
                            OPEN_EXISTING, FILE_ATTRIBUTE_TEMPORARY, nullptr);
        if (file_ == INVALID_HANDLE_VALUE) {
            Log("feed: cannot open %ls (error %lu)", path, GetLastError());
            file_ = nullptr;
            return false;
        }
        LARGE_INTEGER size;
        if (!GetFileSizeEx(file_, &size) || (size_t)size.QuadPart < dz::FILE_SIZE) {
            Log("feed: file too small (%lld)", (long long)size.QuadPart);
            Close();
            return false;
        }
        map_ = CreateFileMappingW(file_, nullptr, PAGE_READWRITE, 0, (DWORD)dz::FILE_SIZE, nullptr);
        if (!map_) { Log("feed: CreateFileMapping error %lu", GetLastError()); Close(); return false; }
        view_ = MapViewOfFile(map_, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, dz::FILE_SIZE);
        if (!view_) { Log("feed: MapViewOfFile error %lu", GetLastError()); Close(); return false; }
        return true;
    }

    void Close()
    {
        if (view_) UnmapViewOfFile(view_);
        if (map_) CloseHandle(map_);
        if (file_) CloseHandle(file_);
        view_ = nullptr;
        map_ = nullptr;
        file_ = nullptr;
    }

    dz::Header* Header() const { return (dz::Header*)view_; }
    const float* Data() const { return view_ ? (const float*)((const BYTE*)view_ + dz::HEADER_SIZE) : nullptr; }

private:
    HANDLE file_ = nullptr, map_ = nullptr;
    void* view_ = nullptr;
};

// ----------------------------------------------------------------------------- сам APO
class DazzleApo final : public IAudioProcessingObject_, public IAudioProcessingObjectRT_,
                        public IAudioProcessingObjectConfiguration_, public IAudioSystemEffects3_ {
public:
    // Аудиодвижок Windows 11 создаёт модуль с агрегацией (pUnkOuter != null): тогда все IUnknown
    // наших интерфейсов делегируются «внешнему» объекту, а свой счётчик живёт во внутреннем IUnknown.
    explicit DazzleApo(IUnknown* outer) : inner_(this) { outer_ = outer ? outer : &inner_; InterlockedIncrement(&g_objects); }
    ~DazzleApo() { InterlockedDecrement(&g_objects); }

    struct Inner final : public IUnknown {
        explicit Inner(DazzleApo* o) : owner(o) {}
        DazzleApo* owner;
        LONG ref = 1;
        STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override { return owner->NonDelegatingQI(riid, ppv); }
        STDMETHODIMP_(ULONG) AddRef() override { return (ULONG)InterlockedIncrement(&ref); }
        STDMETHODIMP_(ULONG) Release() override
        {
            LONG r = InterlockedDecrement(&ref);
            if (r == 0) delete owner;
            return (ULONG)r;
        }
    };
    Inner inner_;
    IUnknown* outer_;

    // ---- IUnknown наших интерфейсов: всё через внешний объект (или свой Inner, если агрегации нет)
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override { return outer_->QueryInterface(riid, ppv); }
    STDMETHODIMP_(ULONG) AddRef() override { return outer_->AddRef(); }
    STDMETHODIMP_(ULONG) Release() override { return outer_->Release(); }

    HRESULT NonDelegatingQI(REFIID riid, void** ppv)
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown) { *ppv = static_cast<IUnknown*>(&inner_); inner_.AddRef(); return S_OK; }
        if (riid == IID_IAudioProcessingObject_) *ppv = static_cast<IAudioProcessingObject_*>(this);
        else if (riid == IID_IAudioProcessingObjectRT_) *ppv = static_cast<IAudioProcessingObjectRT_*>(this);
        else if (riid == IID_IAudioProcessingObjectConfiguration_) *ppv = static_cast<IAudioProcessingObjectConfiguration_*>(this);
        else if (riid == IID_IAudioSystemEffects_) *ppv = static_cast<IAudioSystemEffects_*>(static_cast<IAudioSystemEffects3_*>(this));
        else if (riid == IID_IAudioSystemEffects2_) *ppv = static_cast<IAudioSystemEffects2_*>(static_cast<IAudioSystemEffects3_*>(this));
        else if (riid == IID_IAudioSystemEffects3_) *ppv = static_cast<IAudioSystemEffects3_*>(this);
        else
        {
            *ppv = nullptr;
            char g[40];
            if (Often(&c_qi)) Log("QueryInterface: нет интерфейса %s", Guid(riid, g));
            return E_NOINTERFACE;
        }
        static_cast<IUnknown*>(*ppv)->AddRef();
        return S_OK;
    }

    // ---- IAudioProcessingObject
    STDMETHODIMP Reset() override { reader_.Reset(); return S_OK; }
    STDMETHODIMP GetLatency(HNSTIME_* t) override { if (!t) return E_POINTER; *t = 0; return S_OK; }

    STDMETHODIMP GetRegistrationProperties(APO_REG_PROPERTIES_** pp) override
    {
        if (!pp) return E_POINTER;
        if (Often(&c_reg)) Log("GetRegistrationProperties");
        auto* p = (APO_REG_PROPERTIES_*)CoTaskMemAlloc(sizeof(APO_REG_PROPERTIES_));
        if (!p) return E_OUTOFMEMORY;
        *p = RegProps();
        *pp = p;
        return S_OK;
    }

    STDMETHODIMP Initialize(UINT32 cb, BYTE* data) override
    {
        (void)data;
        if (initialized_) { Log("Initialize: уже инициализирован"); return APOERR_ALREADY_INITIALIZED_; }
        initialized_ = true;
        Log("Initialize (cb=%u)", cb);
        return S_OK;
    }

    STDMETHODIMP IsInputFormatSupported(IAudioMediaType_* opposite, IAudioMediaType_* req, IAudioMediaType_** supported) override
    {
        HRESULT hr = CheckFormat(opposite, req, supported);
        if (Often(&c_fmt)) { Log("IsInputFormatSupported -> 0x%08lX", (unsigned long)hr); LogFormat("req", req); LogFormat("opposite", opposite); }
        return hr;
    }

    STDMETHODIMP IsOutputFormatSupported(IAudioMediaType_* opposite, IAudioMediaType_* req, IAudioMediaType_** supported) override
    {
        HRESULT hr = CheckFormat(opposite, req, supported);
        if (Often(&c_fmt)) { Log("IsOutputFormatSupported -> 0x%08lX", (unsigned long)hr); LogFormat("req", req); LogFormat("opposite", opposite); }
        return hr;
    }

    STDMETHODIMP GetInputChannelCount(UINT32* n) override
    {
        if (!n) return E_POINTER;
        *n = channels_;
        return S_OK;
    }

    // ---- IAudioProcessingObjectConfiguration
    STDMETHODIMP LockForProcess(UINT32 nIn, APO_CONNECTION_DESCRIPTOR_** in, UINT32 nOut, APO_CONNECTION_DESCRIPTOR_** out) override
    {
        if (locked_) { Log("LockForProcess: уже"); return APOERR_ALREADY_INITIALIZED_; }
        if (nIn != 1 || nOut != 1 || !in || !out || !in[0] || !out[0] || !in[0]->pFormat)
        {
            Log("LockForProcess: странные соединения in=%u out=%u", nIn, nOut);
            return E_INVALIDARG;
        }
        UNCOMPRESSEDAUDIOFORMAT_ f{};
        HRESULT hr = in[0]->pFormat->GetUncompressedAudioFormat(&f);
        if (FAILED(hr)) { Log("LockForProcess: формат hr=0x%08lX", (unsigned long)hr); return hr; }
        channels_ = f.dwSamplesPerFrame ? f.dwSamplesPerFrame : 1;
        rate_ = f.fFramesPerSecond > 0 ? f.fFramesPerSecond : 48000.0f;
        isFloat_ = IsEqualGUID(f.guidFormatType, SUBTYPE_IEEE_FLOAT_) && f.dwBytesPerSampleContainer == 4;
        reader_.Reset();
        bool ok = feed_.Open();
        if (ok && dz::HeaderValid(feed_.Header())) InterlockedIncrement((volatile LONG*)&feed_.Header()->apoInstances);
        locked_ = true;
        Log("LockForProcess: %u ch, %.0f Hz, float=%d, feed=%s", channels_, rate_, isFloat_ ? 1 : 0, ok ? "ok" : "unavailable");
        return S_OK;
    }

    STDMETHODIMP UnlockForProcess() override
    {
        if (!locked_) return APOERR_NOT_INITIALIZED_;
        if (dz::HeaderValid(feed_.Header())) InterlockedDecrement((volatile LONG*)&feed_.Header()->apoInstances);
        locked_ = false;
        Log("UnlockForProcess");
        return S_OK;
    }

    // ---- IAudioProcessingObjectRT (поток реального времени: без блокировок, выделений памяти и журнала)
    void STDMETHODCALLTYPE APOProcess(UINT32 nIn, APO_CONNECTION_PROPERTY_** in, UINT32 nOut, APO_CONNECTION_PROPERTY_** out) override
    {
        if (nIn < 1 || nOut < 1 || !in || !out || !in[0] || !out[0]) return;
        APO_CONNECTION_PROPERTY_* ip = in[0];
        APO_CONNECTION_PROPERTY_* op = out[0];
        const UINT32 frames = ip->u32ValidFrameCount;
        op->u32ValidFrameCount = frames;
        op->u32BufferFlags = ip->u32BufferFlags;
        if (!isFloat_ || frames == 0 || !ip->pBuffer || !op->pBuffer) return;

        float* src = (float*)ip->pBuffer;
        float* dst = (float*)op->pBuffer;
        const size_t samples = size_t(frames) * channels_;
        if (ip->u32BufferFlags == BUFFER_SILENT_) {
            for (size_t i = 0; i < samples; i++) dst[i] = 0.0f;
        } else if (dst != src) {
            for (size_t i = 0; i < samples; i++) dst[i] = src[i];
        }

        dz::Header* h = feed_.Header();
        if (!h || !dz::HeaderValid(h)) return;
        const int64_t now = (int64_t)GetTickCount64();
        __atomic_store_n(&h->apoTick, now, __ATOMIC_RELAXED);

        // голос глушим ДО подмешивания звуков (галочка «Голос в эфир» выключена или «глушить, пока играет звук»)
        const bool writerAlive = now - dz::load64(&h->writerTick) <= 1000;
        if (writerAlive && (dz::load32(&h->flags) & dz::FLAG_MUTE_MIC)) {
            for (size_t i = 0; i < samples; i++) dst[i] = 0.0f;
            op->u32BufferFlags = BUFFER_VALID_;
        }

        bool mute = false;
        if (reader_.Mix(h, feed_.Data(), dst, frames, channels_, rate_, now, mute)) {
            dz::SoftClip(dst, samples);
            op->u32BufferFlags = BUFFER_VALID_;
            // диагностика для DazzlePad: сколько блоков подмешано и пик на выходе модуля
            float peak = 0.0f;
            for (size_t i = 0; i < samples; i++) { float a = dst[i] < 0 ? -dst[i] : dst[i]; if (a > peak) peak = a; }
            __atomic_add_fetch(&h->reserved[0], 1u, __ATOMIC_RELAXED);
            uint32_t bits; memcpy(&bits, &peak, 4);
            __atomic_store_n(&h->reserved[1], bits, __ATOMIC_RELAXED);
        }
    }

    UINT32 STDMETHODCALLTYPE CalcInputFrames(UINT32 n) override { return n; }
    UINT32 STDMETHODCALLTYPE CalcOutputFrames(UINT32 n) override { return n; }

    // ---- IAudioSystemEffects2
    STDMETHODIMP GetEffectsList(LPGUID* ids, UINT* count, HANDLE) override
    {
        if (!ids || !count) return E_POINTER;
        if (Often(&c_misc)) Log("GetEffectsList");
        *ids = nullptr;
        *count = 0;
        return S_OK;
    }

    // ---- IAudioSystemEffects3 (Windows 11): управляемых эффектов у нас нет
    STDMETHODIMP GetControllableSystemEffectsList(AUDIO_SYSTEMEFFECT_** effects, UINT* n, HANDLE) override
    {
        if (!effects || !n) return E_POINTER;
        if (Often(&c_misc)) Log("GetControllableSystemEffectsList");
        *effects = nullptr;
        *n = 0;
        return S_OK;
    }
    STDMETHODIMP SetAudioSystemEffectState(GUID, int) override { return E_NOTFOUND_; }

    static APO_REG_PROPERTIES_ RegProps()
    {
        APO_REG_PROPERTIES_ p{};
        p.clsid = CLSID_DazzleApo;
        p.Flags = APO_FLAG_DEFAULT_;
        wcscpy(p.szFriendlyName, L"DazzlePad Mic Feed");
        wcscpy(p.szCopyrightInfo, L"DazzlePad");
        p.u32MajorVersion = 1;
        p.u32MinorVersion = 0;
        p.u32MinInputConnections = 1;
        p.u32MaxInputConnections = 1;
        p.u32MinOutputConnections = 1;
        p.u32MaxOutputConnections = 1;
        p.u32MaxInstances = 0xFFFFFFFF;
        p.u32NumAPOInterfaces = 1;
        p.iidAPOInterfaceList[0] = IID_IAudioProcessingObject_;
        return p;
    }

private:
    HRESULT CheckFormat(IAudioMediaType_* opposite, IAudioMediaType_* req, IAudioMediaType_** supported)
    {
        if (!req || !supported) return E_POINTER;
        *supported = nullptr;
        UNCOMPRESSEDAUDIOFORMAT_ f{};
        if (FAILED(req->GetUncompressedAudioFormat(&f))) return APOERR_FORMAT_NOT_SUPPORTED_;
        if (!IsEqualGUID(f.guidFormatType, SUBTYPE_IEEE_FLOAT_) || f.dwBytesPerSampleContainer != 4) return APOERR_FORMAT_NOT_SUPPORTED_;
        if (opposite) {
            UNCOMPRESSEDAUDIOFORMAT_ o{};
            if (SUCCEEDED(opposite->GetUncompressedAudioFormat(&o)) &&
                (o.dwSamplesPerFrame != f.dwSamplesPerFrame || o.fFramesPerSecond != f.fFramesPerSecond)) {
                // вход и выход должны совпадать (обработка «на месте»): предлагаем противоположный формат
                opposite->AddRef();
                *supported = opposite;
                return S_FALSE;
            }
        }
        req->AddRef();
        *supported = req;
        return S_OK;
    }

    bool initialized_ = false, locked_ = false, isFloat_ = false;
    UINT32 channels_ = 1;
    float rate_ = 48000.0f;
    Feed feed_;
    dz::Reader reader_;
};

// ----------------------------------------------------------------------------- фабрика
class Factory final : public IClassFactory {
public:
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IClassFactory) { *ppv = static_cast<IClassFactory*>(this); AddRef(); return S_OK; }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return 2; }
    STDMETHODIMP_(ULONG) Release() override { return 1; }
    STDMETHODIMP CreateInstance(IUnknown* outer, REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        char g[40];
        if (outer && riid != IID_IUnknown) { Log("CreateInstance: агрегация с %s — нельзя", Guid(riid, g)); return CLASS_E_NOAGGREGATION; }
        auto* o = new (std::nothrow) DazzleApo(outer);
        if (!o) return E_OUTOFMEMORY;
        HRESULT hr = o->NonDelegatingQI(riid, ppv);
        o->inner_.Release();
        if (Often(&c_create)) Log("CreateInstance %s%s -> 0x%08lX", Guid(riid, g), outer ? " (агрегация)" : "", (unsigned long)hr);
        return hr;
    }
    STDMETHODIMP LockServer(BOOL lock) override
    {
        if (lock) InterlockedIncrement(&g_locks); else InterlockedDecrement(&g_locks);
        return S_OK;
    }
};
static Factory g_factory;

extern "C" {

BOOL WINAPI DllMain(HINSTANCE h, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH) {
        g_module = h;
        DisableThreadLibraryCalls(h);
    }
    return TRUE;
}

STDAPI DllGetClassObject(REFCLSID clsid, REFIID riid, void** ppv)
{
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    char g[40];
    if (!IsEqualCLSID(clsid, CLSID_DazzleApo)) { Log("DllGetClassObject: чужой CLSID %s", Guid(clsid, g)); return CLASS_E_CLASSNOTAVAILABLE; }
    LogProcessOnce();
    HRESULT hr = g_factory.QueryInterface(riid, ppv);
    if (Often(&c_getclass)) Log("DllGetClassObject %s -> 0x%08lX", Guid(riid, g), (unsigned long)hr);
    return hr;
}

STDAPI DllCanUnloadNow()
{
    return (g_objects == 0 && g_locks == 0) ? S_OK : S_FALSE;
}

} // extern "C"
