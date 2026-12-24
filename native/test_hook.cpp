// Тест ядра перехватчика: g++ -std=c++17 -O2 test_hook.cpp -o test_hook && ./test_hook
#include "dzhook.h"
#include <cstdio>
#include <cmath>
#include <vector>

static int fails = 0;
#define CHECK(c, msg) do { if (!(c)) { printf("FAIL: %s\n", msg); fails++; } } while (0)

struct Shared {
    std::vector<unsigned char> mem = std::vector<unsigned char>(dz::FILE_SIZE, 0);
    dz::Header* h() { return (dz::Header*)mem.data(); }
    float* data() { return (float*)(mem.data() + dz::HEADER_SIZE); }
    Shared() { auto* x = h(); x->version = dz::VERSION; x->sampleRate = dz::RATE; x->channels = 2; x->capacity = dz::CAPACITY; x->gain = 1; x->magic = dz::MAGIC; }
    double phase = 0;
    void write(int frames, int64_t now, float amp = 0.5f) {
        int64_t wp = h()->writePos;
        for (int i = 0; i < frames; i++) {
            float v = amp * float(std::sin(phase)); phase += 2 * M_PI * 440 / 48000;
            uint32_t idx = uint32_t((wp + i) & (dz::CAPACITY - 1));
            data()[2 * idx] = v; data()[2 * idx + 1] = v;
        }
        dz::store64(&h()->writePos, wp + frames);
        dz::store64(&h()->writerTick, now);
    }
};

static std::vector<uint8_t> Wfx(uint16_t tag, uint16_t ch, uint32_t rate, uint16_t bits, bool ext, uint16_t sub = 0)
{
    std::vector<uint8_t> w(ext ? 40 : 18, 0);
    auto w16 = [&](int o, uint16_t v) { w[o] = uint8_t(v); w[o + 1] = uint8_t(v >> 8); };
    auto w32 = [&](int o, uint32_t v) { for (int i = 0; i < 4; i++) w[o + i] = uint8_t(v >> (8 * i)); };
    uint16_t block = uint16_t(ch * bits / 8);
    w16(0, ext ? 0xFFFE : tag); w16(2, ch); w32(4, rate); w32(8, rate * block); w16(12, block); w16(14, bits); w16(16, ext ? 22 : 0);
    if (ext) { w16(18, bits); w32(20, 3); w16(24, sub); w16(26, 0); w16(28, 0x10); }
    return w;
}

// одна «сессия»: 3 секунды блоков по 10 мс; микрофон — тихий постоянный шум 0.01
static void Run(const char* name, const std::vector<uint8_t>& wfx, dz::Sample expect)
{
    dz::StreamFormat f = dz::ParseWaveFormat(wfx.data());
    CHECK(f.kind == expect, name);
    if (f.kind != expect) return;
    Shared s; dz::HookStream st(f);
    int mixedBlocks = 0, total = 0; float maxPeak = 0; bool silentOk = true, passOk = true, muteOk = true;
    uint32_t blockFrames = f.rate / 100;
    std::vector<uint8_t> mic(size_t(blockFrames) * f.blockAlign);
    std::vector<float> micF(size_t(blockFrames) * f.channels, 0.01f);
    dz::FromFloat(micF.data(), mic.data(), blockFrames, f);
    std::vector<float> back(micF.size());
    for (int ms = 0; ms < 3000; ms += 10) {
        s.write(480, ms);
        uint32_t flags = 0; bool mixed; float peak;
        const uint8_t* out = st.Process(s.h(), s.data(), mic.data(), blockFrames, flags, ms, mixed, peak);
        total++;
        if (mixed) { mixedBlocks++; if (peak > maxPeak) maxPeak = peak; }
        if (mixed && out == mic.data()) passOk = false;
        if (ms == 2000) {   // тишина от Windows: звук должен пройти и снять флаг SILENT
            s.write(480, ms);
            uint32_t fl = dz::BUFFERFLAGS_SILENT;
            st.Process(s.h(), s.data(), mic.data(), blockFrames, fl, ms, mixed, peak);
            silentOk = mixed && !(fl & dz::BUFFERFLAGS_SILENT);
        }
    }
    // голос глушим, звуков нет (писатель жив, но пишет нули)
    s.h()->flags = dz::FLAG_MUTE_MIC;
    for (int ms = 3000; ms < 3200; ms += 10) {
        s.write(480, ms, 0.0f);
        uint32_t flags = 0; bool mixed; float peak;
        const uint8_t* out = st.Process(s.h(), s.data(), mic.data(), blockFrames, flags, ms, mixed, peak);
        dz::ToFloat(out, back.data(), blockFrames, f);
        if (ms >= 3100) for (float v : back) if (std::fabs(v) > 1e-3f) muteOk = false;   // после 50 мс буфера — только нули
    }
    s.h()->flags = 0;
    // писатель умер — поток отдаётся как есть
    uint32_t flags = 0; bool mixed; float peak;
    const uint8_t* out = st.Process(s.h(), s.data(), mic.data(), blockFrames, flags, 9000, mixed, peak);
    bool deadOk = out == mic.data() && !mixed;
    printf("%-24s ch=%u rate=%u: mixed %d/%d, peak %.3f, silent %s, mute %s, dead %s\n", name, f.channels, f.rate, mixedBlocks, total,
           maxPeak, silentOk ? "ok" : "BAD", muteOk ? "ok" : "BAD", deadOk ? "ok" : "BAD");
    CHECK(mixedBlocks >= total - 8, "mixes almost every block (after short warm-up)");
    CHECK(maxPeak > 0.45f && maxPeak < 0.6f, "peak ~ 0.5 + mic");
    CHECK(passOk && silentOk && muteOk && deadOk, "flags/mute/dead");
}

int main()
{
    Run("float32 stereo 48k", Wfx(3, 2, 48000, 32, false), dz::Sample::F32);
    Run("ext float 2ch 192k", Wfx(0, 2, 192000, 32, true, 3), dz::Sample::F32);
    Run("pcm16 mono 44.1k", Wfx(1, 1, 44100, 16, false), dz::Sample::I16);
    Run("ext pcm24 2ch 96k", Wfx(0, 2, 96000, 24, true, 1), dz::Sample::I24);
    Run("pcm32 1ch 16k", Wfx(1, 1, 16000, 32, false), dz::Sample::I32);
    Run("ext float 6ch 48k", Wfx(0, 6, 48000, 32, true, 3), dz::Sample::F32);
    // round trip точности
    dz::StreamFormat f16 = dz::ParseWaveFormat(Wfx(1, 1, 48000, 16, false).data());
    float in[3] = {0.5f, -0.25f, 1.5f}; uint8_t b[6]; float o[3];
    dz::FromFloat(in, b, 3, f16); dz::ToFloat(b, o, 3, f16);
    CHECK(std::fabs(o[0] - 0.5f) < 1e-3 && std::fabs(o[1] + 0.25f) < 1e-3 && o[2] > 0.99f, "pcm16 round trip + clamp");
    {   // таблица маршрутов: чужая или испорченная не должна глушить звук
        static dz::RouteTable t{};
        t.count = 1; t.pids[0] = 7;
        bool ok = !dz::RouteMuted(nullptr, 7) && !dz::RouteMuted(&t, 7);   // нет таблицы, нет подписи
        t.magic = dz::ROUTE_MAGIC;
        ok = ok && dz::RouteMuted(&t, 7) && !dz::RouteMuted(&t, 8);
        t.count = dz::ROUTE_MAX + 1;
        ok = ok && !dz::RouteMuted(&t, 7);
        printf("routes %s\n", ok ? "ok" : "FAIL");
        if (!ok) return 1;
    }
    printf(fails ? "HOOK FAILED (%d)\n" : "HOOK OK\n", fails);
    return fails ? 1 : 0;
}
