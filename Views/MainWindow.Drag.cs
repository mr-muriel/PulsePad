using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DazzlePad.Controls;
using DazzlePad.Core;

namespace DazzlePad.Views
{
    /// <summary>
    /// Перетаскивание пэдов и категорий. Пэд поднимается и идёт за мышью, соседи сразу разъезжаются — порядок виден до того,
    /// как отпустили. Над категорией подсказка меняется на «Переместить в …»; задержались над ней — категория откроется,
    /// и пэд можно поставить на точное место внутри. Esc или правая кнопка возвращают всё как было.
    /// Образцы взаимодействия: Open UI 1404336794 (перестановка карточек) и 1827049989 (перенос в группу).
    /// </summary>
    public partial class MainWindow
    {
        enum DragKind { None, Tile, Category }

        DragKind _drag;
        bool Dragging => _drag != DragKind.None;

        Point _pressAt;
        TileVM? _pressVm, _dragVm;
        FrameworkElement? _pressEl;
        CategoryItem? _pressCat, _dragCat;

        string _dragFrom = "";            // раздел, из которого взяли пэд
        FrameworkElement? _ghost;
        Vector _grab;                     // за какое место держим
        Point _mouse;
        double _tilt;
        bool _small;                      // над боковой панелью пэд уменьшается, чтобы не закрывать категории
        ListBoxItem? _dropItem;
        bool _dropNew;                    // над «Новая категория»
        DateTime _hoverSince;
        readonly DispatcherTimer _dragTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        bool _dragTimerReady;

        /// <summary>Порядок можно менять в своих категориях и во «Все звуки»; откаты идут по времени, поиск — по запросу.</summary>
        bool CanReorder => _category != Library.ReplayCategory && _category != CatalogKey && SearchBox.Text.Trim().Length == 0;

        // ---------------------------------------------------------------- нажатие
        void Tile_LeftDown(object sender, MouseButtonEventArgs e)
        {
            if (Dragging) return;
            _pressAt = e.GetPosition(Root);
            _pressEl = sender as FrameworkElement;
            _pressVm = _pressEl?.DataContext as TileVM;
            if (_pressVm != null) _pressVm.IsPressed = true;
        }

        void Tile_Leave(object sender, MouseEventArgs e)
        {
            // мышь быстро выдернула пэд: начинаем перетаскивание, даже если курсор уже снаружи
            if (_pressVm != null && e.LeftButton == MouseButtonState.Pressed) StartTileDrag(e.GetPosition(Root));
            else ReleasePress();
        }

        void Tile_MouseMove(object sender, MouseEventArgs e)
        {
            if (_pressVm == null || e.LeftButton != MouseButtonState.Pressed || Dragging) return;
            var p = e.GetPosition(Root);
            if ((p - _pressAt).Length >= 7) StartTileDrag(p);
        }

        void ReleasePress()
        {
            if (_pressVm != null) _pressVm.IsPressed = false;
            _pressVm = null;
            _pressEl = null;
            _pressCat = null;
        }

        void Cats_LeftDown(object sender, MouseButtonEventArgs e)
        {
            _pressAt = e.GetPosition(Root);
            var item = e.OriginalSource is DependencyObject d ? ItemsControl.ContainerFromElement(UserList, d) as ListBoxItem : null;
            _pressCat = item?.DataContext as CategoryItem;
            _pressEl = item;
        }

        void Cats_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) { _pressCat = null; return; }
            e.Handled = true;   // иначе список сам перевыбирает категории под курсором
            if (_pressCat == null || Dragging) return;
            var p = e.GetPosition(Root);
            if (Math.Abs(p.Y - _pressAt.Y) >= 6) StartCategoryDrag(p);
        }

        // ---------------------------------------------------------------- начало
        void StartTileDrag(Point p)
        {
            var vm = _pressVm!;
            var el = _pressEl!;
            ReleasePress();
            _drag = DragKind.Tile;
            _dragVm = vm;
            _dragFrom = _category;
            Lift(el, p, 1.04);
            vm.IsDragged = true;
            BeginCapture(p);
        }

        void StartCategoryDrag(Point p)
        {
            var c = _pressCat!;
            var el = _pressEl!;
            ReleasePress();
            _drag = DragKind.Category;
            _dragCat = c;
            Lift(el, p, 1.02);
            CatElement(c)?.SetValue(OpacityProperty, 0.25);
            BeginCapture(p);
        }

        void BeginCapture(Point p)
        {
            if (!_dragTimerReady)
            {
                _dragTimer.Tick += (_, _) => DragTick();
                _dragTimerReady = true;
            }
            _mouse = p;
            Mouse.Capture(Root);
            _dragTimer.Start();
            DragPill.Visibility = Visibility.Visible;
            Follow(p);
        }

        /// <summary>Снимок элемента, который «в руке»: приподнят, с тенью.</summary>
        void Lift(FrameworkElement el, Point p, double scale)
        {
            var at = el.TranslatePoint(new Point(), Root);
            _grab = _pressAt - at;
            double w = el.ActualWidth, h = el.ActualHeight, dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) dc.DrawRectangle(new VisualBrush(el) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, w, h));
            var bmp = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(w * dpi)), Math.Max(1, (int)Math.Ceiling(h * dpi)), 96 * dpi, 96 * dpi, PixelFormats.Pbgra32);
            bmp.Render(dv);
            bmp.Freeze();
            var grow = new ScaleTransform(1, 1);
            var g = new TransformGroup();
            g.Children.Add(grow);
            g.Children.Add(new RotateTransform());
            g.Children.Add(new TranslateTransform());
            _small = false;
            _ghost = new Image
            {
                Source = bmp, Width = w, Height = h, Stretch = Stretch.Fill, RenderTransform = g,
                RenderTransformOrigin = new Point(_grab.X / Math.Max(1, w), _grab.Y / Math.Max(1, h)),
                Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 8, Opacity = 0.45, Direction = 270 },
            };
            var a = new DoubleAnimation(scale, TimeSpan.FromMilliseconds(TilePanel.MotionOff ? 0 : 140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            grow.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            grow.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            DragLayer.Children.Clear();
            DragLayer.Children.Add(_ghost);
        }

        // ---------------------------------------------------------------- движение
        void Root_MouseMove(object sender, MouseEventArgs e)
        {
            if (!Dragging) return;
            var p = e.GetPosition(Root);
            if (!TilePanel.MotionOff) _tilt = Math.Clamp(_tilt + (p.X - _mouse.X) * 0.12, -4, 4);
            _mouse = p;
            Follow(p);
        }

        void Follow(Point p)
        {
            if (_ghost == null) return;
            Canvas.SetLeft(_ghost, p.X - _grab.X);
            Canvas.SetTop(_ghost, p.Y - _grab.Y);
            if (_drag == DragKind.Tile) { Shrink(p.X < Scroll.TranslatePoint(new Point(), Root).X - 12); TrackTile(p); }
            else TrackCategory(p);
        }

        void Shrink(bool on)
        {
            if (on == _small || _ghost?.RenderTransform is not TransformGroup g) return;
            _small = on;
            double k = on ? 0.42 : 1.04;
            var time = TimeSpan.FromMilliseconds(TilePanel.MotionOff ? 0 : 150);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            DoubleAnimation To(double v) => new(v, time) { EasingFunction = ease };
            g.Children[0].BeginAnimation(ScaleTransform.ScaleXProperty, To(k));
            g.Children[0].BeginAnimation(ScaleTransform.ScaleYProperty, To(k));
            // уменьшенный пэд висит справа снизу от курсора: название категории под ним видно
            g.Children[2].BeginAnimation(TranslateTransform.XProperty, To(on ? _grab.X * k + 16 : 0));
            g.Children[2].BeginAnimation(TranslateTransform.YProperty, To(on ? _grab.Y * k + 14 : 0));
        }

        void DragTick()
        {
            if (!Dragging) { _dragTimer.Stop(); return; }
            _tilt *= 0.86;
            if (_drag == DragKind.Tile && _ghost?.RenderTransform is TransformGroup g && g.Children[1] is RotateTransform r) r.Angle = _tilt;

            // у края списка — прокрутка сама
            if (_drag == DragKind.Tile && Scroll.IsVisible)
            {
                var p = Root.TranslatePoint(_mouse, Scroll);
                if (p.X >= 0)
                {
                    double edge = 56, v = p.Y < edge ? -(edge - p.Y) : p.Y > Scroll.ActualHeight - edge ? p.Y - (Scroll.ActualHeight - edge) : 0;
                    if (v != 0 && p.Y > -40)
                    {
                        Scroll.ScrollToVerticalOffset(Scroll.VerticalOffset + Math.Clamp(v, -56, 56) * 0.28);
                        TrackTile(_mouse);
                    }
                }
            }

            // задержались над категорией — открыть её, чтобы выбрать место внутри
            if (_drag == DragKind.Tile && _dropItem?.DataContext is CategoryItem c && c.Key != _category && (DateTime.UtcNow - _hoverSince).TotalMilliseconds > 700)
            {
                string key = c.Key;
                SetDrop(null, false);
                OpenCategory(key);
                if (_dragVm != null && _tileById.TryGetValue(_dragVm.Id, out var vm)) { _dragVm = vm; vm.IsDragged = true; }
                TrackTile(_mouse);
            }
        }

        static TilePanel? PanelOf(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (c is TilePanel p) return p;
                if (PanelOf(c) is { } q) return q;
            }
            return null;
        }

        ListBoxItem? CatElement(CategoryItem c) =>
            (UserList.ItemContainerGenerator.ContainerFromItem(c) ?? StdList.ItemContainerGenerator.ContainerFromItem(c)) as ListBoxItem;

        ListBoxItem? CategoryUnder(Point p)
        {
            foreach (var item in StdList.Items.Cast<CategoryItem>().Concat(_cats))
            {
                if (CatElement(item) is not { IsVisible: true } el) continue;
                var q = Root.TranslatePoint(p, el);
                if (q.X < 0 || q.Y < 0 || q.X > el.ActualWidth || q.Y > el.ActualHeight) continue;
                // часть списка может быть прокручена за край панели
                if (el.DataContext is CategoryItem { IsUser: true } && Inside(p, AddCatBtn)) continue;
                return el;
            }
            return null;
        }

        bool Inside(Point p, FrameworkElement el)
        {
            var q = Root.TranslatePoint(p, el);
            return q.X >= 0 && q.Y >= 0 && q.X <= el.ActualWidth && q.Y <= el.ActualHeight;
        }

        void SetDrop(ListBoxItem? item, bool addNew)
        {
            if (item == _dropItem && addNew == _dropNew) return;
            if (_dropItem != null) _dropItem.Tag = null;
            _dropItem = item;
            _dropNew = addNew;
            _hoverSince = DateTime.UtcNow;
            if (item != null) item.Tag = "drop";
            if (addNew) AddCatBtn.SetResourceReference(BackgroundProperty, "SelectedItemBrush"); else AddCatBtn.ClearValue(BackgroundProperty);
        }

        void Pill(string icon, string text)
        {
            DragPillIcon.Kind = icon;
            if (DragPillText.Text != text) DragPillText.Text = text;
        }

        void TrackTile(Point p)
        {
            var vm = _dragVm!;
            bool addNew = Inside(p, AddCatBtn);
            var item = addNew ? null : CategoryUnder(p);
            SetDrop(item, addNew);
            if (addNew) { Pill("plus", $"Создать категорию с «{Short(vm.Name)}»"); return; }
            if (item?.DataContext is CategoryItem c)
            {
                if (c.Key == vm.Sound.Category || (c.Key == CategoryItem.All && vm.Sound.Category.Length == 0)) Pill("check", c.Key == CategoryItem.All ? "Звук и так без категории" : $"Уже в «{Short(c.Title)}»");
                else if (c.Key == CategoryItem.All) Pill("folder", "Убрать из категории");
                else Pill("folder-input", $"Переместить в «{Short(c.Title)}»");
                return;
            }
            if (!CanReorder) { Pill("folder-input", "Перетащите на категорию слева"); return; }

            int to = -1, at = _tiles.IndexOf(vm);
            bool blocked = false;
            var view = Root.TranslatePoint(p, Scroll);
            if (view.X >= -20 && view.Y >= -20 && view.Y <= Scroll.ActualHeight + 20 && PanelOf(Tiles) is { } panel)
            {
                to = panel.SlotAt(Root.TranslatePoint(p, panel));
                if (to >= 0)
                {
                    // избранные всегда сверху: пэд двигается только среди своих
                    int fav = _tiles.Count(t => t.Favorite);
                    int lim = vm.Favorite ? Math.Clamp(to, 0, fav - 1) : Math.Clamp(to, fav, _tiles.Count - 1);
                    blocked = lim != to;
                    to = lim;
                }
            }
            if (to >= 0 && at >= 0 && to != at) _tiles.Move(at, to);
            if (blocked) Pill(vm.Favorite ? "star-fill" : "star", vm.Favorite ? "Избранные всегда сверху" : "Наверху место для избранных");
            else if (_category != _dragFrom && _category != CategoryItem.All) Pill("folder-input", $"Поставить сюда, в «{Short(_category)}»");
            else Pill("move-horizontal", "Отпустите на новом месте или на категории");
        }

        void TrackCategory(Point p)
        {
            Pill("arrow-up-down", $"Порядок категорий: «{Short(_dragCat!.Title)}»");
            if (PanelOf(UserList) is not { } panel) return;
            var q = Root.TranslatePoint(p, panel);
            int to = panel.SlotAt(new Point(panel.ActualWidth / 2, Math.Clamp(q.Y, 0, Math.Max(0, panel.ActualHeight - 1))));
            int at = _cats.IndexOf(_dragCat);
            if (to < 0 || at < 0 || to == at) return;
            _rebuildingCats = true;
            _cats.Move(at, to);
            UserList.SelectedItem = _cats.FirstOrDefault(c => c.Key == _category);
            _rebuildingCats = false;
        }

        static string Short(string s) => s.Length <= 28 ? s : s[..27].TrimEnd() + "…";

        // ---------------------------------------------------------------- конец
        void Root_LeftUp(object sender, MouseButtonEventArgs e)
        {
            if (!Dragging) { ReleasePress(); return; }
            e.Handled = true;
            if (_drag == DragKind.Tile) DropTile(); else DropCategory();
        }

        void Root_LostCapture(object sender, MouseEventArgs e)
        {
            if (Dragging && Mouse.Captured != Root) CancelDrag();
        }

        /// <summary>Убирает «руку», оставляя снимок пэда — он сам доедет до места.</summary>
        FrameworkElement? EndDrag()
        {
            var ghost = _ghost;
            _ghost = null;
            _drag = DragKind.None;
            _dragTimer.Stop();
            SetDrop(null, false);
            DragPill.Visibility = Visibility.Collapsed;
            if (Mouse.Captured == Root) Mouse.Capture(null);
            _tilt = 0;
            return ghost;
        }

        /// <summary>Снимок доезжает до точки (или втягивается в категорию), потом done.</summary>
        void Settle(FrameworkElement? ghost, Point to, bool shrink, Action done)
        {
            if (ghost == null || TilePanel.MotionOff) { DragLayer.Children.Clear(); done(); return; }
            var time = TimeSpan.FromMilliseconds(shrink ? 170 : 190);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var x = new DoubleAnimation(to.X, time) { EasingFunction = ease };
            x.Completed += (_, _) => { DragLayer.Children.Remove(ghost); done(); };
            if (ghost.RenderTransform is TransformGroup g)
            {
                if (shrink) ghost.RenderTransformOrigin = new Point(0, 0);
                var k = new DoubleAnimation(shrink ? 0.12 : 1, time) { EasingFunction = ease };
                ((ScaleTransform)g.Children[0]).BeginAnimation(ScaleTransform.ScaleXProperty, k);
                ((ScaleTransform)g.Children[0]).BeginAnimation(ScaleTransform.ScaleYProperty, k);
                ((RotateTransform)g.Children[1]).BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, time));
                g.Children[2].BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, time));
                g.Children[2].BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, time));
            }
            if (shrink) ghost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, time));
            ghost.BeginAnimation(Canvas.LeftProperty, x);
            ghost.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(to.Y, time) { EasingFunction = ease });
        }

        void DropTile()
        {
            var vm = _dragVm!;
            var s = vm.Sound;
            var item = _dropItem;
            bool addNew = _dropNew;
            string from = _dragFrom;
            var ghost = EndDrag();
            _dragVm = null;

            if (addNew)
            {
                DragLayer.Children.Clear();
                vm.IsDragged = false;
                Rebuild();
                // спросить название уже после того, как мышь отпущена
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    var name = InputDialog.Ask(this, "Новая категория", $"Куда переместить «{s.Name}»", "");
                    if (string.IsNullOrWhiteSpace(name)) return;
                    s.Category = name.Trim();
                    Lib.AddCategory(s.Category);
                    Lib.Commit();
                    Notify($"«{s.Name}» теперь в «{s.Category}»");
                }));
                return;
            }

            if (item?.DataContext is CategoryItem c)
            {
                string cat = c.Key == CategoryItem.All ? "" : c.Key;
                bool same = cat == s.Category;
                Settle(ghost, item.TranslatePoint(new Point(10, 8), Root), shrink: !same, () =>
                {
                    vm.IsDragged = false;
                    if (same) { Rebuild(); return; }
                    s.Category = cat;
                    Lib.Commit();
                    Notify(cat.Length == 0 ? $"«{s.Name}» теперь без категории" : $"«{s.Name}» теперь в «{c.Title}»");
                });
                return;
            }

            int i = _tiles.IndexOf(vm);
            var panel = PanelOf(Tiles);
            bool moved = _category != from && _category != CategoryItem.All;
            bool place = CanReorder && i >= 0;
            if (panel == null || i < 0 || (!place && !moved)) { vm.IsDragged = false; DragLayer.Children.Clear(); Rebuild(); return; }
            // сосед той же «избранности»: порядок в библиотеке общий, а избранные только показываются выше
            var prev = _tiles.Take(i).LastOrDefault(t => t.Favorite == vm.Favorite);
            var next = _tiles.Skip(i + 1).FirstOrDefault(t => t.Favorite == vm.Favorite);
            Settle(ghost, panel.TranslatePoint(panel.SlotRect(i).TopLeft, Root), shrink: false, () =>
            {
                vm.IsDragged = false;
                string cat = moved ? _category : s.Category;
                if (!place) Lib.Place(s, cat, null, false);
                else if (prev != null) Lib.Place(s, cat, prev.Sound, after: true);
                else Lib.Place(s, cat, next?.Sound, after: false);
                if (moved) Notify($"«{s.Name}» теперь в «{cat}»");
            });
        }

        void DropCategory()
        {
            var c = _dragCat!;
            _dragCat = null;
            var ghost = EndDrag();
            var panel = PanelOf(UserList);
            var order = _cats.Select(x => x.Key).ToList();
            var to = panel != null ? panel.TranslatePoint(panel.SlotRect(Math.Max(0, _cats.IndexOf(c))).TopLeft, Root) : _mouse;
            Settle(ghost, to, shrink: false, () =>
            {
                CatElement(c)?.ClearValue(OpacityProperty);
                Lib.SetCategoryOrder(order);
            });
        }

        void CancelDrag()
        {
            if (!Dragging) return;
            var vm = _dragVm;
            var cat = _dragCat;
            string back = _dragFrom;
            bool tile = _drag == DragKind.Tile;
            _dragVm = null;
            _dragCat = null;
            EndDrag();
            DragLayer.Children.Clear();
            if (vm != null) vm.IsDragged = false;
            if (cat != null) CatElement(cat)?.ClearValue(OpacityProperty);
            if (tile && back != _category) _category = back;
            Rebuild();   // порядок ещё не сохранялся — всё возвращается на место
        }

        /// <summary>Пока пэд в руке, он виден и в чужой категории, которую открыли по дороге.</summary>
        void KeepDragged(List<Sound> arr)
        {
            if (_drag != DragKind.Tile || _dragVm == null || arr.Contains(_dragVm.Sound)) return;
            if (_dragVm.Favorite) arr.Insert(arr.Count(x => x.Favorite), _dragVm.Sound);
            else arr.Add(_dragVm.Sound);
        }

        /// <summary>Порядок без мыши (меню пэда).</summary>
        void ShiftTile(TileVM vm, Func<int, int, int> to)
        {
            var mates = _tiles.Where(t => t.Favorite == vm.Favorite).ToList();
            int i = mates.IndexOf(vm), j = Math.Clamp(to(i, mates.Count), 0, mates.Count - 1);
            if (i < 0 || i == j) return;
            Lib.Place(vm.Sound, vm.Sound.Category, mates[j].Sound, after: j > i);
        }
    }
}
