// DazzlePad — ядро подмешивания звука в микрофон.
// Платформонезависимо: используется модулем APO (Windows) и тестами (любая ОС).
//
// Протокол общей памяти (файл C:\ProgramData\DazzlePad\micfeed.v1, отображаемый в память):
//   [0..63]   Header
//   [64..]    float data[CAPACITY * 2]  — стерео 48 кГц, кольцо
// Писатель — DazzlePad (один). Читатели — экземпляры APO (по одному на микрофон/поток), каждый
// со своей позицией: буфер «широковещательный», читатели ничего не отнимают друг у друга.
#pragma once
#include <cstdint>
#include <cstddef>
#include <cmath>

namespace dz {

constexpr uint32_t MAGIC = 0x46505A44u;      // "DZPF"
constexpr uint32_t VERSION = 1;
constexpr uint32_t RATE = 48000;
constexpr uint32_t CHANNELS = 2;
constexpr uint32_t CAPACITY = 32768;         // кадров (степень двойки), ~0.68 с
constexpr uint32_t HEADER_SIZE = 64;
constexpr size_t FILE_SIZE = HEADER_SIZE + size_t(CAPACITY) * CHANNELS * sizeof(float);

constexpr uint32_t FLAG_MUTE_MIC = 1;        // заглушить голос (галочка «Голос в эфир» выключена / играет звук)

struct Header {
    uint32_t magic;          // 0
    uint32_t version;        // 4
    uint32_t sampleRate;     // 8
    uint32_t channels;       // 12
    uint32_t capacity;       // 16
    uint32_t flags;          // 20
    int64_t  writePos;       // 24  всего записано кадров (монотонно)
    int64_t  writerTick;     // 32  мс (GetTickCount64) последней записи
    int64_t  apoTick;        // 40  мс последней обработки любым экземпляром APO
    int32_t  apoInstances;   // 48  сколько экземпляров APO сейчас работает
    float    gain;           // 52
    uint32_t reserved[2];    // 56
};
static_assert(sizeof(Header) == HEADER_SIZE, "Header must be 64 bytes");
static_assert(offsetof(Header, writePos) == 24, "layout");
static_assert(offsetof(Header, writerTick) == 32, "layout");
static_assert(offsetof(Header, apoTick) == 40, "layout");
static_assert(offsetof(Header, apoInstances) == 48, "layout");
static_assert(offsetof(Header, gain) == 52, "layout");

inline int64_t load64(const int64_t* p) { return __atomic_load_n(p, __ATOMIC_ACQUIRE); }
inline uint32_t load32(const uint32_t* p) { return __atomic_load_n(p, __ATOMIC_ACQUIRE); }
inline void store64(int64_t* p, int64_t v) { __atomic_store_n(p, v, __ATOMIC_RELEASE); }

inline bool HeaderValid(const Header* h) {
    return h && load32(&h->magic) == MAGIC && h->version == VERSION && h->capacity == CAPACITY
        && h->channels == CHANNELS && h->sampleRate == RATE;
}

/// Читатель одного экземпляра APO.
class Reader {
public:
    // Целевая задержка и предел отставания (в кадрах 48 кГц).
    static constexpr int64_t TARGET = RATE * 80 / 1000;   // 80 мс — запас на подвисания DazzlePad (сборка мусора, ноутбук на батарее)
    static constexpr int64_t MAX_LAG = RATE * 300 / 1000;  // 300 мс — дальше догоняем

    void Reset() { synced_ = false; starving_ = false; frac_ = 0; }

    /// Подмешивает звук DazzlePad в буфер микрофона out (float, interleaved, channels каналов, outRate Гц).
    /// muteMic — выставляется, если голос нужно заглушить (вызывающий обнуляет вход ДО вызова Mix).
    /// Возвращает true, если что-то подмешано.
    bool Mix(Header* h, const float* data, float* out, uint32_t frames, uint32_t channels,
             double outRate, int64_t nowMs, bool& muteMic)
    {
        muteMic = false;
        if (!HeaderValid(h) || frames == 0 || channels == 0 || !(outRate > 1000)) { synced_ = false; return false; }
        int64_t wt = load64(&h->writerTick);
        if (nowMs - wt > 1000 || wt - nowMs > 1000) { synced_ = false; return false; }   // DazzlePad не пишет
        muteMic = (load32(&h->flags) & FLAG_MUTE_MIC) != 0;

        const int64_t wp = load64(&h->writePos);
        const double step = double(RATE) / outRate;   // кадров источника на кадр микрофона

        if (!synced_ || wp < readPos_ || wp - readPos_ > int64_t(CAPACITY) - 4096) {
            readPos_ = wp > TARGET ? wp - TARGET : 0;
            frac_ = 0;
            synced_ = true;
        }
        int64_t avail = wp - readPos_;
        if (avail > MAX_LAG) {                          // отстали (часы микрофона медленнее) — догоняем
            readPos_ = wp - TARGET;
            frac_ = 0;
            avail = TARGET;
        }
        const double needD = frac_ + frames * step;
        const int64_t need = int64_t(std::ceil(needD)) + 1;
        // не хватило — ждём, пока снова наберётся хотя бы половина запаса: одна пауза вместо дробных заиканий
        if (avail < need || (starving_ && avail < need + TARGET / 2)) { starving_ = true; return false; }
        starving_ = false;

        float g = h->gain;
        if (!(g > 0.0f && g < 8.0f)) g = 1.0f;
        const uint32_t mask = CAPACITY - 1;
        for (uint32_t i = 0; i < frames; i++) {
            const double p = frac_ + i * step;
            const int64_t ip = int64_t(p);
            const float f = float(p - double(ip));
            const uint32_t i0 = uint32_t((readPos_ + ip) & mask), i1 = uint32_t((readPos_ + ip + 1) & mask);
            const float l = (data[2 * i0] + (data[2 * i1] - data[2 * i0]) * f) * g;
            const float r = (data[2 * i0 + 1] + (data[2 * i1 + 1] - data[2 * i0 + 1]) * f) * g;
            float* o = out + size_t(i) * channels;
            if (channels == 1) {
                o[0] += 0.5f * (l + r);
            } else {
                o[0] += l;
                o[1] += r;
                for (uint32_t c = 2; c < channels; c++) o[c] += 0.5f * (l + r);
            }
        }
        const int64_t adv = int64_t(needD);
        frac_ = needD - double(adv);
        readPos_ += adv;
        return true;
    }

    int64_t ReadPos() const { return readPos_; }

private:
    bool synced_ = false;
    bool starving_ = false;
    int64_t readPos_ = 0;
    double frac_ = 0;
};

/// Мягкое ограничение, чтобы сумма голоса и звука не хрипела.
inline void SoftClip(float* buf, size_t n) {
    for (size_t i = 0; i < n; i++) {
        float x = buf[i];
        if (x > 1.0f) buf[i] = 1.0f;
        else if (x < -1.0f) buf[i] = -1.0f;
    }
}

} // namespace dz
