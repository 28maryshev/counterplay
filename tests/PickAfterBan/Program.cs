using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Пик сразу после своего бана (просьба владельца, 31.12): остальные ещё банят,
/// на экране баны команд и тир-лист, и клик по нему выбирает уже мой пик.
///
/// 1. До моего бана клик по тир-листу наводит бан, после — пик, на том же экране.
/// 2. Выбранный подсвечен; наведение мышью рисует пик, а не «кому мешает бан».
/// 3. Выбор доживает до моего хода, кнопка готова сразу — и пока держится
///    панель раскрытых банов, и когда клиент переложил наведённого в championId.
/// 4. Забанили, взяли, навёл другого в самом клиенте — выбора больше нет.
/// 5. Сборка врага или иконки доехали в тот же миг, что и мой ход, — кнопка
///    всё равно есть (01.01: снимок «мой ход» затирался прежним).
/// 6. То же в песочнице, на её собственном драфте.
///
/// Снимки для глаз: переменная CP_SNAP — папка.
/// </summary>
internal static class Program
{
    private static int _fails;

    private const int Sona = 37, Braum = 201, Lulu = 117, Yasuo = 157, LeeSin = 64;

    private static readonly List<int> Picks = [], Bans = [], Locks = [];

    [STAThread]
    private static int Main()
    {
        var root = TestRoot.Use("PickAfterBan");
        PoolStore.DirOverride = Path.Combine(root, "pools");
        Directory.CreateDirectory(PoolStore.DirOverride);
        PoolStore.Reload();
        Console.OutputEncoding = Encoding.UTF8;
        Log.FileDisabled = true;
        Loc.SetLanguage("ru");

        var db = RecommendationEngine.FindDb();
        if (db is null) { Console.WriteLine("базы нет — проверять нечем"); return 0; }
        using var engine = RecommendationEngine.Create(db, "emerald");
        engine.Mastery = new Dictionary<int, long>();
        Assets(TestRoot.Player);
        var s = AppSettings.Current;
        s.BansTierMode = "picks"; s.BansTierList = true; s.DraftHover = true;
        s.DraftWidth = 1400; s.DraftHeight = 900; s.DraftPlacement = "remember";
        s.DraftLeft = -32000; s.DraftTop = -32000;

        var snap = Environment.GetEnvironmentVariable("CP_SNAP");
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Clicks(engine, snap);
        Turn(engine);
        Dropped(engine);
        LateData(engine);
        Sandbox(engine, snap);
        app.Shutdown();

        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: пик выбирается сразу после своего бана"
                                      : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    private static void Clicks(RecommendationEngine engine, string? snap)
    {
        Console.WriteLine("до бана и после:");
        var w = Open(engine);
        var before = Draft(done: false);
        w.UpdateBans(engine.RecommendBans(before), before, engine);
        Pump();
        Click(w, Sona);
        Check("до моего бана клик наводит бан", Bans.SequenceEqual([Sona]) && Picks.Count == 0, Calls());
        Check("и кнопка — «забанить»", Vis(w, "BanBar") && !Vis(w, "PickBar"), "");
        Check("пик в тир-листе не подсвечен", Chosen(w).Count == 0, "");
        Hover(w, Yasuo, enter: true);
        Check("наведение до бана — без примерки в мой слот", Previews(w) == 0, $"{Previews(w)}");
        Hover(w, Yasuo, enter: false);

        var done = Draft(done: true);
        w.UpdateBans([], done, engine);
        Pump();
        Bans.Clear();
        Hover(w, Lulu, enter: true);
        Check("наведение после бана — примерка в мой слот, как у пика", Previews(w) > 0, $"{Previews(w)}");
        Hover(w, Lulu, enter: false);
        Check("курсор ушёл — подсветки нет", Art(w).Children.Count == 0, "");
        Click(w, Lulu);
        Check("после моего бана клик наводит пик, а не бан", Picks.SequenceEqual([Lulu]) && Bans.Count == 0, Calls());
        Check("выбранный подсвечен, и только он", Chosen(w).Distinct().SequenceEqual([Lulu]), Names(Chosen(w)));
        Check("кольцо видно на экране", RingShown(w, Lulu) && !RingShown(w, Sona), "");
        Check("экран прежний: баны команд и тир-лист",
              Vis(w, "BansDonePanel") && Vis(w, "TierListBar") && !Vis(w, "RecScroll"), "");
        Check("не мой ход — кнопок нет, ничего не залочено",
              !Vis(w, "PickBar") && !Vis(w, "BanBar") && Locks.Count == 0, "");
        if (snap is { Length: > 0 }) Snap(w, snap, "pick-after-ban.png");

        // Передумал; и вид «Баны» того же тир-листа ведёт себя так же.
        Call(w, "TierMode_Click", new Border { Tag = "bans" }, Mouse0());
        Pump();
        var second = Walk((ItemsControl)w.FindName("BanTierList")).OfType<FrameworkElement>()
            .Where(f => f.Name == "TierCellRoot").Select(f => ((TierCell)f.DataContext).ChampionId)
            .First(id => id is not (Yasuo or LeeSin or Lulu));
        Click(w, second);
        Check("передумал — подсвечен новый", Picks.SequenceEqual([Lulu, second])
              && Chosen(w).Distinct().SequenceEqual([second]), Names(Chosen(w)));
        Click(w, Yasuo);
        Check("клик по забаненному выбор не трогает", Picks.Count == 2
              && Chosen(w).Distinct().SequenceEqual([second]), Calls());
        w.Close();

        // Показал ещё в объявлении — после бана он уже подсвечен.
        w = Open(engine);
        w.UpdateBans([], Draft(done: true, intent: Braum), engine);
        Pump();
        Check("показанный в объявлении подсвечен после бана", Chosen(w).Distinct().SequenceEqual([Braum]), Names(Chosen(w)));
        w.Close();
    }

    private static void Turn(RecommendationEngine engine)
    {
        Console.WriteLine();
        Console.WriteLine("мой ход:");
        var w = Open(engine);
        w.UpdateBans([], Draft(done: true), engine);
        Pump();
        Click(w, Lulu);
        w.UpdateBans([], Draft(done: true, intent: Lulu), engine);
        Pump();

        // Баны врагов раскрыты первым снимком пиков, и первый пик — мой: панель
        // ещё держится, а кнопка уже нужна. Наведённый в мой ход — в championId.
        var first = Draft(done: true, champ: Lulu, theirs: [24, 893], picks: true, myTurn: true);
        w.UpdateRecommendations(engine.Recommend(first, 6), first, engine);
        Pump();
        Check("панель банов держится, а кнопка пика уже активна", Vis(w, "BansDonePanel") && Vis(w, "PickBar")
              && Text(w, "PickText") == Loc.T("pick.confirm", DataDragon.Name(Lulu)), Text(w, "PickText"));
        Wait(4.3);
        Check("пики: выбор и кнопка на месте", Vis(w, "RecScroll") && Vis(w, "PickBar") && Hovered(w) == Lulu,
              DataDragon.Name(Hovered(w)));
        w.UpdateRecommendations(engine.Recommend(first, 6), first, engine);
        Pump();
        Check("и после следующего события тоже", Vis(w, "PickBar") && Hovered(w) == Lulu, "");
        Check("сама программа ничего не залочила", Locks.Count == 0, "");
        Call(w, "PickConfirm_Click", new Border(), Mouse0());
        Pump();
        Check("нажал — лочится выбранный", Locks.SequenceEqual([Lulu]), string.Join(",", Locks));

        Wait(2.2);   // «Выбираю…» держится на кнопке две секунды

        // Навёл другого в самом клиенте: кнопка идёт за ним, а не лочит старого.
        var other = Draft(done: true, champ: Braum, theirs: [24, 893], picks: true, myTurn: true);
        w.UpdateRecommendations(engine.Recommend(other, 6), other, engine);
        Pump();
        Check("навёл другого в клиенте — кнопка за ним", Vis(w, "PickBar")
              && Text(w, "PickText") == Loc.T("pick.confirm", DataDragon.Name(Braum)), Text(w, "PickText"));
        w.Close();
    }

    private static void Dropped(RecommendationEngine engine)
    {
        Console.WriteLine();
        Console.WriteLine("выбранного больше нет:");
        // Клиент показ ещё не снял (intent прежний) — самый неудобный случай.
        var cases = new (string What, DraftState D)[]
        {
            ("забанил союзник, баны ещё идут", Draft(done: true, intent: Lulu, ours: [Yasuo, LeeSin, Lulu])),
            ("забанили враги", Draft(done: true, intent: Lulu, theirs: [Lulu], picks: true, myTurn: true)),
            ("взял враг", Draft(done: true, intent: Lulu, enemy: Lulu, picks: true, myTurn: true)),
        };
        foreach (var (what, d) in cases)
        {
            var w = Open(engine);
            w.UpdateBans([], Draft(done: true), engine);
            Pump();
            Click(w, Lulu);
            var had = Hovered(w) == Lulu;
            if (d.InBanPhase) w.UpdateBans([], d, engine);
            else w.UpdateRecommendations(engine.Recommend(d, 6), d, engine);
            Pump();
            Check($"{what} — выбор снят, кнопки нет",
                  had && Hovered(w) == 0 && !Vis(w, "PickBar")
                      && (!Vis(w, "TierListBar") || Chosen(w).Count == 0),   // на пиках тир-листа нет
                  $"выбор {Hovered(w)}, кнопка {Vis(w, "PickBar")}, подсвечено {Names(Chosen(w))}");
            w.Close();
        }
    }

    /// <summary>
    /// 01.01, драфт 05:36:50: враг взял чемпиона, его сборка поехала с сервера и
    /// доехала вместе со снимком «мой ход». Окно перерисовывало прежний снимок
    /// поверх нового, и кнопки не было 23 секунды — до следующей перемены в драфте.
    /// Очередь окна здесь та же: сперва «доехало», за ним мой ход.
    /// </summary>
    private static void LateData(RecommendationEngine engine)
    {
        Console.WriteLine();
        Console.WriteLine("данные доехали вместе с моим ходом:");
        foreach (var (what, arrived) in new (string, Action<OverlayWindow>)[]
                 { ("сборка врага", w => w.BuildsArrived()), ("иконки", w => w.IconsArrived()) })
        {
            var w = Open(engine);
            var wait = Draft(done: true, intent: Lulu, enemy: 76, picks: true);
            w.UpdateRecommendations(engine.Recommend(wait, 6), wait, engine);
            Pump();
            var turn = Draft(done: true, intent: Lulu, enemy: 76, picks: true, myTurn: true);
            var recs = engine.Recommend(turn, 6);
            arrived(w);
            w.UpdateRecommendations(recs, turn, engine);
            Pump();
            Check($"{what} — кнопка на месте", Vis(w, "PickBar") && Vis(w, "RecScroll"), Text(w, "PickText"));
            w.Close();

            // То же посреди советов бана: советы остаются на экране.
            w = Open(engine);
            var ban = Draft(done: false);
            w.UpdateBans(engine.RecommendBans(ban), ban, engine);
            Pump();
            arrived(w);
            Pump();
            Check($"{what} в фазе банов — советы банов на месте", Vis(w, "BanScroll"), "");
            w.Close();
        }
    }

    /// Песочница целиком: объявление, мой бан, выбор, конец банов, мой ход
    /// первым пиком. Боты и таймеры — её собственные.
    private static void Sandbox(RecommendationEngine engine, string? snap)
    {
        Console.WriteLine();
        Console.WriteLine("песочница:");
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var asm = typeof(OverlayWindow).Assembly;
        Counterplay.Sandbox.Active = true;
        var mode = asm.GetType("Counterplay.TestMode")!;
        mode.GetMethod("EnterSandboxData", Any)!.Invoke(null, [engine]);
        var w = Open(engine);
        var type = asm.GetType("Counterplay.TestPanel")!;
        var panel = (Window)Activator.CreateInstance(type, Any, null,
            [w, engine, DataDragon.GetAllIconUrls().Keys.ToList(), false, false, false], null)!;
        type.GetField("PlanSeconds", Any)!.SetValue(null, 1.0);
        // Как в TestMode: наведение и лок ставят чемпиона в мой слот панели.
        w.HoverHandler = id => { Picks.Add(id); Call(panel, "SetMy", id); return Task.FromResult(200); };
        w.LockHandler  = id => { Locks.Add(id); Call(panel, "LockMy", id); return Task.FromResult(200); };
        w.BanLockHandler = id => { Call(panel, "LockMyBan", id); return Task.FromResult(200); };
        Pump();
        DraftState? Last() => (DraftState?)typeof(OverlayWindow).GetField("_lastDraft", Any)!.GetValue(w);

        // Я — первым из своих: чья команда начинает, песочница решает жребием,
        // так что мой ход — сразу за банами или после одного вражеского пика.
        var radios = (System.Windows.Controls.RadioButton[])type.GetField("_meRadio", Any)!.GetValue(panel)!;
        var groups = (int[][])type.GetField("GroupsMyFirst", Any)!.GetValue(panel)!;
        var me = groups.First(g => g.Any(c => c < 5)).First(c => c < 5);
        radios[me].IsChecked = true;
        Press(radios[me]);
        Press((System.Windows.Controls.Button)type.GetField("_stageBans", Any)!.GetValue(panel)!);
        Check("баны начались, мой ход банить",
              Until(() => Last() is { InPlanning: false, MyBanInProgress: true } && Vis(w, "BanScroll"), 6), "");
        Click(w, Yasuo);
        Check("клик до бана — бан", Vis(w, "BanBar") && Picks.Count == 0, Calls());
        Call(w, "BanConfirm_Click", new Border(), Mouse0());
        Check("бан сделан, остальные банят",
              Until(() => Last() is { InBanPhase: true, MyBanDone: true } && Vis(w, "BansDonePanel"), 2), "");

        // Кого банят реже всех: боты банят по популярности.
        var pick = Cells(w).Where(c => !c.Banned && Last()!.MyTeam.All(p => p.EffectiveChampionId != c.ChampionId))
            .Select(c => c.ChampionId).Distinct().OrderBy(engine.BanRate).First();
        Click(w, pick);
        Check($"выбрал {DataDragon.Name(pick)}, пока банят: он в моём слоте наведённым, фаза банов идёт",
              Last() is { InBanPhase: true, Me: { ChampionId: 0 } m } && m.PickIntentId == pick
              && Chosen(w).Distinct().SequenceEqual([pick]) && Vis(w, "BansDonePanel"), Names(Chosen(w)));
        if (snap is { Length: > 0 }) Snap(w, snap, "sandbox-pick-after-ban.png");

        var turn = Until(() => Last() is { InBanPhase: false, MyPickInProgress: true }, 45);
        Pump();
        if (Last()!.MyTeamBans.Concat(Last()!.TheirTeamBans).Contains(pick))
            Check("боты его всё же забанили — выбор снят", Hovered(w) == 0 && !Vis(w, "PickBar"), "");
        else
        {
            Check("мой ход — он выбран, кнопка активна сразу", turn && Hovered(w) == pick && Vis(w, "PickBar"),
                  $"{Text(w, "PickText")}, панель банов {Vis(w, "BansDonePanel")}");
            Call(w, "PickConfirm_Click", new Border(), Mouse0());
            Pump();
            Check("нажал — пик взят", Last()?.Me?.ChampionId == pick || Locks.SequenceEqual([pick]), "");
        }
        Call(panel, "StopSim");
        panel.Hide();
        w.Close();
        Pump();
        mode.GetMethod("LeaveSandboxData", Any)!.Invoke(null, null);
    }

    // ── Общее ────────────────────────────────────────────────────────────────

    private static OverlayWindow Open(RecommendationEngine engine)
    {
        Picks.Clear(); Bans.Clear(); Locks.Clear();
        var w = new OverlayWindow
        {
            FollowClient    = false,
            HoverHandler    = id => { Picks.Add(id); return Task.FromResult(200); },
            LockHandler     = id => { Locks.Add(id); return Task.FromResult(200); },
            BanHoverHandler = id => { Bans.Add(id); return Task.FromResult(200); },
            BanLockHandler  = _ => Task.FromResult(200),
        };
        // Невидимо для человека (см. AramWindow).
        w.ShowInTaskbar = false; w.ShowActivated = false;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -32000; w.Top = -32000;
        w.WindowStyle = WindowStyle.None; w.AllowsTransparency = true; w.Opacity = 0;
        w.Show();
        w.SetEngine(engine);
        Pump();
        return w;
    }

    private static DraftState Draft(bool done, int intent = 0, int champ = 0, int enemy = 0,
        List<int>? ours = null, List<int>? theirs = null, bool picks = false, bool myTurn = false)
    {
        var my = new List<DraftPlayer>
        {
            new(0, champ, intent, "utility", true),
            new(1, 0, 86, "top", false),      // Гарен
            new(2, 0, 222, "bottom", false),  // Джинкс
        };
        var their = Enumerable.Range(5, 5).Select(c => new DraftPlayer(c, c == 5 ? enemy : 0, 0, "", false)).ToList();
        return new DraftState(
            MyTeam: my, TheirTeam: their, MyTeamBans: ours ?? [Yasuo, LeeSin], TheirTeamBans: theirs ?? [],
            Me: my[0], MyPosition: "utility", DirectOpponent: null, ExposedToCounter: false,
            InBanPhase: !picks, Bench: [], IsAram: false,
            MyPickActionId: 10, MyPickInProgress: myTurn, ActiveCells: myTurn ? [0] : [],
            FirstPickCell: 0, MyBanActionId: done ? -1 : 0, MyBanInProgress: !done, MyBanDone: done);
    }

    /// Живая ячейка тир-листа на экране — той половины, что сейчас видна.
    private static FrameworkElement? Cell(OverlayWindow w, int id)
    {
        w.UpdateLayout();
        var list = (DependencyObject)w.FindName(Vis(w, "BanTierList") ? "BanTierList" : "TierList");
        return Walk(list).OfType<FrameworkElement>()
            .FirstOrDefault(f => f is { Name: "TierCellRoot", DataContext: TierCell c } && c.ChampionId == id);
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject d)
    {
        yield return d;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            foreach (var x in Walk(VisualTreeHelper.GetChild(d, i))) yield return x;
    }

    private static void Click(OverlayWindow w, int id)
    {
        if (Cell(w, id) is { } cell) cell.RaiseEvent(Mouse0());
        else Check($"{DataDragon.Name(id)} есть в тир-листе", false, "");
        Pump();
    }

    private static void Hover(OverlayWindow w, int id, bool enter)
    {
        Cell(w, id)?.RaiseEvent(new System.Windows.Input.MouseEventArgs(Mouse.PrimaryDevice, 0)
        { RoutedEvent = enter ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent });
        Pump();
    }

    private static bool RingShown(OverlayWindow w, int id) =>
        Cell(w, id) is { } cell && Walk(cell).OfType<System.Windows.Shapes.Ellipse>()
            .Any(e => e is { Name: "ChosenRing", Visibility: Visibility.Visible, ActualWidth: > 40 });

    private static MouseButtonEventArgs Mouse0() => new(Mouse.PrimaryDevice, 0, MouseButton.Left)
        { RoutedEvent = UIElement.MouseLeftButtonDownEvent };

    private static void Press(System.Windows.Controls.Primitives.ButtonBase b) =>
        b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    private static List<TierCell> Cells(OverlayWindow w) =>
        [.. new[] { "TierList", "BanTierList" }
            .SelectMany(n => ((ItemsControl)w.FindName(n)).ItemsSource as IEnumerable<TierRoleCol> ?? [])
            .SelectMany(c => c.TierCells)];

    private static List<int> Chosen(OverlayWindow w) => [.. Cells(w).Where(c => c.Chosen).Select(c => c.ChampionId)];

    private static int Hovered(OverlayWindow w) =>
        (int)typeof(OverlayWindow).GetField("_pickHoverId", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;

    private static Canvas Art(Window w) => (Canvas)w.FindName("SynLinks");

    /// Примерка в мой слот: портрет кандидата кругом (у подсветки бана его нет).
    private static int Previews(Window w) => Art(w).Children.OfType<System.Windows.Shapes.Ellipse>().Count();

    private static string Text(Window w, string name) => ((TextBlock)w.FindName(name)).Text;

    private static string Names(IEnumerable<int> ids) => string.Join(", ", ids.Distinct().Select(DataDragon.Name));

    private static string Calls() => $"пики [{Names(Picks)}], баны [{Names(Bans)}]";

    private static bool Vis(Window w, string name) =>
        w.FindName(name) is FrameworkElement { Visibility: Visibility.Visible };

    private static void Call(object o, string method, params object[] args) =>
        o.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
         .Invoke(o, args);

    private static bool Until(Func<bool> done, double seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < until) Wait(0.1);
        return done();
    }

    /// Подождать, не останавливая очередь окна: таймеры песочницы тикают.
    private static void Wait(double seconds)
    {
        var frame = new DispatcherFrame();
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        t.Tick += (_, _) => { t.Stop(); frame.Continue = false; };
        t.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void Pump()
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Thread.Sleep(30);
        }
    }

    private static void Snap(Window w, string dir, string file)
    {
        Directory.CreateDirectory(dir);
        var root = (FrameworkElement)w.Content;
        var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(Path.Combine(dir, file));
        enc.Save(fs);
    }

    /// Имена и иконки: кэш игрока копируем к себе — его папку не трогаем.
    private static void Assets(string playerDir)
    {
        foreach (var sub in new[] { "ddragon", "icons" })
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
    }

    private static void Check(string what, bool ok, string detail)
    {
        Console.WriteLine($"  [{(ok ? "ок" : "ПЛОХО")}] {what}{(detail.Length > 0 ? "  — " + detail : "")}");
        if (!ok) _fails++;
    }
}
