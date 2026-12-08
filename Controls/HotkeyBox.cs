using System;
using System.Windows;
using System.Windows.Controls;
using DazzlePad.Input;

namespace DazzlePad.Controls
{
    /// <summary>Поле «нажмите сочетание»: клик → запись через глобальный хук. Esc — отмена, Backspace — очистить.</summary>
    public sealed class HotkeyBox : Grid
    {
        readonly Button _btn = new();
        readonly Button _clear = new() { Content = "✕", Width = 38, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Убрать сочетание" };
        bool _waiting;
        string _value = "";

        public event Action? Changed;

        public string Value
        {
            get => _value;
            set { _value = value ?? ""; UpdateText(); }
        }

        public HotkeyBox()
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _btn.HorizontalContentAlignment = HorizontalAlignment.Left;
            _btn.FontWeight = FontWeights.Normal;
            _btn.MinWidth = 180;
            SetColumn(_btn, 0);
            SetColumn(_clear, 1);
            Children.Add(_btn);
            Children.Add(_clear);
            _btn.Click += (_, _) => Begin();
            _clear.Click += (_, _) => { Cancel(); Value = ""; Changed?.Invoke(); };
            Unloaded += (_, _) => Cancel();
            Loaded += (_, _) =>
            {
                _clear.SetResourceReference(StyleProperty, "GhostBtn");
                UpdateText();
            };
        }

        /// <summary>Сразу перейти в режим записи сочетания.</summary>
        public void Begin()
        {
            var kb = App.Keyboard;
            if (kb == null || !kb.IsRunning)
            {
                DazzlePad.Views.Dlg.Show("Глобальные горячие клавиши недоступны (не удалось поставить хук клавиатуры).", "PulsePad");
                return;
            }
            _waiting = true;
            _btn.Content = "Нажмите сочетание…  (Esc — отмена)";
            _btn.Foreground = (System.Windows.Media.Brush)FindResource("Accent2Brush");
            kb.BeginCapture(hk =>
            {
                _waiting = false;
                Value = hk?.Serialize() ?? "";
                Changed?.Invoke();
            }, () =>
            {
                _waiting = false;
                UpdateText();
            });
        }

        void Cancel()
        {
            if (_waiting) App.Keyboard?.CancelCapture();
            _waiting = false;
        }

        void UpdateText()
        {
            if (_waiting) return;
            string t = Hotkey.Pretty(_value);
            _btn.Content = t.Length > 0 ? "⌨  " + t : "Не назначено — нажмите, чтобы задать";
            _btn.ClearValue(Control.ForegroundProperty);
            if (t.Length == 0 && IsLoaded) _btn.Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush");
            _clear.Visibility = t.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
