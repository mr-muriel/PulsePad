using System.Linq;
using System.Windows;
using System.Windows.Input;
using DazzlePad.Core;

namespace DazzlePad.Views
{
    public partial class SoundEditWindow : Window
    {
        readonly Sound _s;
        const string NoCategory = "Без категории";

        public SoundEditWindow(Sound s)
        {
            _s = s;
            InitializeComponent();
            NameBox.Text = s.Name;
            CatBox.ItemsSource = new[] { NoCategory }.Concat(App.Library.Categories).ToList();
            CatBox.Text = s.Category.Length == 0 ? NoCategory : s.Category;
            HkBox.Value = s.Hotkey;
            VolSlider.Value = s.Volume;
            LoopBox.IsChecked = s.Loop;
            FavBox.IsChecked = s.Favorite;
            PathText.Text = "Файл: " + s.FullPath;
            OwnColorBox.IsChecked = s.Color.Length > 0;
            ColorBtn.Hex = s.Color.Length > 0 ? s.Color : "#" + Palette.ForSound(s).ToString()[3..];
            ColorBtn.Changed += () => OwnColorBox.IsChecked = true;
            ShowCover();
            UpdateVol();
            Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
        }

        void ShowCover()
        {
            var img = CoverHelper.Load(_s.CoverPath, 128);
            CoverBox.Background = img != null ? new System.Windows.Media.ImageBrush(img) { Stretch = System.Windows.Media.Stretch.UniformToFill }
                                              : (System.Windows.Media.Brush)FindResource("PanelAltBrush");
            CoverEmpty.Visibility = img != null ? Visibility.Collapsed : Visibility.Visible;
            CoverRemoveBtn.IsEnabled = _s.Cover.Length > 0;
        }

        void CoverFile_Click(object sender, RoutedEventArgs e) { if (LookPickers.PickCoverFile(this, _s)) ShowCover(); }
        void CoverPaste_Click(object sender, RoutedEventArgs e) { if (LookPickers.CoverFromClipboard(this, _s)) ShowCover(); }
        void CoverRemove_Click(object sender, RoutedEventArgs e) { LookPickers.RemoveCover(_s); ShowCover(); }

        void Vol_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateVol();
        void UpdateVol() { if (VolText != null && VolSlider != null) VolText.Text = $"{VolSlider.Value * 100:0}%"; }

        void Drag_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

        void Save_Click(object sender, RoutedEventArgs e)
        {
            string hk = HkBox.Value;
            if (hk.Length > 0)
            {
                var owner = MainWindow.HotkeyOwner(hk, _s.Id, null);
                if (owner != null)
                {
                    var r = Dlg.Show(this, $"Это сочетание уже занято: {owner}.\nПереназначить его на этот звук?",
                                            "Горячая клавиша", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (r != MessageBoxResult.Yes) return;
                    MainWindow.ReleaseHotkey(hk, _s.Id, null);
                    App.Settings.Save();
                }
            }

            string name = NameBox.Text.Trim();
            if (name.Length > 0) _s.Name = name;
            string cat = (CatBox.Text ?? "").Trim();
            _s.Category = cat == NoCategory ? "" : cat;
            if (_s.Category.Length > 0 && !App.Library.Categories.Contains(_s.Category)) App.Library.Categories.Add(_s.Category);
            _s.Hotkey = hk;
            _s.Volume = (float)VolSlider.Value;
            _s.Loop = LoopBox.IsChecked == true;
            _s.Favorite = FavBox.IsChecked == true;
            _s.Color = OwnColorBox.IsChecked == true ? ColorBtn.Hex : "";
            DialogResult = true;
        }
    }
}
