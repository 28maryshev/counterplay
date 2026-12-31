using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Image = System.Windows.Controls.Image;

namespace Counterplay;

// Окно драфта — своё: кнопки «Быстрый выбор» и «Свои руны», своя страница
// предметов под сборками и зелёное «это уже в клиенте». Сами окна — src/Ui/Loadout.
public partial class OverlayWindow
{
    /// Слоты рун аккаунта. null — клиента нет, окна работают с одним запасом.
    public SlotsClient? Slots { get; set; }

    /// (страница, имя чемпиона) → клиент принял.
    public Func<Loadouts.ItemPage, string, Task<bool>>? ExportItemPageHandler { get; set; }

    /// Как показать окна своих рун и предметов: проверки показывают их невидимыми.
    internal Action<Window> ShowLoadoutWindow { get; set; } = w => w.Show();

    private QuickRunesWindow? _quick;
    private OwnRunesWindow? _ownRunes;
    private ItemPagesWindow? _itemPages;

    // ── Что уже в клиенте ───────────────────────────────────────────────────

    // Страница, которую клиент принял последней, и подпись под кнопкой.
    private (RunePage Page, string Label)? _appliedRunes;

    // Она своя, а не с карточки: кнопка зелёная, пока игрок не выберет карточку.
    private bool _appliedOwn;

    // Что из предметов в клиенте: набор у нас там один, поэтому и зелёная кнопка
    // одна. Ключ — по содержимому: поменялось — уже не то, что в игре.
    private string? _exportedItems;

    private void ResetApplied()
    {
        _appliedRunes = null;
        _appliedOwn = false;
        _exportedItems = null;
        ResetSpells();
    }

    private void RunesApplied(RunePage page, string label, bool own)
    {
        _appliedRunes = (page, label);
        _appliedOwn = own;
        if (own) _runeTouched = true;   // своё включено — подбор выбор не перехватывает
        PulseApplyButton(on: false);
        RenderApplyButton();
    }

    /// Выбранное на панели — ровно то, что в игре.
    private bool RunesInGame => _appliedRunes is { } a
        && (_appliedOwn || PageAt(_runeSelected) is { } p && Loadouts.Same(p, a.Page));

    private void RenderApplyButton()
    {
        var done = RunesInGame;
        ApplyRunesText.Text = Loc.T("runes.apply");
        ApplyRunesText.Foreground = done ? LoadoutUi.Green : LoadoutUi.Strong;
        ApplyRunesBtn.Background = done ? LoadoutUi.GreenDim : RuneOnFill;
        ApplyRunesBtn.BorderBrush = done ? LoadoutUi.Green : RuneOnEdge;
        ApplyRunesNote.Text = _appliedRunes is { } a ? Loc.T("runes.inGame", a.Label) : "";
        ApplyRunesNote.Foreground = done ? LoadoutUi.Green : LoadoutUi.Muted;
        ApplyRunesNote.Visibility = _appliedRunes is null ? Visibility.Collapsed : Visibility.Visible;
        ApplyRunesBtn.ToolTip = _appliedRunes is null ? null : ApplyRunesNote.Text;
    }

    /// Строка состояния над панелью; null — убрать.
    private void ShowRunesStatus(string? key, bool ok = true)
    {
        RunesStatus.Visibility = key is null ? Visibility.Collapsed : Visibility.Visible;
        if (key is null) return;
        RunesStatus.Text = Loc.T(key);
        RunesStatus.Foreground = ok ? WinBrush : LossBrush;
    }

    /// Уже этой ширины блок не раскладывается: шесть предметов и четыре пары
    /// заклинаний обрезались бы. В узком окне уменьшаем его целиком.
    private const double RunesBodyWidth = 684;

    private void RunesBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || e.NewSize.Width <= 0) return;
        var scale = Math.Min(1, e.NewSize.Width / RunesBodyWidth);
        RunesBody.LayoutTransform = scale < 1 ? new ScaleTransform(scale, scale) : Transform.Identity;
    }

    // ── Руны ────────────────────────────────────────────────────────────────

    private void QuickRunes_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenQuickRunes();
    }

    internal QuickRunesWindow? OpenQuickRunes()
    {
        if (_quick is { IsVisible: true }) { _quick.Activate(); return _quick; }
        if (_runeStats is not { } stats || _runeChoices.Count == 0) return null;
        var (champ, name) = (_runeChampId, _runeChampName);
        _quick = new QuickRunesWindow(name, PageAt(_runeSelected) ?? _runeChoices[0].Page,
            [.. stats.Keystones.Select(k => k.Page)], Slots, async page =>
            {
                if (ApplyRunesHandler is null || !await ApplyRunesHandler(page, champ, name)) return false;
                if (champ == _runeChampId) RunesApplied(page, RuneIcons.NameOf(page.Perks[0]), own: true);
                return true;
            });
        Present(_quick);
        return _quick;
    }

    private void OwnRunes_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenOwnRunes();
    }

    internal OwnRunesWindow OpenOwnRunes()
    {
        if (_ownRunes is { IsVisible: true }) { _ownRunes.Activate(); return _ownRunes; }
        _ownRunes = new OwnRunesWindow(Slots, [.. _runeStats?.Keystones.Select(k => k.Page) ?? []]);
        _ownRunes.Enabled += (name, page) => RunesApplied(page, name, own: true);
        Present(_ownRunes);
        return _ownRunes;
    }

    private void Present(Window w)
    {
        if (IsVisible) w.Owner = this;
        ShowLoadoutWindow(w);
    }

    /// Драфт кончился или чемпион другой: окна про него закрываем. «Свои руны» с
    /// несохранённой расстановкой оставляем — закрывать за игрока нечестно.
    private void CloseLoadoutWindows(bool all)
    {
        _quick?.Close();
        _itemPages?.Close();
        (_quick, _itemPages) = (null, null);
        OwnItemsPopup.IsOpen = false;
        if (all && _ownRunes?.Board.Dirty == false) _ownRunes.Close();
    }

    // ── Своя страница предметов ─────────────────────────────────────────────

    /// Страницы сменились вне окна драфта (синхронизация).
    public void RefreshOwnItems() => Dispatcher.InvokeAsync(RenderOwnItems);

    private void RenderOwnItems()
    {
        if (_runeStats is null) return;
        var page = Loadouts.SelectedFor(_runeChampId);
        OwnItemsName.Text = page is null ? Loc.T("own.itemsNone") : page.Name + " ▾";
        OwnItemsMini.Children.Clear();
        if (page is not null)
        {
            // Стартовые у всех одни и те же — лицо страницы дают следующие разделы.
            foreach (var id in page.Sections.Skip(1).Concat(page.Sections.Take(1))
                         .SelectMany(s => s.Items).Select(i => i.Id).Distinct().Take(4))
            {
                var img = new Image
                { Source = ItemIcons.GetOrLoad(id), Width = 20, Height = 20, Margin = new Thickness(2, 0, 0, 0) };
                Tips.Item(img, id);
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                OwnItemsMini.Children.Add(img);
            }
        }
        OwnItemsSetText.Text = Loc.T("own.setUp");
        OwnItemsExportText.Text = Loc.T("runes.export");
        var done = page is not null && _exportedItems == PageKey(page);
        OwnItemsExport.Background = done ? LoadoutUi.GreenDim : ExportFill;
        OwnItemsExport.BorderBrush = done ? LoadoutUi.Green : ExportEdge;
        OwnItemsExportText.Foreground = done ? LoadoutUi.Green : ExportText;
        LoadoutUi.Enable(OwnItemsExport, page is not null && page.Sections.Any(s => s.Items.Count > 0));
    }

    private static string PageKey(Loadouts.ItemPage p) => "page|" + p.Id + "|" + p.Print();
    private static string BuildKey(bool ai, IEnumerable<int> items) => (ai ? "ai|" : "best|") + string.Join(",", items);

    /// Кнопка с названием — список страниц; страниц ещё нет — сразу «Настроить».
    private void OwnItems_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var pages = Loadouts.ItemsFor(_runeChampId);
        if (pages.Count == 0) { OpenItemPages(); return; }
        var now = Loadouts.SelectedFor(_runeChampId)?.Id;
        OwnItemsList.Children.Clear();
        foreach (var p in pages)
        {
            var b = LoadoutUi.Button(p.Name, p.Id == now ? LoadoutUi.Look.Gold : LoadoutUi.Look.Plain, () =>
            {
                OwnItemsPopup.IsOpen = false;
                Loadouts.Select(_runeChampId, p.Id);
                RenderOwnItems();
            }, 30, 12);
            b.Margin = new Thickness(0, 0, 0, 4);
            OwnItemsList.Children.Add(b);
        }
        OwnItemsPopup.IsOpen = true;
    }

    private void SetUpItems_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenItemPages();
    }

    internal ItemPagesWindow? OpenItemPages()
    {
        if (_itemPages is { IsVisible: true }) { _itemPages.Activate(); return _itemPages; }
        if (_runeStats is null) return null;
        _itemPages = new ItemPagesWindow(_runeChampId, _runeChampName, StarterPage(), ExportPageAsync,
            _exportedItems?.StartsWith("page|") == true && Loadouts.SelectedFor(_runeChampId) is { } p
            && _exportedItems == PageKey(p) ? p.Print() : null);
        _itemPages.PageChanged += RenderOwnItems;
        Present(_itemPages);
        RenderOwnItems();
        return _itemPages;
    }

    /// Первая страница чемпиона — не пустая: стартовые роли, лучшая сборка и что
    /// ещё берут. С готового проще начать, чем с чистого листа.
    private Loadouts.ItemPage StarterPage()
    {
        var page = ItemPagesWindow.Blank(_runeChampId, Loc.T("own.itemsPageN", 1));
        var best = BestBuild(_runeStats!)?.Items ?? [];
        Fill(0, RunesImporter.StartItems(_runeRole).Take(3));
        Fill(1, best);
        Fill(2, Situational(_runeStats, best));
        return page;

        void Fill(int section, IEnumerable<int> ids) =>
            page.Sections[section].Items = [.. ids.Where(ItemIcons.InPatch).Select(i => new Loadouts.ItemCount { Id = i })];
    }

    private void ExportOwnItems_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (Loadouts.SelectedFor(_runeChampId) is { } page) _ = ExportPageAsync(page);
    }

    private async Task<bool> ExportPageAsync(Loadouts.ItemPage page)
    {
        if (ExportItemPageHandler is null) return false;
        var key = PageKey(page);
        var (champ, name) = (_runeChampId, _runeChampName);
        var ok = await ExportItemPageHandler(page, name);
        if (champ != _runeChampId) return ok;
        ItemsExported(ok ? key : null);
        return ok;
    }

    /// Клиент ответил на экспорт предметов; null — не принял, прежнее в силе.
    private void ItemsExported(string? key)
    {
        if (key is not null) _exportedItems = key;
        ShowRunesStatus(key is null ? "runes.failed" : "runes.exportedToSets", key is not null);
        if (_runeStats is { } stats) RenderBuilds(stats);
        RenderOwnItems();
    }

    /// Сборка с лучшим винрейтом — она на панели одна, и от неё идёт подбор.
    private static BuildData? BestBuild(ChampStats stats) => stats.Builds.MaxBy(b => b.Winrate);

    /// Ситуативные для набора в магазине: другая сборка и ходовые предметы
    /// чемпиона, которых в самой сборке нет.
    private static List<int> Situational(ChampStats? stats, IReadOnlyList<int> full) =>
        stats is null ? [] : stats.Builds
            .SelectMany(x => x.Items)
            .Concat(stats.Items.Select(i => i.Id))
            .Distinct()
            .Where(i => !full.Contains(i))
            .Take(8)
            .ToList();
}
