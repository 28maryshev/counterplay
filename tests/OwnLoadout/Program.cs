using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Своё в драфте: руны, заклинания призывателя и предметы.
///
/// Здесь — память Флеша, что уходит в клиент и правила страницы рун; слоты
/// аккаунта, запас и слияние — Slots.cs; панель драфта и три окна — Windows.cs.
///
/// Аргумент — папка: сохранить туда снимки. Окна невидимые, руны — макет.
/// </summary>
internal static partial class Program
{
    private static int _fails;
    private const string Me = "TEST-me", Other = "TEST-other";
    private const int Shen = 98, Braum = 201;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var part = Environment.GetEnvironmentVariable("OWN_PART") ?? "";
        var code = 1;
        if (part == "drag") OnOwnDesktop(() => code = Run(args));   // спискам под мышью (panel) там не раскрыться
        else code = Run(args);
        if (part.Length > 0) return code;
        // «Всё подряд» — ещё две части, но своими процессами: у перетаскивания свой рабочий стол,
        // а кнопки меняют язык, и закрытые прежними частями окна драфта падали бы на перерисовке.
        foreach (var own in new[] { "buttons", "drag" })
        {
            var info = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = false };
            info.Environment["OWN_PART"] = own;
            using var child = System.Diagnostics.Process.Start(info)!;
            child.WaitForExit();
            if (code == 0) code = child.ExitCode;
        }
        return code;
    }

    private static int Run(string[] args)
    {
        // Части идут порознь и одновременно: data — хранение и клиент без окон, panel —
        // панель и три окна, send — отправка, leave — закрытие и черновики,
        // life — смена клиента и чемпиона, удаление, подписи, мониторы, drag — перетаскивание
        // настоящей мышью, buttons — кнопки настроек на всех языках,
        // steady — выбор рун не скачет при смене дерева. Не названа — всё подряд.
        var part = Environment.GetEnvironmentVariable("OWN_PART") ?? "";
        bool Runs(string p) => part.Length == 0 || part == p;
        var root = Path.Combine(Path.GetTempPath(), "counterplay-test-root",
            "OwnLoadout" + part + Environment.GetEnvironmentVariable("SHOT_LANG"));   // языки идут одновременно
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        Directory.CreateDirectory(root);
        AppPaths.RootOverride = root;
        DataDb.DirOverride = Path.Combine(   // база матчей — настоящая, только чтение
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Counterplay");
        PoolStore.DirOverride = Path.Combine(root, "pools");
        Directory.CreateDirectory(PoolStore.DirOverride);
        Log.FileDisabled = true;
        Loc.Init();
        Loc.SetLanguage(Environment.GetEnvironmentVariable("SHOT_LANG") ?? "ru");
        try
        {
            Assets();
            if (part == "accounts") ByAccount().GetAwaiter().GetResult();
            if (Runs("data")) {
            ByAccount().GetAwaiter().GetResult();
            FlashMemory();
            Sending().GetAwaiter().GetResult();
            ToClient().GetAwaiter().GetResult();
            Rules();
            Store(root);
            Slots().GetAwaiter().GetResult();
            Safety().GetAwaiter().GetResult();
            Computers();
            Items().GetAwaiter().GetResult();
            Advice();
            }
            // Картинки заранее: доехав посреди проверки, они перерисовали бы окно под рукой.
            if (part is not ("data" or "accounts")) Task.Run(() => ItemIcons.WarmAsync(ItemCatalog.All.Select(i => i.Id), CancellationToken.None)).GetAwaiter().GetResult();
            var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("/Counterplay;component/src/Ui/Theme.xaml", UriKind.Relative) });
            if (part is "data" or "accounts") { }
            else if (RecommendationEngine.FindDb() is { } db)
            {
                using var engine = RecommendationEngine.Create(db, "emerald");
                engine.Mastery = new Dictionary<int, long>();
                if (Runs("panel")) Window(engine, args.FirstOrDefault());
                if (Runs("send")) SendWindows(engine, args.FirstOrDefault());
                if (Runs("leave")) Leaving(engine, args.FirstOrDefault());
                if (Runs("life")) Life(engine, args.FirstOrDefault());
                if (Runs("steady")) Steady(engine, args.FirstOrDefault());
                if (part == "buttons") SettingsButtons(args.FirstOrDefault());
                if (part == "drag") Dragging(engine, args.FirstOrDefault());
            }
            else Console.WriteLine("базы нет — окно проверять нечем");
            app.Shutdown();
        }
        finally { AppPaths.RootOverride = null; }
        Console.WriteLine(_fails == 0 ? "\nИТОГ: своё в драфте работает" : $"\nИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    private static void Check(string what, bool ok, object? got = null)
    {
        Console.WriteLine((ok ? "  ок    " : "  ПЛОХО ") + what + (ok || got is null ? "" : $" — {got}"));
        if (!ok) _fails++;
    }

    // ── 1. Память Флеша ──────────────────────────────────────────────────────

    /// История клиента: игры (секунда начала, D, F).
    private static JsonElement History(string owner, params (long At, int D, int F)[] games) =>
        JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            games = new
            {
                games = games.Select(g => new
                {
                    gameCreation = g.At * 1000,
                    participants = new[] { new { spell1Id = g.D, spell2Id = g.F } },
                    participantIdentities = new[] { new { player = new { puuid = owner } } },
                }),
            },
        })).RootElement;

    // Забыть прочитанное — как после перезапуска программы.
    private static void Restart() =>
        typeof(FlashSide).GetField("_store", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, null);

    private static void FlashMemory()
    {
        Console.WriteLine("память Флеша:");
        FlashSide.SetAccount(Me);
        // Пары в данных лежат по номерам: Флеш то первый (4,14), то второй (3,4).
        Check("игр нет — Флеш во всех парах на одной клавише, D",
              FlashSide.Slot is null && FlashSide.Arrange(4, 14) == (4, 14) && FlashSide.Arrange(3, 4) == (4, 3));
        using (var draft = JsonDocument.Parse(
            """{"localPlayerCellId":1,"myTeam":[{"cellId":0,"spell1Id":4,"spell2Id":14},{"cellId":1,"spell1Id":7,"spell2Id":4}]}"""))
            FlashSide.SeeDraft(draft.RootElement);
        Check("игр нет, в клиенте Флеш на F — все пары на F, но привычкой это не считаем",
              FlashSide.Slot is null && FlashSide.Arrange(4, 14) == (14, 4) && FlashSide.Arrange(3, 4) == (3, 4));
        FlashSide.SetAccount("TEST-third");
        Check("другой аккаунт — чужой выбор не в счёт", FlashSide.Arrange(3, 4) == (4, 3));
        FlashSide.SetAccount(Me);
        FlashSide.Learn(History(Me, (500, 14, 4), (400, 4, 12), (300, 14, 4), (200, 11, 4), (100, 6, 7)), Me);
        Check("чаще на F, одна игра на D и одна без Флеша — F", FlashSide.Slot == 2, FlashSide.Slot);
        Check("пара встаёт под сторону, без Флеша — не трогаем",
              FlashSide.Arrange(4, 14) == (14, 4) && FlashSide.Arrange(6, 7) == (6, 7));
        FlashSide.Learn(History(Other, (900, 4, 14), (800, 4, 14)), Me);
        Check("чужая история (смена аккаунта) сторону не меняет", FlashSide.Slot == 2, FlashSide.Slot);
        FlashSide.Learn(History(Other, (900, 4, 14)), Other);
        Check("у другого аккаунта — своя", FlashSide.Slot == 1, FlashSide.Slot);
        FlashSide.SetAccount(Me);
        Restart();
        Check("после перезапуска помним", FlashSide.Slot == 2, FlashSide.Slot);
        FlashSide.SetManual(1, 1000);
        FlashSide.Learn(History(Me, (500, 14, 4), (400, 14, 4)), Me);
        Check("переставил сам — старые игры не перебивают", FlashSide.Slot == 1, FlashSide.Slot);
        FlashSide.Learn(History(Me, (1200, 14, 4), (1100, 14, 4), (500, 4, 14)), Me);
        Check("новые игры на F — снова F", FlashSide.Slot == 2, FlashSide.Slot);
    }

    // ── 2. Что уходит в клиент ───────────────────────────────────────────────

    private static async Task ToClient()
    {
        Console.WriteLine("в клиент:");
        const string sel = "/lol-champ-select/v1/session/my-selection";
        var hist = new[] { (Queue: 420, Champion: 98, Win: true, At: DateTimeOffset.UtcNow.AddHours(-2)) };
        using var fake = new FakeLcu(Me, "me", hist);
        using var http = new LcuHttpClient(fake.Credentials, TimeSpan.FromSeconds(5));
        fake.Fixed[sel] = (200, """{"spell1Id":4,"spell2Id":14}""");   // в клиенте сейчас — на D

        async Task<string> Send(params int[] pair)
        {
            await RunesImporter.ApplySpellsAsync(http, pair, CancellationToken.None);
            using var d = JsonDocument.Parse(fake.Bodies[$"PATCH {sel}"]);
            return $"{d.RootElement.GetProperty("spell1Id")},{d.RootElement.GetProperty("spell2Id")}";
        }
        var got = await Send(4, 12);
        Check("прошлые игры — F, в клиенте сейчас D: уходит F", got == "12,4", got);
        FlashSide.SetAccount("TEST-new");
        got = await Send(12, 4);
        Check("игр не видели — как стоит в клиенте (D)", got == "4,12", got);
        fake.Fixed[sel] = (200, """{"spell1Id":14,"spell2Id":4}""");
        got = await Send(4, 12);
        Check("игр не видели, в клиенте на F — уходит F, и пары на экране тоже",
              got == "12,4" && FlashSide.Arrange(4, 3) == (3, 4), got);

        // Обычное обновление профиля само учит сторону.
        fake.Fixed["/lol-match-history/v1/products/lol/current-summoner/matches?begIndex=0&endIndex=20"] =
            (200, History(Me, (3000, 4, 14), (2900, 4, 14)).GetRawText());
        await SessionTracker.RefreshAsync(http, CancellationToken.None);
        Check("обновление профиля прочло сторону из истории", FlashSide.Slot == 1, FlashSide.Slot);

    }

    // ── 3. Правила страницы ──────────────────────────────────────────────────

    private static readonly RunePage Page =
        new(8400, 8300, [8437, 8446, 8429, 8451], [8306, 8345], [5008, 5008, 5001], 0, 0);

    private static void Rules()
    {
        Console.WriteLine("страница рун:");
        Check("справочник рун загружен (нужна сеть)", RuneIcons.Trees.Count == 5, RuneIcons.Trees.Count);
        var d = new RuneDraft(RuneIcons.SlotOf, [Page]);
        d.Load(Page);
        Check("готовая страница — полная", d.Complete && d.ToPage().Perks.SequenceEqual(Page.Perks));
        d.Pick(8439);
        Check("кейстоун меняется в своём ряду", d.Perks.SequenceEqual([8439, 8446, 8429, 8451]));
        var rows = RuneIcons.Trees.First(t => t.Style == 8300).Rows;
        int R(int id) => RuneIcons.SlotOf(id)!.Value.Row;
        var free = Enumerable.Range(1, 3).First(r => r != R(8306) && r != R(8345));
        d.Pick(rows[free][0]);
        Check("третья вторичная вытесняет выбранную первой", d.Secondary.SequenceEqual([8345, rows[free][0]]),
              string.Join(",", d.Secondary));
        var mate = rows[free][1];
        d.Pick(mate);
        Check("вторичная того же ряда заменяет соседку", d.Secondary.SequenceEqual([8345, mate]), string.Join(",", d.Secondary));
        Check("кейстоун вторичного дерева не берётся", !d.Pick(rows[0][0]));
        d.SetPrimary(8300);
        Check("вторичное сделали основным — деревья поменялись", d.Primary == 8300 && d.Sub == 8400);
        d.SetPrimary(8400);
        Check("вернулись — руны на месте", d.Perks[0] == 8439 && d.Secondary.Contains(8345));
        d.Load(Page with { Perks = [8437, 999999, 8429, 8451] });
        Check("руны больше нет в игре — страница неполная", !d.Complete);
    }

    private static DraftState Draft(bool done = true)
    {
        string[] pos = ["top", "jungle", "middle", "bottom", "utility"];
        int[] mine = [Shen, 64, 103, 222, 412], foes = [122, 254, 61, 51, done ? 89 : 0];
        var my = mine.Select((c, i) => new DraftPlayer(i, c, 0, pos[i], i == 0)).ToList();
        var their = foes.Select((c, i) => new DraftPlayer(i + 5, c, 0, pos[i], false)).ToList();
        return new DraftState(my, their, [], [], my[0], "top", their[0], false, false, [], false,
                              -1, false, [], 0, -1, false, MyBanDone: true);
    }

    private static void ShowRunes(OverlayWindow w, int champ) => w.ShowRunes(
        RunesClient.GetAsync(champ, "top", CancellationToken.None).GetAwaiter().GetResult(),
        champ, DataDragon.Name(champ), "top", 122);

    private static IEnumerable<T> All<T>(DependencyObject o) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var c = VisualTreeHelper.GetChild(o, i);
            if (c is T t) yield return t;
            foreach (var x in All<T>(c)) yield return x;
        }
    }

    private static IEnumerable<UIElement> ByText(DependencyObject root, string text)
    {
        Pump();   // перерисованное появляется в дереве на следующем проходе разметки
        return All<TextBlock>(root).Where(t => t.Text == text).ToList();
    }

    private static void Press(UIElement el)
    {
        // Через диспетчер: иначе продолжения после await ушли бы в чужой поток.
        el.Dispatcher.Invoke(() => el.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        { RoutedEvent = UIElement.MouseLeftButtonDownEvent }));
        // Событие Direct: всплывает только MouseDown — нажатие по тексту дойдёт до
        // кнопки через него.
        for (var p = VisualTreeHelper.GetParent(el); el is TextBlock && p is not null; p = VisualTreeHelper.GetParent(p))
            if (p is Border { Cursor: not null } b) { Press(b); break; }
        Pump();
    }

    private static void Assets()
    {
        var ct = CancellationToken.None;
        DataDragon.LoadAsync(Loc.DDragonLocale, ct).GetAwaiter().GetResult();
        IconCache.PreloadAllAsync(null, ct).GetAwaiter().GetResult();
        RuneIcons.LoadAsync(Loc.DDragonLocale, ct).GetAwaiter().GetResult();
        ItemIcons.LoadNamesAsync(Loc.DDragonLocale, ct).GetAwaiter().GetResult();
        ItemFacts.LoadAsync(ct).GetAwaiter().GetResult();
        SpellIcons.LoadAsync(Loc.DDragonLocale, ct).GetAwaiter().GetResult();
    }

    /// Подписи, которым не хватило места: обрезаны многоточием или краем. Только печатает —
    /// названия рун и страниц обрезаются и по делу, судить по списку и снимку.
    private static void Cut(Window w, string file)
    {
        foreach (var t in All<TextBlock>(w).Where(t => t is { IsVisible: true, ActualWidth: > 0 } && t.Text.Length > 1))
        {
            var (clip, need) = (LayoutInformation.GetLayoutClip(t), 0.0);
            if (t.TextWrapping == TextWrapping.NoWrap && t.TextTrimming != TextTrimming.None)
                need = new FormattedText(t.Text, System.Globalization.CultureInfo.InvariantCulture, t.FlowDirection,
                    new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch), t.FontSize, t.Foreground, 1).WidthIncludingTrailingWhitespace
                    + t.Padding.Left + t.Padding.Right;
            var right = t.TransformToAncestor(w).Transform(new System.Windows.Point(t.ActualWidth, 0)).X;
            if (need > t.ActualWidth + 1 || clip is not null || right > w.ActualWidth + 1)
                Console.WriteLine($"  ТЕСНО {file}: «{t.Text}» — {need:0} в {t.ActualWidth:0}{(clip is null ? "" : ", срезано краем")}");
        }
    }

    private static void Snap(Window w, string? dir, string file)
    {
        if (Environment.GetEnvironmentVariable("SHOT_LANG") is { Length: > 0 }) Cut(w, file);
        if (dir is null) return;
        Directory.CreateDirectory(dir);
        var root = (FrameworkElement)w.Content;
        int cx = (int)Math.Ceiling(root.ActualWidth), cy = (int)Math.Ceiling(root.ActualHeight);
        var bmp = new RenderTargetBitmap(cx * 2, cy * 2, 192, 192, PixelFormats.Pbgra32);
        // Фон рисует само окно, а не его содержимое.
        if (w.Background is SolidColorBrush { Color.A: > 0 } bg)
        {
            var back = new DrawingVisual();
            using (var dc = back.RenderOpen()) dc.DrawRectangle(bg, null, new Rect(0, 0, cx, cy));
            bmp.Render(back);
        }
        bmp.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(Path.Combine(dir, file));
        enc.Save(fs);
    }

    private static void Wait(double seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until) Pump();
    }

    private static void Pump()
    {
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        Thread.Sleep(30);
    }

    private static void ShowHidden(Window w)
    {
        w.ShowInTaskbar = false;
        w.ShowActivated = false;
        w.Opacity = 0;   // память: только прозрачность прячет окно
        w.Show();
    }
}
