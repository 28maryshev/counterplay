using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Counterplay;

/// <summary>
/// «Руны с других аккаунтов»: вошли в аккаунт — что добавилось в запас. Слева слоты
/// клиента, их никто не трогал; справа запас, новое сверху и выделено, у каждой
/// страницы — с какого она аккаунта (владелец, 02.01.2027).
///
/// Только показ: фокуса не забирает и ничего не меняет. Закрыл игрок — второй раз о том
/// же не говорим; закрыла программа (драфт, игра) — скажем позже.
/// </summary>
internal sealed class MovedRunesWindow : Window
{
    private readonly SlotBoard _board;
    private readonly Loadouts.RunesNews _news;
    private readonly StackPanel _slots = new(), _reserve = new();
    private bool _quiet;

    /// Чьи слоты показаны.
    public string Account { get; }

    /// Игрок попросил открыть «Свои руны».
    public event Action? OpenRunes;

    public MovedRunesWindow(SlotBoard board, Loadouts.RunesNews news)
    {
        (_board, _news, Account) = (board, news, board.Account ?? "");
        Title = Loc.T("own.newsTitle");
        Background = new System.Windows.Media.SolidColorBrush(PoolSettingsWindow.Bg);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowActivated = false;
        PoolUi.Apply(this);
        var chrome = PoolUi.Chrome(this, Title, Layout(), resizable: true);
        Content = chrome;
        WindowScale.Apply(this, chrome, 800, 520, 560, 320);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Closed += (_, _) =>
        {
            if (_quiet) return;
            Loadouts.Told(Account, _news);
            _ = SyncClient.AfterEditAsync(PoolStore.AccountPuuid, "свои руны: прочитано");
        };
        Loaded += async (_, _) =>
        {
            await RuneIcons.WarmAsync(CancellationToken.None);
            if (IsLoaded) Render();
        };
        Render();
    }

    /// Закрыть, не считая прочитанным: начался драфт или игра, сменился аккаунт.
    public void CloseQuietly()
    {
        _quiet = true;
        Close();
    }

    private Grid Layout()
    {
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        void Line(string text, double size, System.Windows.Media.Brush brush, bool bold = false)
        {
            var t = LoadoutUi.Text(text, size, brush, bold);
            t.TextWrapping = TextWrapping.Wrap;
            t.Margin = new Thickness(0, 0, 0, 3);
            head.Children.Add(t);
        }
        if (_news.Added.Count > 0) Line(Loc.T("own.newsAdded", _news.Added.Count), 16, LoadoutUi.GoldText, bold: true);
        if (_news.Copies > 0) Line(Loc.T("own.newsCopies", _news.Copies), _news.Added.Count > 0 ? 13 : 16, LoadoutUi.GoldText, bold: _news.Added.Count == 0);
        Line(Loc.T("own.newsCalm"), 13, LoadoutUi.Strong);

        var cols = new Grid();
        cols.ColumnDefinitions.Add(new ColumnDefinition());
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        cols.ColumnDefinitions.Add(new ColumnDefinition());
        void Column(int at, string caption, StackPanel list)
        {
            var c = LoadoutUi.Caption(caption);
            DockPanel.SetDock(c, Dock.Top);
            var col = new DockPanel { Children = { c, new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } } };
            Grid.SetColumn(col, at);
            cols.Children.Add(col);
        }
        Column(0, Loc.T("own.newsStay"), _slots);
        Column(2, Loc.T("own.reserve"), _reserve);

        var open = LoadoutUi.Button(Loc.T("own.newsOpen"), LoadoutUi.Look.Gold, () => { Close(); OpenRunes?.Invoke(); }, 38, 14);
        var close = LoadoutUi.Button(Loc.T("own.newsClose"), LoadoutUi.Look.Cyan, Close, 38, 14);
        close.Margin = new Thickness(8, 0, 0, 0);
        var foot = LoadoutUi.Row(open, close);
        foot.Margin = new Thickness(0, 10, 0, 0);

        var g = new Grid { Margin = new Thickness(16, 14, 16, 14) };
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition());
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(cols, 1);
        Grid.SetRow(foot, 2);
        g.Children.Add(head);
        g.Children.Add(cols);
        g.Children.Add(foot);
        return g;
    }

    private void Render()
    {
        _slots.Children.Clear();
        _reserve.Children.Clear();
        for (var i = 0; i < _board.Slots.Length; i++)
        {
            var row = new DockPanel();
            var num = OwnRunesWindow.Number(i + 1, new Thickness(0, 0, 8, 0));
            DockPanel.SetDock(num, Dock.Left);
            row.Children.Add(num);
            row.Children.Add(_board.Slots[i] is { } page ? OwnRunesWindow.Face(page) : LoadoutUi.Text(Loc.T("own.slotEmpty"), 13, LoadoutUi.Muted));
            _slots.Children.Add(Box(row, LoadoutUi.Cyan, dashed: false));
        }

        foreach (var p in _news.Added) _reserve.Children.Add(Added(p));
        var rest = _board.Reserve.Where(r => _news.Added.All(a => a.Id != r.Id)).ToList();
        if (rest.Count > 0 && _news.Added.Count > 0)
        {
            var was = LoadoutUi.Caption(Loc.T("own.newsBefore"));
            was.Margin = new Thickness(0, 8, 0, 6);
            _reserve.Children.Add(was);
        }
        foreach (var p in rest) _reserve.Children.Add(Box(OwnRunesWindow.Face(p), LoadoutUi.Edge, dashed: true));
        if (_reserve.Children.Count == 0) _reserve.Children.Add(LoadoutUi.Text(Loc.T("own.newsEmpty"), 13, LoadoutUi.Muted));
    }

    /// Новая в запасе: золотая рамка и подпись, откуда она.
    private static Border Added(Loadouts.SavedRunes page)
    {
        var from = LoadoutUi.Text(page.Account is null ? Loc.T("own.newsOld")
            : Loadouts.OwnerName(page) is { } n ? Loc.T("own.newsFrom", n) : Loc.T("own.newsOther"), 12, LoadoutUi.GoldText);
        from.Margin = new Thickness(44, 4, 0, 0);
        var b = Box(new StackPanel { Children = { OwnRunesWindow.Face(page), from } }, LoadoutUi.Gold, dashed: true);
        b.Background = LoadoutUi.GoldDim;
        return b;
    }

    private static Border Box(UIElement child, System.Windows.Media.Brush edge, bool dashed)
    {
        var b = OwnRunesWindow.RowBox(child, edge, dashed);
        b.Cursor = System.Windows.Input.Cursors.Arrow;   // нажимать здесь нечего
        return b;
    }
}
