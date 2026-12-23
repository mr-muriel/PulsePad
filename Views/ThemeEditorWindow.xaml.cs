using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DazzlePad.Controls;
using DazzlePad.Core;

namespace DazzlePad.Views
{
    /// <summary>Редактор своей темы с живым превью на всём приложении.</summary>
    public partial class ThemeEditorWindow : Window
    {
        readonly CustomTheme _t;
        readonly string _revertTo;
        readonly Dictionary<string, ColorButton> _buttons = new();
        bool _saved, _loading;

        public string SavedId => _t.Id;

        static readonly (string key, string title, string hint)[] Fields =
        {
            ("Bg", "Фон окна", "самый задний слой"),
            ("Panel", "Панели", "боковая и нижняя панели, окна"),
            ("PanelAlt", "Пэды и поля", "основа пэдов, кнопки, поля ввода"),
            ("Text", "Текст", "основной текст"),
            ("Muted", "Второстепенный текст", "подписи, подсказки"),
            ("Accent", "Акцент", "главные кнопки, выделение, ваш голос на ленте"),
            ("Accent2", "Второй цвет", "звук ПК на ленте, индикаторы"),
        };

        /// <param name="editId">id своей темы для редактирования; null — новая на основе текущей.</param>
        public ThemeEditorWindow(string? editId)
        {
            InitializeComponent();
            _revertTo = ThemeManager.Current;
            bool editing = editId != null && ThemeManager.Custom.Any(c => c.Id == editId);
            _t = editing ? ThemeManager.FromExisting(editId!) : ThemeManager.FromExisting(ThemeManager.Current);
            if (!editing) _t.Id = "";
            TitleText.Text = editing ? "Редактор темы" : "Новая тема";
            NameBox.Text = _t.Name;

            int row = 0;
            foreach (var (key, title, hint) in Fields)
            {
                ColorsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 12, 0) };
                label.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
                var h = new TextBlock { Text = hint, FontSize = 11.5 };
                h.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                label.Children.Add(h);
                var btn = new ColorButton { Hex = Get(key), Width = 150, Margin = new Thickness(0, 8, 0, 0) };
                string k = key;
                btn.Changed += () => { Set(k, btn.Hex); Preview(); };
                Grid.SetRow(label, row);
                Grid.SetRow(btn, row);
                Grid.SetColumn(btn, 1);
                ColorsGrid.Children.Add(label);
                ColorsGrid.Children.Add(btn);
                _buttons[key] = btn;
                row++;
            }

            _loading = true;
            BaseCombo.ItemsSource = ThemeManager.All.ToList();
            _loading = false;
            Closed += (_, _) => { if (!_saved) ThemeManager.Apply(_revertTo); };
            Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); Preview(); };
        }

        string Get(string key) => key switch
        {
            "Bg" => _t.Bg, "Panel" => _t.Panel, "PanelAlt" => _t.PanelAlt, "Text" => _t.Text,
            "Muted" => _t.Muted, "Accent" => _t.Accent, _ => _t.Accent2,
        };

        void Set(string key, string v)
        {
            switch (key)
            {
                case "Bg": _t.Bg = v; break;
                case "Panel": _t.Panel = v; break;
                case "PanelAlt": _t.PanelAlt = v; break;
                case "Text": _t.Text = v; break;
                case "Muted": _t.Muted = v; break;
                case "Accent": _t.Accent = v; break;
                default: _t.Accent2 = v; break;
            }
        }

        void Preview() => ThemeManager.Preview(_t);

        void Base_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || BaseCombo.SelectedItem is not ThemeInfo info) return;
            var src = ThemeManager.FromExisting(info.Id);
            foreach (var (key, _, _) in Fields)
            {
                string v = key switch
                {
                    "Bg" => src.Bg, "Panel" => src.Panel, "PanelAlt" => src.PanelAlt, "Text" => src.Text,
                    "Muted" => src.Muted, "Accent" => src.Accent, _ => src.Accent2,
                };
                Set(key, v);
                _buttons[key].Hex = v;
            }
            Preview();
        }

        void Drag_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

        void Save_Click(object sender, RoutedEventArgs e)
        {
            _t.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "Моя тема" : NameBox.Text.Trim();
            ThemeManager.SaveCustom(_t);
            ThemeManager.Apply(_t.Id);
            _saved = true;
            DialogResult = true;
        }
    }
}
