using System;
using System.Collections.Generic;
using System.Windows.Input;

namespace DazzlePad.Input
{
    /// <summary>Сочетание клавиш: модификаторы + клавиша. Хранится строкой вида "Ctrl+Alt+F10".
    /// Клавиши — виртуальные коды Windows, поэтому работают на любой раскладке.</summary>
    public readonly record struct Hotkey(ModifierKeys Mods, Key Key)
    {
        public static Hotkey? Parse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var mods = ModifierKeys.None;
            Key key = Key.None;
            foreach (var raw in text.Split('+'))
            {
                string p = raw.Trim();
                switch (p.ToLowerInvariant())
                {
                    case "ctrl": case "control": mods |= ModifierKeys.Control; break;
                    case "shift": mods |= ModifierKeys.Shift; break;
                    case "alt": mods |= ModifierKeys.Alt; break;
                    case "win": case "windows": mods |= ModifierKeys.Windows; break;
                    default:
                        if (Enum.TryParse(p, true, out Key k)) key = k;
                        break;
                }
            }
            return key == Key.None ? null : new Hotkey(mods, key);
        }

        public string Serialize()
        {
            var parts = new List<string>();
            if (Mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (Mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            if (Mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (Mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
            parts.Add(Key.ToString());
            return string.Join("+", parts);
        }

        public string Display()
        {
            var parts = new List<string>();
            if (Mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (Mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            if (Mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (Mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
            parts.Add(KeyName(Key));
            return string.Join(" + ", parts);
        }

        public static string Pretty(string? text) => Parse(text)?.Display() ?? "";

        static string KeyName(Key k)
        {
            if (k >= Key.D0 && k <= Key.D9) return ((int)(k - Key.D0)).ToString();
            if (k >= Key.NumPad0 && k <= Key.NumPad9) return "Num " + (int)(k - Key.NumPad0);
            return k switch
            {
                Key.OemPlus => "=", Key.OemMinus => "-", Key.OemTilde => "`", Key.OemComma => ",",
                Key.OemPeriod => ".", Key.OemQuestion => "/", Key.OemSemicolon => ";", Key.OemQuotes => "'",
                Key.OemOpenBrackets => "[", Key.OemCloseBrackets => "]", Key.OemPipe => "\\",
                Key.Multiply => "Num *", Key.Add => "Num +", Key.Subtract => "Num -", Key.Divide => "Num /",
                Key.Decimal => "Num .", Key.Space => "Space", Key.Return => "Enter", Key.Back => "Backspace",
                Key.Capital => "CapsLock", Key.Prior => "PageUp", Key.Next => "PageDown", Key.Snapshot => "PrintScreen",
                Key.Scroll => "ScrollLock", Key.Pause => "Pause", Key.Insert => "Insert", Key.Delete => "Delete",
                Key.Home => "Home", Key.End => "End", Key.Left => "←", Key.Right => "→", Key.Up => "↑", Key.Down => "↓",
                Key.MediaPlayPause => "Play/Pause", Key.MediaNextTrack => "Next", Key.MediaPreviousTrack => "Prev",
                Key.MediaStop => "Media Stop", Key.VolumeMute => "Mute",
                _ => k.ToString(),
            };
        }
    }
}
