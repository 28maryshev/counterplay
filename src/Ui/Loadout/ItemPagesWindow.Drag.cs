using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Image = System.Windows.Controls.Image;
using Point = System.Windows.Point;

namespace Counterplay;

// «Настроить» — перетаскивание предметов: за курсором едет картинка, соседи
// раздвигаются и показывают место, отпустили — картинка на него встаёт. Страница
// меняется сразу, движение только догоняет: следующий предмет можно брать, не дожидаясь.
internal sealed partial class ItemPagesWindow
{
    private const double Pic = 48;
    private const int SlideMs = 150, FlyMs = 160;

    private sealed record Held(FrameworkElement Tile, int Id, int Section, int Index);

    private readonly Canvas _ghostLayer = new() { IsHitTestVisible = false };
    private Held? _from;
    private Point _start;
    private Vector _grab;        // за какое место картинки взяли
    private Border? _ghost;      // картинка за курсором
    private Border? _hot;        // раздел под курсором
    private Border? _gap;        // пустое место, куда встанет предмет
    private (int Section, int Before)? _place;
    private (int Section, Rect[] Tiles)? _slots;   // где плитки раздела стоят без пустого места

    /// Плитку можно нести или нажать: в каталоге нажатие добавляет в подсвеченный
    /// раздел, на странице — убирает.
    private void Carry(FrameworkElement el, int id, int section, int index) =>
        el.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _from = new Held(el, id, section, index);
            _start = e.GetPosition(this);
            _grab = (Vector)e.GetPosition(PicOf(el));
        };

    private void WireDrag()
    {
        PreviewMouseMove += (_, e) =>
        {
            if (_from is not { } from) return;
            if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
            var p = e.GetPosition(this);
            if (_ghost is null)
            {
                if ((p - _start).Length < 4) return;
                Lift(from);
                // Только после картинки: захват мыши тут же присылает ещё одно движение,
                // и оно завело бы вторую.
                CaptureMouse();
            }
            var at = e.GetPosition(_ghostLayer) - _grab;
            Canvas.SetLeft(_ghost!, at.X);
            Canvas.SetTop(_ghost!, at.Y);
            Look(from, p);
        };
        // Страница длиннее окна, а нужный раздел — за краем: у края она едет сама,
        // и колёсико при занятой кнопке работает.
        _edge.Tick += (_, _) =>
        {
            if (_from is not { } from || _ghost is null) { _edge.Stop(); return; }
            var p = Mouse.GetPosition(this);
            var at = TranslatePoint(p, PageView);
            if (at.X < 0 || at.X > PageView.ActualWidth || at.Y < -EdgeZone || at.Y > PageView.ActualHeight + EdgeZone) return;
            var by = at.Y < EdgeZone ? at.Y - EdgeZone : Math.Max(0, at.Y - PageView.ActualHeight + EdgeZone);
            ScrollPage(from, p, Math.Clamp(by / 3, -12, 12));
        };
        PreviewMouseWheel += (_, e) =>
        {
            if (_from is not { } from || _ghost is null) return;
            e.Handled = true;
            ScrollPage(from, e.GetPosition(this), -e.Delta / 2.0);
        };
        PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_from is not { } from) return;
            e.Handled = true;
            if (_ghost is null)
            {
                _from = null;
                Click(from.Id, from.Section, from.Index);
                return;
            }
            var p = e.GetPosition(this);
            var to = SectionAt(p);
            PutDown(from, to, to < 0 ? -1 : IndexAt(to, p));
        };
        LostMouseCapture += (_, _) => { if (_ghost is not null) EndDrag(); };
    }

    private const double EdgeZone = 36;
    private readonly System.Windows.Threading.DispatcherTimer _edge = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private ScrollViewer PageView => (ScrollViewer)_sections.Parent;

    private void ScrollPage(Held from, Point p, double by)
    {
        var to = Math.Clamp(PageView.VerticalOffset + by, 0, PageView.ScrollableHeight);
        if (to == PageView.VerticalOffset) return;
        PageView.ScrollToVerticalOffset(to);
        PageView.UpdateLayout();
        Look(from, p);
    }

    /// Раздел под курсором и место в нём.
    private void Look(Held from, Point p)
    {
        var to = SectionAt(p);
        Aim(to < 0 ? null : _boxes[to].Box);
        ShowPlace(from, to, to < 0 ? -1 : IndexAt(to, p));
    }

    internal void Click(int id, int section, int index)
    {
        if (section >= 0) { RemoveOne(section, index); return; }
        Add(id, _section);
        // Разделы длинные, и текущий бывает ниже края: показать, куда предмет лёг.
        UpdateLayout();
        TileOf(_section, id)?.BringIntoView();
    }

    // ── Взяли, несём, отпустили ─────────────────────────────────────────────

    private void Lift(Held from)
    {
        // Взяли за цену или название — картинка сама подъезжает под курсор.
        var hold = new Vector(Math.Clamp(_grab.X, 6, Pic - 6), Math.Clamp(_grab.Y, 6, Pic - 6));
        var (size, move) = (new ScaleTransform(1, 1, Pic / 2, Pic / 2), new TranslateTransform());
        var img = new Image { Source = ItemIcons.Cached(from.Id), Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        _ghost = new Border
        {
            Width = Pic, Height = Pic, Background = LoadoutUi.Card, BorderBrush = LoadoutUi.GoldText,
            BorderThickness = new Thickness(1.3), Child = img,
            RenderTransform = new TransformGroup { Children = { size, move } },
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 4, Direction = 270, Opacity = 0.65 },
        };
        _ghostLayer.Children.Add(_ghost);
        Run(size, ScaleTransform.ScaleXProperty, 1.12, SlideMs);
        Run(size, ScaleTransform.ScaleYProperty, 1.12, SlideMs);
        Run(move, TranslateTransform.XProperty, 0, SlideMs, hold.X - _grab.X);
        Run(move, TranslateTransform.YProperty, 0, SlideMs, hold.Y - _grab.Y);
        _grab = hold;
        _slots = null;
        _edge.Start();
        Run(from.Tile, OpacityProperty, 0.3, SlideMs);
    }

    private void PutDown(Held from, int to, int before)
    {
        var ghost = LetGo();
        if (to < 0 && from.Section >= 0)
        {
            // Вынесли со страницы — убрать совсем.
            Slide(() => { CloseGap(); RemoveAll(from.Section, from.Index); });
            Vanish(ghost);
            return;
        }
        var had = to >= 0 && _page.Sections[to].Items.Any(i => i.Id == from.Id);
        Slide(() =>
        {
            CloseGap();
            if (to < 0) return;
            if (from.Section < 0) { Add(from.Id, to, before); Highlight(to); }
            else Move(from.Section, from.Index, to, before);
        });
        if (from.Section < 0) Run(from.Tile, OpacityProperty, 1, SlideMs);
        var at = to < 0 ? from.Tile : TileOf(to, from.Id) ?? from.Tile;
        // Новая плитка проступает под подлетающей картинкой; прежняя уже на месте.
        if (!had) Run(at, OpacityProperty, 1, FlyMs, to < 0 ? null : 0);
        else if (from.Section == to) Run(at, OpacityProperty, 1, FlyMs, 0.3);
        Land(ghost, at, to);
    }

    /// Перенос оборвался: картинка возвращается, откуда взяли.
    private void EndDrag()
    {
        var from = _from;
        if (_ghost is null) { _from = null; return; }
        var ghost = LetGo();
        Slide(CloseGap);
        Run(from!.Tile, OpacityProperty, 1, FlyMs);
        Land(ghost, from.Tile, from.Section);
    }

    /// Руки свободны: дальше картинка долетает сама.
    private Border LetGo()
    {
        var ghost = _ghost!;
        _edge.Stop();
        Aim(null);
        (_from, _ghost) = (null, null);
        if (IsMouseCaptured) ReleaseMouseCapture();
        return ghost;
    }

    private void Land(Border ghost, FrameworkElement tile, int section)
    {
        if (!tile.IsVisible) { Vanish(ghost); return; }
        // Плитки ещё съезжаются — летим туда, где плитка встанет, а не где она сейчас.
        var to = PicOf(tile).TranslatePoint(default, _ghostLayer) - ShiftOf(tile);
        if (section >= 0) to -= ShiftOf(_boxes[section].Box);
        var view = section >= 0 ? PageView : _catalogScroll;
        var seen = new Rect(view.TranslatePoint(default, _ghostLayer), view.RenderSize);
        if (!seen.Contains(to + new Vector(Pic / 2, Pic / 2))) { Vanish(ghost); return; }
        var size = ((TransformGroup)ghost.RenderTransform).Children[0];
        Run(size, ScaleTransform.ScaleXProperty, 1, FlyMs);
        Run(size, ScaleTransform.ScaleYProperty, 1, FlyMs);
        Run(ghost, Canvas.LeftProperty, to.X, FlyMs);
        Run(ghost, Canvas.TopProperty, to.Y, FlyMs, done: () => _ghostLayer.Children.Remove(ghost));
    }

    private void Vanish(Border ghost)
    {
        var size = ((TransformGroup)ghost.RenderTransform).Children[0];
        Run(size, ScaleTransform.ScaleXProperty, 0.6, FlyMs);
        Run(size, ScaleTransform.ScaleYProperty, 0.6, FlyMs);
        Run(ghost, OpacityProperty, 0, FlyMs, done: () => _ghostLayer.Children.Remove(ghost));
    }

    // ── Место, куда встанет ─────────────────────────────────────────────────

    private void Aim(Border? box)
    {
        if (ReferenceEquals(box, _hot)) return;
        Edge(_hot, false);
        _hot = box;
        Edge(_hot, true);

        static void Edge(Border? b, bool on)
        {
            if (b is null) return;
            if (b.BorderBrush is not SolidColorBrush { IsFrozen: false } brush)
                b.BorderBrush = brush = new SolidColorBrush(((SolidColorBrush)LoadoutUi.Cyan).Color) { Opacity = 0 };
            Run(brush, System.Windows.Media.Brush.OpacityProperty, on ? 1 : 0, SlideMs);
        }
    }

    /// Раздвинуть предметы раздела. Такой в нём уже есть или предмет остаётся на своём
    /// месте — раздвигать нечего.
    private void ShowPlace(Held from, int to, int before)
    {
        (int, int)? place = null;
        if (to >= 0)
        {
            var items = _page.Sections[to].Items;
            if (before < 0) before = items.Count;
            var stays = from.Section == to ? before == from.Index || before == from.Index + 1 : items.Any(i => i.Id == from.Id);
            if (!stays) place = (to, before);
        }
        if (place == _place) return;
        Slide(() =>
        {
            CloseGap();
            if (place is not var (section, at)) return;
            _place = place;
            _gap = new Border
            {
                Width = from.Tile.ActualWidth, Height = Math.Max(Pic, from.Tile.ActualHeight), Margin = new Thickness(0, 0, 2, 8),
                Child = new Border
                {
                    Width = Pic, Height = Pic, VerticalAlignment = VerticalAlignment.Top, Background = LoadoutUi.CyanDim,
                    BorderBrush = LoadoutUi.Cyan, BorderThickness = new Thickness(1.3), CornerRadius = new CornerRadius(3),
                },
            };
            var row = _boxes[section].Items.Children;
            // В пустом разделе место занимает надпись «перетащи сюда».
            if (row.Count == 1) row[0].Visibility = Visibility.Collapsed;
            row.Insert(at, _gap);
            Run(_gap, OpacityProperty, 1, SlideMs, 0);
        });
    }

    private void CloseGap()
    {
        if (_gap?.Parent is WrapPanel row)
        {
            row.Children.Remove(_gap);
            row.Children[^1].Visibility = Visibility.Visible;
        }
        (_gap, _place) = (null, null);
    }

    private int SectionAt(Point p) => _boxes.FindIndex(b => Over(b.Box, p) && Over(PageView, p));

    /// Перед каким предметом раздела отпустили; мимо предметов — в конец. Меряем по
    /// местам без пустого: оно само двигает плитки, и ответ дрожал бы.
    private int IndexAt(int section, Point p)
    {
        var row = _boxes[section].Items;
        if (_slots?.Section != section)
            _slots = (section, [.. row.Children.Cast<FrameworkElement>().Where(x => x.Tag is int)
                .Select(x => new Rect((Point)VisualTreeHelper.GetOffset(x), x.RenderSize))]);
        var tiles = _slots.Value.Tiles;
        var at = TranslatePoint(p, row);
        if (tiles.Length == 0 || at.Y < tiles[0].Top) return -1;
        for (var i = 0; i < tiles.Length; i++)
        {
            if (at.Y > tiles[i].Bottom) continue;
            if (at.X <= tiles[i].Left + tiles[i].Width / 2) return i;
            // Правее последнего в ряду — сразу за ним, а не в конец раздела.
            if (i + 1 < tiles.Length && tiles[i + 1].Top > tiles[i].Top) return i + 1;
        }
        return -1;
    }

    private bool Over(FrameworkElement el, Point p)
    {
        var at = TranslatePoint(p, el);
        return el.IsVisible && at.X >= 0 && at.Y >= 0 && at.X <= el.ActualWidth && at.Y <= el.ActualHeight;
    }

    // ── Движение ────────────────────────────────────────────────────────────

    private static FrameworkElement PicOf(FrameworkElement tile) => (FrameworkElement)((StackPanel)tile).Children[0];

    private FrameworkElement? TileOf(int section, int id) => section >= _boxes.Count ? null
        : _boxes[section].Items.Children.OfType<FrameworkElement>().FirstOrDefault(x => x.Tag is int i && i == id);

    private static Vector ShiftOf(FrameworkElement el) => el.RenderTransform is TranslateTransform t ? new(t.X, t.Y) : default;

    /// Всё, что ездит: разделы в столбик и предметы в них. Ключ переживает перерисовку.
    private IEnumerable<(string Key, FrameworkElement El)> Movers()
    {
        for (var i = 0; i < _boxes.Count; i++)
        {
            yield return ($"#{i}", _boxes[i].Box);
            foreach (var x in _boxes[i].Items.Children.OfType<FrameworkElement>())
                if (x != _gap && x.Visibility == Visibility.Visible)
                    yield return (x.Tag is int id ? $"{i}:{id}" : $"{i}+", x);
        }
        if (_sections.Children.Count > 0) yield return ("add", (FrameworkElement)_sections.Children[^1]);
    }

    /// Поменять раскладку и плавно довести всё от прежних мест до новых.
    private void Slide(Action change)
    {
        var was = new Dictionary<string, Point>();
        foreach (var (key, el) in Movers()) was[key] = (Point)(VisualTreeHelper.GetOffset(el) + ShiftOf(el));
        change();
        _sections.UpdateLayout();
        foreach (var (key, el) in Movers())
        {
            var by = was.TryGetValue(key, out var old) ? old - (Point)VisualTreeHelper.GetOffset(el) : default;
            if (by.Length < 0.5) { el.RenderTransform = Transform.Identity; continue; }
            var t = new TranslateTransform();
            el.RenderTransform = t;
            Run(t, TranslateTransform.XProperty, 0, SlideMs, by.X);
            Run(t, TranslateTransform.YProperty, 0, SlideMs, by.Y);
        }
    }

    private static readonly IEasingFunction Ease = Frozen(new CubicEase { EasingMode = EasingMode.EaseOut });

    private static CubicEase Frozen(CubicEase e) { e.Freeze(); return e; }

    private static void Run(IAnimatable what, DependencyProperty prop, double to, int ms, double? from = null, Action? done = null)
    {
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { From = from, EasingFunction = Ease };
        if (done is not null) a.Completed += (_, _) => done();
        what.BeginAnimation(prop, a);
    }
}
