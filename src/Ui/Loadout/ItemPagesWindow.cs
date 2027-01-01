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
internal sealed partial class ItemPagesWindow : Window, ILoadoutWindow
{
    /// Страницу поменяли или выбрали другую — панель драфта перерисует свою строку.
    public event Action? PageChanged;

    private readonly int _champ;
    private readonly Func<Loadouts.ItemPage, Task<Sent>> _export;
    private readonly int _version = Loadouts.Version;
    private readonly WrapPanel _tabs = new() { Margin = new Thickness(0, 0, 0, 10) };
    private readonly Stack<string> _undo = new();
    private Loadouts.ItemPage _page;
    private string _saved = "";  // отпечаток того, что записано
    private bool _stored;        // страница есть в сохранённых: новую и стартовую пишет только «Сохранить»
    private int _section;        // раздел, куда кладёт клик в каталоге
    private bool _busy;

    internal Loadouts.ItemPage Page => _page;
    internal int Champ => _champ;

    /// <param name="fresh">Новая страница чемпиона с готовым набором. Каждый раз спрашиваем
    /// заново: данные могли доехать, пока окно открыто.</param>
    /// <param name="exported">Отпечаток страницы, которая уже в клиенте.</param>
    /// <param name="open">С какой страницы начать; null — с выбранной.</param>
    public ItemPagesWindow(int champ, string champion, Func<Loadouts.ItemPage> fresh,
                           Func<Loadouts.ItemPage, Task<Sent>> export, string? exported = null, Loadouts.ItemPage? open = null)
    {
        _exported = exported;
        _champ = champ;
        _export = export;
        _fresh = fresh;
        _page = open ?? fresh();
        // Страниц ещё нет, но начатую в прошлый раз не сохранили — она, а не стартовая.
        Show(open ?? Loadouts.SelectedFor(champ) ?? LoadoutDrafts.ItemsFor(champ).FirstOrDefault() ?? _page);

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

        var chrome = PoolUi.Chrome(this, Title, layers, resizable: true, side: DraftClock.Face(this));
        Content = chrome;
        WindowScale.Apply(this, chrome, 880, 720, 720, 460, AppSettings.PlaceOf("items"));
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        WireDrag();
        Loaded += async (_, _) =>
        {
            await ItemIcons.WarmAsync(ItemCatalog.All.Select(i => i.Id)
                .Union(_page.Sections.SelectMany(s => s.Items).Select(i => i.Id)), CancellationToken.None);
            // Картинки доехали посреди переноса — плитку из-под руки не выдёргиваем.
            while (IsLoaded && _from is not null) await Task.Delay(100);
            if (!IsLoaded) return;
            _tiles.Clear();
            RenderAll();
        };
        Closing += (_, e) => e.Cancel = !Leave();
        Closed += (_, _) => { if (Loadouts.Version != _version) _ = SyncClient.AfterEditAsync(PoolStore.AccountPuuid, "свои предметы"); };
        RenderAll();
    }

    private void RenderAll()
    {
        // Пришедшее с другого компьютера могло заменить страницу.
        if (_stored && Loadouts.ItemsFor(_champ).All(p => p.Id != _page.Id)
            && Loadouts.SelectedFor(_champ) is { } other) Show(other);
        RenderTabs();
        RenderCatalog();
        RenderPage();
    }

    // ── Страницы ────────────────────────────────────────────────────────────

    private void RenderTabs()
    {
        _tabs.Children.Clear();
        // Несохранённые — тоже: и открытая, и начатые раньше.
        foreach (var p in Loadouts.ItemsFor(_champ).Concat(LoadoutDrafts.ItemsFor(_champ)).Append(_page).DistinctBy(p => p.Id))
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
        if (page.Id == _page.Id || !Leave()) return;
        Show(page);
        if (_stored) Loadouts.Select(_champ, page.Id);
        RenderAll();
        PageChanged?.Invoke();
    }

    private readonly Func<Loadouts.ItemPage> _fresh;

    /// С полным набором, как первая страница чемпиона (владелец, 01.01), а не пустая.
    private Loadouts.ItemPage Fresh()
    {
        var p = _fresh();
        p.Name = NextName();
        return p;
    }

    internal void NewPage()
    {
        if (!Leave()) return;
        Show(Fresh());
        RenderAll();
        PageChanged?.Invoke();
    }

    /// «Страница N» с первым свободным номером.
    private string NextName()
    {
        var taken = Loadouts.ItemsFor(_champ).Concat(LoadoutDrafts.ItemsFor(_champ)).Select(p => p.Name).ToHashSet();
        return Enumerable.Range(1, taken.Count + 1).Select(n => Loc.T("own.itemsPageN", n)).First(n => !taken.Contains(n));
    }

    /// Выбрали другую страницу в списке на панели: здесь — та же (С7). Несохранённое
    /// уже в черновике, спрашивать не о чем.
    internal void SwitchTo(Loadouts.ItemPage page)
    {
        if (_busy || page.Id == _page.Id) return;
        Show(page);
        RenderAll();
    }

    private string? _elsewhere;   // драфт уже за другого чемпиона — вот за кого

    /// null — чемпион тот же или драфта нет.
    internal void PlayingNow(string? other)
    {
        if (_elsewhere == other) return;
        _elsewhere = other;
        RenderFoot();
    }

    /// Пустая страница: три привычных раздела, их заполнит готовый набор.
    public static Loadouts.ItemPage Blank(int champ, string name) => new()
    {
        Champ = champ, Name = Loadouts.Clip(name),
        Sections = [.. new[] { ("own.secStart", SetBlock.Start), ("own.secCore", SetBlock.Core), ("own.secAlt", SetBlock.Alt) }
            .Select(k => new Loadouts.ItemSection { Name = Loc.T(k.Item1), Kind = k.Item2 })],
    };

    /// Открыть страницу — с правками, если их не сохранили в прошлый раз. Копией:
    /// иначе несохранённые правки попадали бы в хранилище.
    private void Show(Loadouts.ItemPage page)
    {
        var have = Loadouts.ItemsFor(_champ).FirstOrDefault(p => p.Id == page.Id);
        _stored = have is not null;
        var draft = LoadoutDrafts.ItemsOf(page.Id);
        _saved = have is not null ? have.Print() : draft is null ? page.Print() : "";
        _page = Copy(draft ?? page);
        _undo.Clear();
        _removed = null;
        _section = Loadouts.CoreOf(_page);
    }

    private void DeletePage()
    {
        _gone = _stored || Dirty ? (Loadouts.ItemsFor(_champ).FirstOrDefault(p => p.Id == _page.Id), Copy(_page)) : null;
        LoadoutDrafts.DropItems(_page.Id);
        Loadouts.RemoveItems(_page.Id);
        // Удалили последнюю — страниц нет; новая перед глазами пока ничья.
        Show(Loadouts.SelectedFor(_champ) ?? Fresh());
        RenderAll();
        PageChanged?.Invoke();
    }

    // Удалённая страница: сохранённой и с правками. Вернуть можно, пока окно открыто.
    private (Loadouts.ItemPage? Saved, Loadouts.ItemPage Edited)? _gone;

    private void BringPageBack()
    {
        if (_gone is not { } gone || !Leave()) return;
        _gone = null;
        if (gone.Saved is { } was) Loadouts.SaveItems(Copy(was));
        if (gone.Saved?.Print() != gone.Edited.Print()) LoadoutDrafts.SetItems(gone.Edited);
        if (gone.Saved is not null) Loadouts.Select(_champ, gone.Edited.Id);
        Show(gone.Edited);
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
        _removed = null;
        edit();
        _section = Math.Clamp(_section, 0, Math.Max(0, _page.Sections.Count - 1));
        if (render) RenderPage(); else RenderFoot();
    }

    private void Undo()
    {
        if (!_undo.TryPop(out var was)) return;
        _page = JsonSerializer.Deserialize<Loadouts.ItemPage>(was)!;
        _removed = null;
        _section = Math.Clamp(_section, 0, Math.Max(0, _page.Sections.Count - 1));
        RenderPage();
    }

    private void Save()
    {
        if (!Dirty && _stored) return;
        Loadouts.SaveItems(Copy(_page));
        _saved = _page.Print();
        _stored = true;
        RenderTabs();
        RenderFoot();
        PageChanged?.Invoke();
    }

    private bool _quiet;

    public bool Finishing => false;

    public void CloseQuietly()
    {
        _quiet = true;
        Close();
    }

    /// Уходим со страницы. false — остаёмся. В драфте не спрашиваем: правки в черновике.
    private bool Leave()
    {
        if (!Dirty || _quiet || LoadoutAsk.Quitting || LoadoutAsk.InDraft()) return true;
        switch (LoadoutAsk.Leave(this, Loc.T("own.pageUnsaved", _page.Name)))
        {
            case LoadoutAsk.Leaving.Stay: return false;
            case LoadoutAsk.Leaving.Save: Save(); return true;
            default:
                _saved = _page.Print();
                LoadoutDrafts.DropItems(_page.Id);
                return true;
        }
    }

    /// Предмет в раздел. Уже лежит — прибавить количество.
    internal void Add(int id, int section, int before = -1)
    {
        // Разделов не осталось — предмету нужен хотя бы один.
        if (_page.Sections.Count == 0) section = 0;
        else if (section < 0 || section >= _page.Sections.Count) return;
        Change(() =>
        {
            if (_page.Sections.Count == 0) _page.Sections.Add(new Loadouts.ItemSection { Name = Loc.T("own.secNew") });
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
        if (_page.Sections[section].Items[index].Count <= 1) RemoveAll(section, index);
        else Change(() => _page.Sections[section].Items[index].Count--);
    }

    /// Крестик: убрать предмет из раздела совсем, сколько бы его ни было.
    internal void RemoveAll(int section, int index)
    {
        var item = _page.Sections[section].Items[index];
        Remove(ItemIcons.InPatch(item.Id) ? ItemIcons.NameOf(item.Id) : item.Name ?? $"#{item.Id}",
               () => _page.Sections[section].Items.RemoveAt(index));
    }

    private string? _removed;   // что убрали последней правкой: «Вернуть» её отменит

    private void Remove(string what, Action edit)
    {
        Change(edit, render: false);
        _removed = what;
        RenderPage();
    }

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
        ((TextBlock)_go.Child).Text = Loc.T("own.sending");
        var sent = _page.Print();
        var result = await _export(Copy(_page));
        _busy = false;
        if (result == Sent.Ok) (_exported, _failed) = (sent, LoadoutUi.Skipped(_page));
        else _failed = result.Say();
        RenderFoot();
        if (result == Sent.Ok && LoadoutAsk.InDraft()) CloseQuietly();   // дело сделано, драфт не ждёт (Р2)
    }
}
