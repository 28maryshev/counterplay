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
    public Func<Loadouts.ItemPage, string, Task<Sent>>? ExportItemPageHandler { get; set; }

    /// Как показать окна своих рун и предметов: проверки показывают их невидимыми.
    internal Action<Window> ShowLoadoutWindow { get; set; } = w => w.Show();

    private QuickRunesWindow? _quick;
    private OwnRunesWindow? _ownRunes;
    private readonly List<ItemPagesWindow> _itemPages = [];   // не больше одного окна на чемпиона
    private int _itemPagesAsk;

    internal RecommendationEngine? Engine => _engine;

    // ── Что уже в клиенте ───────────────────────────────────────────────────

    // Страница, которую клиент принял последней, и подпись под кнопкой.
    private (RunePage Page, string Label)? _appliedRunes;

    // Она своя, а не с карточки: кнопка зелёная, пока игрок не выберет карточку.
    private bool _appliedOwn;

    // Кнопка окна, из которого пришла своя страница: зелёная, пока та в клиенте.
    private Border? _appliedFrom;

    // Что из предметов в клиенте: набор у чемпиона там один, поэтому и зелёная кнопка
    // одна. Ключ — по содержимому: поменялось — уже не то, что в игре.
    private string? _exportedItems;

    private void ResetApplied()
    {
        _appliedRunes = null;
        _appliedOwn = false;
        _appliedFrom = null;
        _exportedItems = null;
        _clientKnown = false;
        ResetSpells();
    }

    /// <param name="from">Кнопка своих рун; null — страница с карточки.</param>
    private void RunesApplied(RunePage page, string label, Border? from)
    {
        _appliedRunes = (page, label);
        _clientKnown = false;   // прежний ответ клиента — про то, что было до отправки
        _clientAsk++;
        _appliedFrom = from;
        _appliedOwn = from is not null;
        if (_appliedOwn) _runeTouched = true;   // своё включено — подбор выбор не перехватывает
        PulseApplyButton(on: false);
        // Рамка карточки зеленеет вместе с кнопкой (владелец, 31.12).
        if (_runeStats is not null) RenderRuneOptions(_lastOpponentId); else RenderApplyButton();
    }

    /// Рамка выбора у рун и предметов, как у заклинаний: в клиенте — зелёная,
    /// выбрано, но не отправлено — жёлтая. null — ни то, ни другое.
    private static (System.Windows.Media.Brush Fill, System.Windows.Media.Brush Edge)? ChoiceLook(bool sent, bool selected) =>
        sent ? (LoadoutUi.GreenDim, LoadoutUi.Green) : selected ? (RowOn, RowOnEdge) : null;

    /// Выбранное на панели — ровно то, что в игре.
    private bool RunesInGame => RunesLive && _appliedRunes is { } a
        && (_appliedOwn || PageAt(_runeSelected) is { } p && Loadouts.Same(p, a.Page));

    private void RenderApplyButton()
    {
        var done = RunesInGame;
        LoadoutUi.Enable(ApplyRunesBtn, _runeChoices.Count > 0 || _appliedOwn);   // без статистики — только своё
        ApplyRunesText.Text = Loc.T(_runesSending > 0 ? "runes.applying" : "runes.apply");
        ApplyRunesText.Foreground = done ? LoadoutUi.Green : LoadoutUi.Strong;
        ApplyRunesBtn.Background = done ? LoadoutUi.GreenDim : RuneOnFill;
        ApplyRunesBtn.BorderBrush = done ? LoadoutUi.Green : RuneOnEdge;
        // Своего ещё не отправляли или в клиенте уже другое — говорим, что там сейчас.
        ApplyRunesNote.Text = RunesLive ? Loc.T("runes.inGame", _appliedRunes!.Value.Label)
            : _clientKnown && _clientRunes is { } now ? Loc.T("own.inClient", now.Name) : "";
        ApplyRunesNote.Foreground = done ? LoadoutUi.Green : LoadoutUi.Muted;
        ApplyRunesNote.Visibility = ApplyRunesNote.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ApplyRunesBtn.ToolTip = ApplyRunesNote.Text.Length == 0 ? null : ApplyRunesNote.Text;
        foreach (var (btn, text) in new[] { (QuickRunesBtn, QuickRunesText), (OwnRunesBtn, OwnRunesText) })
        {
            var from = _appliedFrom == btn && RunesLive;
            btn.Background = from ? LoadoutUi.GreenDim : RowOn;
            btn.BorderBrush = from ? LoadoutUi.Green : RowOnEdge;
            text.Foreground = from ? LoadoutUi.Green : ExportText;
        }
    }

    /// Строка состояния над панелью; null — убрать.
    private void ShowRunesStatus(string? text, System.Windows.Media.Brush? brush = null)
    {
        RunesUndo.Visibility = Visibility.Collapsed;
        _bringBack = null;
        RunesStatus.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        if (text is null) return;
        RunesStatus.Text = text;
        RunesStatus.Foreground = brush ?? MuteBrush;
    }

    /// Чем кончилась отправка. <paramref name="done"/> — ключ слов об удаче; null — молчим.
    private void ShowSent(Sent sent, string? done, string refused = "own.refused")
    {
        if (sent != Sent.Ok) ShowRunesStatus(sent.Say(refused), LossBrush);
        else ShowRunesStatus(done is null ? null : Loc.T(done), WinBrush);
    }

    /// Уже этой ширины блок не раскладывается: шесть предметов и четыре пары
    /// заклинаний обрезались бы. В узком окне уменьшаем его целиком.
    private const double RunesBodyWidth = 684;
    private const double OwnNameScale = 0.93;
    private bool _ownNameFits = true;

    private void RunesBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || e.NewSize.Width <= 0) return;
        var scale = Math.Min(1, e.NewSize.Width / RunesBodyWidth);
        // Окно тянут уже — первым уходит название своей страницы (владелец, 31.12):
        // иконки и «▾» остаются, полное имя — в подсказке.
        _ownNameFits = scale >= OwnNameScale;
        RenderOwnName();
        RunesBody.LayoutTransform = scale < 1 ? new ScaleTransform(scale, scale) : Transform.Identity;
    }

    // ── Руны ────────────────────────────────────────────────────────────────

    private void QuickRunes_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        // Повторное нажатие закрывает (владелец, 31.12), и так у всех трёх кнопок.
        // Несохранённое окно спросит само, как и на крестик.
        if (_quick is { IsVisible: true }) _quick.Close(); else OpenQuickRunes();
    }

    internal QuickRunesWindow? OpenQuickRunes()
    {
        if (_quick is { IsVisible: true }) { _quick.Activate(); return _quick; }
        if (_runeStats is null) return null;
        // Две доски слотов сразу мешали бы друг другу. Не закрылись — остались с вопросом.
        _ownRunes?.Close();
        if (_ownRunes is { IsVisible: true }) return null;
        var (champ, name) = (_runeChampId, _runeChampName);
        _quick = new QuickRunesWindow(champ, name, () => Slots, async page =>
            {
                // Окно от прошлого чемпиона: отправили бы под чужим именем.
                if (champ != _runeChampId) return Sent.Refused;
                return (await SendRunesAsync(page, RuneIcons.NameOf(page.Perks[0]), QuickRunesBtn)).Result;
            });
        _quick.Switched += (name, page) => RunesApplied(page, name, OwnRunesBtn);
        Present(_quick);
        return _quick;
    }

    private void OwnRunes_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_ownRunes is { IsVisible: true }) _ownRunes.Close(); else OpenOwnRunes();
    }

    /// <param name="over">Окно, поверх которого открыть; null — окно драфта.</param>
    internal OwnRunesWindow OpenOwnRunes(Window? over = null)
    {
        if (_ownRunes is { IsVisible: true }) return Raise(_ownRunes, over);
        _quick?.Close();
        if (_moved is { IsVisible: true } said) said.Close();   // запас откроется целиком — сказанное прочитано
        _ownRunes = new OwnRunesWindow(() => Slots, [.. _runeStats?.Keystones.Select(k => k.Page) ?? []]);
        _ownRunes.Enabled += (name, page) => RunesApplied(page, name, OwnRunesBtn);
        _ownRunes.Send = (page, name) => SendRunesAsync(page, name, OwnRunesBtn, name);
        _ownRunes.MadeRoom += (page, back) => OfferBack(page, back);
        _ownRunes.BringBack = BringBackAsync;
        Present(_ownRunes, over);
        return _ownRunes;
    }

    private void Present(Window w, Window? over = null)
    {
        if (over is { IsVisible: true }) w.Owner = over;
        else if (IsVisible) w.Owner = this;
        w.Closed += (_, _) => LoadoutClosed();
        ShowLoadoutWindow(w);
    }

    /// Уже открыто — вперёд. Настройки всегда поверх остальных окон, и окно,
    /// принадлежащее драфту, осталось бы под ними.
    private static T Raise<T>(T w, Window? over) where T : Window
    {
        if (over is { IsVisible: true }) w.Owner = over;
        w.Activate();
        return w;
    }

    /// Драфт кончился или чемпион другой: окна про него закрываем. С несохранёнными
    /// правками оставляем: закрывать за игрока нечестно, а вопрос посреди драфта
    /// помешал бы. Открытые из пулов или настроек к драфту не относятся.
    private void CloseLoadoutWindows(bool all)
    {
        _quick?.Close();
        _quick = null;
        foreach (var w in _itemPages.ToList())
            if (w is { Owner: null or OverlayWindow, Dirty: false }) w.Close();
        OwnItemsPopup.IsOpen = false;
        _ownRunes?.ForgetRoom();   // руны ждали места для прошлого чемпиона
        if (all && _ownRunes is { Owner: null or OverlayWindow, Board.Dirty: false }) _ownRunes.Close();
    }

    // ── Своя страница предметов ─────────────────────────────────────────────

    /// Страницы сменились вне окна драфта (синхронизация).
    public void RefreshOwnItems() => Dispatcher.InvokeAsync(RenderOwnItems);

    // Обычный вид кнопки своей страницы — тот же, что в разметке.
    private static readonly System.Windows.Media.Brush OwnItemsFill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x18, 0xC8, 0x9B, 0x3C));

    /// Сколько предметов страницы видно на панели.
    private const int OwnFace = 3;

    private void RenderOwnItems()
    {
        if (_runeStats is null) return;
        var page = Loadouts.SelectedFor(_runeChampId);
        OwnItemsBtn.ToolTip = page?.Name ?? Loc.T("own.itemsNone");
        RenderOwnName();
        OwnItemsMini.Children.Clear();
        // Лицо страницы — сборка; стартовые у всех одни и те же, а промежуточные — только части.
        var core = page is null ? 0 : Loadouts.CoreOf(page);
        var face = page is null ? [] : page.Sections.Skip(core).Concat(page.Sections.Take(core)
                .OrderBy(s => s.Kind is SetBlock.Parts or SetBlock.Start))
            .SelectMany(s => s.Items).Select(i => i.Id).Distinct().Take(OwnFace).ToList();
        for (var i = 0; i < OwnFace; i++)
        {
            // Размер и шаг — как у предметов в строках сборок; пусто — такая же рамка.
            var slot = new Border
            {
                Width = 26, Height = 26, Margin = new Thickness(0, 0, i < OwnFace - 1 ? 3 : 0, 0),
                CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), BorderBrush = AltStroke,
            };
            if (i < face.Count)
            {
                var img = new Image { Source = ItemIcons.GetOrLoad(face[i]) };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                slot.Child = img;
                Tips.Item(slot, face[i]);
            }
            OwnItemsMini.Children.Add(slot);
        }
        OwnItemsSetText.Text = Loc.T("own.setUp");
        OwnItemsExportText.Text = Loc.T("runes.export");
        var done = page is not null && _exportedItems == PageKey(page);
        OwnItemsExport.Background = done ? LoadoutUi.GreenDim : ExportFill;
        OwnItemsExport.BorderBrush = done ? LoadoutUi.Green : ExportEdge;
        OwnItemsExportText.Foreground = done ? LoadoutUi.Green : ExportText;
        OwnItemsBtn.Background = done ? LoadoutUi.GreenDim : OwnItemsFill;
        OwnItemsBtn.BorderBrush = done ? LoadoutUi.Green : RowOnEdge;
        OwnItemsName.Foreground = done ? LoadoutUi.Green : ExportText;
        LoadoutUi.Enable(OwnItemsExport, page is not null && page.Sections.Any(s => s.Items.Count > 0));
    }

    private void RenderOwnName()
    {
        var name = Loadouts.SelectedFor(_runeChampId)?.Name;
        OwnItemsName.Text = !_ownNameFits ? "▾" : name is null ? Loc.T("own.itemsNone") : name + " ▾";
    }

    private static string PageKey(Loadouts.ItemPage p) => "page|" + p.Id + "|" + p.Print();
    private static string BuildKey(bool ai, IEnumerable<int> items) => (ai ? "ai|" : "best|") + string.Join(",", items);

    private DateTime _ownListClosed;
    private bool _ownListPressed;   // нажали на кнопку при закрытом списке — отпустят, откроем

    private void OwnItemsPopup_Closed(object? sender, EventArgs e) => _ownListClosed = DateTime.UtcNow;

    // Список открывается, когда кнопку мыши отпустили, а не когда нажали: он
    // закрывается от любого события мыши мимо себя, и отпускание закрывало бы
    // только что открытый (владелец, 31.12: «сразу же закрывается»).
    private void OwnItems_Down(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        // Список закрывается самим нажатием мимо него, то есть и по этой кнопке:
        // открыть его тут же снова значило бы, что повторное нажатие не закрывает.
        _ownListPressed = !OwnItemsPopup.IsOpen
            && DateTime.UtcNow - _ownListClosed >= TimeSpan.FromMilliseconds(300);
    }

    private void OwnItems_Leave(object sender, System.Windows.Input.MouseEventArgs e) => _ownListPressed = false;

    private void OwnItems_Up(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_ownListPressed) return;
        _ownListPressed = false;
        OpenOwnList();
    }

    /// Кнопка с названием — список страниц; страниц ещё нет — сразу «Настроить».
    private void OpenOwnList()
    {
        var pages = Loadouts.ItemsFor(_runeChampId);
        if (pages.Count == 0) { OpenItemPages(); return; }
        var now = Loadouts.SelectedFor(_runeChampId)?.Id;
        OwnItemsList.Children.Clear();
        foreach (var p in pages)
        {
            var look = _exportedItems == PageKey(p) ? LoadoutUi.Look.Green
                : p.Id == now ? LoadoutUi.Look.Gold : LoadoutUi.Look.Plain;
            var b = LoadoutUi.Button(p.Name, look, () =>
            {
                OwnItemsPopup.IsOpen = false;
                Loadouts.Select(_runeChampId, p.Id);
                RenderOwnItems();
                ItemPagesOf(_runeChampId)?.SwitchTo(p);   // открытое «Настроить» — на ту же страницу
            }, 30, 12);
            b.Margin = new Thickness(0, 0, 0, 4);
            OwnItemsList.Children.Add(b);
        }
        OwnItemsPopup.IsOpen = true;
    }

    private void SetUpItems_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (ItemPagesOf(_runeChampId) is { } open) open.Close(); else OpenItemPages();
    }

    internal ItemPagesWindow? OpenItemPages()
    {
        if (_runeStats is null) return null;
        if (ItemPagesOf(_runeChampId) is { } open) return Raise(open, null);
        return ShowItemPages(_runeChampId, _runeChampName, DraftStarter(), null);
    }

    /// Набор берём на момент нажатия; драфт ушёл к другому чемпиону — прежний.
    private Func<Loadouts.ItemPage> DraftStarter()
    {
        var (champ, role, stats) = (_runeChampId, _runeRole, _runeStats);
        return () =>
        {
            if (champ == _runeChampId && _runeStats is not null) (role, stats) = (_runeRole, _runeStats);
            return StarterPage(champ, role, stats);
        };
    }

    /// Окно прошлого чемпиона осталось с несохранённым: экспорт в нём ни к чему.
    /// Открытые из пулов и настроек правят кого угодно — их не трогаем.
    private void TellWhoPlays(bool drafting)
    {
        foreach (var w in _itemPages)
            if (w.Owner is null or OverlayWindow) w.PlayingNow(drafting && w.Champ != _runeChampId ? _runeChampName : null);
    }

    /// Две правки одной страницы сразу затирали бы друг друга.
    private ItemPagesWindow? ItemPagesOf(int champ) => _itemPages.FirstOrDefault(w => w.Champ == champ);

    private ItemPagesWindow ShowItemPages(int champ, string name, Func<Loadouts.ItemPage> starter, Window? over, Loadouts.ItemPage? open = null)
    {
        var inGame = champ == _runeChampId && Loadouts.SelectedFor(champ) is { } p && _exportedItems == PageKey(p)
            ? p.Print() : null;
        var w = new ItemPagesWindow(champ, name, starter, page => ExportAnyPageAsync(champ, name, page), inGame, open);
        w.PageChanged += RenderOwnItems;
        w.Closed += (_, _) => _itemPages.Remove(w);
        _itemPages.Add(w);
        Present(w, over);
        RenderOwnItems();
        return w;
    }

    /// Страницы любого чемпиона — из пулов и настроек, драфт для этого не нужен.
    internal async Task<ItemPagesWindow?> OpenItemPagesAsync(int champ, Window over)
    {
        if (ItemPagesOf(champ) is { } open) return Raise(open, over);
        var ask = ++_itemPagesAsk;
        // Данные нужны только новой странице. Есть сохранённые — окно их не ждёт.
        var (ready, starter) = Starter(champ);
        if (Loadouts.SelectedFor(champ) is null) await ready;
        // Пока ждали сеть, окно могли закрыть или выбрать другого чемпиона.
        if (ask != _itemPagesAsk || !over.IsVisible) return null;
        if (ItemPagesOf(champ) is { } now) return Raise(now, over);
        _itemPages.Find(w => w.Owner is not (null or OverlayWindow))?.Close();   // прежнее, открытое так же
        return ShowItemPages(champ, DataDragon.Name(champ), starter, over);
    }

    /// Новая страница любого чемпиона. Данные ещё едут — в ней одни стартовые.
    private (Task Ready, Func<Loadouts.ItemPage> Page) Starter(int champ)
    {
        var data = StarterDataAsync(champ);
        return (data, () =>
        {
            var (role, stats) = data.IsCompletedSuccessfully ? data.Result : (_engine?.PrimaryRole(champ) ?? "", null);
            return StarterPage(champ, role, stats);
        });
    }

    private async Task<(string Role, ChampStats? Stats)> StarterDataAsync(int champ)
    {
        ChampStats? stats = null;
        string? role = null;
        // Нет сети — не держим игрока: страница откроется с одними стартовыми.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try
        {
            await RunesClient.EnsureManifestAsync(limit.Token);
            role = RunesClient.ResolveRole(champ, "");
            if (role is not null) stats = await RunesClient.GetAsync(champ, role, limit.Token);
        }
        catch (OperationCanceledException) { }
        return (role ?? _engine?.PrimaryRole(champ) ?? "", stats);
    }

    private async Task<Sent> ExportAnyPageAsync(int champ, string name, Loadouts.ItemPage page)
    {
        if (_runeStats is not null && champ == _runeChampId) return await ExportPageAsync(page);
        if (ExportItemPageHandler is null) return Sent.NoClient;
        var sent = await ExportItemPageHandler(page, name);
        if (sent != Sent.Ok) return sent;
        return sent;   // у другого чемпиона набор свой: этот в клиенте остался
    }

    /// Первая страница чемпиона — тот же набор, что ставит в магазин обычный экспорт
    /// (<see cref="RunesImporter.ReadySet"/>): с готового проще начать, чем с чистого листа.
    /// Данных нет — раздел для сборки всё равно стоит, пустой.
    internal static Loadouts.ItemPage StarterPage(int champ, string role, ChampStats? stats)
    {
        var page = ItemPagesWindow.Blank(champ, Loc.T("own.itemsPageN", 1));
        var best = stats is null ? [] : BestBuild(stats)?.Items ?? [];
        var ready = RunesImporter.ReadySet(role, best, Situational(stats, best)).ToDictionary(b => b.Kind);
        if (ready.ContainsKey(SetBlock.Parts)) page.Sections.Insert(1, new() { Kind = SetBlock.Parts });
        foreach (var s in page.Sections)
            if (ready.TryGetValue(s.Kind, out var b))
                (s.Name, s.Items) = (Loc.T(b.Title), [.. b.Items.Select(i => new Loadouts.ItemCount { Id = i })]);
        return page;
    }

    private void ExportOwnItems_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (Loadouts.SelectedFor(_runeChampId) is { } page) _ = ExportPageAsync(page);
    }

    private async Task<Sent> ExportPageAsync(Loadouts.ItemPage page)
    {
        if (ExportItemPageHandler is null) return Sent.NoClient;
        var key = PageKey(page);
        var (champ, name) = (_runeChampId, _runeChampName);
        var sent = await ExportItemPageHandler(page, name);
        if (champ != _runeChampId) return sent;
        if (sent == Sent.Ok) _buildSelected = -1;   // выбрана теперь своя страница, а не строка сборки
        ItemsExported(sent, key);
        if (sent == Sent.Ok && LoadoutUi.Skipped(page) is { } gone) ShowRunesStatus(gone, LossBrush);
        return sent;
    }

    /// Клиент ответил на экспорт предметов. Не принял — прежнее в силе.
    private void ItemsExported(Sent sent, string key)
    {
        if (sent == Sent.Ok) _exportedItems = key;
        ShowSent(sent, "runes.exportedToSets");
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
