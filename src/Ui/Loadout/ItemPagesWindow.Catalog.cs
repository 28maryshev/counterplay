using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Image = System.Windows.Controls.Image;
using TextBox = System.Windows.Controls.TextBox;

namespace Counterplay;

// «Настроить» — каталог: поиск, классы значками, столбик характеристик, предметы.
internal sealed partial class ItemPagesWindow
{
    private ItemCatalog.Class _class = ItemCatalog.Class.All;
    private ItemCatalog.Stat _stats;
    private TextBox _query = null!;
    private readonly TextBlock _classText = LoadoutUi.Text("", 13, LoadoutUi.GoldText, bold: true);
    private readonly UniformGrid _classes = new() { Rows = 1 };
    private readonly StackPanel _filters = new() { Width = 34 };
    private readonly WrapPanel _catalog = new();
    private ScrollViewer _catalogScroll = null!;

    // Плитки держим: фильтр только прячет лишние, а не рисует две сотни заново.
    private readonly Dictionary<int, FrameworkElement> _tiles = [];

    internal IReadOnlyList<int> Shown => [.. _catalog.Children.OfType<FrameworkElement>().Select(x => x.Tag).OfType<int>()];

    private Grid CatalogColumn()
    {
        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        top.Children.Add(LoadoutUi.Caption(Loc.T("own.findItem")));
        (var box, _query) = LoadoutUi.Input(Loc.T("own.itemName"));
        _query.TextChanged += (_, _) => RenderTiles();
        top.Children.Add(box);
        var head = LoadoutUi.Row(LoadoutUi.Text(Loc.T("own.itemSections") + " ", 13, LoadoutUi.Muted), _classText);
        head.Margin = new Thickness(0, 10, 0, 4);
        top.Children.Add(head);
        top.Children.Add(new Border
        { Child = _classes, BorderBrush = LoadoutUi.Bronze, BorderThickness = new Thickness(0, 0, 0, 1) });

        var side = new Border
        {
            Child = new ScrollViewer { Content = _filters, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden },
            BorderBrush = LoadoutUi.Bronze, BorderThickness = new Thickness(0, 0, 1, 0), Margin = new Thickness(0, 0, 6, 0),
        };
        _catalogScroll = new ScrollViewer { Content = _catalog, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var bottom = new DockPanel();
        DockPanel.SetDock(side, Dock.Left);
        bottom.Children.Add(side);
        bottom.Children.Add(_catalogScroll);

        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(bottom, 1);
        g.Children.Add(top);
        g.Children.Add(bottom);
        return g;
    }

    internal static string NameOf(ItemCatalog.Class c) => Loc.T("own.cls." + c.ToString().ToLowerInvariant());
    internal static string NameOf(ItemCatalog.Stat s) => Loc.T("own.stat." + s.ToString().ToLowerInvariant());

    private void RenderCatalog()
    {
        var chosen = ItemCatalog.Filters.SelectMany(g => g).Where(s => _stats.HasFlag(s)).Select(NameOf);
        _classText.Text = string.Join(", ", chosen.Prepend(NameOf(_class)));

        _classes.Children.Clear();
        foreach (var c in Enum.GetValues<ItemCatalog.Class>())
            _classes.Children.Add(Toggle(ShopIcons.Of(c), 26, 40, _class == c, NameOf(c), below: true, () => Choose(c)));

        _filters.Children.Clear();
        _filters.Children.Add(Toggle(ShopIcons.Reset, 20, 27, false, Loc.T("own.stat.reset"), below: false, () => Choose(ItemCatalog.Stat.None)));
        foreach (var group in ItemCatalog.Filters)
        {
            foreach (var s in group)
                _filters.Children.Add(Toggle(ShopIcons.Of(s), 20, 27, _stats.HasFlag(s), NameOf(s), below: false, () => Choose(s)));
            if (group != ItemCatalog.Filters[^1])
                _filters.Children.Add(new Border { Height = 1, Background = LoadoutUi.Bronze, Margin = new Thickness(6, 4, 8, 4) });
        }
        RenderTiles();
    }

    internal void Choose(ItemCatalog.Class c)
    {
        _class = c;
        RenderCatalog();
    }

    /// Характеристики складываются: предмет должен давать все выбранные. None — сброс.
    internal void Choose(ItemCatalog.Stat s)
    {
        _stats = s == ItemCatalog.Stat.None ? ItemCatalog.Stat.None : _stats ^ s;
        RenderCatalog();
    }

    private void RenderTiles()
    {
        _catalog.Children.Clear();
        foreach (var e in ItemCatalog.Find(_class, _stats, _query.Text.Trim()))
        {
            if (!_tiles.TryGetValue(e.Id, out var tile))
                _tiles[e.Id] = tile = LoadoutUi.Item(e.Id, 1, el => Carry(el, e.Id, -1, -1));
            _catalog.Children.Add(tile);
        }
        if (_catalog.Children.Count == 0)
            _catalog.Children.Add(LoadoutUi.Text(Loc.T("own.notFound"), 13, LoadoutUi.Muted));
        _catalogScroll.ScrollToTop();
    }

    private static Border Toggle(ImageSource? icon, double size, double height, bool on, string name, bool below, Action click)
    {
        var img = new Image { Source = icon, Width = size, Height = size, Opacity = on ? 1 : 0.7 };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var b = new Border
        {
            Child = img, Height = height, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = name, Tag = name,
            Background = on ? LoadoutUi.GoldDim : System.Windows.Media.Brushes.Transparent,
            BorderBrush = on ? LoadoutUi.GoldText : System.Windows.Media.Brushes.Transparent,
            BorderThickness = below ? new Thickness(0, 0, 0, 3) : new Thickness(3, 0, 0, 0),
        };
        LoadoutUi.OnClick(b, click);
        return b;
    }
}
