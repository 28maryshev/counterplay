using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursor = System.Windows.Input.Cursor;
using Cursors = System.Windows.Input.Cursors;
using Image = System.Windows.Controls.Image;
using FontFamily = System.Windows.Media.FontFamily;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Counterplay;

// Окно драфта — панель рун: лучшая страница и применение рун в клиент.
// Вторая карточка — подбор рун под состав — в OverlayWindow.RunesAi.cs.
public partial class OverlayWindow
{
    // ── Руны и билд ──────────────────────────────────────────────────────────

    private ChampStats? _runeStats;

    private IReadOnlyList<RuneChoice> _runeChoices = [];

    // Выбранная карточка: 0…n-1 — варианты, n — подбор под состав (если он есть).
    private int _runeSelected;

    private int _runeChampId;

    private string _runeChampName = "";

    /// Функция импорта в клиент. Ставится из Program (в тестовом режиме — null).
    public Func<RunePage, int, string, Task<RunesResult>>? ApplyRunesHandler { get; set; }

    /// (core, полный билд, ситуативные, role, championId, имя) → успех.
    public Func<IReadOnlyList<int>, IReadOnlyList<int>, IReadOnlyList<int>, string, int, string, Task<ItemsResult>>? ExportBuildHandler { get; set; }

    /// Выставить саммонер-спеллы: пара id по клавишам, D и F.
    public Func<IReadOnlyList<int>, Task<bool>>? ApplySpellsHandler { get; set; }

    /// Руна в подсказке/на кнопке: иконка, название и короткое описание.
    public sealed record RuneVm(BitmapImage? Icon, string Name, string Desc)
    {
        /// Кольцо поверх иконки: руна, заменённая подбором, или пустое место под неё.
        public Brush Ring { get; init; } = Brushes.Transparent;
    }

    /// Элемент кнопки варианта рун (привязка в XAML).
    public sealed record RuneOptionVm(
        int Index, string Label, string WinrateText, string GamesText, string Tip,
        BitmapImage? KeystoneIcon, Brush WinrateBrush, Brush Background, Brush BorderBrush,
        // Мелкие иконки на кнопке: первая строка — основное дерево (без кейстоуна),
        // вторая — вторичное. Видно, чем варианты отличаются, без наведения.
        IReadOnlyList<RuneVm> PrimaryMini,
        IReadOnlyList<RuneVm> SecondaryMini,
        // Полное дерево в подсказке.
        string TreeTitle, string SubTreeTitle,
        IReadOnlyList<RuneVm> PrimaryRunes,
        IReadOnlyList<RuneVm> SecondaryRunes,
        IReadOnlyList<RuneVm> ShardRunes)
    {
        // Подбор под состав: вместо винрейта знак Counterplay AI; пока пики
        // идут — шкала, пустые кружки и блёклая карточка (кроме знака).
        public bool IsAi { get; init; }
        public Visibility WrVis => IsAi ? Visibility.Collapsed : Visibility.Visible;
        public Visibility AiVis => IsAi ? Visibility.Visible : Visibility.Collapsed;
        public Visibility FillVis { get; init; } = Visibility.Collapsed;
        /// Мелкие руны подбора — одной строкой под знаком; пока пики идут, их нет.
        public IReadOnlyList<RuneVm> AiMini => IsAi && Index >= 0 ? [.. PrimaryMini, .. SecondaryMini] : [];
        public double FillWidth { get; init; }
        public double BodyOpacity { get; init; } = 1.0;
        public Brush KeystoneRing { get; init; } = Brushes.Transparent;
        public Visibility LabelVis => Label.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility TreeVis => SubTreeTitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility TipVis => Tip.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // Подбор: почему эти руны — заголовок и руны с причинами, как у строки
        // подбора сборки (OverlayWindow.RunesAi.cs, RuneWhy).
        public string WhyHead { get; init; } = "";
        public IReadOnlyList<WhyItemVm> WhyItems { get; init; } = [];
        public Visibility WhyVis => WhyItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Cursor Cursor => Index >= 0 ? Cursors.Hand : Cursors.Arrow;
    }

    private string _runeRole = "";

    /// Показать панель рун/билда. stats=null — панели нет (данных мало/нет сети).
    public void ShowRunes(ChampStats? stats, int championId, string championName, string role, int? opponentId) =>
        Dispatcher.InvokeAsync(() =>
        {
            var sameChamp = _runeStats is not null && _runeChampId == championId && _runeRole == role;
            _runeStats = stats;
            _runeChampId = championId;
            _runeChampName = championName;
            _runeRole = role;
            _lastOpponentId = opponentId;

            if (stats is null || stats.Keystones.Count == 0)
            {
                _runesWaiting = false;
                RunesBar.Visibility = Visibility.Collapsed;
                CloseLoadoutWindows(all: false);
                if (CenterNotPicks) return;                        // строку держит вид банов или заглушка
                RunesGoneRow();
                return;
            }

            if (!sameChamp) { CloseLoadoutWindows(all: false); ResetApplied(); }
            // Одна страница — с лучшим винрейтом (владелец, 31.12); вторая карточка — подбор.
            _runeChoices = [.. RunesClient.Choices(stats, opponentId)
                .OrderByDescending(c => c.Winrate + c.VsDelta).Take(1)];
            _runeSelected = 0;
            _buildSelected = -1;   // новый чемпион — прошлый выбор сборки не в счёт
            _aiGlowFor = 0;        // и подсветку подбора показываем заново
            _aiFillShown = 0;      // шкала подбора растёт с нуля до доли сделанных пиков
            ResetRuneAi();
            RenderRuneOptions(opponentId);

            QuickRunesText.Text = Loc.T("own.quick");
            OwnRunesText.Text = Loc.T("own.runes");
            RenderBuilds(stats);
            RenderSpells();
            RenderOwnItems();

            RunesStatus.Visibility = Visibility.Collapsed;
            // Ещё видна панель банов (первые секунды пиков) — руны готовы, но
            // строку не трогаем: покажет RenderFull, когда окно перейдёт к пикам.
            if (CenterNotPicks) { _runesWaiting = true; return; }
            RunesBar.Visibility = AppSettings.Current.DraftRunes
                ? Visibility.Visible : Visibility.Collapsed;
            TierListBar.Visibility = Visibility.Collapsed;   // руны заняли Row 1 — тир-лист прячем
            RolePoolBar.Visibility = Visibility.Collapsed;   // и пул роли тоже
            if (!RunesInGame) PulseApplyButton();   // сразу подсвечиваем: вариант выбран по умолчанию
        });

    private static readonly Brush RuneOnFill   = new SolidColorBrush(Color.FromArgb(0x28, 0x36, 0xD6, 0xE7));

    private static readonly Brush RuneOffFill  = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));

    private static readonly Brush RuneOnEdge   = new SolidColorBrush(Color.FromRgb(0x36, 0xD6, 0xE7));

    private static readonly Brush RuneOffEdge  = new SolidColorBrush(Color.FromRgb(0x2A, 0x3A, 0x4F));

    private void RenderRuneOptions(int? opponentId)
    {
        var opp = opponentId is { } o ? DataDragon.Name(o) : null;
        RunesTitle.Text = _runeStats?.Troll is { } troll
            // Тролл-пик: чем он необычен — роль или класс сборки.
            ? Loc.T("troll.runesTitle", _runeChampName,
                    troll.IsBuild ? Loc.T($"troll.cls.{troll.Class}") : RecommendationEngine.RoleWord(troll.Role))
            : opp != null
            ? Loc.T("runes.titleVs", _runeChampName, opp)
            : Loc.T("runes.title", _runeChampName);

        // Подбор считаем первым: появившись, он может сам стать выбранным.
        var ai = RuneAiCard(_runeChoices.Count);

        var vms = new List<RuneOptionVm>();
        for (int i = 0; i < _runeChoices.Count; i++)
        {
            var c = _runeChoices[i];
            var total = c.Winrate + c.VsDelta;

            // Подсказка: честно показываем размер выборки и вклад матчапа —
            // чтобы было видно, где цифра надёжна, а где это лишь намёк.
            var tip = new StringBuilder();
            tip.AppendLine(Loc.T("runes.tipBase", c.Winrate.ToString("0.0"), c.Games.ToString("N0")));
            // Словами, а не «−2,3 п.п.» (владелец, 20.11: «на человеческом
            // языке, чтоб всем было понятно»).
            // Игры — этого кейстоуна против оппонента (с 07.12.2026; было — все
            // игры против оппонента). Своих игр нет — поправка лишь средняя по
            // прочим кейстоунам, и про «с ней» говорить нечего.
            if (c.VsKsGames > 0 && Math.Abs(c.VsDelta) >= 0.1)
                tip.AppendLine(Loc.T(c.VsDelta >= 0 ? "runes.tipVsUp" : "runes.tipVsDown",
                                     Math.Abs(c.VsDelta).ToString("0.0"), c.VsKsGames.ToString("N0")));
            tip.Append(Loc.T("runes.tipPick", c.PickRate.ToString("0")));

            vms.Add(RuneCard(c, i, tip.ToString(), NoRunes) with
            {
                WinrateText = total.ToString("0.0") + "%",
                GamesText = FormatGames(c.Games),
                WinrateBrush = WinrateBrush(total),
            });
        }

        // Верхний ряд: лучшая страница и подбор. Нижний — кнопки, они в разметке.
        foreach (var child in RuneGrid.Children.OfType<ContentPresenter>().ToList())
            RuneGrid.Children.Remove(child);

        var template = (DataTemplate)RunesBar.FindResource("RuneOptionTemplate");
        foreach (var vm in vms) RuneGrid.Children.Add(new ContentPresenter { Content = vm, ContentTemplate = template });

        _runeAiPresenter = null;
        if (ai is not null)
        {
            var cp = new ContentPresenter { Content = ai, ContentTemplate = template };
            Grid.SetColumn(cp, 1);
            RuneGrid.Children.Add(cp);
            _runeAiPresenter = cp;
        }

        RenderApplyButton();
        AfterRuneAiRender();
    }

    /// Карточка страницы рун: кейстоун, мелкие руны, полное дерево в подсказке.
    /// changed — руны, заменённые подбором: они в кольце.
    private RuneOptionVm RuneCard(RuneChoice c, int index, string tip, IReadOnlySet<int> changed)
    {
        // Своя страница включена — выбор она, а не карточка.
        var look = ChoiceLook(sent: _appliedRunes is { } a && Loadouts.Same(c.Page, a.Page),
                              selected: index == _runeSelected && !_appliedOwn);

        RuneVm Vm(int id) => new(RuneIcons.Icon(id), RuneIcons.NameOf(id), RuneIcons.DescOf(id))
        {
            Ring = changed.Contains(id) ? AiBrush : Brushes.Transparent,
        };

        // Неизвестные руны не показываем: Riot убирает их между сезонами
        // (например, Eyeball Collection), и в старой статистике они ещё есть —
        // рисовать «#8138» вместо названия нельзя.
        List<RuneVm> Vms(IEnumerable<int> ids) =>
            ids.Where(RuneIcons.Known).Select(Vm).ToList();

        // Основное дерево: 4 руны (первая — кейстоун), вторичное: 2, плюс осколки.
        var primary   = Vms(c.Page.Perks);
        var secondary = Vms(c.Page.Secondary);
        var shards    = Vms(c.Page.Shards);

        // На кнопке — две строки иконок: сверху остаток основного дерева,
        // снизу вторичное. Так видно структуру страницы, а кнопка остаётся узкой.
        var primaryMini = Vms(c.Page.Perks.Skip(1));

        return new RuneOptionVm(
            Index: index,
            Label: RuneIcons.NameOf(c.Keystone),
            WinrateText: "",
            GamesText: "",
            Tip: tip,
            KeystoneIcon: RuneIcons.Icon(c.Keystone),
            WinrateBrush: MuteBrush,
            Background: look?.Fill ?? RuneOffFill,
            BorderBrush: look?.Edge ?? RuneOffEdge,
            PrimaryMini: primaryMini,
            SecondaryMini: secondary,
            TreeTitle: $"{RuneIcons.NameOf(c.Keystone)} · {RuneIcons.StyleName(c.Page.Primary)}",
            SubTreeTitle: RuneIcons.StyleName(c.Page.Sub),
            PrimaryRunes: primary,
            SecondaryRunes: secondary,
            ShardRunes: shards);
    }

    private static string FormatGames(int g) =>
        g >= 1000 ? $"{g / 1000.0:0.#}k" : g.ToString();

    internal void RuneOption_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not int idx) return;
        // Пустое место под будущий подбор выбирать нечего.
        if (idx < 0 || PageAt(idx) is null) return;
        _runeSelected = idx;
        _runeTouched = true;     // выбрал сам — подбор, появившись, выбор не перехватит
        _appliedOwn = false;     // теперь кнопка — про выбранную карточку
        RenderRuneOptions(_lastOpponentId);
        PulseApplyButton(!RunesInGame);   // выбор сменился — подсветка вспыхивает заново
        RunesStatus.Visibility = Visibility.Collapsed;  // прошлый «применено» уже неактуален
        e.Handled = true;
    }

    /// Страница карточки: вариант или подбор под состав. null — такой карточки нет.
    private RunePage? PageAt(int idx) =>
        idx >= 0 && idx < _runeChoices.Count ? _runeChoices[idx].Page
        : idx == _runeChoices.Count ? _runeAdvice?.Choice.Page
        : null;

    private int? _lastOpponentId;

    private async void ApplyRunes_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (ApplyRunesHandler is null || _runeChoices.Count == 0) return;
        // Выбрана своя страница — её и отправляем ещё раз, а не карточку без рамки.
        var own = _appliedOwn ? _appliedRunes : null;
        var from = own is null ? null : _appliedFrom;
        // Страница из «Своих рун» уже стоит в слоте: копия вытеснила бы ещё одну.
        if (own is not null && from == OwnRunesBtn) return;
        var ai = PageAt(_runeSelected) is not null && _runeSelected == _runeChoices.Count;
        var page = own?.Page ?? PageAt(_runeSelected) ?? _runeChoices[0].Page;
        var champ = _runeChampId;

        RunesStatus.Text = Loc.T("runes.applying");
        RunesStatus.Foreground = MuteBrush;
        RunesStatus.Visibility = Visibility.Visible;

        var result = await ApplyRunesHandler(page, _runeChampId, _runeChampName);
        var ok = result == RunesResult.Applied;

        if (champ != _runeChampId) return;   // драфт ушёл дальше — ответ уже не про это

        // Заклинания — своей кнопкой, в строке выше (OverlayWindow.Spells.cs).
        ShowRunesStatus(ok ? "runes.applied" : result == RunesResult.ReserveFull ? "own.fullApply" : "runes.failed", ok);
        if (result == RunesResult.ReserveFull) OpenOwnRunes().AskForRoom();
        if (ok) RunesApplied(page, own?.Label ?? (ai ? "Counterplay AI" : RuneIcons.NameOf(page.Perks[0])), from);
    }

    /// Справочники Riot доехали позже панели — так бывает, когда программу
    /// запустили без сети. Перерисовать то, что уже на экране: без справочника
    /// у вариантов рун нет ни названий, ни иконок, у сборки — названий предметов.
    /// Выбранный вариант и строка сборки сохраняются.
    public void RefsArrived() => Dispatcher.InvokeAsync(() =>
    {
        if (_runeStats is not { Keystones.Count: > 0 } stats) return;
        RenderRuneOptions(_lastOpponentId);
        RenderBuilds(stats);
        RenderSpells();
        RenderOwnItems();
    });

    public void HideRunes() => Dispatcher.InvokeAsync(() =>
    {
        _runesWaiting = false;
        RunesBar.Visibility = Visibility.Collapsed;
        CloseLoadoutWindows(all: false);
        ResetApplied();
        if (_lastDraft?.InBanPhase != true && !CenterNotPicks) RunesGoneRow();
    });

    /// Рун нет — что встаёт в нижнюю строку центра: у подбора пул роли, у
    /// драфта без роли — тир-лист (пула роли там нет: роли нет).
    private void RunesGoneRow()
    {
        if (_blindView) { RenderTierList(_lastDraft); return; }
        TierListBar.Visibility = Visibility.Collapsed;   // тир-лист — только под банами
        RenderRolePool(_lastDraft);
    }

    // Руны пришли, пока на экране были баны: показать, когда окно перейдёт к пикам.
    private bool _runesWaiting;
}
