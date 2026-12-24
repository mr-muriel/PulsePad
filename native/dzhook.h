// Ядро перехватчика микрофона (DazzleHook): разбор формата потока WASAPI и подмешивание звука
// DazzlePad в блок, который приложение (Discord, игра) получает из IAudioCaptureClient::GetBuffer.
// Без зависимостей от Windows — проверяется тестом test_hook.cpp на любой ОС.
#pragma once
#include "dzcore.h"
#include <cstdint>
#include <cstring>
#include <vector>

namespace dz {

enum class Sample : uint8_t { Unknown, F32, I16, I24, I32 };

struct StreamFormat {
    Sample kind = Sample::Unknown;
    uint32_t channels = 0;
    uint32_t rate = 0;
    uint32_t blockAlign = 0;   // байт на кадр
    bool Valid() const { return kind != Sample::Unknown && channels > 0 && channels <= 32 && rate >= 1000 && blockAlign > 0; }
};

inline uint16_t rd16(const uint8_t* p) { return uint16_t(p[0] | (p[1] << 8)); }
inline uint32_t rd32(const uint8_t* p) { return uint32_t(p[0]) | (uint32_t(p[1]) << 8) | (uint32_t(p[2]) << 16) | (uint32_t(p[3]) << 24); }

/// Разбор WAVEFORMATEX / WAVEFORMATEXTENSIBLE (байты как в памяти Windows, little-endian).
inline StreamFormat ParseWaveFormat(const uint8_t* w)
{
    StreamFormat f;
    if (!w) return f;
    uint16_t tag = rd16(w + 0);
    f.channels = rd16(w + 2);
    f.rate = rd32(w + 4);
    f.blockAlign = rd16(w + 12);
    uint16_t bits = rd16(w + 14);
    uint16_t cb = rd16(w + 16);
    if (tag == 0xFFFE && cb >= 22) tag = rd16(w + 24);   // WAVE_FORMAT_EXTENSIBLE: первые 2 байта SubFormat — код формата
    uint32_t container = f.channels ? f.blockAlign / f.channels : 0;
    if (tag == 3 && bits == 32 && container == 4) f.kind = Sample::F32;
    else if (tag == 1 && container == 2) f.kind = Sample::I16;
    else if (tag == 1 && container == 3) f.kind = Sample::I24;
    else if (tag == 1 && container == 4) f.kind = Sample::I32;
    return f;
}

inline void ToFloat(const uint8_t* src, float* dst, uint32_t frames, const StreamFormat& f)
{
    const size_t n = size_t(frames) * f.channels;
    switch (f.kind) {
    case Sample::F32: std::memcpy(dst, src, n * 4); break;
    case Sample::I16:
        for (size_t i = 0; i < n; i++) dst[i] = float(int16_t(rd16(src + 2 * i))) / 32768.0f;
        break;
    case Sample::I24:
        for (size_t i = 0; i < n; i++) {
            const uint8_t* p = src + 3 * i;
            int32_t v = int32_t(uint32_t(p[0]) << 8 | uint32_t(p[1]) << 16 | uint32_t(p[2]) << 24) >> 8;
            dst[i] = float(v) / 8388608.0f;
        }
        break;
    case Sample::I32:
        for (size_t i = 0; i < n; i++) dst[i] = float(double(int32_t(rd32(src + 4 * i))) / 2147483648.0);
        break;
    default: break;
    }
}

inline void FromFloat(const float* src, uint8_t* dst, uint32_t frames, const StreamFormat& f)
{
    const size_t n = size_t(frames) * f.channels;
    switch (f.kind) {
    case Sample::F32: std::memcpy(dst, src, n * 4); break;
    case Sample::I16:
        for (size_t i = 0; i < n; i++) {
            float x = src[i] * 32767.0f;
            int32_t v = int32_t(x >= 0 ? x + 0.5f : x - 0.5f);
            if (v > 32767) v = 32767; else if (v < -32768) v = -32768;
            dst[2 * i] = uint8_t(v); dst[2 * i + 1] = uint8_t(v >> 8);
        }
        break;
    case Sample::I24:
        for (size_t i = 0; i < n; i++) {
            double x = double(src[i]) * 8388607.0;
            int32_t v = int32_t(x >= 0 ? x + 0.5 : x - 0.5);
            if (v > 8388607) v = 8388607; else if (v < -8388608) v = -8388608;
            uint8_t* p = dst + 3 * i;
            p[0] = uint8_t(v); p[1] = uint8_t(v >> 8); p[2] = uint8_t(v >> 16);
        }
        break;
    case Sample::I32:
        for (size_t i = 0; i < n; i++) {
            double x = double(src[i]) * 2147483647.0;
            if (x > 2147483647.0) x = 2147483647.0; else if (x < -2147483648.0) x = -2147483648.0;
            int32_t v = int32_t(x);
            uint8_t* p = dst + 4 * i;
            p[0] = uint8_t(v); p[1] = uint8_t(v >> 8); p[2] = uint8_t(v >> 16); p[3] = uint8_t(uint32_t(v) >> 24);
        }
        break;
    default: break;
    }
}

constexpr uint32_t BUFFERFLAGS_SILENT = 0x2;   // AUDCLNT_BUFFERFLAGS_SILENT

/// Один захватываемый поток приложения. Process() вызывается из перехваченного GetBuffer:
/// src — данные микрофона от Windows, на выходе — указатель на наш буфер с подмешанным звуком
/// (или src, если ничего делать не нужно). Буфер живёт до следующего вызова.
class HookStream {
public:
    explicit HookStream(const StreamFormat& f) : fmt_(f) {}
    const StreamFormat& Format() const { return fmt_; }

    const uint8_t* Process(Header* h, const float* feed, const uint8_t* src, uint32_t frames, uint32_t& flags, int64_t nowMs,
                           bool& mixedOut, float& peakOut)
    {
        mixedOut = false;
        peakOut = 0;
        if (!fmt_.Valid() || frames == 0 || !src || !HeaderValid(h)) return src;
        const int64_t wt = load64(&h->writerTick);
        if (nowMs - wt > 1000 || wt - nowMs > 1000) { reader_.Reset(); return src; }   // DazzlePad не пишет

        const size_t n = size_t(frames) * fmt_.channels;
        if (tmp_.size() < n) tmp_.resize(n);
        if (out_.size() < size_t(frames) * fmt_.blockAlign) out_.resize(size_t(frames) * fmt_.blockAlign);

        const bool mute = (load32(&h->flags) & FLAG_MUTE_MIC) != 0;
        if (mute || (flags & BUFFERFLAGS_SILENT)) std::fill(tmp_.begin(), tmp_.begin() + n, 0.0f);
        else ToFloat(src, tmp_.data(), frames, fmt_);

        bool muteUnused = false;
        bool mixed = reader_.Mix(h, feed, tmp_.data(), frames, fmt_.channels, double(fmt_.rate), nowMs, muteUnused);
        if (!mixed && !mute) return src;   // звука нет и глушить не надо — отдаём как есть

        SoftClip(tmp_.data(), n);
        float peak = 0;
        for (size_t i = 0; i < n; i++) { float a = tmp_[i] < 0 ? -tmp_[i] : tmp_[i]; if (a > peak) peak = a; }
        FromFloat(tmp_.data(), out_.data(), frames, fmt_);
        if (mixed) flags &= ~BUFFERFLAGS_SILENT;
        else flags |= BUFFERFLAGS_SILENT;      // заглушили голос, а звуков нет — честная тишина
        mixedOut = mixed;
        peakOut = peak;
        return out_.data();
    }

private:
    StreamFormat fmt_;
    Reader reader_;
    std::vector<float> tmp_;
    std::vector<uint8_t> out_;
};

// Таблица маршрутов ("Local\\DazzlePad.Route.v1"): процессы, в которые звук сейчас подмешивать не надо.
// Отдельная от общей памяти со звуком, поэтому старые и новые версии программы и модуля совместимы между собой.
constexpr uint32_t ROUTE_MAGIC = 0x54525A44u;   // "DZRT"
constexpr uint32_t ROUTE_MAX = 1022;
struct RouteTable {
    uint32_t magic;
    uint32_t count;
    uint32_t pids[ROUTE_MAX];
};
static_assert(sizeof(RouteTable) == 4096, "RouteTable must be 4 KB");

inline bool RouteMuted(const RouteTable* t, uint32_t pid)
{
    if (!t || load32(&t->magic) != ROUTE_MAGIC) return false;
    uint32_t n = load32(&t->count);
    if (n > ROUTE_MAX) return false;
    for (uint32_t i = 0; i < n; i++) if (load32(&t->pids[i]) == pid) return true;
    return false;
}

} // namespace dz
