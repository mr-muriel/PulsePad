using System;
using System.Linq;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using DazzlePad.Core;

namespace DazzlePad.Audio
{
    /// <summary>
    /// «Сразу в микрофон»: делает виртуальный кабель (CABLE Output) микрофоном Windows по умолчанию,
    /// а при выключении/выходе возвращает прежний микрофон. Discord, игры и всё, где выбран
    /// «микрофон по умолчанию», сразу слышат и голос, и звуки — без настройки в каждом приложении.
    /// </summary>
    public static class MicOverride
    {
        // Недокументированный, но давно стабильный интерфейс Windows (им пользуются SoundSwitch, EarTrumpet и др.)
        [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPolicyConfig
        {
            [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr format);
            [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, int isDefault, IntPtr format);
            [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id);
            [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr endpointFormat, IntPtr mixFormat);
            [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, int isDefault, IntPtr defaultPeriod, IntPtr minPeriod);
            [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr period);
            [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
            [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
            [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, int fxStore, IntPtr key, IntPtr value);
            [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, int fxStore, IntPtr key, IntPtr value);
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
            [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
        }

        [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
        class PolicyConfigClient { }

        static readonly string[] CableCaptureHints =
        {
            "cable output", "vb-audio virtual cable", "voicemeeter out", "voicemeeter output", "virtual audio cable", "line 1 (virtual"
        };

        public static bool IsCableCapture(string name) =>
            CableCaptureHints.Any(h => name.Contains(h, StringComparison.OrdinalIgnoreCase));

        public static bool Active { get; private set; }
        public static string LastError { get; private set; } = "";

        static void SetDefault(string id)
        {
            var pc = (IPolicyConfig)new PolicyConfigClient();
            try
            {
                foreach (int role in new[] { 0, 1, 2 })   // Console, Multimedia, Communications
                    Marshal.ThrowExceptionForHR(pc.SetDefaultEndpoint(id, role));
            }
            finally { Marshal.ReleaseComObject(pc); }
        }

        static (string id, string name)? DefaultCapture(MMDeviceEnumerator en)
        {
            try
            {
                var d = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                return (d.ID, d.FriendlyName);
            }
            catch { return null; }
        }

        /// <summary>Включить: запомнить текущий микрофон и поставить кабель по умолчанию.</summary>
        public static bool Enable(AppSettings s)
        {
            LastError = "";
            try
            {
                using var en = new MMDeviceEnumerator();
                var cable = en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)
                              .FirstOrDefault(d => IsCableCapture(d.FriendlyName));
                if (cable == null)
                {
                    LastError = "Не найден «CABLE Output» — установите VB-Cable.";
                    return false;
                }
                var cur = DefaultCapture(en);
                if (cur != null && cur.Value.id != cable.ID && !IsCableCapture(cur.Value.name))
                {
                    s.MicOverrideSavedId = cur.Value.id;
                    s.MicOverrideSavedName = cur.Value.name;
                }
                SetDefault(cable.ID);
                Active = true;
                s.Save();
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }

        /// <summary>Вернуть прежний микрофон по умолчанию.</summary>
        public static void Restore(AppSettings s)
        {
            Active = false;
            if (string.IsNullOrEmpty(s.MicOverrideSavedId)) return;
            try
            {
                using var en = new MMDeviceEnumerator();
                var exists = en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).Any(d => d.ID == s.MicOverrideSavedId);
                if (exists) SetDefault(s.MicOverrideSavedId);
            }
            catch { }
            s.MicOverrideSavedId = "";
            s.Save();
        }

        /// <summary>При запуске: включить, если было включено; или прибрать за прошлым аварийным выходом.</summary>
        public static void OnStartup(AppSettings s)
        {
            if (s.MicOverride) Enable(s);
            else if (!string.IsNullOrEmpty(s.MicOverrideSavedId)) Restore(s);
        }
    }
}
