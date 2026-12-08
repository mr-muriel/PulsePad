using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace DazzlePad.Audio
{
    /// <summary>
    /// Писатель общей памяти для перехватчика (native/DazzleHook) в Discord/играх. Раскладка — как в native/dzcore.h:
    ///   [0..63] заголовок, [64..] float[32768 * 2] — стерео 48 кГц, кольцо.
    /// Перехватчик внутри приложения читает отсюда и подмешивает звук в то, что приложение берёт с микрофона.
    /// Память именованная ("Local\DazzlePad.Feed.v1"), файл и права администратора не нужны.
    /// </summary>
    public sealed unsafe class MicFeed : IDisposable
    {
        public const uint Magic = 0x46505A44;     // "DZPF"
        public const uint Version = 1;
        public const uint Rate = 48000;
        public const uint Channels = 2;
        public const uint Capacity = 32768;        // кадров, степень двойки
        public const int HeaderSize = 64;
        public const long FileSize = HeaderSize + (long)Capacity * Channels * sizeof(float);
        public const uint FlagMuteMic = 1;
        public const string MapName = "Local\\DazzlePad.Feed.v1";

        // смещения полей заголовка
        const int OffMagic = 0, OffVersion = 4, OffRate = 8, OffChannels = 12, OffCapacity = 16, OffFlags = 20;
        const int OffWritePos = 24, OffWriterTick = 32, OffApoTick = 40, OffApoInstances = 48, OffGain = 52;
        const int OffMixedBlocks = 56, OffMixPeak = 60;

        public static string DefaultFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PulsePad");
        public static string DefaultPath => Path.Combine(DefaultFolder, "micfeed.v1");

        FileStream? _fs;
        MemoryMappedFile? _mmf;
        MemoryMappedViewAccessor? _view;
        byte* _p;

        public bool IsOpen => _p != null;
        public string LastError { get; private set; } = "";

        /// <summary>path = null — именованная память (обычный режим); путь к файлу — для тестов.</summary>
        public bool TryOpen(string? path = null)
        {
            if (IsOpen) return true;
            try
            {
                if (path == null)
                {
                    _mmf = MemoryMappedFile.CreateOrOpen(MapName, FileSize, MemoryMappedFileAccess.ReadWrite);
                    _view = _mmf.CreateViewAccessor(0, FileSize, MemoryMappedFileAccess.ReadWrite);
                    byte* q = null;
                    _view.SafeMemoryMappedViewHandle.AcquirePointer(ref q);
                    _p = q + _view.PointerOffset;
                    InitHeader();
                    LastError = "";
                    return true;
                }
                if (!File.Exists(path))
                {
                    LastError = "нет файла связи — нужна настройка микрофонов";
                    return false;
                }
                _fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
                if (_fs.Length < FileSize) _fs.SetLength(FileSize);
                _mmf = MemoryMappedFile.CreateFromFile(_fs, null, FileSize, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false);
                _view = _mmf.CreateViewAccessor(0, FileSize, MemoryMappedFileAccess.ReadWrite);
                byte* p = null;
                _view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
                _p = p + _view.PointerOffset;
                InitHeader();
                LastError = "";
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Dispose();
                return false;
            }
        }

        uint U32(int off) => Volatile.Read(ref *(uint*)(_p + off));
        void SetU32(int off, uint v) => Volatile.Write(ref *(uint*)(_p + off), v);
        long I64(int off) => Volatile.Read(ref *(long*)(_p + off));
        void SetI64(int off, long v) => Volatile.Write(ref *(long*)(_p + off), v);

        void InitHeader()
        {
            if (U32(OffMagic) == Magic && U32(OffVersion) == Version && U32(OffCapacity) == Capacity &&
                U32(OffChannels) == Channels && U32(OffRate) == Rate)
                return;
            SetU32(OffMagic, 0);
            SetU32(OffVersion, Version);
            SetU32(OffRate, Rate);
            SetU32(OffChannels, Channels);
            SetU32(OffCapacity, Capacity);
            SetU32(OffFlags, 0);
            SetI64(OffWritePos, 0);
            SetI64(OffWriterTick, 0);
            *(float*)(_p + OffGain) = 1f;
            new Span<byte>(_p + HeaderSize, (int)(FileSize - HeaderSize)).Clear();
            SetU32(OffMagic, Magic);   // последним — читатели видят заголовок только целиком
        }

        public long WritePos => IsOpen ? I64(OffWritePos) : 0;
        public long ApoTick => IsOpen ? I64(OffApoTick) : 0;
        public int ApoInstances => IsOpen ? Volatile.Read(ref *(int*)(_p + OffApoInstances)) : 0;

        /// <summary>Перехватчик в каком-то приложении сейчас получает микрофон (идёт звонок/запись).</summary>
        public bool ApoAlive => IsOpen && Math.Abs(Environment.TickCount64 - ApoTick) < 1500;
        /// <summary>Сколько блоков со звуком уже подмешано в приложения (растёт, пока звук реально уходит).</summary>
        public uint MixedBlocks => IsOpen ? Volatile.Read(ref *(uint*)(_p + OffMixedBlocks)) : 0;

        /// <summary>Записать кадры (стерео, чередующиеся L R).</summary>
        public void Write(float[] stereo, int frames)
        {
            if (!IsOpen || frames <= 0) return;
            long wp = I64(OffWritePos);
            float* data = (float*)(_p + HeaderSize);
            const long mask = Capacity - 1;
            for (int i = 0; i < frames; i++)
            {
                long idx = (wp + i) & mask;
                data[2 * idx] = stereo[2 * i];
                data[2 * idx + 1] = stereo[2 * i + 1];
            }
            SetI64(OffWritePos, wp + frames);          // после данных — читатель видит только готовое
            SetI64(OffWriterTick, Environment.TickCount64);
        }

        public void SetMuteMic(bool mute)
        {
            if (IsOpen) SetU32(OffFlags, mute ? FlagMuteMic : 0);
        }

        /// <summary>Сообщить модулю «я живой», даже если сейчас нечего писать.</summary>
        public void Touch()
        {
            if (IsOpen) SetI64(OffWriterTick, Environment.TickCount64);
        }

        /// <summary>Перестать подмешивать (модуль увидит «писатель молчит» и пропустит микрофон как есть).</summary>
        public void Detach()
        {
            if (!IsOpen) return;
            SetU32(OffFlags, 0);
            SetI64(OffWriterTick, 0);
        }

        public void Dispose()
        {
            try
            {
                if (_p != null) { Detach(); _view?.SafeMemoryMappedViewHandle.ReleasePointer(); }
            }
            catch { }
            _p = null;
            try { _view?.Dispose(); } catch { }
            try { _mmf?.Dispose(); } catch { }
            try { _fs?.Dispose(); } catch { }
            _view = null;
            _mmf = null;
            _fs = null;
        }
    }
}
