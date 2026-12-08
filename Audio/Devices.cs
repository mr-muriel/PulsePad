using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace DazzlePad.Audio
{
    public sealed record AudioDevice(int Index, string Name, string Display);

    /// <summary>Список устройств WinMM (MME). Имена в MME обрезаны до 31 символа,
    /// поэтому для показа подбираем полное имя из Core Audio.</summary>
    public static class Devices
    {
        public static readonly string[] CableHints =
        {
            "cable input", "vb-audio virtual", "voicemeeter input", "voicemeeter aux input",
            "voicemeeter vaio", "virtual audio cable", "line 1 (virtual"
        };

        public static bool IsCable(string name) =>
            CableHints.Any(h => name.Contains(h, StringComparison.OrdinalIgnoreCase));

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WAVEOUTCAPS
        {
            public ushort wMid, wPid;
            public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
            public uint dwFormats;
            public ushort wChannels, wReserved1;
            public uint dwSupport;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WAVEINCAPS
        {
            public ushort wMid, wPid;
            public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
            public uint dwFormats;
            public ushort wChannels, wReserved1;
        }

        [DllImport("winmm.dll")] static extern int waveOutGetNumDevs();
        [DllImport("winmm.dll")] static extern int waveInGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "waveOutGetDevCapsW")]
        static extern int waveOutGetDevCaps(IntPtr id, ref WAVEOUTCAPS caps, int size);
        [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "waveInGetDevCapsW")]
        static extern int waveInGetDevCaps(IntPtr id, ref WAVEINCAPS caps, int size);

        public static List<AudioDevice> Outputs()
        {
            var full = FullNames(render: true);
            var list = new List<AudioDevice>();
            try
            {
                int n = waveOutGetNumDevs();
                for (int i = 0; i < n; i++)
                {
                    var c = new WAVEOUTCAPS();
                    if (waveOutGetDevCaps((IntPtr)i, ref c, Marshal.SizeOf<WAVEOUTCAPS>()) == 0)
                        list.Add(new AudioDevice(i, c.szPname, Expand(c.szPname, full)));
                }
            }
            catch { }
            return list;
        }

        public static List<AudioDevice> Inputs()
        {
            var full = FullNames(render: false);
            var list = new List<AudioDevice>();
            try
            {
                int n = waveInGetNumDevs();
                for (int i = 0; i < n; i++)
                {
                    var c = new WAVEINCAPS();
                    if (waveInGetDevCaps((IntPtr)i, ref c, Marshal.SizeOf<WAVEINCAPS>()) == 0)
                        list.Add(new AudioDevice(i, c.szPname, Expand(c.szPname, full)));
                }
            }
            catch { }
            return list;
        }

        static string Expand(string shortName, List<string> full) =>
            full.FirstOrDefault(f => f.StartsWith(shortName, StringComparison.OrdinalIgnoreCase)) ?? shortName;

        static List<string> FullNames(bool render)
        {
            var res = new List<string>();
            try
            {
                using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                foreach (var d in en.EnumerateAudioEndPoints(
                             render ? NAudio.CoreAudioApi.DataFlow.Render : NAudio.CoreAudioApi.DataFlow.Capture,
                             NAudio.CoreAudioApi.DeviceState.Active))
                {
                    try { res.Add(d.FriendlyName); } catch { }
                }
            }
            catch { }
            return res;
        }

        /// <summary>Имя микрофона Windows по умолчанию.</summary>
        public static string DefaultCaptureName()
        {
            try
            {
                using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                return en.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Capture, NAudio.CoreAudioApi.Role.Communications).FriendlyName;
            }
            catch { return ""; }
        }

        /// <summary>Полные имена активных устройств вывода (для захвата звука компьютера).</summary>
        public static List<string> RenderEndpoints() => FullNames(render: true);

        /// <summary>Имя устройства вывода по умолчанию в Windows (для проверки «наушники = кабель»).</summary>
        public static string DefaultOutputName()
        {
            try
            {
                using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                return en.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia).FriendlyName;
            }
            catch { return ""; }
        }

        /// <summary>Индекс по имени. -1 = устройство Windows по умолчанию; null = не найдено.</summary>
        public static int? Find(List<AudioDevice> list, string name)
        {
            if (string.IsNullOrEmpty(name)) return -1;
            var exact = list.FirstOrDefault(d => d.Name == name || d.Display == name);
            if (exact != null) return exact.Index;
            var partial = list.FirstOrDefault(d => d.Display.Contains(name, StringComparison.OrdinalIgnoreCase)
                                                || name.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase));
            return partial?.Index;
        }
    }
}
