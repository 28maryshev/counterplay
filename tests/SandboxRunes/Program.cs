using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using RadioButton = System.Windows.Controls.RadioButton;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Песочница показывает руны и сборку после «Выбрать» (владелец, 02.11: «в
/// тестовой среде не отображаются руны»).
///
/// С 16.09 руны и сборка ждут подтверждённого пика (`Me.ChampionId`), а
/// песочница отдавала моего чемпиона только наведением (`PickIntentId`) — и
/// после «Выбрать» тоже. Панели рун в песочнице не было полтора месяца.
///
/// 1. Навёл (как клик по карточке) — чемпион наведён, рун нет, «Выбрать» есть.
/// 2. «Выбрать» (обработчик лока песочницы) — чемпион взят, мой ход сделан
///    (как у клиента: действия пика больше нет), руны и сборка на экране.
/// 3. Враги выбирают — шкала подбора растёт. Подбор (Counterplay AI) ждёт и
///    союзников — и предметы (с 21.11), и руны: в панели песочницы — «ждём
///    пиков»; союзники выбрали — в строке подбора предметы, на карточке рун
///    страница, в панели — разбор (владелец, 19.11: «добавь всё это в
///    песочницу, я буду тестить»).
/// 4. Сменил чемпиона руками — снова наведение, руны ушли.
/// 5. Обработчик лока, который ставит песочница, подтверждает пик (а не наводит).
///
/// Панель песочницы и окно — невидимые; руны — макет; база матчей настоящая,
/// только чтение; данные песочницы — в своей папке.
/// </summary>
internal static class Program
{
    private static int _fails;
    private const int Shen = 98, Braum = 201;
    private static readonly int[] Enemies = [54, 64, 103, 222, 412];
    private static readonly int[] Allies = [122, 121, 7, 51];        // Дариус, Ка'Зикс, ЛеБлан, Кейтлин

    [STAThread]
    private static int Main()
    {
        var root = Path.Combine(Path.GetTempPath(), "counterplay-test-root", "SandboxRunes");
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        Directory.CreateDirectory(root);
        AppPaths.RootOverride = root;
        var playerDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Counterplay");
        DataDb.DirOverride = playerDir;   // база матчей — настоящая, только чтение
        PoolStore.DirOverride = Path.Combine(root, "pools");
        Directory.CreateDirectory(PoolStore.DirOverride);
        PoolStore.Reload();
        Console.OutputEncoding = Encoding.UTF8;
        Log.FileDisabled = true;
        Loc.SetLanguage("ru");

        try
        {
            Source();

            var db = RecommendationEngine.FindDb();
            if (db is null) { Console.WriteLine("базы нет — песочницу проверять нечем"); return Done(); }
            using var engine = RecommendationEngine.Create(db, "emerald");
            engine.Mastery = new Dictionary<int, long>();

            Assets(playerDir);
            var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Sandbox(engine);
            app.Shutdown();
        }
        finally
        {
            RunesClient.UseMock = false;
            AppPaths.RootOverride = null;
        }
        return Done();
    }

    private static int Done()
    {
        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: в песочнице после «Выбрать» есть руны и сборка"
                                      : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    // ── 5. Обработчик лока песочницы ─────────────────────────────────────────

    /// Обработчик ставит TestMode вместе с сетью и справочниками — целиком его
    /// здесь не поднять. Поэтому смотрим исходник всей папки песочницы:
    /// присваивание LockHandler должно подтверждать пик.
    private static void Source()
    {
        Console.WriteLine("обработчик лока песочницы:");
        var dir = Path.Combine(Repo(), "src", "Dev", "Sandbox");
        var lines = Directory.GetFiles(dir, "*.cs")
            .SelectMany(f => File.ReadAllLines(f).Select(l => (File: Path.GetFileName(f), Line: l)))
            .Where(x => x.Line.Contains("LockHandler") && x.Line.Contains("=>") && !x.Line.Contains("Ban"))
            .ToList();
        Check("«Выбрать» в песочнице подтверждает пик (LockMy), а не наводит (SetMy)",
              lines.Count > 0 && lines.All(x => x.Line.Contains("LockMy")),
              string.Join(" | ", lines.Select(x => $"{x.File}: {x.Line.Trim()}")));
    }

    // ── 1–4. Песочница ───────────────────────────────────────────────────────

    private static void Sandbox(RecommendationEngine engine)
    {
        Console.WriteLine();
        Console.WriteLine("песочница:");
        var s = AppSettings.Current;
        s.DraftRunes = true;
        s.DraftWidth = 1400; s.DraftHeight = 900; s.DraftPlacement = "remember";
        s.DraftLeft = -32000; s.DraftTop = -32000;

        var asm = typeof(OverlayWindow).Assembly;
        Counterplay.Sandbox.Active = true;
        var mode = asm.GetType("Counterplay.TestMode")!;
        mode.GetMethod("EnterSandboxData", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [engine]);
        RunesClient.UseMock = true;

        var overlay = new OverlayWindow();
        ShowHidden(overlay);
        overlay.SetEngine(engine);
        var panelType = asm.GetType("Counterplay.TestPanel")!;
        var panel = (Window)Activator.CreateInstance(panelType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
            [overlay, engine, DataDragon.GetAllIconUrls().Keys.ToList(), false, false, false], null)!;
        Pump();

        DraftState? Last() => Get<DraftState>(overlay, "_lastDraft");
        var rows = (string[])panelType.GetField("_rowRoles", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel)!;
        var radios = Get<RadioButton[]>(panel, "_meRadio")!;
        radios[Array.IndexOf(rows, "utility")].IsChecked = true;
        Click(Get<Button>(panel, "_stageDraft")!);
        Pump();

        // 1. Наведение.
        Call(panel, "SetMy", Shen);
        Wait(0.5);
        var d = Last();
        Check("навёл — чемпион наведён, мой ход, рун нет",
              d?.Me is { ChampionId: 0, PickIntentId: Shen } && d.MyPickActionId >= 0 && !Vis(overlay, "RunesBar"),
              $"взят {d?.Me?.ChampionId}, наведён {d?.Me?.PickIntentId}, действие {d?.MyPickActionId}, руны {Vis(overlay, "RunesBar")}");

        // 2. «Выбрать».
        Call(panel, "LockMy", Shen);
        var shown = WaitFor(() => Vis(overlay, "RunesBar") && Vis(overlay, "BuildList"), 5);
        d = Last();
        Check("«Выбрать» — чемпион взят, ход сделан, руны и сборка на экране",
              shown && d?.Me is { ChampionId: Shen, PickIntentId: 0 } && d.MyPickActionId == -1 && !d.MyPickInProgress,
              $"взят {d?.Me?.ChampionId}, действие {d?.MyPickActionId}, руны {Vis(overlay, "RunesBar")}, сборка {Vis(overlay, "BuildList")}");

        // 3. Враги выбирают.
        var enemy = Get<ComboBox[]>(panel, "_enemy")!;
        for (var n = 1; n <= 5; n++)
        {
            enemy[n - 1].SelectedItem = DataDragon.Name(Enemies[n - 1]);
            Wait(0.7);
            var row = AiRow(overlay);
            if (n == 2)
                Check("враги выбирают — шкала подбора растёт, пик остаётся взятым",
                      row is { Index: -1, FillVis: Visibility.Visible } && Last()?.Me?.ChampionId == Shen,
                      $"строка {row?.Index}, шкала {row?.FillVis}, взят {Last()?.Me?.ChampionId}");
        }

        // 3б. Подбор ждёт союзников, потом — предметы, страница рун и разбор в панели.
        var text = Get<TextBlock>(panel, "_runeAiText")!;
        Wait(0.5);
        Check("враги все, союзников нет — подбор предметов и рун ждёт, в панели «ждём пиков»",
              AiRow(overlay) is { Index: -1, FillVis: Visibility.Visible }
              && RuneAi(overlay) is { Index: -1 } && text.Text.Contains("── ПРЕДМЕТЫ ──\nждём пиков"),
              $"строка предметов {AiRow(overlay)?.Index}, карточка рун {RuneAi(overlay)?.Index}, панель: {text.Text}");
        var ally = Get<ComboBox[]>(panel, "_ally")!;
        var me = Array.IndexOf(rows, "utility");
        for (int i = 0, k = 0; i < 5; i++)
            if (i != me) ally[i].SelectedItem = DataDragon.Name(Allies[k++]);
        var ready = WaitFor(() => RuneAi(overlay) is { Index: >= 0 }, 5);
        var items = AiRow(overlay);
        Check("союзники выбрали — в строке подбора (последней) предметы",
              items is { Index: >= 1, FillVis: Visibility.Collapsed } && items.Slots.Count(x => x.HasTip) == 6
              && items.PlanHead.Length > 0 && items.WhyItems.Count == items.Slots.Select(x => x.Tip).Distinct().Count(),
              $"строка {items?.Index}, предметов {items?.Slots.Count(x => x.HasTip)}");
        Check("союзники выбрали — на карточке подбора рун страница, в панели разбор",
              ready && text.Text.Contains("нужно: ") && text.Text.Contains("порядок: ")
              && text.Text.Contains("оппонент по линии") && text.Text.Contains("страница:"),
              $"карточка {RuneAi(overlay)?.Index}, панель: {text.Text.Replace("\n", " / ")}");

        // 4. Сменил руками.
        Call(panel, "SetMy", Braum);
        var gone = WaitFor(() => !Vis(overlay, "RunesBar"), 3);
        d = Last();
        Check("сменил чемпиона — снова наведение, руны ушли",
              gone && d?.Me is { ChampionId: 0, PickIntentId: Braum } && d.MyPickActionId >= 0,
              $"взят {d?.Me?.ChampionId}, наведён {d?.Me?.PickIntentId}, руны {Vis(overlay, "RunesBar")}");

        // 6. Пик за меня берёт песочница (владелец, 21.11: «похоже, программа
        // сама по таймеру выбирает мне чемпиона, а руны появляются, когда
        // чемпиона выбираю я»).
        ProgramPicks(panel, overlay, rows, Last);

        Call(panel, "ResetDraft");
        panel.Hide();
        overlay.Close();
        Pump();
        mode.GetMethod("LeaveSandboxData", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null);
    }

    /// Авто-драфт и «мгновенный драфт» ставят чемпиона в мой слот сами — это пик,
    /// и руны должны прийти, как после «Выбрать». Таймер авто-драфта
    /// останавливаем и ходы ведём сами: время хода — записью в _pickAt.
    private static void ProgramPicks(Window panel, OverlayWindow overlay, string[] rows, Func<DraftState?> last)
    {
        var me = Array.IndexOf(rows, "utility");
        var ally = Get<ComboBox[]>(panel, "_ally")!;
        var pickAt = Get<Dictionary<int, DateTime>>(panel, "_pickAt")!;
        var groupsMyFirst = (int[][])panel.GetType()
            .GetField("GroupsMyFirst", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;

        void Restart()
        {
            Call(panel, "ResetDraft");
            Click(Get<Button>(panel, "_stageDraft")!);
            Pump();
        }

        // Запустить авто-драфт с порядком «мы первые»; таймер стоит, ходы
        // переключает проверка.
        void Start()
        {
            Call(panel, "ToggleSim");
            Get<System.Windows.Threading.DispatcherTimer>(panel, "_simTimer")!.Stop();
            panel.GetType().GetField("_simGroups", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(panel, groupsMyFirst);
        }
        void ToTurn(int turn)
        {
            panel.GetType().GetField("_simTurn", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(panel, turn);
            Call(panel, "StartTurn");
        }
        var myTurn = Array.FindIndex(groupsMyFirst, g => g.Contains(me));

        // Перейти к ходу моей группы (боты прошлых ходов не нужны: подбору
        // хватает и пустых слотов).
        int ToMyTurn()
        {
            Start();
            ToTurn(myTurn);
            return myTurn;
        }
        int Turn() => (int)panel.GetType()
            .GetField("_simTurn", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel)!;
        void Tick() { Call(panel, "SimTick", null!, EventArgs.Empty); Pump(); }
        void Expire(Func<int, bool> which)
        {
            foreach (var cell in pickAt.Keys.Where(which).ToList()) pickAt[cell] = DateTime.UtcNow.AddSeconds(-1);
        }

        // Конец моего хода — отдельный момент (_myTurnEnd): к нему клиент берёт
        // наведённого сам.
        void EndMyTurn() => panel.GetType().GetField("_myTurnEnd", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(panel, (DateTime?)DateTime.UtcNow.AddSeconds(-1));

        // 6а. Пик выбран заранее — он в моём слоте наведением с начала драфта,
        // как будто я навёл (владелец, 22.11: «показывается как hover, пока не
        // придёт его очередь»), на моём ходу тоже (21.11: брать сразу — не
        // надо); конец хода — взят.
        Restart();
        ally[me].SelectedItem = DataDragon.Name(Shen);
        Pump();
        Start();
        Pump();
        var d = last();
        Check("мой заранее выбранный пик — наведением с начала драфта, ещё до моего хода",
              d?.Me is { ChampionId: 0, PickIntentId: Shen },
              $"взят {d?.Me?.ChampionId}, наведён {d?.Me?.PickIntentId}");
        var turn = myTurn;
        ToTurn(turn);
        Expire(_ => true);
        Tick();
        d = last();
        Check("авто-драфт показал мой заранее выбранный пик на моём ходу наведением — ход ещё мой, рун нет",
              Turn() == turn && d?.Me is { ChampionId: 0, PickIntentId: Shen } && !Vis(overlay, "RunesBar"),
              $"ход {Turn()} (ждали {turn}), взят {d?.Me?.ChampionId}, наведён {d?.Me?.PickIntentId}, руны {Vis(overlay, "RunesBar")}");
        EndMyTurn();
        Tick();
        var shown = WaitFor(() => Vis(overlay, "RunesBar"), 5);
        d = last();
        Check("время хода вышло — запланированный пик взят, руны на экране",
              shown && Turn() > turn && d?.Me is { ChampionId: Shen, PickIntentId: 0 } && d.MyPickActionId == -1,
              $"ход {Turn()}, взят {d?.Me?.ChampionId}, наведён {d?.Me?.PickIntentId}, действие {d?.MyPickActionId}, руны {Vis(overlay, "RunesBar")}");

        // 6б. Плана нет: навёл (клик по карточке) — ход ещё мой, рун нет; время
        // хода вышло — наведённый берётся сам, как у клиента.
        Restart();
        turn = ToMyTurn();
        Expire(c => c != me);
        Tick();                                     // боты моей группы взяли
        Call(panel, "SetMy", Braum);
        Pump();
        Tick();
        d = last();
        Check("навёл на своём ходу — ход ещё мой, чемпион наведён, рун нет",
              Turn() == turn && d?.Me is { ChampionId: 0, PickIntentId: Braum } && !Vis(overlay, "RunesBar"),
              $"ход {Turn()} (ждали {turn}), взят {d?.Me?.ChampionId}, наведён {d?.Me?.PickIntentId}, руны {Vis(overlay, "RunesBar")}");
        EndMyTurn();
        Tick();
        shown = WaitFor(() => Vis(overlay, "RunesBar"), 5);
        d = last();
        Check("время хода вышло — наведённый взят сам, ход дальше, руны на экране",
              shown && Turn() > turn && d?.Me is { ChampionId: Braum, PickIntentId: 0 } && d.MyPickActionId == -1,
              $"ход {Turn()}, взят {d?.Me?.ChampionId}, наведён {d?.Me?.PickIntentId}, руны {Vis(overlay, "RunesBar")}");

        // 6в. «Мгновенный драфт» заполняет и мой слот — драфт закончен, пик взят.
        Restart();
        Call(panel, "InstantDraft");
        Pump();
        shown = WaitFor(() => Vis(overlay, "RunesBar"), 5);
        d = last();
        Check("«мгновенный драфт» — мой чемпион взят, руны на экране",
              shown && d?.Me is { ChampionId: > 0, PickIntentId: 0 } && d.MyPickActionId == -1,
              $"взят {d?.Me?.ChampionId}, наведён {d?.Me?.PickIntentId}, руны {Vis(overlay, "RunesBar")}");

        // 6г. Пики союзника и врага выбраны заранее: союзник наводит своего с
        // начала драфта и берёт его в свой ход (владелец, 22.11). Враг до своего
        // хода в окне пуст, как от клиента; в свой ход его наведённый — в
        // championId, ход не завершён. Выбранный посреди драфта, до хода клетки,
        // — тоже наведение.
        Restart();
        var enemy = Get<ComboBox[]>(panel, "_enemy")!;
        int mate  = groupsMyFirst[2].First(c => c != me);   // союзник второго хода
        int later = groupsMyFirst[4].First(c => c != me);   // союзник моего хода
        int foe   = groupsMyFirst[3][0];                    // враг третьего хода
        const int Darius = 122, Caitlyn = 51, Malphite = 54;
        ally[mate].SelectedItem = DataDragon.Name(Darius);
        enemy[foe - 5].SelectedItem = DataDragon.Name(Malphite);
        Pump();
        Start();
        ToTurn(0);
        ally[later].SelectedItem = DataDragon.Name(Caitlyn);   // посреди драфта
        Pump();
        string Slot(DraftPlayer? p) => $"взят {p?.ChampionId}, наведён {p?.PickIntentId}";
        d = last();
        Check("до своего хода союзник наводит заранее выбранного, враг пуст (как от клиента), выбранный посреди драфта — наведён",
              d?.MyTeam[mate] is { ChampionId: 0, PickIntentId: Darius }
              && d.MyTeam[later] is { ChampionId: 0, PickIntentId: Caitlyn }
              && d.TheirTeam[foe - 5] is { ChampionId: 0, PickIntentId: 0 },
              $"союзник: {Slot(d?.MyTeam[mate])}; посреди драфта: {Slot(d?.MyTeam[later])}; враг: {Slot(d?.TheirTeam[foe - 5])}");
        ToTurn(2);
        Expire(_ => true);
        Tick();
        d = last();
        Check("ход союзника — он взял наведённого; пришёл ход врага — его выбранный в championId, ход не завершён",
              Turn() == 3 && d?.MyTeam[mate] is { ChampionId: Darius, PickIntentId: 0 }
              && !d.ActiveCells.Contains(mate)
              && d.MyTeam[later] is { ChampionId: 0, PickIntentId: Caitlyn }
              && d.TheirTeam[foe - 5] is { ChampionId: Malphite, PickIntentId: 0 }
              && d.ActiveCells.Contains(foe),
              $"ход {Turn()}; союзник: {Slot(d?.MyTeam[mate])}; следующий: {Slot(d?.MyTeam[later])}; враг: {Slot(d?.TheirTeam[foe - 5])}");
        Expire(_ => true);
        Tick();
        d = last();
        Check("ход врага кончился — его заранее выбранный взят",
              Turn() == 4 && d?.TheirTeam[foe - 5] is { ChampionId: Malphite, PickIntentId: 0 }
              && !d.ActiveCells.Contains(foe),
              $"ход {Turn()}; враг: {Slot(d?.TheirTeam[foe - 5])}");
        Expire(c => c != me);
        Tick();
        d = last();
        Check("ход союзника, выбранного посреди драфта, — взял наведённого",
              d?.MyTeam[later] is { ChampionId: Caitlyn, PickIntentId: 0 },
              $"ход {Turn()}; союзник: {Slot(d?.MyTeam[later])}");

        BotThinking(panel, me, ally, enemy, groupsMyFirst, last, Restart, Start, ToTurn, Turn, Tick);
    }

    /// <summary>
    /// 6д. Раздумья ботов (владелец, 07.12: «пусть иногда показывают чемпионов
    /// прежде чем пикать, иногда переключают показанных — у врагов и у
    /// союзников»). Моменты раздумий — записью в _thinkAt, как время пика в
    /// _pickAt: бот навёл — в окне наведён и союзник, и враг (с 08.12);
    /// передумал — наведён другой; момент пика — взят последний наведённый;
    /// выбранное руками бот не перебивает, и в его ход оно взято сразу. Затем
    /// расписание: кто-то берёт сразу, кто-то наводит, кто-то передумывает,
    /// между сменами не меньше трёх секунд, пик не позже 25-й секунды; до
    /// своего хода показывают и союзники, и враги, а я, первый ход и выбранные
    /// руками — никогда.
    /// </summary>
    private static void BotThinking(Window panel, int me, ComboBox[] ally, ComboBox[] enemy, int[][] groups,
                                    Func<DraftState?> last, Action restart, Action start, Action<int> toTurn,
                                    Func<int> turn, Action tick)
    {
        var pickAt  = Get<Dictionary<int, DateTime>>(panel, "_pickAt")!;
        var thinkAt = Get<Dictionary<int, List<DateTime>>>(panel, "_thinkAt")!;
        string Slot(DraftPlayer? p) => $"взят {p?.ChampionId}, наведён {p?.PickIntentId}";
        // Строка панели: наведённый — полупрозрачный и курсивом (владелец, 08.12:
        // «враги не показывают своих чемпионов, они их сразу пикают» — в панели
        // наведение выглядело как пик).
        bool Ghost(ComboBox cb) => cb.Opacity < 1 && cb.FontStyle == FontStyles.Italic;
        string Look(ComboBox cb) => $"в панели {(Ghost(cb) ? "наводит" : "как взятый")} ({cb.Opacity:0.##})";
        // Свой ход клетки: всем в группе пик через минуту, раздумья — только по команде.
        void Hold(int t)
        {
            toTurn(t);
            thinkAt.Clear();
            foreach (var c in groups[t]) pickAt[c] = DateTime.UtcNow.AddSeconds(60);
        }
        void ThinkNow(int cell) => thinkAt[cell] = [DateTime.UtcNow.AddSeconds(-1)];

        int allyTurn = Array.FindIndex(groups, g => g.All(c => c < 5) && g.Any(c => c != me));
        int bot = groups[allyTurn].First(c => c != me);
        restart();
        start();
        Hold(allyTurn);
        ThinkNow(bot);
        tick();
        var d = last();
        var first = d?.MyTeam[bot].ChampionId ?? 0;
        Check("6д: союзник-бот в свой ход навёл — в окне в championId, ход не завершён (как от клиента); в панели полупрозрачный",
              turn() == allyTurn && d?.MyTeam[bot] is { ChampionId: > 0, PickIntentId: 0 }
              && d.ActiveCells.Contains(bot) && Ghost(ally[bot]),
              $"ход {turn()} (ждали {allyTurn}); {Slot(d?.MyTeam[bot])}; {Look(ally[bot])}");
        ThinkNow(bot);
        tick();
        d = last();
        var second = d?.MyTeam[bot].ChampionId ?? 0;
        Check("6д: передумал — наведён другой, ход всё ещё не завершён",
              turn() == allyTurn && second > 0 && second != first && d!.ActiveCells.Contains(bot),
              $"было {first}; {Slot(d?.MyTeam[bot])}");
        pickAt[bot] = DateTime.UtcNow.AddSeconds(-1);
        tick();
        d = last();
        Check("6д: момент пика — взял последнего наведённого; в панели как взятый",
              d?.MyTeam[bot] is { PickIntentId: 0 } p && p.ChampionId == second && second > 0
              && !d.ActiveCells.Contains(bot) && !Ghost(ally[bot]),
              $"ждали {second}; {Slot(d?.MyTeam[bot])}; {Look(ally[bot])}");

        // Выбранное руками: бот, который уже наводил, его не перебивает, и в
        // его ход оно взято сразу.
        restart();
        start();
        Hold(allyTurn);
        ThinkNow(bot);
        tick();
        ThinkNow(bot);                                  // собирался передумать…
        const int Darius = 122, Garen = 86;
        // Другой, чем навёл бот: тот же чемпион слот не сменит.
        int mine = last()?.MyTeam[bot].EffectiveChampionId == Darius ? Garen : Darius;
        ally[bot].SelectedItem = DataDragon.Name(mine);   // …а я выбрал за него
        tick();
        d = last();
        Check("6д: выбрал руками за наводившего бота — взят сразу, бот не передумал",
              d?.MyTeam[bot] is { PickIntentId: 0 } m && m.ChampionId == mine && !d.ActiveCells.Contains(bot)
              && !thinkAt.ContainsKey(bot),
              $"{Slot(d?.MyTeam[bot])}, раздумья {(thinkAt.ContainsKey(bot) ? "остались" : "сняты")}");

        // Враг: в свой ход наводит — в панели полупрозрачный, в окне в
        // championId, ход не завершён; момент пика — взят он.
        int foeTurn = Array.FindIndex(groups, g => g.All(c => c >= 5));
        int foe = groups[foeTurn][0];
        restart();
        start();
        Hold(foeTurn);
        ThinkNow(foe);
        tick();
        d = last();
        var hovered = enemy[foe - 5].SelectedItem as string ?? "";
        Check("6д: враг-бот в свой ход навёл — в панели полупрозрачный, в окне в championId, ход не завершён",
              hovered.Length > 0 && hovered != "—" && Ghost(enemy[foe - 5])
              && d?.TheirTeam[foe - 5] is { ChampionId: > 0, PickIntentId: 0 } h && DataDragon.Name(h.ChampionId) == hovered
              && d.ActiveCells.Contains(foe),
              $"в панели «{hovered}», {Look(enemy[foe - 5])}; окно: {Slot(d?.TheirTeam[foe - 5])}");
        pickAt[foe] = DateTime.UtcNow.AddSeconds(-1);
        tick();
        d = last();
        Check("6д: момент пика врага — взят наведённый; в панели как взятый",
              d?.TheirTeam[foe - 5] is { ChampionId: > 0 } q && DataDragon.Name(q.ChampionId) == hovered
              && !d.ActiveCells.Contains(foe) && !Ghost(enemy[foe - 5]),
              $"навёл «{hovered}»; окно: {Slot(d?.TheirTeam[foe - 5])}; {Look(enemy[foe - 5])}");

        // Расписание раздумий на пустом слоте: 300 ходов подряд.
        restart();
        start();
        toTurn(allyTurn);
        int none = 0, once = 0, changed = 0;
        var bad = new List<string>();
        for (int i = 0; i < 300; i++)
        {
            var now = DateTime.UtcNow;
            Call(panel, "StartTurn");
            var pick = (pickAt[bot] - now).TotalSeconds;
            var times = thinkAt.TryGetValue(bot, out var l) ? l.Select(t => (t - now).TotalSeconds).ToList() : [];
            if (times.Count == 0) none++; else if (times.Count == 1) once++; else changed++;
            if (pick is < 2.9 or > 25.2) bad.Add($"пик на {pick:0.0} с");
            if (times.Any(t => t < 0.9 || t > pick - 0.9)) bad.Add($"наведения {string.Join("/", times.Select(t => $"{t:0.0}"))} при пике {pick:0.0}");
            for (int k = 1; k < times.Count; k++)
                if (times[k] - times[k - 1] < 2.9) bad.Add($"передумал через {times[k] - times[k - 1]:0.0} с");
        }
        Check("6д: расписание — кто-то берёт сразу, кто-то наводит, кто-то передумывает; паузы ≥ 3 с, пик ≤ 25 с",
              none > 10 && once > 30 && changed > 20 && bad.Count == 0,
              $"сразу {none}, навёл {once}, передумал {changed} из 300; {string.Join("; ", bad.Distinct().Take(3))}");

        // До своего хода показывают только союзники: враг в клиенте до своего
        // хода пуст (владелец, 08.12). Я, первый ход и выбранный руками —
        // никогда.
        restart();
        int manual = groups[^1][0] == me ? groups[^2][0] : groups[^1][0];
        (manual < 5 ? ally[manual] : enemy[manual - 5]).SelectedItem = DataDragon.Name(Darius);
        start();
        thinkAt.Clear();
        var declared = new HashSet<int>();
        for (int i = 0; i < 50; i++)
        {
            Call(panel, "PlanDeclares", DateTime.UtcNow, me);
            declared.UnionWith(thinkAt.Keys);
            thinkAt.Clear();
        }
        Check("6д: до своего хода показывают только союзники; враги, я, первый ход и выбранный руками — нет",
              declared.Any(c => c < 5) && !declared.Any(c => c >= 5)
              && !declared.Contains(me) && !declared.Overlaps(groups[0]) && !declared.Contains(manual),
              $"показывали клетки {string.Join(",", declared.OrderBy(c => c))}; я {me}, первый ход {string.Join(",", groups[0])}, руками {manual}");
        restart();

        // Объявление в фазе банов (владелец, 08.12, по снимку, где показали все
        // четверо): один союзник — чаще всего, четверо — реже всего. 1000
        // объявлений подряд; ждём 400/300/200/100, порядок держится с запасом.
        var plan = (System.Collections.IList)panel.GetType()
            .GetField("_hoverPlan", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel)!;
        var byCount = new int[6];
        for (int i = 0; i < 1000; i++)
        {
            plan.Clear();
            Call(panel, "PlanHovers", DateTime.UtcNow);
            var cells = plan.Cast<object>().Select(x => (int)x.GetType().GetField("Item1")!.GetValue(x)!).Distinct().Count();
            byCount[Math.Min(cells, 5)]++;
        }
        plan.Clear();
        Check("6д: объявление — показывают от одного до четырёх, один чаще всего, четверо реже всего",
              byCount[0] == 0 && byCount[5] == 0
              && byCount[1] > byCount[2] && byCount[2] > byCount[3] && byCount[3] > byCount[4] && byCount[4] > 0,
              $"0: {byCount[0]}, 1: {byCount[1]}, 2: {byCount[2]}, 3: {byCount[3]}, 4: {byCount[4]} из 1000");
    }

    /// Строка подбора — всегда последняя: после ходовой сборки и второй, если есть.
    private static OverlayWindow.BuildRowVm? AiRow(Window w) =>
        (((ItemsControl)w.FindName("BuildList")).ItemsSource as IEnumerable<OverlayWindow.BuildRowVm>)?
        .LastOrDefault();

    // ── Общее ────────────────────────────────────────────────────────────────

    private static string Repo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Counterplay.csproj"))) d = d.Parent;
        return d?.FullName ?? ".";
    }

    /// Имена, иконки и предметы. Кэш игрока копируем к себе — его папку не трогаем.
    private static void Assets(string playerDir)
    {
        foreach (var sub in new[] { "ddragon", "icons", "items" })
        {
            var from = Path.Combine(playerDir, sub);
            if (!Directory.Exists(from)) continue;
            foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(AppPaths.Root, Path.GetRelativePath(playerDir, f));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                if (!File.Exists(to)) File.Copy(f, to);
            }
        }
        DataDragon.LoadAsync(Loc.DDragonLocale, CancellationToken.None).GetAwaiter().GetResult();
        IconCache.PreloadAllAsync(null, CancellationToken.None).GetAwaiter().GetResult();
        RuneIcons.LoadAsync(Loc.DDragonLocale, CancellationToken.None).GetAwaiter().GetResult();
        ItemIcons.LoadNamesAsync(Loc.DDragonLocale, CancellationToken.None).GetAwaiter().GetResult();
        ItemFacts.LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    private static T? Get<T>(object o, string field) where T : class =>
        o.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(o) as T;

    private static void Call(object o, string method, params object[] args) =>
        o.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
         .Invoke(o, args);

    private static void Click(Button b) =>
        b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    private static bool Vis(Window w, string name) =>
        w.FindName(name) is FrameworkElement fe && fe.Visibility == Visibility.Visible;

    private static bool WaitFor(Func<bool> done, double seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            if (done()) return true;
            Wait(0.25);
        }
        return done();
    }

    private static void Wait(double seconds)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        t.Tick += (_, _) => { t.Stop(); frame.Continue = false; };
        t.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        Pump();
    }

    private static void Pump()
    {
        for (var i = 0; i < 3; i++)
        {
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            Thread.Sleep(60);
        }
    }

    /// Окно показываем так, чтобы человек его не увидел (см. AramWindow).
    private static void ShowHidden(Window w)
    {
        w.ShowInTaskbar = false;
        w.ShowActivated = false;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -32000; w.Top = -32000;
        w.WindowStyle = WindowStyle.None;
        w.AllowsTransparency = true;
        w.Opacity = 0;
        w.Show();
    }

    /// Карточка подбора рун — третья в сетке панели рун.
    private static OverlayWindow.RuneOptionVm? RuneAi(Window w) =>
        ((Grid)w.FindName("RuneGrid")).Children.OfType<ContentPresenter>()
            .Select(c => c.Content).OfType<OverlayWindow.RuneOptionVm>().FirstOrDefault(v => v.IsAi);

    private static void Check(string what, bool ok, string detail)
    {
        Console.WriteLine($"  [{(ok ? "ок" : "ПЛОХО")}] {what}{(detail.Length > 0 ? "  — " + detail : "")}");
        if (!ok) _fails++;
    }
}
