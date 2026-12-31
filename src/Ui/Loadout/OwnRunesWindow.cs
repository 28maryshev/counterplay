using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace Counterplay;

/// <summary>
/// «Свои руны»: слева слоты аккаунта в клиенте, справа запас программы. Слотов
/// ровно столько, сколько даёт аккаунт. Страницу тянут на слот (OwnRunesWindow.Drag.cs)
/// или жмут «В слот» — тогда на слотах появляется «Сюда». Карандаш открывает
/// правку здесь же (OwnRunesWindow.Edit.cs). Перестановки — <see cref="SlotBoard"/>.
/// </summary>
internal sealed partial class OwnRunesWindow : Window
{
    /// Включили страницу: название и руны — панель драфта покажет, что применено.
    public event Action<string, RunePage>? Enabled;

    private readonly SlotBoard _board;
    private readonly IReadOnlyList<RunePage> _popular;
    private readonly int _version = Loadouts.Version;
    private readonly Grid _root = new() { Margin = new Thickness(16, 14, 16, 14) };

    private readonly StackPanel _count = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _slotList = new();
    private readonly StackPanel _reserveList = new();
    private readonly TextBlock _reserveCount = LoadoutUi.Text("", 13, LoadoutUi.GoldText, bold: true);
    private readonly TextBox _search;
    private readonly Border _new;
    private readonly ContentControl _save = new() { HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ContentControl _others = new();
    private readonly TextBlock _say = LoadoutUi.Text("", 13, LoadoutUi.Muted);
    private readonly Grid _pages;
    private string? _pick;     // страница запаса, которой ищут слот
    private bool _busy;
    private bool _room;        // открыто, чтобы освободить место: вопросы о других аккаунтах — потом

    internal SlotBoard Board => _board;

    /// Аккаунт, чьи слоты на экране.
    private string? Puuid { get; set; } = PoolStore.AccountPuuid;

    public OwnRunesWindow(Func<SlotsClient?> client, IReadOnlyList<RunePage> popular)
    {
        _board = new SlotBoard(client);
        _popular = popular;
        Title = Loc.T("own.runes");
        Background = new SolidColorBrush(PoolSettingsWindow.Bg);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        PoolUi.Apply(this);

        (var searchBox, _search) = LoadoutUi.Input(Loc.T("own.find"));
        _search.TextChanged += (_, _) => RenderReserve();
        _new = LoadoutUi.Button(Loc.T("own.new"), LoadoutUi.Look.Cyan, () => Edit(null), 36);
        _pages = Layout(searchBox);
        _root.Children.Add(_pages);
        _root.Children.Add(_ghostLayer);

        var chrome = PoolUi.Chrome(this, Title, _root, resizable: true, side: DraftClock.Face(this));
        Content = chrome;
        WindowScale.Apply(this, chrome, 840, 520, 700, 400, AppSettings.PlaceOf("runes"));
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (_editing) _ = BackAsync(); else if (_pick is not null) { _pick = null; Render(); } else Close();
        };
        WireDrag();
        Loadouts.Changed += OnStoreChanged;
        Closed += (_, _) => Loadouts.Changed -= OnStoreChanged;
        Loaded += async (_, _) => await StartAsync();
        Closing += OnClosing;
        // Правки едут на другие компьютеры сразу, как и прочие настройки.
        Closed += (_, _) => { if (Loadouts.Version != _version) _ = SyncClient.AfterEditAsync(Puuid, "свои руны"); };
        Render();
    }

    private Grid Layout(Grid searchBox)
    {
        var left = new DockPanel();
        var leftHead = LoadoutUi.Caption(Loc.T("own.slots"));
        DockPanel.SetDock(leftHead, Dock.Top);
        left.Children.Add(leftHead);
        left.Children.Add(Scroll(_slotList));

        var right = new DockPanel();
        var head = LoadoutUi.Row(LoadoutUi.Text(Loc.T("own.reserve") + " ", 13, LoadoutUi.Muted), _reserveCount);
        head.Margin = new Thickness(0, 0, 0, 6);
        var tools = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        _new.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(_new, Dock.Right);
        tools.Children.Add(_new);
        tools.Children.Add(searchBox);
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(tools, Dock.Top);
        right.Children.Add(head);
        right.Children.Add(tools);
        right.Children.Add(Scroll(_reserveList));

        var cols = new Grid();
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var arrow = LoadoutUi.Text("⇄", 22, LoadoutUi.GoldText);
        arrow.FontFamily = PoolUi.SymbolFont;
        arrow.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetColumn(arrow, 1);
        Grid.SetColumn(right, 2);
        cols.Children.Add(left);
        cols.Children.Add(arrow);
        cols.Children.Add(right);

        var foot = new DockPanel { Margin = new Thickness(0, 10, 12, 0) };
        DockPanel.SetDock(_save, Dock.Left);
        foot.Children.Add(_save);
        _others.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(_others, Dock.Right);
        foot.Children.Add(_others);
        DockPanel.SetDock(_undo, Dock.Right);
        foot.Children.Add(_undo);
        _say.Margin = new Thickness(12, 0, 0, 0);
        _say.TextWrapping = TextWrapping.Wrap;
        foot.Children.Add(_say);

        _count.Margin = new Thickness(0, 0, 0, 12);
        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition());
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(cols, 1);
        Grid.SetRow(foot, 2);
        g.Children.Add(new StackPanel { Children = { _roomBar, _count } });
        g.Children.Add(cols);
        g.Children.Add(foot);
        return g;

        static ScrollViewer Scroll(UIElement x) => new()
        { Content = x, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    // ── Открытие ────────────────────────────────────────────────────────────

    private async Task StartAsync()
    {
        await _board.ReadAsync();
        RestoreDrafts();
        await FollowOthersAsync();
        await RuneIcons.WarmAsync(CancellationToken.None);
        if (IsLoaded && !_editing) Render();
        if (_again) await ClientAgainAsync();
    }

    private bool _again;   // клиент сменился, пока окно было занято

    /// Клиент подключился, пропал или в нём другой аккаунт (В10): показать его
    /// слоты. Несохранённая перестановка ждёт в черновике своего аккаунта.
    internal async Task ClientAgainAsync(bool reconnected = true)
    {
        if (_busy || !_started) { _again = true; return; }
        _again = false;
        var me = PoolStore.AccountPuuid ?? Puuid;
        var moved = Puuid is not null && me != Puuid;
        if (!moved && !reconnected && _board.Online) return;
        Lock(true);
        Puuid = me;
        await _board.ReadAsync();
        Lock(false);
        if (_edited is { } e && SlotLike(e) is { } same) _edited = same;   // номера страниц слотов — новые
        RestoreDrafts();
        if (moved) Say(Loc.T("own.accountSwitched"));
        if (_board.Online) await FollowOthersAsync();
    }

    /// Страница доски, как эта: та же или, если слоты перечитали, с теми же названием и рунами.
    private Loadouts.SavedRunes? SlotLike(Loadouts.SavedRunes p) => _board.Find(p.Id)
        ?? _board.Slots.FirstOrDefault(s => s is not null && s.Name == p.Name && Loadouts.Same(s.ToPage(), p.ToPage()));

    /// Расстановку сохранили на другом аккаунте или приехала с другого компьютера.
    internal async Task FollowOthersAsync(bool press = false)
    {
        if (_busy || _room && !press) return;
        Lock(true);
        var said = await LoadoutSync.RunAsync(this, _board, Puuid, press);
        Lock(false);
        if (said is not null) Say(said.Text, said.Ok switch { true => LoadoutUi.Green, false => LoadoutUi.Bad, _ => LoadoutUi.Muted });
        if (!_editing) Render();
    }

    /// Пока клиент отвечает, страницы не двигаем: он получил бы одно, а на доске другое.
    private void Lock(bool on)
    {
        _busy = on;
        _pages.IsHitTestVisible = !on;
        if (!on && _again) Dispatcher.InvokeAsync(() => _ = ClientAgainAsync());
    }

    /// Страницу добавили или убрали мимо окна: показать то, что есть.
    private void OnStoreChanged() => Dispatcher.InvokeAsync(() =>
    {
        if (_board.Refresh() && !_editing && _from is null) Render();
    });

    private void Say(string text, Brush? brush = null)
    {
        _undo.Content = null;
        // Сказать нечего — «Удалена. Вернуть» остаётся, пока окно открыто.
        if (text.Length == 0 && _deleted is { } gone) { OfferDeleted(gone); return; }
        _say.Text = text;
        _say.Foreground = brush ?? LoadoutUi.Muted;
    }

    // ── Отрисовка ───────────────────────────────────────────────────────────

    internal void Render()
    {
        _count.Children.Clear();
        var n = _board.Slots.Length;
        if (_board.Online)
        {
            _count.Children.Add(LoadoutUi.Text(Loc.T("own.slotCount", n), 15, LoadoutUi.Cyan, bold: true));
            for (var i = 0; i < n; i++)
                _count.Children.Add(Number(i + 1, new Thickness(i == 0 ? 10 : 4, 0, 0, 0)));
        }
        else _count.Children.Add(LoadoutUi.Text(Loc.T("own.offline"), 14, LoadoutUi.Muted));

        _slotList.Children.Clear();
        _rows.Clear();
        for (var i = 0; i < n; i++) _slotList.Children.Add(SlotRow(i));
        RenderReserve();

        var save = LoadoutUi.Button(Loc.T(_board.Dirty ? "own.saveLayout" : "own.layoutSaved"), LoadoutUi.Look.Gold,
                                    () => _ = SaveAsync(), 40, 14);
        LoadoutUi.Enable(save, _board.Dirty);
        _save.Content = save;
        // Расставлено не так, как на другом аккаунте, — взять оттуда можно всегда (С11).
        var others = _board.Online && _board.Differ().There.Count > 0;
        _others.Content = others ? LoadoutUi.Button(Loc.T("own.takeOthers"), LoadoutUi.Look.Plain, () => _ = FollowOthersAsync(press: true), 40, 13) : null;
        LoadoutUi.Enable(_others, !_board.Dirty);
        Remember();
    }

    private void RenderReserve()
    {
        _rows.RemoveAll(r => r.Slot < 0);
        _reserveList.Children.Clear();
        _reserveCount.Text = Loc.T("own.reserveOf", _board.Reserve.Count, Loadouts.MaxReserve);
        _reserveCount.Foreground = _board.ReserveFull ? LoadoutUi.Bad : LoadoutUi.GoldText;
        LoadoutUi.Enable(_new, !_board.ReserveFull);
        var q = _search.Text.Trim();
        var shown = _board.Reserve.Where(p => q.Length == 0
            || p.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        foreach (var p in shown) _reserveList.Children.Add(ReserveRow(p));
        if (shown.Count == 0)
        {
            var empty = LoadoutUi.Text(Loc.T(q.Length > 0 ? "own.notFound" : "own.empty"), 13, LoadoutUi.Muted);
            empty.Margin = new Thickness(4, 8, 0, 0);
            empty.TextWrapping = TextWrapping.Wrap;
            _reserveList.Children.Add(empty);
        }
    }

    private Border SlotRow(int slot)
    {
        var page = _board.Slots[slot];
        var row = new DockPanel();
        if (_pick is not null)
            Right(row, LoadoutUi.Button(Loc.T("own.here"), LoadoutUi.Look.CyanFull, () =>
            {
                PlaceAt(_pick!, slot);
                _pick = null;
                Render();
            }));
        else if (page is not null)
        {
            Right(row, Grip());
            Right(row, Pencil(page));
            var on = _board.Current == slot;
            Right(row, Turn(page, on, () => _ = EnableAsync(slot)));
        }
        var num = Number(slot + 1, new Thickness(0, 0, 8, 0));
        DockPanel.SetDock(num, Dock.Left);
        row.Children.Add(num);
        row.Children.Add(page is null ? LoadoutUi.Text(Loc.T("own.slotEmpty"), 13, LoadoutUi.Muted)
            : Face(page, _board.IsTemp(page) ? Loc.T("own.temp") : null));
        var b = RowBox(Warned(row, page), _pick is not null ? LoadoutUi.GoldText : LoadoutUi.Cyan, dashed: false);
        _rows.Add(new DragRow(b, slot, page));
        return b;
    }

    private Border ReserveRow(Loadouts.SavedRunes page)
    {
        var row = new DockPanel();
        var grip = Grip();
        grip.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(grip, Dock.Left);
        row.Children.Add(grip);
        if (_room)
        {
            // Место нужно сейчас: удаляем с одного нажатия, «Вернуть» — на панели.
            Right(row, LoadoutUi.Button(Loc.T("own.delete"), LoadoutUi.Look.Gold, () => _ = MakeRoomAsync(page)));
            row.Children.Add(Face(page));
            return RowBox(row, LoadoutUi.Edge, dashed: true);
        }
        Right(row, Pencil(page));
        var on = _pick == page.Id;
        if (_board.Online)
            Right(row, LoadoutUi.Button(Loc.T(on ? "own.cancel" : "own.toSlot"), LoadoutUi.Look.Cyan, () =>
            {
                _pick = on ? null : page.Id;
                Render();
            }));
        if (_board.Online && _pick is null)
        {
            var playing = _board.Current >= 0 && Loadouts.Same(_board.Slots[_board.Current]!.ToPage(), page.ToPage());
            Right(row, Turn(page, playing, () => _ = EnableReserveAsync(page)));
        }
        row.Children.Add(Face(page));
        var b = RowBox(Warned(row, page), on ? LoadoutUi.GoldText : LoadoutUi.Edge, dashed: true);
        _rows.Add(new DragRow(b, -1, page));
        return b;
    }

    /// «Включить» или зелёное «В игре». Руны, которой в игре нет, клиент не примет.
    private static Border Turn(Loadouts.SavedRunes page, bool on, Action click)
    {
        var b = LoadoutUi.Button(Loc.T(on ? "own.inGame" : "own.enable"), on ? LoadoutUi.Look.Green : LoadoutUi.Look.Cyan, click);
        LoadoutUi.Enable(b, !LoadoutUi.Gone(page));
        return b;
    }

    /// Под строкой страницы — что с ней не так.
    private static UIElement Warned(DockPanel row, Loadouts.SavedRunes? page)
    {
        if (page is null || !LoadoutUi.Gone(page)) return row;
        var gone = LoadoutUi.Text("⚠ " + Loc.T("own.runeGone"), 12, LoadoutUi.Bad);
        gone.TextWrapping = TextWrapping.Wrap;
        gone.Margin = new Thickness(4, 6, 0, 0);
        return new StackPanel { Children = { row, gone } };
    }

    private static Border RowBox(UIElement child, Brush edge, bool dashed) => new()
    {
        Child = child, Background = dashed ? LoadoutUi.Card : LoadoutUi.CyanDim, BorderBrush = edge,
        BorderThickness = new Thickness(1.3), CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 6, 8, 6),
        Margin = new Thickness(0, 0, 4, 6), MinHeight = 56, Cursor = System.Windows.Input.Cursors.Hand,
    };

    private static void Right(DockPanel row, FrameworkElement el)
    {
        DockPanel.SetDock(el, Dock.Right);
        if (el is Border) el.Margin = new Thickness(6, 0, 0, 0);
        el.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(el);
    }

    private static Border Number(int n, Thickness margin)
    {
        var t = LoadoutUi.Text(n.ToString(), 13, LoadoutUi.DarkText, bold: true);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        return new Border
        {
            Child = t, Background = LoadoutUi.Cyan, CornerRadius = new CornerRadius(5), Width = 22, Height = 22,
            Margin = margin, VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private static TextBlock Grip()
    {
        var t = LoadoutUi.Text("⠿", 18, LoadoutUi.Muted);
        t.FontFamily = PoolUi.SymbolFont;
        t.Margin = new Thickness(8, 0, 0, 0);
        return t;
    }

    private Border Pencil(Loadouts.SavedRunes page)
    {
        var b = LoadoutUi.Button("✎", LoadoutUi.Look.Cyan, () => Edit(page), size: 16);
        b.Padding = new Thickness(9, 0, 9, 0);
        ((TextBlock)b.Child).FontFamily = PoolUi.SymbolFont;
        b.ToolTip = Loc.T("own.edit");
        return b;
    }

    /// Ключевая крупно, название и остальные руны мелко.
    /// <param name="note">Приписка к названию: «Временная».</param>
    private static Grid Face(Loadouts.SavedRunes page, string? note = null)
    {
        var key = LoadoutUi.Rune(page.Perks[0], 36);
        var minis = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
        foreach (var id in page.Perks.Skip(1).Concat(page.Secondary).Where(RuneIcons.Known))
        {
            var i = LoadoutUi.Rune(id, 18);
            i.Margin = new Thickness(0, 0, 2, 0);
            minis.Children.Add(i);
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        text.Children.Add(LoadoutUi.Text(page.Name, 14, LoadoutUi.Strong, bold: true));
        if (note is not null) minis.Children.Insert(0, LoadoutUi.Text(note + "  ", 11, LoadoutUi.GoldText));
        // Кнопки заняли место — руны мельче, а не обрезаны.
        text.Children.Add(new Viewbox { Child = minis, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left });
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(text, 1);
        g.Children.Add(key);
        g.Children.Add(text);
        return g;
    }

    // ── Действия ────────────────────────────────────────────────────────────

    /// Из запаса в слот — и сказать, кто кого сменил.
    private void PlaceAt(string id, int slot)
    {
        var (page, old) = (_board.Find(id), _board.Slots[slot]);
        _board.Place(id, slot);
        if (page is null || _board.Slots[slot]?.Id != id) return;
        Say(old is null ? Loc.T("own.nowInSlot", page.Name, slot + 1) : Loc.T("own.nowInSlotMoved", page.Name, slot + 1, old.Name));
    }

    /// true — клиент принял расстановку.
    private async Task<bool> SaveAsync()
    {
        if (_busy) return false;
        if (!_board.Dirty) return true;
        Lock(true);
        Say(Loc.T("own.saving"));
        var sent = await _board.SaveAsync(Puuid);
        Lock(false);
        Say(sent == Sent.Ok ? "" : sent.Say("own.saveFailed"), LoadoutUi.Bad);
        if (sent == Sent.Ok && _board.Switched is { } on) Enabled?.Invoke(on.Name, on.ToPage());
        Render();
        Finish(sent == Sent.Ok);
        return sent == Sent.Ok;
    }

    private async Task EnableAsync(int slot)
    {
        if (_busy || _board.Slots[slot] is not { } page) return;
        Lock(true);
        Say(Loc.T("own.sending"));
        var sent = await _board.EnableAsync(slot, Puuid);
        Lock(false);
        Say(sent == Sent.Ok ? "" : sent.Say(), LoadoutUi.Bad);
        Render();
        if (sent == Sent.Ok)
        {
            Enabled?.Invoke(page.Name, page.ToPage());
            if (LoadoutAsk.InDraft()) CloseQuietly();   // дело сделано, драфт не ждёт (Р2)
        }
        Finish(sent == Sent.Ok);
    }
}
