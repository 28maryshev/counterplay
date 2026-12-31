using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace Counterplay;

/// <summary>
/// Кирпичики окон «Быстрый выбор», «Свои руны» и «Настроить»: цвета, кнопки,
/// круглые иконки рун. Кнопки срабатывают на нажатие, как и всё в окне драфта.
/// </summary>
internal static class LoadoutUi
{
    public static readonly Brush Strong = Rgb(0xE6, 0xED, 0xF3);
    public static readonly Brush Muted = Rgb(0x9F, 0xB3, 0xC8);
    public static readonly Brush Edge = Rgb(0x41, 0x60, 0x7A);
    public static readonly Brush Cyan = Rgb(0x36, 0xD6, 0xE7);
    public static readonly Brush CyanDim = Argb(0x2B, 0x36, 0xD6, 0xE7);
    public static readonly Brush CyanText = Rgb(0xA9, 0xF1, 0xFA);
    public static readonly Brush DarkText = Rgb(0x04, 0x20, 0x2A);
    public static readonly Brush Gold = Rgb(0xC8, 0x9B, 0x3C);
    public static readonly Brush GoldDim = Argb(0x24, 0xC8, 0x9B, 0x3C);
    public static readonly Brush GoldText = Rgb(0xF0, 0xD4, 0x8A);
    public static readonly Brush Bronze = Rgb(0x78, 0x5A, 0x28);
    public static readonly Brush Bad = Rgb(0xE0, 0x5B, 0x5B);
    public static readonly Brush Cross = Rgb(0xD0, 0x3A, 0x3A);
    public static readonly Brush Card = Rgb(0x1A, 0x28, 0x36);
    public static readonly Brush Field = Rgb(0x07, 0x11, 0x1D);
    public static readonly Brush Block = Rgb(0x21, 0x2C, 0x38);
    public static readonly Brush BlockHead = Rgb(0x36, 0x46, 0x58);
    public static readonly Brush Disc = Rgb(0x0F, 0x18, 0x22);

    // Принятое клиентом — зелёным (владелец, 31.12).
    public static readonly Brush Green = Rgb(0x57, 0xC9, 0x8A);
    public static readonly Brush GreenDim = Argb(0x33, 0x57, 0xC9, 0x8A);

    private static Brush Rgb(byte r, byte g, byte b) => Argb(0xFF, r, g, b);

    private static Brush Argb(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

    public static TextBlock Text(string s, double size, Brush brush, bool bold = false) => new()
    {
        Text = s, FontSize = size, Foreground = brush, TextTrimming = TextTrimming.CharacterEllipsis,
        FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
    };

    /// Подпись раздела окна.
    public static TextBlock Caption(string s)
    {
        var t = Text(s, 13, Muted);
        t.Margin = new Thickness(0, 0, 0, 6);
        return t;
    }

    public enum Look { Cyan, CyanFull, Gold, Plain, Green }

    /// Кнопка с текстом. Tag — для проверок и поиска не нужен: ищут по подписи.
    public static Border Button(string text, Look look, Action click, double height = 34, double size = 13)
    {
        var (bg, edge, fg) = look switch
        {
            Look.CyanFull => (Cyan, Cyan, DarkText),
            Look.Cyan => (CyanDim, (Brush)System.Windows.Media.Brushes.Transparent, CyanText),
            Look.Gold => (GoldDim, Gold, GoldText),
            Look.Green => (GreenDim, Green, Green),
            _ => (Card, Edge, Strong),
        };
        var label = Text(text, size, fg, bold: true);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        var b = new Border
        {
            Child = label, Background = bg, BorderBrush = edge, BorderThickness = new Thickness(1.3),
            CornerRadius = new CornerRadius(7), Padding = new Thickness(12, 0, 12, 0), Height = height,
            Cursor = Cursors.Hand,
        };
        OnClick(b, click);
        return b;
    }

    /// «Удалить»: срабатывает второе нажатие. Двойной щелчок за два не считаем, а
    /// передумал — через четыре секунды кнопка снова обычная.
    public static Border Delete(Action act)
    {
        DateTime? asked = null;
        Border b = null!;
        var calm = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        calm.Tick += (_, _) =>
        {
            calm.Stop();
            asked = null;
            ((TextBlock)b.Child).Text = Loc.T("own.delete");
        };
        b = Button(Loc.T("own.delete"), Look.Plain, () =>
        {
            if (asked is { } at)
            {
                if (DateTime.UtcNow - at < TimeSpan.FromMilliseconds(500)) return;
                calm.Stop();
                act();
                return;
            }
            asked = DateTime.UtcNow;
            ((TextBlock)b.Child).Text = Loc.T("own.deleteSure");
            calm.Start();
        }, 36);
        return b;
    }

    public static void Enable(FrameworkElement b, bool on)
    {
        b.IsEnabled = on;
        b.Opacity = on ? 1 : 0.45;
    }

    public static void OnClick(UIElement el, Action click) => el.MouseLeftButtonDown += (_, e) =>
    {
        e.Handled = true;
        click();
    };

    /// Поле ввода с подсказкой внутри, пока пусто.
    public static (Grid Box, TextBox Input) Input(string hint, string text = "", Brush? edge = null)
    {
        var input = new TextBox
        {
            Text = text, FontSize = 14, Height = 36, Background = Field, BorderBrush = edge ?? Edge,
            Foreground = Strong, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 0, 8, 0),
        };
        var ghost = Text(hint, 14, Muted);
        ghost.IsHitTestVisible = false;
        ghost.Margin = new Thickness(11, 0, 8, 0);
        ghost.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        input.TextChanged += (_, _) => ghost.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var g = new Grid();
        g.Children.Add(input);
        g.Children.Add(ghost);
        return (g, input);
    }

    /// <summary>
    /// Круглая иконка-кнопка. <paramref name="inset"/> — доля поля вокруг картинки:
    /// значки деревьев и осколков квадратные и без него вылезают за кружок.
    /// <paramref name="off"/> — яркость невыбранной; <paramref name="live"/> = false —
    /// дерево ещё не выбрано: едва видна и не нажимается. <paramref name="tip"/> —
    /// показывать ли название под курсором.
    /// </summary>
    public static Border Round(ImageSource? img, double size, bool on, Brush ring, double inset,
                               string name, bool tip, Action click, double off = 0.32, bool live = true)
    {
        var g = new Grid();
        g.Children.Add(new Ellipse { Fill = Disc });
        if (img is not null)
        {
            var pic = new Image { Source = img, Stretch = Stretch.Uniform, Margin = new Thickness(size * inset) };
            RenderOptions.SetBitmapScalingMode(pic, BitmapScalingMode.HighQuality);
            g.Children.Add(pic);
        }
        g.Children.Add(new Ellipse { Stroke = on ? ring : Edge, StrokeThickness = on ? 2.4 : 1 });
        var b = new Border
        {
            Width = size, Height = size, Child = g, Opacity = on ? 1 : off, Cursor = Cursors.Hand,
            Background = System.Windows.Media.Brushes.Transparent, ToolTip = tip ? name : null, Tag = name,
        };
        if (!live)
        {
            b.Opacity = 0.13;
            b.IsHitTestVisible = false;
            return b;
        }
        ToolTipService.SetInitialShowDelay(b, 500);
        b.MouseEnter += (_, _) => b.Opacity = 1;
        b.MouseLeave += (_, _) => b.Opacity = on ? 1 : off;
        OnClick(b, click);
        return b;
    }

    /// Картинка руны кружком — просто показать, без нажатия.
    public static Image Rune(int id, double size)
    {
        var i = new Image { Source = RuneIcons.Cached(id), Width = size, Height = size };
        Tips.Rune(i, id);
        RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality);
        return i;
    }

    /// «A», «B» и «C» — названия страниц в сообщениях.
    public static string Names(IEnumerable<string> names)
    {
        var all = names.Select(n => Loc.T("own.quoted", n)).ToList();
        return all.Count < 2 ? string.Concat(all) : Loc.T("own.and", string.Join(Loc.ListSep, all.SkipLast(1)), all[^1]);
    }

    /// На странице руна, которую Riot убрал из игры: клиент её не примет.
    public static bool Gone(Loadouts.SavedRunes page) =>
        RuneIcons.Loaded && page.Perks.Concat(page.Secondary).Any(id => id != 0 && !RuneIcons.Known(id));

    /// «Пропущено: …» — предметы страницы, которых в игре больше нет. null — все на месте.
    public static string? Skipped(Loadouts.ItemPage page)
    {
        var gone = page.Sections.SelectMany(s => s.Items).Where(i => !ItemIcons.InPatch(i.Id)).DistinctBy(i => i.Id).ToList();
        return gone.Count == 0 ? null : Loc.T("own.skipped", Names(gone.Select(i => i.Name ?? $"#{i.Id}")));
    }

    public static StackPanel Row(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var x in items) p.Children.Add(x);
        return p;
    }

    /// Плитка предмета: картинка, цена, название (окно «Настроить»).
    /// <param name="remove">Есть — под курсором в углу красный крестик.</param>
    /// <param name="was">Как предмет назывался: его могли убрать из игры.</param>
    public static FrameworkElement Item(int id, int count, Action<FrameworkElement> wire, Action? remove = null, string? was = null)
    {
        var gone = !ItemIcons.InPatch(id);
        const double pic = 48;
        var top = new Grid { Width = pic, Height = pic, HorizontalAlignment = HorizontalAlignment.Center };
        var img = new Image { Source = ItemIcons.Cached(id), Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        top.Children.Add(new Border { Background = Card, BorderBrush = Bronze, BorderThickness = new Thickness(1.3), Child = img });
        if (count > 1)
            top.Children.Add(new Border
            {
                Background = Field, CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 0, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 2, 2), Child = Text(count.ToString(), 11, Strong, bold: true),
            });
        var cost = Text(ItemIcons.CostOf(id).ToString(), 11, GoldText, bold: true);
        cost.HorizontalAlignment = HorizontalAlignment.Center;
        var name = new TextBlock
        {
            Text = gone ? "⚠ " + (was ?? $"#{id}") : ItemIcons.NameOf(id), FontSize = 10.5, Foreground = gone ? Bad : Strong, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, MaxHeight = 44, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var p = new StackPanel
        {
            Width = 77, Margin = new Thickness(0, 0, 2, 8), Cursor = Cursors.Hand, Tag = id,
            Background = System.Windows.Media.Brushes.Transparent,
        };
        p.Children.Add(top);
        p.Children.Add(cost);
        p.Children.Add(name);
        if (gone) p.ToolTip = Loc.T("own.itemGone"); else Tips.Item(p, id);
        wire(p);
        if (remove is not null)
        {
            var mark = Text("✕", 10, System.Windows.Media.Brushes.White, bold: true);
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            var x = new Border
            {
                Child = mark, Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Cross,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -5, -7, 0), Visibility = Visibility.Hidden, ToolTip = Loc.T("own.removeItem"),
            };
            OnClick(x, remove);
            top.Children.Add(x);
            p.MouseEnter += (_, _) => x.Visibility = Visibility.Visible;
            p.MouseLeave += (_, _) => x.Visibility = Visibility.Hidden;
        }
        return p;
    }
}
