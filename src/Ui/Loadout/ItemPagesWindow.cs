using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace Counterplay;

/// <summary>
/// «Настроить»: страницы предметов чемпиона, как магазин в игре. Слева все
/// предметы с поиском, классами и характеристиками (ItemPagesWindow.Catalog.cs),
/// справа страница с разделами — такой её покажет магазин (ItemPagesWindow.Page.cs).
/// Правки записывает «Сохранить» (владелец, 31.12) и «Экспортировать»; уходя с
/// несохранённой страницы, окно спрашивает.
/// </summary>
internal sealed partial class ItemPagesWindow : Window
{
    /// Страницу поменяли или выбрали другую — панель драфта перерисует свою строку.
    public event Action? PageChanged;

    private readonly int _champ;
    private readonly Func<Loadouts.ItemPage, Task<ItemsResult>> _export;
    private readonly int _version = Loadouts.Version;
    private readonly WrapPanel _tabs = new() { Margin = new Thickness(0, 0, 0, 10) };
    private readonly Stack<string> _undo = new();
    private Loadouts.ItemPage _page;
    private string _saved;       // отпечаток того, что записано
    private int _section;        // раздел, куда кладёт клик в каталоге
    private bool _busy;

    internal Loadouts.ItemPage Page => _page;
    internal int Champ => _champ;

    /// <param name="starter">Чем заполнить самую первую страницу чемпиона.</param>
    /// <param name="exported">Отпечаток страницы, которая уже в клиенте.</param>
    public ItemPagesWindow(int champ, string champion, Loadouts.ItemPage starter,
                           Func<Loadouts.ItemPage, Task<ItemsResult>> export, string? exported = null)
    {
        _exported = exported;
        _champ = champ;
        _export = export;
        if (Loadouts.SelectedFor(champ) is { } have) _page = Copy(have);
        else Loadouts.SaveItems(Copy(_page = starter));   // копия: иначе несохранённые правки попадали бы в хранилище
        _saved = _page.Print();
        _section = CoreIndex();

        Title = Loc.T("own.itemsTitle", champion);
        Background = new SolidColorBrush(PoolSettingsWindow.Bg);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        PoolUi.Apply(this);

        var top = new StackPanel();
        top.Children.Add(LoadoutUi.Caption(Loc.T("own.choosePage")));
        top.Children.Add(_tabs);
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6, GridUnitType.Star) });
        var right = PageColumn();
        Grid.SetColumn(right, 2);
        body.Children.Add(CatalogColumn());
        body.Children.Add(right);
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(body);
        var layers = new Grid { Margin = new Thickness(16, 12, 16, 14) };
        layers.Children.Add(root);
        layers.Children.Add(_ghostLayer);

        var chrome = PoolUi.Chrome(this, Title, layers, resizable: true);
        Content = chrome;
        WindowScale.Apply(this, chrome, 880, 720, 720, 460, AppSettings.PlaceOf("items"));
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        WireDrag();
        Loaded += async (_, _) =>
        {
            LoadoutAsk.Incoming(this);
            await ItemIcons.WarmAsync(ItemCatalog.All.Select(i => i.Id)
                .Union(_page.Sections.SelectMany(s => s.Items).Select(i => i.Id)), CancellationToken.None);
            if (!IsLoaded) return;
            _tiles.Clear();
            RenderAll();
        };
        Closing += (_, _) =>
        {
            Leave();
            if (Loadouts.Version != _version) _ = SyncClient.AfterEditAsync(PoolStore.AccountPuuid, "свои предметы");
        };
        RenderAll();
    }

    private void RenderAll()
    {
        // Пришедшее с другого компьютера могло заменить страницу.
        if (Loadouts.ItemsFor(_champ).FirstOrDefault(p => p.Id == _page.Id) is null
            && Loadouts.SelectedFor(_champ) is { } other) Show(Copy(other));
        RenderTabs();
        RenderCatalog();
        RenderPage();
    }

    // ── Страницы ────────────────────────────────────────────────────────────

    private void RenderTabs()
    {
        _tabs.Children.Clear();
        foreach (var p in Loadouts.ItemsFor(_champ))
        {
            var on = p.Id == _page.Id;
            Tab(p.Name, on ? LoadoutUi.Look.Cyan : LoadoutUi.Look.Plain, () => Open(p), on);
        }
        Tab(Loc.T("own.new"), LoadoutUi.Look.Gold, NewPage, false);

        void Tab(string text, LoadoutUi.Look look, Action click, bool on)
        {
            var b = LoadoutUi.Button(text, look, click, 36, 14);
            if (on) b.BorderBrush = LoadoutUi.Cyan;
            b.Margin = new Thickness(0, 0, 6, 4);
            b.MaxWidth = 230;
            _tabs.Children.Add(b);
        }
    }

    private void Open(Loadouts.ItemPage page)
    {
        if (page.Id == _page.Id) return;
        Leave();
        Show(Copy(page));
        Loadouts.Select(_champ, page.Id);
        RenderAll();
        PageChanged?.Invoke();
    }

    internal void NewPage()
    {
        Leave();
        Show(Blank(_champ, Loc.T("own.itemsPageN", Loadouts.ItemsFor(_champ).Count + 1)));
        Loadouts.SaveItems(Copy(_page));
        RenderAll();
        PageChanged?.Invoke();
    }

    /// Пустая страница: три привычных раздела.
    public static Loadouts.ItemPage Blank(int champ, string name) => new()
    {
        Champ = champ, Name = Loadouts.Clip(name),
        Sections = [.. new[] { "own.secStart", "own.secCore", "own.secAlt" }
            .Select(k => new Loadouts.ItemSection { Name = Loc.T(k) })],
    };

    private void Show(Loadouts.ItemPage page)
    {
        _page = page;
        _saved = page.Print();
        _undo.Clear();
        _section = CoreIndex();
    }

    private int CoreIndex() => Math.Min(1, Math.Max(0, _page.Sections.Count - 1));

    private void DeletePage()
    {
        Loadouts.RemoveItems(_page.Id);
        _saved = _page.Print();   // удалённую сохранять не предлагаем
        if (Loadouts.SelectedFor(_champ) is not { } next) { NewPage(); return; }
        Show(Copy(next));
        RenderAll();
        PageChanged?.Invoke();
    }

    // ── Правки ──────────────────────────────────────────────────────────────

    internal static Loadouts.ItemPage Copy(Loadouts.ItemPage p) =>
        JsonSerializer.Deserialize<Loadouts.ItemPage>(JsonSerializer.Serialize(p))!;

    /// Правка страницы: запомнить, как было. На диск её кладёт «Сохранить».
    private void Change(Action edit, bool render = true)
    {
        _undo.Push(JsonSerializer.Serialize(_page));
        edit();
        _section = Math.Clamp(_section, 0, Math.Max(0, _page.Sections.Count - 1));
        if (render) RenderPage(); else RenderFoot();
    }

    private void Undo()
    {
        if (!_undo.TryPop(out var was)) return;
        _page = JsonSerializer.Deserialize<Loadouts.ItemPage>(was)!;
        _section = Math.Clamp(_section, 0, Math.Max(0, _page.Sections.Count - 1));
        RenderPage();
    }

    private void Save()
    {
        if (!Dirty) return;
        Loadouts.SaveItems(Copy(_page));
        _saved = _page.Print();
        RenderTabs();
        RenderFoot();
        PageChanged?.Invoke();
    }

    /// Уходим со страницы. «Нет» — правки остаются несохранёнными и пропадают.
    private void Leave()
    {
        if (Dirty && LoadoutAsk.Sure(this, Title, Loc.T("own.pageUnsaved"))) Save();
    }

    /// Предмет в раздел. Уже лежит — прибавить количество.
    internal void Add(int id, int section, int before = -1)
    {
        if (section < 0 || section >= _page.Sections.Count) return;
        Change(() =>
        {
            var items = _page.Sections[section].Items;
            if (items.FirstOrDefault(i => i.Id == id) is { } have) { have.Count = Math.Min(9, have.Count + 1); return; }
            var item = new Loadouts.ItemCount { Id = id };
            if (before >= 0 && before < items.Count) items.Insert(before, item); else items.Add(item);
        });
    }

    /// Убрать один предмет: из двух зелий останется одно.
    internal void RemoveOne(int section, int index)
    {
        if (section < 0 || section >= _page.Sections.Count || index < 0
            || index >= _page.Sections[section].Items.Count) return;
        Change(() =>
        {
            var items = _page.Sections[section].Items;
            if (--items[index].Count <= 0) items.RemoveAt(index);
        });
    }

    /// Крестик: убрать предмет из раздела совсем, сколько бы его ни было.
    internal void RemoveAll(int section, int index) => Change(() => _page.Sections[section].Items.RemoveAt(index));

    /// Перенести между разделами или на другое место в своём.
    internal void Move(int from, int index, int to, int before)
    {
        if (from == to && (before == index || before == index + 1)) return;
        Change(() =>
        {
            var src = _page.Sections[from].Items;
            var item = src[index];
            src.RemoveAt(index);
            if (from == to && before > index) before--;
            var dst = _page.Sections[to].Items;
            if (dst.FirstOrDefault(i => i.Id == item.Id) is { } have) have.Count = Math.Min(9, have.Count + item.Count);
            else if (before >= 0 && before < dst.Count) dst.Insert(before, item);
            else dst.Add(item);
        });
    }

    private async Task ExportAsync()
    {
        if (_busy) return;
        Save();   // в клиенте и на диске должно быть одно и то же
        _busy = true;
        LoadoutUi.Enable(_go, false);
        var sent = _page.Print();
        var result = await _export(Copy(_page));
        _busy = false;
        if (result == ItemsResult.Applied) _exported = sent;
        else _failed = OverlayWindow.ItemsText(result);
        RenderFoot();
    }
}
