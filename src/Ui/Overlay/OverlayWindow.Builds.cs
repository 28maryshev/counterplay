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
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;
using FontFamily = System.Windows.Media.FontFamily;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Counterplay;

// Окно драфта — сборки предметов: строки сборок, сборка под состав, экспорт в клиент.
public partial class OverlayWindow
{
    // ── Сборки ───────────────────────────────────────────────────────────────

    /// Слот предмета: CORE выделен золотой рамкой, ситуативные — тусклой.
    public sealed record SlotVm(ImageSource? Icon, string Tip, Brush Stroke, Thickness Thickness, double Dim)
    {
        /// Что предмет делает — кусками с цветом, как в клиенте.
        public IReadOnlyList<ItemDesc.Part> DescParts { get; init; } = [];
        public Visibility DescVis => DescParts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        /// Цена: столько же во всех языках, поэтому просто число.
        public int Cost { get; init; }
        public string CostText => Cost > 0 ? Cost.ToString("N0") : "";
        public Visibility CostVis => Cost > 0 ? Visibility.Visible : Visibility.Collapsed;
        /// У пустых рамок подсказки нет: показывать в ней нечего.
        public bool HasTip => Tip.Length > 0;
        /// Почему предмет в этой сборке (OverlayWindow.BuildWhy.cs). Цвет
        /// заголовка — цвет строки: бирюзовый у подбора, золотой у ходовой.
        public string WhyText { get; init; } = "";
        public Brush? WhyBrush { get; init; }
        public string WhyHead => Loc.T("build.whyHead");
        public Visibility WhyVis => WhyText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// Строка сборки: винрейт/игры слева, 6 слотов, кнопка экспорта. Выбранная — золотом.
    public sealed record BuildRowVm(
        int Index, IReadOnlyList<SlotVm> Slots, string ExportText,
        string WrText, Brush WrBrush, string GamesText,
        Brush RowBg, Brush RowStroke,
        string Reason, Visibility ReasonVis,
        Visibility WrVis, Visibility AiVis, string TipHead,
        // Пустое место под будущий подбор: блёклые рамки и кнопка без знака
        // вопроса, а слева горящий знак и шкала — сколько врагов уже выбрали.
        // RowOpacity гасит только рамки и кнопку, знак не тускнеет.
        Visibility HintVis, double RowOpacity, Visibility FillVis, double FillWidth,
        Brush ExportBg, Brush ExportStroke, Brush ExportFg)
    {
        /// Подсказка строки подбора: предметы — название и почему именно он
        /// (OverlayWindow.BuildWhy.cs). Есть список — общих причин нет.
        public IReadOnlyList<WhyItemVm> WhyItems { get; init; } = [];
        public Visibility WhyItemsVis => WhyItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public AiTipVm? AiTip => AiVis == Visibility.Visible ? AiTipVm.Items : null;
        public Visibility AiTipVis => AiVis;
        /// План на линию — тот же, что в подсказке рун (DraftPicture.Plan.cs).
        public string PlanHead { get; init; } = "";
        public string PlanWhy { get; init; } = "";
        public Visibility PlanVis => PlanHead.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PlanWhyVis => PlanWhy.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// Длина шкалы под знаком подбора; совпадает с шириной знака в шаблоне.
    private const double AiFillMax = 72;

    // Сколько шкалы уже показано (0…1): на новом пике врага она дорастает
    // отсюда, а не с нуля. Строку перерисовывает каждый ховер — без этого шкала
    // заново росла бы на каждое движение мыши.
    private double _aiFillShown;

    private static readonly Brush AiBrush    = new SolidColorBrush(Color.FromRgb(0x36, 0xD6, 0xE7));

    // Кнопка экспорта в двух видах: золотая у настоящей сборки и пустая рамка на
    // месте будущего подбора.
    private static readonly Brush ExportFill = new SolidColorBrush(Color.FromArgb(0x22, 0xC8, 0x9B, 0x3C));

    private static readonly Brush ExportEdge = new SolidColorBrush(Color.FromArgb(0x55, 0xC8, 0x9B, 0x3C));

    private static readonly Brush ExportText = new SolidColorBrush(Color.FromRgb(0xF0, 0xD4, 0x8A));

    private static readonly Brush SkelFill   = new SolidColorBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));

    private static readonly Brush SkelEdge   = new SolidColorBrush(Color.FromArgb(0x33, 0x55, 0x70, 0x89));

    private static readonly Brush Transparent = new SolidColorBrush(Colors.Transparent);

    private static readonly Brush CoreStroke = new SolidColorBrush(Color.FromRgb(0xC8, 0x9B, 0x3C));

    private static readonly Brush AltStroke  = new SolidColorBrush(Color.FromArgb(0x55, 0x55, 0x70, 0x89));

    // Подсветка выбранной сборки — золото (в тон кнопке экспорта).
    private static readonly Brush RowOn     = new SolidColorBrush(Color.FromArgb(0x22, 0xC8, 0x9B, 0x3C));

    private static readonly Brush RowOff    = new SolidColorBrush(Colors.Transparent);

    private static readonly Brush RowOnEdge = new SolidColorBrush(Color.FromRgb(0xC8, 0x9B, 0x3C));

    private static readonly Brush RowOffEdge = new SolidColorBrush(Colors.Transparent);

    private int _buildSelected = -1;   // -1 = ничего не выбрано

    // Что показано в панели сейчас: обычные сборки либо подбор под состав врагов.
    // Экспорт и выделение работают с этим списком, а не со всем, что пришло с
    // сервера, — иначе кнопка отправляла бы в клиент не ту сборку, что на экране.
    private List<BuildData> _shownBuilds = [];

    private List<string> _buildReasons = [];

    // Что именно заменено под состав врагов — эти слоты подсвечиваем, иначе
    // подбор неотличим от обычной сборки: разница бывает в один предмет.
    private List<HashSet<int>> _buildChanged = [];

    private List<bool> _buildIsAi = [];

    // Почему стоит каждый предмет строки подбора; у ходовых сборок — null.
    private List<IReadOnlyDictionary<int, BuildAdvisor.ItemWhy>?> _buildWhy = [];

    // Для какого чемпиона уже показали вспышку подбора. Строка перерисовывается
    // на каждый ховер и выбор, а вспышка — событие «сборка появилась», и мигать
    // на каждую перерисовку она не должна.
    private int _aiGlowFor;

    // Строка подбора — всегда последняя: после ходовой сборки и второй, если
    // она есть. Шкала и вспышка ищут её контейнер по этому номеру.
    private int _aiRow = 1;

    private void RenderBuilds(ChampStats stats)
    {
        if (BestBuild(stats) is not { } best)
        {
            _shownBuilds = [];
            BuildList.Visibility = Visibility.Collapsed;
            return;
        }

        // Подбор под состав считаем, только когда драфт закончен — как и руны
        // (DraftProgress): все пятеро врагов и все свои взяли окончательно.
        // Пятый враг способен перевернуть решение — один лечащийся терпим,
        // двое требуют среза лечения, — а свои решают предметы поддержки и
        // пробивание. До 21.11 ждали только врагов, и на красной стороне подбор
        // приходил, пока наш пятый ещё выбирал: по его наведению или без него.
        var (locked, total, done) = DraftProgress();
        var enemies = _lastDraft?.TheirTeam
            .Select(p => p.EffectiveChampionId).Where(x => x != 0).Distinct().ToList() ?? [];
        // Своя команда — для предметов поддержки: кого усиливать, зависит от того,
        // кто рядом.
        var allies = _lastDraft?.MyTeam
            .Select(p => p.EffectiveChampionId).Where(x => x != 0).Distinct().ToList() ?? [];
        // Тролл-пик (TrollPicks): сборка как есть — подбор под врагов вернул бы
        // её к обычной, и строки подбора нет вовсе.
        var troll = stats.Troll is not null;
        var picture = done && !troll ? DraftPictureFor(stats) : null;
        // Тот же вариант, что у рун: сменился он — от его набора и подбираем.
        var path = done && !troll ? PathFor(stats) : null;
        var (aiStats, aiBase) = path is { Switched: true } ? (path.Stats, path.Stats.Builds[0]) : (stats, best);
        var advice = done && _engine is not null && !troll
            ? BuildAdvisor.Adapt(aiStats, aiBase, enemies, allies, id => _engine.DamageShare(id),
                                 picture, _runeAdvice?.Choice.Page)
            : new BuildAdvisor.Advice([], []);
        var adapted = advice.Builds;
        BuildAiTrace?.Invoke(troll ? "тролль-пик: сборка как есть"
            : !done ? $"ждём пиков: выбрали {locked} из {total}"
            : advice.Trace.Count == 0 ? "судить не по чему: справочник предметов не загружен или врагов не разобрать"
            : (path is { Name.Length: > 0 } pn ? pn.Name + (pn.Switched ? $": {pn.Why}" : "") + "\n" : "") + string.Join("\n", advice.Trace));

        // Строки: сборка с лучшим винрейтом (владелец, 31.12: одна, а не все) и
        // подбор под врагов. До появления подбора его строка стоит блёклым
        // пустым местом: видно, что там что-то будет. Третья строка — своя
        // страница, она в разметке (OverlayWindow.Loadout.cs).
        _shownBuilds = [best];
        _buildReasons = [""];
        _buildChanged = [[]];
        _buildIsAi = [false];
        _buildWhy = [null];

        // Показываем ОДНУ сборку под состав, а не набор вариантов: игрок покупает
        // один набор предметов, и выбор из двух «умных» сборок перекладывает на
        // него ту работу, ради которой всё и затевалось.
        foreach (var a in adapted.Take(1))
        {
            _shownBuilds.Add(aiBase with { Items = a.Items });
            _buildReasons.Add(string.Join("\n", a.Reasons.Select(r => "• " + r)));
            _buildChanged.Add([.. a.Changed]);
            _buildIsAi.Add(true);
            _buildWhy.Add(a.Why);
        }

        // Состав известен целиком, а менять нечего — подбор всё равно приходит:
        // шкала дошла до конца, и игрок ждёт предметы. Это та же ходовая сборка,
        // и в подсказке — что именно состав требует и почему это уже куплено;
        // пустая строка читалась бы как отказ или поломка. Только если подбор
        // правда считался: без справочника предметов или ходовых предметов
        // чемпиона он пуст, потому что судить не по чему, — тогда строка ждёт.
        var covered = done && _engine is not null && adapted.Count == 0 && !troll
                      && ItemFacts.Loaded && stats.Items.Count > 0;
        if (covered)
        {
            _shownBuilds.Add(aiBase);
            _buildReasons.Add(string.Join("\n", advice.Covered.Select(c => "• " + c)));
            _buildChanged.Add([]);
            _buildIsAi.Add(true);
            _buildWhy.Add(advice.BaseWhy);
        }

        var rows = new List<BuildRowVm>();
        for (int i = 0; i < _shownBuilds.Count; i++)
        {
            var b = _shownBuilds[i];
            var reason = _buildReasons[i];
            var changed = _buildChanged[i];
            var isAi = _buildIsAi[i];
            var slots = new List<SlotVm>();

            // CORE — набор, который реально играли вместе (у него и винрейт),
            // выделен рамкой. Остальные слоты — ходовые докупки, которыми сборка
            // добита до шести. Порядок — порядок покупки, как в выгрузке: раньше
            // ядро шло первым, и предмет, который собирают первым, мог стоять
            // четвёртым.
            var core = b.Core.Count > 0 ? b.Core.ToHashSet() : b.Items.Take(3).ToHashSet();
            foreach (var id in b.Items.Take(6))
            {
                var isCore = core.Contains(id);
                var swapped = changed.Contains(id);
                slots.Add(new SlotVm(
                    ItemIcons.GetOrLoad(id),
                    ItemIcons.NameOf(id)
                        + (swapped ? $" · {Loc.T("runes.aiForDraft")}" : isCore ? $" · {Loc.T("runes.core")}" : ""),
                    swapped ? AiBrush : isCore ? CoreStroke : AltStroke,
                    new Thickness(swapped ? 2 : isCore ? 1.5 : 1),
                    swapped || isCore ? 1.0 : 0.85)
                {
                    DescParts = ItemIcons.DescPartsOf(id),
                    Cost = ItemIcons.CostOf(id),
                    WhyText = isAi
                        ? AiItemWhy(id, _buildWhy[i]?.GetValueOrDefault(id), isCore, stats)
                        : BuildItemWhy(id, isCore, b, stats),
                    WhyBrush = isAi ? AiBrush : CoreStroke,
                });
            }
            // Добиваем до 6 слотов пустыми рамками — сетка ровная.
            while (slots.Count < 6)
                slots.Add(new SlotVm(null, "", AltStroke, new Thickness(1), 1.0));

            // У подбора подсказка строки — список предметов с причинами, а не
            // общие задачи состава: рядом с набором задача читалась как ответ
            // каждого предмета, и Мандат выходил «против маг. урона».
            var whyItems = isAi ? RowWhy(b.Items, _buildWhy[i], core, stats) : [];
            if (whyItems.Count > 0) reason = "";

            // Именно этот набор уже в клиенте — кнопка зелёная (владелец, 31.12).
            var sent = _exportedItems == BuildKey(isAi, b.Items);
            var look = ChoiceLook(sent, selected: i == _buildSelected);   // и рамка строки тоже
            rows.Add(new BuildRowVm(
                Index: i,
                Slots: slots,
                ExportText: Loc.T("runes.export"),
                WrText: isAi ? Loc.T("runes.aiBuild") : b.Winrate.ToString("0.0") + "%",
                WrBrush: isAi ? AiBrush : WinrateBrush(b.Winrate),
                // «Под драфт», а не «под состав» (с 07.12.2026, письмо игрока): сборка
                // подобрана до игры и не видит ни золота, ни того, кто раскормлен.
                GamesText: isAi ? Loc.T("runes.aiForDraft") : FormatGames(b.Games),
                RowBg: look?.Fill ?? RowOff,
                RowStroke: look?.Edge ?? RowOffEdge,
                Reason: reason,
                ReasonVis: reason.Length > 0 ? Visibility.Visible : Visibility.Collapsed,
                WrVis: isAi ? Visibility.Collapsed : Visibility.Visible,
                AiVis: isAi ? Visibility.Visible : Visibility.Collapsed,
                // Заголовок подсказки. У подбора нет своего винрейта: такой
                // набор целиком никто не играл, и чужой процент был бы враньём —
                // вместо него подпись о том, откуда набор взялся.
                TipHead: isAi
                    ? (covered ? Capitalize(Loc.T("runes.aiCovered")) : Loc.T("runes.aiTipHead"))
                    : troll ? Loc.T("troll.buildTip")
                    : Loc.T("runes.buildTip", b.Winrate.ToString("0.0"), FormatGames(b.Games)),
                HintVis: isAi ? Visibility.Visible : Visibility.Collapsed,
                RowOpacity: 1.0,
                FillVis: Visibility.Collapsed,
                FillWidth: 0,
                ExportBg: sent ? LoadoutUi.GreenDim : ExportFill,
                ExportStroke: sent ? LoadoutUi.Green : ExportEdge,
                ExportFg: sent ? LoadoutUi.Green : ExportText)
            {
                WhyItems = whyItems,
                PlanHead = isAi ? picture?.PlanHead ?? "" : "",
                PlanWhy = isAi ? PlanText(picture, path) : "",
            });
        }

        // Подбора пока нет — вторую строку занимает его след: шесть блёклых
        // рамок, а слева наш знак, который горит всегда, и шкала — сколько
        // игроков из десяти уже выбрали окончательно (та же, что у подбора
        // рун). Шкала дошла до конца — на месте рамок появляются предметы.
        // Панель не меняет высоту, и заранее видно, где будет подбор и сколько
        // его ждать.
        var fill = Math.Min(1.0, (double)locked / total);
        var aiReady = _buildIsAi.Contains(true);
        if (!aiReady && !troll)
        {
            var empty = new List<SlotVm>();
            for (var k = 0; k < 6; k++)
                empty.Add(new SlotVm(null, "", AltStroke, new Thickness(1), 1.0));

            rows.Add(new BuildRowVm(
                Index: -1,                      // не выбирается и не экспортируется
                Slots: empty,
                ExportText: "",
                WrText: "",
                WrBrush: AiBrush,
                GamesText: "",
                RowBg: RowOff,
                RowStroke: RowOffEdge,
                Reason: "",
                ReasonVis: Visibility.Collapsed,
                WrVis: Visibility.Collapsed,
                AiVis: Visibility.Visible,
                TipHead: Loc.T("runes.aiSoon"),
                HintVis: Visibility.Collapsed,
                RowOpacity: 0.38,
                FillVis: Visibility.Visible,
                // Шкала рисуется уже показанной долей; до новой она дорастёт
                // анимацией (GrowAiFill) — иначе перескок не заметить.
                FillWidth: AiFillMax * _aiFillShown,
                // Та же кнопка, только пустая: текст прозрачный, чтобы ширина
                // осталась кнопочной.
                ExportBg: SkelFill, ExportStroke: SkelEdge, ExportFg: Transparent));

            if (fill != _aiFillShown)
            {
                var from = _aiFillShown;
                _aiFillShown = fill;
                Dispatcher.BeginInvoke(new Action(() => GrowAiFill(from, fill)), DispatcherPriority.Loaded);
            }
        }

        _aiRow = rows.Count - 1;
        BuildList.ItemsSource = rows;
        BuildList.Visibility = Visibility.Visible;

        // Подбор появился — коротко подсвечиваем строку, чтобы её заметили: она
        // возникает в момент, когда человек смотрит на список чемпионов, а не на
        // панель сборок.
        if (aiReady && _aiGlowFor != stats.ChampionId)
        {
            _aiGlowFor = stats.ChampionId;
            // Контейнеры строк создаются на следующем проходе разметки — до него
            // подсвечивать нечего.
            Dispatcher.BeginInvoke(new Action(GlowAiRow), DispatcherPriority.Loaded);
        }
    }

    /// Заглавная буква — по языку программы, а не Windows: на английской
    /// Windows турецкое «i» становилось «I» вместо «İ».
    private static string Capitalize(string s)
    {
        if (s.Length == 0) return s;
        System.Globalization.CultureInfo culture;
        try { culture = System.Globalization.CultureInfo.GetCultureInfo(Loc.Current); }
        catch (System.Globalization.CultureNotFoundException) { culture = System.Globalization.CultureInfo.InvariantCulture; }
        return char.ToUpper(s[0], culture) + s[1..];
    }

    /// Шкала под знаком подбора дорастает до новой доли — враг выбрал ещё
    /// одного. Растёт заметно, но коротко: игрок в этот момент смотрит на
    /// список чемпионов и ловит движение краем глаза.
    private void GrowAiFill(double from, double to)
    {
        if (BuildList.ItemContainerGenerator.ContainerFromIndex(_aiRow) is not ContentPresenter cp) return;
        cp.ApplyTemplate();
        if (cp.ContentTemplate?.FindName("AiFillBar", cp) is not FrameworkElement bar) return;
        GrowFill(bar, from, to);
    }

    /// Рост шкалы под знаком Counterplay AI — общий для подбора сборки и рун.
    private static void GrowFill(FrameworkElement bar, double from, double to)
    {
        var grow = new DoubleAnimation(AiFillMax * from, AiFillMax * to, TimeSpan.FromMilliseconds(450))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        bar.BeginAnimation(WidthProperty, grow);
    }

    /// Вспышка вокруг строки подбора: свет вспыхивает белым почти мгновенно, а
    /// дальше медленно остывает в синий и гаснет — как настоящая вспышка, у
    /// которой резкий удар и длинный хвост. Эффект снимается совсем: постоянная
    /// подсветка отвлекала бы от самой сборки.
    private void GlowAiRow()
    {
        if (BuildList.ItemContainerGenerator.ContainerFromIndex(_aiRow) is not UIElement row) return;
        FlashAi(row);
    }

    /// Вспышка вокруг того, что подобрал Counterplay AI, — строки сборки или
    /// карточки рун. Кольцо «AiGlowRing» берётся из шаблона элемента: свет от
    /// него куда плотнее, чем от содержимого — у строки прозрачный фон, и
    /// свечение, построенное по иконкам, выходило жидким при большом радиусе.
    private static void FlashAi(UIElement row)
    {
        Border? ring = null;
        if (row is ContentPresenter cp)
        {
            cp.ApplyTemplate();
            ring = cp.ContentTemplate?.FindName("AiGlowRing", cp) as Border;
        }
        var ringGlow = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Color.FromRgb(0x8C, 0xE6, 0xFF),
            ShadowDepth = 0,
            BlurRadius = 0,
            Opacity = 0,
        };
        if (ring is not null) ring.Effect = ringGlow;

        var glow = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Color.FromRgb(0x36, 0xD6, 0xE7),
            ShadowDepth = 0,
            BlurRadius = 0,
            Opacity = 0,
        };
        row.Effect = glow;

        // Удар вспышки — меньше десятой доли секунды: глаз воспринимает такое
        // как «появилось разом», а не как выехавшую анимацию.
        var flash = TimeSpan.FromSeconds(0.08);
        // Короткая полка на пике: свет держится на полной яркости ещё мгновение
        // и оттого читается ярче — мгновенный пик глаз сглаживает и теряет.
        var hold = TimeSpan.FromSeconds(0.12);
        var decay = TimeSpan.FromSeconds(3.0);
        var peak = KeyTime.FromTimeSpan(flash);
        var full = KeyTime.FromTimeSpan(flash + hold);
        var end = KeyTime.FromTimeSpan(flash + hold + decay);

        // Затухание неравномерное: сначала свет спадает быстро, потом долго
        // тлеет. Равномерное гасло бы как выключаемая лампа — заметно и скучно.
        static KeySpline Ease() => new(0.0, 0.7, 0.2, 1.0);

        var rise = new DoubleAnimationUsingKeyFrames();
        rise.KeyFrames.Add(new LinearDoubleKeyFrame(80, peak));
        rise.KeyFrames.Add(new LinearDoubleKeyFrame(80, full));
        rise.KeyFrames.Add(new SplineDoubleKeyFrame(0, end, Ease()));

        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, peak));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, full));
        fade.KeyFrames.Add(new SplineDoubleKeyFrame(0, end, Ease()));

        // Вспышка ледяная-синяя, а не белая: белое читалось как засветка экрана,
        // синее — как наш свет. Пока гаснет, синий густеет и уходит в глубокий.
        var heat = new ColorAnimationUsingKeyFrames();
        heat.KeyFrames.Add(new LinearColorKeyFrame(Color.FromRgb(0x8C, 0xE6, 0xFF), peak));
        heat.KeyFrames.Add(new LinearColorKeyFrame(Color.FromRgb(0x8C, 0xE6, 0xFF), full));
        heat.KeyFrames.Add(new SplineColorKeyFrame(Color.FromRgb(0x1E, 0x8F, 0xE8), end, Ease()));
        // Сама обводка тоже вспыхивает и гаснет: она и даёт ту плотность света,
        // которой не хватало halo.
        var edge = new DoubleAnimationUsingKeyFrames();
        edge.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, peak));
        edge.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, full));
        edge.KeyFrames.Add(new SplineDoubleKeyFrame(0, end, Ease()));

        // Эффекты снимаем после вспышки: висящий DropShadow дорог при перерисовке
        // и слегка размывает иконки предметов.
        fade.Completed += (_, _) =>
        {
            row.Effect = null;
            if (ring is not null) ring.Effect = null;
        };

        glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.BlurRadiusProperty, rise);
        glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, fade);
        glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.ColorProperty, heat);

        if (ring is null) return;
        ring.BeginAnimation(UIElement.OpacityProperty, edge);
        ringGlow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.BlurRadiusProperty, rise.Clone());
        ringGlow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, fade.Clone());
        ringGlow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.ColorProperty, heat.Clone());
    }

    /// Клик по строке сборки — выбор (рамка золотом, у выгруженной зелёная), без экспорта.
    internal void BuildRow_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not int idx) return;
        if (_runeStats is null) return;
        // Пустое место под будущий подбор выбирать нечего.
        if (idx < 0 || idx >= _shownBuilds.Count) return;
        _buildSelected = idx;
        RenderBuilds(_runeStats);
        e.Handled = true;
    }

    /// <summary>
    /// Свечение вокруг кнопки «Применить руны»: яркая вспышка при выборе варианта,
    /// затем непрерывная пульсация — кнопка «зовёт», пока руны не применены.
    /// Каждый новый выбор перезапускает анимацию с нуля.
    /// </summary>
    private void PulseApplyButton(bool on = true)
    {
        if (!on)
        {
            // Применили — свечение гасим (действие больше не требуется).
            ApplyGlowRing.BeginAnimation(OpacityProperty, null);
            ApplyGlowRing.Opacity = 0;
            if (ApplyGlowRing.Effect is DropShadowEffect g)
                g.BeginAnimation(DropShadowEffect.BlurRadiusProperty, null);
            return;
        }

        // ОДНА вспышка при выборе (не мигает постоянно): резко разгорается и
        // оседает на ровном свечении — кнопка остаётся подсвеченной, но не
        // отвлекает морганием.
        var op = new DoubleAnimationUsingKeyFrames();
        op.KeyFrames.Add(new EasingDoubleKeyFrame(0.0,  KeyTime.FromTimeSpan(TimeSpan.Zero)));
        op.KeyFrames.Add(new EasingDoubleKeyFrame(1.0,  KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140)),
                                                  new SineEase { EasingMode = EasingMode.EaseOut }));
        op.KeyFrames.Add(new EasingDoubleKeyFrame(0.75, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(900)),
                                                  new SineEase { EasingMode = EasingMode.EaseInOut }));
        op.FillBehavior = FillBehavior.HoldEnd;
        ApplyGlowRing.BeginAnimation(OpacityProperty, op);

        // Ореол: широкая вспышка → устойчивое сильное свечение.
        if (ApplyGlowRing.Effect is DropShadowEffect glow)
        {
            var blur = new DoubleAnimationUsingKeyFrames();
            blur.KeyFrames.Add(new EasingDoubleKeyFrame(8,  KeyTime.FromTimeSpan(TimeSpan.Zero)));
            blur.KeyFrames.Add(new EasingDoubleKeyFrame(34, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140)),
                                                        new SineEase { EasingMode = EasingMode.EaseOut }));
            blur.KeyFrames.Add(new EasingDoubleKeyFrame(20, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(900)),
                                                        new SineEase { EasingMode = EasingMode.EaseInOut }));
            blur.FillBehavior = FillBehavior.HoldEnd;
            glow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, blur);
        }
    }

    internal async void ExportBuild_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (ExportBuildHandler is null || _runeStats is null) return;
        if (sender is not FrameworkElement fe || fe.Tag is not int idx) return;
        if (idx < 0 || idx >= _shownBuilds.Count) return;

        // Экспортируемая сборка становится выбранной — видно, что именно уехало.
        _buildSelected = idx;
        RenderBuilds(_runeStats);

        RunesStatus.Text = Loc.T("runes.exporting");
        RunesStatus.Foreground = MuteBrush;
        RunesStatus.Visibility = Visibility.Visible;

        // Три части набора: core (ключевые предметы этой сборки), полный билд из
        // 6 слотов в порядке покупки — так он и встаёт в магазине игры — и
        // ситуативные: другая сборка и ходовые предметы чемпиона. Раньше
        // ситуативные брались только из прочих сборок, а вторая теперь бывает
        // редко.
        var b = _shownBuilds[idx];
        var core = b.Core.Count > 0 ? b.Core : b.Items.Take(2).ToList();
        var full = b.Items;
        var situational = Situational(_runeStats, full);   // OverlayWindow.Loadout.cs

        var (key, champ) = (BuildKey(_buildIsAi[idx], full), _runeChampId);
        var sent = await ExportBuildHandler(core, full, situational, _runeRole, _runeChampId, _runeChampName);
        if (champ == _runeChampId) ItemsExported(sent, key);
    }
}
