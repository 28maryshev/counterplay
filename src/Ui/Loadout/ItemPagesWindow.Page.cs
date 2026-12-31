using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Point = System.Windows.Point;
using TextBox = System.Windows.Controls.TextBox;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace Counterplay;

// «Настроить» — страница справа: разделы, перетаскивание, «Отменить», «Сохранить», экспорт.
internal sealed partial class ItemPagesWindow
{
    private readonly StackPanel _sections = new();
    private readonly ContentControl _undoHost = new();
    private readonly ContentControl _saveHost = new() { Margin = new Thickness(8, 0, 8, 0) };
    private readonly ContentControl _goHost = new();
    private readonly TextBlock _failText = LoadoutUi.Text("", 12, LoadoutUi.Bad);
    private readonly ContentControl _note = new();
    private Border _go = new();
    private string? _exported;   // отпечаток страницы, которую принял клиент
    private string? _failed;     // почему экспорт не вышел

    private readonly Canvas _ghostLayer = new() { IsHitTestVisible = false };
    private readonly List<(Border Box, WrapPanel Items)> _boxes = [];
    private (FrameworkElement Tile, int Id, int Section, int Index)? _from;
    private Point _start;
    private FrameworkElement? _ghost;
    private Border? _hot;

    private DockPanel PageColumn()
    {
        var foot = new DockPanel { Margin = new Thickness(0, 10, 12, 0) };
        DockPanel.SetDock(_failText, Dock.Bottom);
        foot.Children.Add(_failText);
        DockPanel.SetDock(_note, Dock.Top);
        foot.Children.Add(_note);
        // Три кнопки в ряд, по порядку действий (владелец, 31.12).
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        Grid.SetColumn(_saveHost, 1);
        Grid.SetColumn(_goHost, 2);
        row.Children.Add(_undoHost);
        row.Children.Add(_saveHost);
        row.Children.Add(_goHost);
        foot.Children.Add(row);
        var p = new DockPanel();
        DockPanel.SetDock(foot, Dock.Bottom);
        p.Children.Add(foot);
        p.Children.Add(new Border
        {
            Background = LoadoutUi.Field, BorderBrush = LoadoutUi.Bronze, BorderThickness = new Thickness(1.3),
            CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 10, 4, 6),
            Child = new ScrollViewer { Content = _sections, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        });
        return p;
    }

    private void RenderPage()
    {
        _sections.Children.Clear();
        _boxes.Clear();

        var top = new DockPanel { Margin = new Thickness(0, 0, 6, 4) };
        var del = LoadoutUi.Delete(DeletePage);
        del.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(del, Dock.Right);
        var (box, name) = LoadoutUi.Input(Loc.T("own.name"), _page.Name, LoadoutUi.Bronze);
        name.MaxLength = Loadouts.MaxName;
        name.FontWeight = FontWeights.Bold;
        name.Foreground = LoadoutUi.GoldText;
        Rename(name, t => _page.Name = t, () => _page.Name);
        top.Children.Add(del);
        top.Children.Add(box);
        _sections.Children.Add(top);

        for (var s = 0; s < _page.Sections.Count; s++) _sections.Children.Add(Section(s));
        var add = LoadoutUi.Button(Loc.T("own.addSection"), LoadoutUi.Look.Gold, () =>
        {
            Change(() => _page.Sections.Add(new Loadouts.ItemSection { Name = Loc.T("own.secNew") }), render: false);
            _section = _page.Sections.Count - 1;
            RenderPage();
        }, 36);
        add.Margin = new Thickness(0, 10, 6, 6);
        _sections.Children.Add(add);
        RenderFoot();
    }

    /// Название правится на месте; пустое не принимаем — в магазине раздел без имени не найти.
    private void Rename(TextBox box, Action<string> set, Func<string> get)
    {
        var fresh = true;   // «Отменить» отменяет всё переименование, а не по букве
        box.GotKeyboardFocus += (_, _) => fresh = true;
        box.TextChanged += (_, _) =>
        {
            var t = Loadouts.Clip(box.Text);
            if (t.Length == 0 || t == get()) return;
            if (fresh) Change(() => set(t), render: false);
            else { set(t); RenderFoot(); }
            fresh = false;
        };
        box.LostKeyboardFocus += (_, _) => { if (Loadouts.Clip(box.Text).Length == 0) box.Text = get(); };
    }

    private Border Section(int index)
    {
        var sec = _page.Sections[index];
        var head = new DockPanel();
        var x = LoadoutUi.Text("✕", 13, LoadoutUi.Muted);
        x.Padding = new Thickness(8, 4, 8, 4);
        x.Cursor = System.Windows.Input.Cursors.Hand;
        x.ToolTip = Loc.T("own.removeSection");
        LoadoutUi.OnClick(x, () => Remove(sec.Name, () => _page.Sections.RemoveAt(index)));
        DockPanel.SetDock(x, Dock.Right);
        head.Children.Add(x);
        var name = new TextBox
        {
            Text = sec.Name, FontSize = 14, FontWeight = FontWeights.Bold, MaxLength = Loadouts.MaxName,
            Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 4, 0, 4), Foreground = LoadoutUi.Strong,
        };
        name.GotKeyboardFocus += (_, _) => Highlight(index);
        Rename(name, t => sec.Name = t, () => sec.Name);
        head.Children.Add(name);

        var items = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        for (var i = 0; i < sec.Items.Count; i++)
        {
            var at = i;
            items.Children.Add(LoadoutUi.Item(sec.Items[i].Id, sec.Items[i].Count, el => Carry(el, sec.Items[at].Id, index, at),
                () => RemoveAll(index, at), sec.Items[i].Name));
        }
        var hint = LoadoutUi.Text(sec.Items.Count == 0 ? Loc.T("own.dropHere") : "+", sec.Items.Count == 0 ? 13 : 20, LoadoutUi.Muted);
        hint.HorizontalAlignment = HorizontalAlignment.Center;
        var put = new Border
        {
            Child = hint, Height = 48, MinWidth = 48, BorderBrush = LoadoutUi.Edge, BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(3), Margin = new Thickness(sec.Items.Count == 0 ? 0 : 15, 0, 0, 8),
            Padding = new Thickness(sec.Items.Count == 0 ? 16 : 0, 0, sec.Items.Count == 0 ? 16 : 0, 0),
            VerticalAlignment = VerticalAlignment.Top, Background = System.Windows.Media.Brushes.Transparent,
        };
        items.Children.Add(put);

        var body = new StackPanel();
        body.Children.Add(new Border
        { Child = head, BorderBrush = LoadoutUi.Bronze, BorderThickness = new Thickness(0, 0, 0, 1) });
        body.Children.Add(items);
        var b = new Border
        {
            Child = body, Padding = new Thickness(6, 2, 6, 0), Margin = new Thickness(0, 6, 6, 0),
            CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1.3),
            BorderBrush = System.Windows.Media.Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand,
        };
        LoadoutUi.OnClick(b, () => Highlight(index));
        _boxes.Add((b, items));
        Shade(b, index == _section);
        return b;
    }

    private static void Shade(Border b, bool on) =>
        b.Background = on ? LoadoutUi.GoldDim : System.Windows.Media.Brushes.Transparent;

    /// Раздел, куда попадёт клик по предмету слева.
    internal void Highlight(int section)
    {
        _section = section;
        for (var i = 0; i < _boxes.Count; i++) Shade(_boxes[i].Box, i == section);
    }

    private void RenderFoot()
    {
        // Правка — сразу в черновик: погаснет свет, а она на месте.
        if (Dirty) LoadoutDrafts.SetItems(_page); else LoadoutDrafts.DropItems(_page.Id);
        var unsaved = Dirty || !_stored;
        var undo = LoadoutUi.Button(Loc.T("own.undo"), LoadoutUi.Look.Plain, Undo, 44, 14);
        undo.ToolTip = Loc.T("own.undoTip");
        LoadoutUi.Enable(undo, _undo.Count > 0);
        _undoHost.Content = undo;
        var save = LoadoutUi.Button(Loc.T(unsaved ? "own.save" : "own.saved"), LoadoutUi.Look.Gold, Save, 44, 14);
        LoadoutUi.Enable(save, unsaved);
        _saveHost.Content = save;
        var done = _exported is not null && _exported == _page.Print();
        _go = LoadoutUi.Button(Loc.T("own.export"), done ? LoadoutUi.Look.Green : LoadoutUi.Look.CyanFull,
                               () => _ = ExportAsync(), 44, 14);
        LoadoutUi.Enable(_go, _page.Sections.Any(s => s.Items.Count > 0));
        _goHost.Content = _elsewhere is null ? _go : Elsewhere(_elsewhere);
        _note.Content = _removed is { } what ? Note(Loc.T("own.removed", what), Undo)
            : _gone is { } gone ? Note(Loc.T("own.pageDeleted", gone.Edited.Name), BringPageBack) : null;
        _failText.Text = _failed ?? "";
        _failText.TextWrapping = TextWrapping.Wrap;
        _failText.Visibility = _failed is null ? Visibility.Collapsed : Visibility.Visible;
        _failed = null;
    }

    /// Окно осталось от прошлого чемпиона: отправлять отсюда уже незачем.
    private static TextBlock Elsewhere(string champion)
    {
        var t = LoadoutUi.Text(Loc.T("own.otherChamp", champion), 13, LoadoutUi.GoldText, bold: true);
        t.TextWrapping = TextWrapping.Wrap;
        t.TextAlignment = TextAlignment.Center;
        return t;
    }

    /// Что убрали или удалили — и «Вернуть».
    private static DockPanel Note(string text, Action back)
    {
        var b = LoadoutUi.Button(Loc.T("own.bringBack"), LoadoutUi.Look.Cyan, back, 30);
        b.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(b, Dock.Right);
        return new DockPanel { Margin = new Thickness(2, 0, 0, 8), Children = { b, LoadoutUi.Text(text, 13, LoadoutUi.Muted) } };
    }

    internal bool Dirty => _page.Print() != _saved;

    // ── Перетаскивание ──────────────────────────────────────────────────────

    /// Плитку можно нести или нажать: в каталоге нажатие добавляет в подсвеченный
    /// раздел, на странице — убирает.
    private void Carry(FrameworkElement el, int id, int section, int index) =>
        el.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _from = (el, id, section, index);
            _start = e.GetPosition(this);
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
                CaptureMouse();
                _ghost = LoadoutUi.Item(from.Id, 1, _ => { });
                _ghost.Opacity = 0.92;
                _ghostLayer.Children.Add(_ghost);
            }
            var at = e.GetPosition(_ghostLayer);
            Canvas.SetLeft(_ghost, at.X - 39);
            Canvas.SetTop(_ghost, at.Y - 30);
            var to = SectionAt(p);
            Aim(to < 0 ? null : _boxes[to].Box);
        };
        PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_from is not { } from) return;
            var dragged = _ghost is not null;
            var p = e.GetPosition(this);
            var to = SectionAt(p);
            var before = to < 0 ? -1 : IndexAt(to, p);
            EndDrag();
            e.Handled = true;
            if (!dragged) Click(from.Id, from.Section, from.Index);
            else if (to >= 0 && from.Section < 0) { Add(from.Id, to, before); Highlight(to); }
            else if (to >= 0) Move(from.Section, from.Index, to, before);
            // Вынесли со страницы — убрать совсем.
            else if (from.Section >= 0) RemoveAll(from.Section, from.Index);
        };
        LostMouseCapture += (_, _) => { if (_ghost is not null) EndDrag(); };
    }

    internal void Click(int id, int section, int index)
    {
        if (section < 0) Add(id, _section);
        else RemoveOne(section, index);
    }

    private void Aim(Border? box)
    {
        if (ReferenceEquals(box, _hot)) return;
        if (_hot is not null) _hot.BorderBrush = System.Windows.Media.Brushes.Transparent;
        _hot = box;
        if (_hot is not null) _hot.BorderBrush = LoadoutUi.Cyan;
    }

    private void EndDrag()
    {
        var had = _ghost is not null;
        Aim(null);
        _ghostLayer.Children.Clear();
        (_from, _ghost) = (null, null);
        if (had && IsMouseCaptured) ReleaseMouseCapture();
    }

    private int SectionAt(Point p) => _boxes.FindIndex(b => Over(b.Box, p) && Over((FrameworkElement)_sections.Parent, p));

    /// Перед каким предметом раздела отпустили; мимо предметов — в конец.
    private int IndexAt(int section, Point p)
    {
        var tiles = _boxes[section].Items.Children;
        for (var i = 0; i < tiles.Count - 1; i++)
        {
            var el = (FrameworkElement)tiles[i];
            var at = TranslatePoint(p, el);
            if (at.Y >= 0 && at.Y <= el.ActualHeight && at.X <= el.ActualWidth / 2) return i;
        }
        return -1;
    }

    private bool Over(FrameworkElement el, Point p)
    {
        var at = TranslatePoint(p, el);
        return el.IsVisible && at.X >= 0 && at.Y >= 0 && at.X <= el.ActualWidth && at.Y <= el.ActualHeight;
    }
}
