// Тест ядра модуля микрофона (запускается на любой ОС):  g++ -std=c++17 -O2 test_core.cpp -o test_core && ./test_core [feed.bin]
#include "dzcore.h"
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <vector>
#include <cmath>
#include <fstream>

static int fails = 0;
#define CHECK(c, msg) do { if (!(c)) { printf("FAIL: %s\n", msg); fails++; } } while (0)

struct Shared {
    std::vector<unsigned char> mem = std::vector<unsigned char>(dz::FILE_SIZE, 0);
    dz::Header* h() { return (dz::Header*)mem.data(); }
    float* data() { return (float*)(mem.data() + dz::HEADER_SIZE); }
    void init() {
        auto* x = h();
        x->version = dz::VERSION; x->sampleRate = dz::RATE; x->channels = 2; x->capacity = dz::CAPACITY; x->gain = 1; x->magic = dz::MAGIC;
    }
    // писатель (как MicFeed.Write в C#)
    void write(const float* st, int frames, int64_t now) {
        int64_t wp = h()->writePos;
        for (int i = 0; i < frames; i++) {
            uint32_t idx = uint32_t((wp + i) & (dz::CAPACITY - 1));
            data()[2 * idx] = st[2 * i];
            data()[2 * idx + 1] = st[2 * i + 1];
        }
        dz::store64(&h()->writePos, wp + frames);
        dz::store64(&h()->writerTick, now);
    }
};

// Симуляция: писатель на частоте writerRate (кадров/с «по часам ПК») пишет синус 440 Гц кусками по 5 мс,
// читатель — микрофон на outRate Гц, блоки по 10 мс. Возвращает выход читателя (моно-канал 0).
static std::vector<float> Simulate(Shared& s, dz::Reader& r, double outRate, uint32_t ch, double writerRate, int seconds,
                                   int& mixedBlocks, int& totalBlocks, int stopWriterAtMs = -1)
{
    std::vector<float> out;
    double phase = 0, writeDebt = 0;
    const double freq = 440;
    std::vector<float> chunk;
    double outFramesDebt = 0;
    for (int ms = 0; ms < seconds * 1000; ms++) {
        // писатель: каждые 5 мс
        if (ms % 5 == 0 && (stopWriterAtMs < 0 || ms < stopWriterAtMs)) {
            writeDebt += writerRate * 0.005;
            int n = int(writeDebt);
            writeDebt -= n;
            chunk.assign(size_t(n) * 2, 0);
            for (int i = 0; i < n; i++) {
                float v = 0.5f * float(std::sin(phase));
                phase += 2 * M_PI * freq / dz::RATE;   // писатель всегда «думает», что пишет 48 кГц
                chunk[2 * i] = v;
                chunk[2 * i + 1] = v;
            }
            s.write(chunk.data(), n, ms);
        }
        // читатель: каждые 10 мс
        if (ms % 10 == 9) {
            outFramesDebt += outRate * 0.010;
            uint32_t n = uint32_t(outFramesDebt);
            outFramesDebt -= n;
            std::vector<float> buf(size_t(n) * ch, 0.0f);
            bool mute = false;
            totalBlocks++;
            if (r.Mix(s.h(), s.data(), buf.data(), n, ch, outRate, ms, mute)) mixedBlocks++;
            for (uint32_t i = 0; i < n; i++) out.push_back(buf[size_t(i) * ch]);
        }
    }
    return out;
}

static double MaxJump(const std::vector<float>& v, size_t from) {
    double m = 0;
    for (size_t i = from + 1; i < v.size(); i++) m = std::max(m, (double)std::fabs(v[i] - v[i - 1]));
    return m;
}

static double Freq(const std::vector<float>& v, size_t from, double rate) {
    int zc = 0;
    for (size_t i = from + 1; i < v.size(); i++) if ((v[i - 1] < 0) != (v[i] < 0)) zc++;
    return zc / 2.0 / ((v.size() - from) / rate);
}

int main(int argc, char** argv)
{
    // ---- 1. перекрёстная проверка файла, записанного C# (MicFeed)
    if (argc > 1) {
        std::ifstream f(argv[1], std::ios::binary);
        std::vector<unsigned char> mem((std::istreambuf_iterator<char>(f)), {});
        CHECK(mem.size() == dz::FILE_SIZE, "C# file size == FILE_SIZE");
        if (mem.size() == dz::FILE_SIZE) {
            auto* h = (dz::Header*)mem.data();
            const float* d = (const float*)(mem.data() + dz::HEADER_SIZE);
            CHECK(dz::HeaderValid(h), "C# header valid");
            CHECK(h->writePos == 1000, "C# writePos == 1000");
            CHECK(h->flags == dz::FLAG_MUTE_MIC, "C# mute flag");
            CHECK(h->writerTick != 0, "C# writerTick set");
            CHECK(std::fabs(h->gain - 1.0f) < 1e-6, "C# gain 1");
            bool ok = true;
            for (int i = 0; i < 1000; i++) ok &= d[2 * i] == i / 1000.0f && d[2 * i + 1] == -i / 1000.0f;
            CHECK(ok, "C# sample data layout");
            printf("C# <-> C++ layout: magic=%08X writePos=%lld flags=%u  %s\n", h->magic, (long long)h->writePos, h->flags, ok ? "OK" : "BAD");
        }
    }

    // ---- 2. микрофон 44.1 кГц моно, часы совпадают
    {
        Shared s; s.init(); dz::Reader r; int mixed = 0, total = 0;
        auto out = Simulate(s, r, 44100, 1, 48000, 5, mixed, total);
        size_t warm = 44100 / 2;
        double jump = MaxJump(out, warm), fr = Freq(out, warm, 44100);
        printf("44.1k mono:  mixed %d/%d blocks, freq %.1f Hz, max jump %.4f\n", mixed, total, fr, jump);
        CHECK(mixed >= total - 6, "44.1k: mixes almost every block");
        CHECK(std::fabs(fr - 440) < 3, "44.1k: frequency preserved (resampling)");
        CHECK(jump < 0.04, "44.1k: no clicks/discontinuities");
    }

    // ---- 2b. 192 кГц стерео (как у ROG CARNYX)
    {
        Shared s; s.init(); dz::Reader r; int mixed = 0, total = 0;
        auto out = Simulate(s, r, 192000, 2, 48000, 5, mixed, total);
        printf("192k stereo: mixed %d/%d blocks\n", mixed, total);
        CHECK(mixed >= total - 6, "192k: mixes almost every block");
    }

    // ---- 3. два микрофона сразу (48 кГц стерео и 16 кГц моно) читают одно и то же, не мешая друг другу
    {
        Shared s; s.init(); dz::Reader a, b;
        int ma = 0, ta = 0, mb = 0, tb = 0;
        std::vector<float> outA, outB;
        double phase = 0;
        std::vector<float> chunk(240 * 2);
        for (int ms = 0; ms < 3000; ms++) {
            if (ms % 5 == 0) {
                for (int i = 0; i < 240; i++) { float v = 0.5f * float(std::sin(phase)); phase += 2 * M_PI * 440 / 48000; chunk[2 * i] = v; chunk[2 * i + 1] = v; }
                s.write(chunk.data(), 240, ms);
            }
            if (ms % 10 == 9) {
                bool m;
                std::vector<float> ba(480 * 2, 0.f), bb(160, 0.f);
                ta++; tb++;
                if (a.Mix(s.h(), s.data(), ba.data(), 480, 2, 48000, ms, m)) ma++;
                if (b.Mix(s.h(), s.data(), bb.data(), 160, 1, 16000, ms, m)) mb++;
                for (int i = 0; i < 480; i++) outA.push_back(ba[2 * i]);
                for (int i = 0; i < 160; i++) outB.push_back(bb[i]);
            }
        }
        double fa = Freq(outA, 24000, 48000), fb = Freq(outB, 8000, 16000);
        printf("two mics:    A %d/%d %.1f Hz, B %d/%d %.1f Hz, jumps %.4f / %.4f\n", ma, ta, fa, mb, tb, fb, MaxJump(outA, 24000), MaxJump(outB, 8000));
        CHECK(ma >= ta - 6 && mb >= tb - 6, "two mics: both get audio");
        CHECK(std::fabs(fa - 440) < 3 && std::fabs(fb - 440) < 3, "two mics: both correct frequency");
        CHECK(MaxJump(outA, 24000) < 0.04 && MaxJump(outB, 8000) < 0.12, "two mics: continuous");
    }

    // ---- 4. часы расходятся (ПК пишет на 0.3% быстрее, чем микрофон забирает) — 60 с без переполнения
    {
        Shared s; s.init(); dz::Reader r; int mixed = 0, total = 0;
        auto out = Simulate(s, r, 48000, 2, 48000 * 1.003, 60, mixed, total);
        int resyncs = 0;
        // скачок позиции даёт разрыв синуса — считаем крупные скачки
        for (size_t i = 24001; i < out.size(); i++) if (std::fabs(out[i] - out[i - 1]) > 0.05) resyncs++;
        printf("drift +0.3%%: mixed %d/%d, catch-ups %d over 60 s\n", mixed, total, resyncs);
        CHECK(mixed >= total - 10, "drift fast: still mixing");
        CHECK(resyncs <= 30, "drift fast: rare catch-ups");
    }
    {
        Shared s; s.init(); dz::Reader r; int mixed = 0, total = 0;
        Simulate(s, r, 48000, 2, 48000 * 0.997, 60, mixed, total);
        printf("drift -0.3%%: mixed %d/%d\n", mixed, total);
        CHECK(mixed >= total * 0.95, "drift slow: mostly mixing (short waits only)");
    }

    // ---- 5. DazzlePad закрылся — через секунду модуль перестаёт подмешивать (микрофон как есть)
    {
        Shared s; s.init(); dz::Reader r; int mixed = 0, total = 0;
        auto out = Simulate(s, r, 48000, 1, 48000, 4, mixed, total, 1500);
        double tailMax = 0;
        for (size_t i = out.size() - 48000; i < out.size(); i++) tailMax = std::max(tailMax, (double)std::fabs(out[i]));
        printf("writer stops: mixed %d/%d, tail level %.4f\n", mixed, total, tailMax);
        CHECK(tailMax == 0, "writer stopped: no more mixing");
    }

    // ---- 6. мусор в заголовке — ничего не делаем
    {
        Shared s; dz::Reader r; bool m;
        std::vector<float> buf(480, 0.25f);
        CHECK(!r.Mix(s.h(), s.data(), buf.data(), 480, 1, 48000, 0, m), "invalid header: no mix");
        CHECK(buf[0] == 0.25f, "invalid header: buffer untouched");
    }

    printf(fails ? "\n%d FAILED\n" : "\nCORE OK\n", fails);
    return fails ? 1 : 0;
}
