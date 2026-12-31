using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Вход в драфт из сайдбара.
///
/// Владелец снял на видео (30.10.2026, 180 кадров в секунду): игра найдена,
/// окно растягивается до размера драфта, и почти полсекунды в большом окне
/// висит панель профиля — «Игра найдена — подтверди», остальное пустое. Потом
/// появляется драфт.
///
/// Причина: окно меняет размер мгновенно, и WPF тут же перерисовывает его тем,
/// что в нём сейчас стоит. А размер менялся первым — до того, как сайдбар
/// уступил место драфту, и до долгой сборки подбора.
///
/// Проверка ловит каждое изменение размера окна (WM_SIZE) на входе в драфт и
/// смотрит, что в этот момент на экране. Нет базы — проверять нечего.
/// </summary>
internal static class Program
{
    private static int _fails;

    [STAThread]
    private static int Main()
    {
        // Своя папка вместо папки игрока — до первого обращения к хранилищам.
        var root = Path.Combine(Path.GetTempPath(), "counterplay-test-root", "DraftEnter");
        AppPaths.RootOverride = root;
        Directory.CreateDirectory(root);
        var playerDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Counterplay");
        DataDb.DirOverride = playerDir;   // база матчей — настоящая, только чтение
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

        // Раскладка как у владельца: запомненная, 1390×923.
        var s = AppSettings.Current;
        s.DraftPlacement = "remember";
        s.DraftWidth = 1390; s.DraftHeight = 923;
        s.DraftLeft = -32000; s.DraftTop = -32000;

        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

        Enter("пики", engine, (w, d) => w.UpdateRecommendations(engine.Recommend(d, s.DraftCount), d, engine),
              Scene(banPhase: false));
        Enter("баны", engine, (w, d) => w.UpdateBans(engine.RecommendBans(d), d, engine),
              Scene(banPhase: true));

        app.Shutdown();
        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: в окне драфтового размера панели профиля нет"
                                      : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    private sealed record Frame(int Width, int Height, bool Idle, bool Draft);

    private static void Enter(string what, RecommendationEngine engine,
                              Action<OverlayWindow, DraftState> start, DraftState draft)
    {
        Console.WriteLine($"вход в драфт ({what}):");
        var w = new OverlayWindow { FollowClient = false };   // настоящий клиент LoL проверке не указ
        ShowHidden(w);
        w.SetEngine(engine);
        w.DraftEnded();   // клиент в лобби — окно в виде сайдбара
        Pump();

        var idle  = (UIElement)w.FindName("IdlePanel");
        var full  = (UIElement)w.FindName("FullView");
        Check("до драфта — панель профиля", idle.IsVisible, $"ширина {w.ActualWidth:0}");
        CheckRiotText(w, sidebar: true);
        var sidebarW = w.ActualWidth;

        // Каждое изменение размера: что видно в окне в этот момент.
        var frames = new List<Frame>();
        var src = HwndSource.FromHwnd(new WindowInteropHelper(w).Handle)!;
        src.AddHook((IntPtr h, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
        {
            if (msg == 0x0005 /* WM_SIZE */)
            {
                var v = lp.ToInt64();
                frames.Add(new Frame((int)(v & 0xFFFF), (int)((v >> 16) & 0xFFFF),
                                     idle.Visibility == Visibility.Visible,
                                     full.Visibility == Visibility.Visible));
            }
            return IntPtr.Zero;
        });

        start(w, draft);
        Pump();

        var dpi = VisualTreeHelperDpi(w);
        var grown = frames.Where(f => f.Width / dpi > sidebarW + 50).ToList();
        Check("окно выросло до драфта", grown.Count > 0,
              $"изменений размера {frames.Count}, ширина {w.ActualWidth:0}");
        var bad = grown.FirstOrDefault(f => f.Idle || !f.Draft);
        Check("в большом окне ни разу не было панели профиля или пустоты", bad is null,
              bad is null ? $"{grown.Count} изменений размера, всё время вид драфта"
                          : $"{bad.Width}×{bad.Height}: панель профиля {(bad.Idle ? "видна" : "нет")}, " +
                            $"вид драфта {(bad.Draft ? "виден" : "нет")}");
        Check("после — вид драфта", full.IsVisible && !idle.IsVisible,
              $"драфт {(full.IsVisible ? "виден" : "нет")}, профиль {(idle.IsVisible ? "виден" : "нет")}");
        CheckRiotText(w, sidebar: false);
        w.Close();
    }

    /// <summary>
    /// Обязательный текст Riot (03.12.2026). В драфте — целиком на виду, в
    /// сайдбаре — первая фраза, а целиком в подсказке. Полный текст должен
    /// быть виден хоть где-то: Riot требует «readily visible to players».
    /// </summary>
    private static void CheckRiotText(OverlayWindow w, bool sidebar)
    {
        var full  = (System.Windows.Controls.TextBlock)w.FindName("Disclaimer");
        var brief = (System.Windows.Controls.TextBlock)w.FindName("DisclaimerShort");
        var text  = full.Text;
        Check("полный текст Riot на месте",
              text.Contains("isn't endorsed by Riot Games") &&
              text.Contains("trademarks or registered trademarks of Riot Games, Inc."),
              $"«{text[..Math.Min(40, text.Length)]}…»");
        if (sidebar)
        {
            var tip = (brief.ToolTip as System.Windows.Controls.TextBlock)?.Text ?? "";
            Check("сайдбар: короткая строка вместо полного текста",
                  brief.IsVisible && !full.IsVisible,
                  $"короткая {(brief.IsVisible ? "видна" : "нет")}, полная {(full.IsVisible ? "видна" : "нет")}");
            Check("сайдбар: в подсказке полный текст", tip == text,
                  tip.Length == 0 ? "подсказки нет" : $"{tip.Length} знаков из {text.Length}");
            CheckTightFooter(w, brief);
        }
        else
            Check("драфт: полный текст виден", full.IsVisible && !brief.IsVisible,
                  $"полная {(full.IsVisible ? "видна" : "нет")}, короткая {(brief.IsVisible ? "видна" : "нет")}");
    }

    /// <summary>
    /// Подвал сайдбара прижат (владелец, 01.01.2027): от панели профиля до строки
    /// Riot и от строки до низа окна — без лишней пустоты, а сама строка целая.
    /// Меряем на экране профиля: у экрана загрузки высоту держит фон.
    /// </summary>
    private static void CheckTightFooter(OverlayWindow w, System.Windows.Controls.TextBlock brief)
    {
        w.ShowReady("Готов");
        w.SetVersion("1.0.0");
        Pump();
        var root  = (FrameworkElement)w.FindName("RootGrid");
        var info  = (FrameworkElement)w.FindName("ReadyInfo");
        var ver   = (FrameworkElement)w.FindName("VersionText");
        Rect Box(FrameworkElement e) =>
            e.TransformToAncestor(root).TransformBounds(new Rect(e.RenderSize));
        var above = Box(brief).Top - Box(info).Bottom;
        var mid   = Box(ver).Top - Box(brief).Bottom;
        var below = root.ActualHeight - Box(ver).Bottom;
        Check("сайдбар: вокруг строки Riot нет лишней пустоты",
              above is >= 0 and <= 6 && mid is >= 0 and <= 2 && below is >= 0 and <= 4,
              $"сверху {above:0.#}, до версии {mid:0.#}, под версией {below:0.#}");
        var line = new System.Windows.Media.FormattedText(brief.Text, System.Globalization.CultureInfo.InvariantCulture,
            System.Windows.FlowDirection.LeftToRight,
            new System.Windows.Media.Typeface(brief.FontFamily, brief.FontStyle, brief.FontWeight, brief.FontStretch),
            brief.FontSize, System.Windows.Media.Brushes.Black, 1.0);
        Check("сайдбар: строка Riot не обрезана",
              brief.ActualWidth >= line.Width && brief.ActualHeight >= line.Height - 1,
              $"место {brief.ActualWidth:0}×{brief.ActualHeight:0.#}, текст {line.Width:0}×{line.Height:0.#}");
    }

    private static double VisualTreeHelperDpi(Window w) =>
        PresentationSource.FromVisual(w)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;

    // Соло/дуо, я — Браум в саппорте. В банах никто ещё не выбран.
    private static DraftState Scene(bool banPhase)
    {
        var my = new List<DraftPlayer>
        {
            new(0, banPhase ? 0 : 126, 0, "middle", false),
            new(1, banPhase ? 0 : 17,  0, "jungle", false),
            new(2, banPhase ? 0 : 222, 0, "bottom", false),
            new(3, banPhase ? 0 : 201, 0, "utility", true),
            new(4, banPhase ? 0 : 106, 0, "top", false),
        };
        var their = new List<DraftPlayer>
        {
            new(5, banPhase ? 0 : 238, 0, "", false), new(6, banPhase ? 0 : 157, 0, "", false),
            new(7, banPhase ? 0 : 893, 0, "", false), new(8, banPhase ? 0 : 203, 0, "", false),
            new(9, banPhase ? 0 : 555, 0, "", false),
        };
        return new DraftState(
            MyTeam: my, TheirTeam: their, MyTeamBans: [], TheirTeamBans: [],
            Me: my[3], MyPosition: "utility", DirectOpponent: null, ExposedToCounter: false,
            InBanPhase: banPhase, Bench: [], IsAram: false,
            MyPickActionId: -1, MyPickInProgress: false, ActiveCells: [],
            FirstPickCell: -1, MyBanActionId: -1, MyBanInProgress: false, MyBanDone: !banPhase);
    }

    private static void Pump()
    {
        for (var i = 0; i < 3; i++)
        {
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            Thread.Sleep(40);
        }
    }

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

    private static void Check(string what, bool ok, string detail)
    {
        Console.WriteLine($"  [{(ok ? "ок" : "ПЛОХО")}] {what} — {detail}");
        if (!ok) _fails++;
    }
}
