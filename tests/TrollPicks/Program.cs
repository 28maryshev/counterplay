using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Counterplay;
using Application = System.Windows.Application;

namespace Counterplay.Tests;

/// <summary>
/// Режим «Тролл-пики» (владелец, 09.12.2026): в нормалах вместо обычного
/// подбора — редкие пики и необычные сборки из наших матчей, которые всё же
/// подходят драфту. В ранкеде — нет.
///
/// 1. Список с сайта (troll.json) разбирается: пики по ролям, у необычной
///    сборки — свой файл связки, ходовая сборка в нём заменена.
/// 2. Настройка выключена или очередь — ранкед: подбор обычный, тот же самый,
///    без тега «Тролль».
/// 3. Нормал и настройка: советы — только тролл-пики моей роли, у каждого
///    первым тег «Тролль»; счёт — по драфту (слагаемые не одна редкость), в
///    разборе по слагаемым есть надбавка за редкость, и сумма слагаемых — счёт.
/// 4. Тролл-пик, взятый союзником, не советуется.
/// 5. Наведённый (подбор по одному чемпиону) — с тегом, только если он тролль.
/// 6. ARAM — не нормал: режим молчит.
/// 7. Панель: у тролл-сборки одна строка — сама сборка, без строки подбора под
///    врагов и без карточки подбора рун (они вернули бы сборку к обычной);
///    заголовок — «Тролль: …». У обычного чемпиона строка подбора на месте —
///    сравнение показывает, что проверка ловит разницу.
///
/// База матчей — настоящая, только чтение; список тролл-пиков — свой, ниже.
/// </summary>
internal static class Program
{
    private static int _fails;

    private const int Teemo = 17, Kennen = 85, Jhin = 202, Garen = 86, Sion = 14, Ashe = 22,
                      KogMaw = 96, Veigar = 45, Twitch = 29, Thresh = 412, Shen = 98, Lulu = 117;
    private static readonly int[] SupportPool = [Teemo, Kennen, Jhin, Garen, Sion, Ashe, KogMaw, Veigar];

    // Сборка AP-Твича: Зуб Нашора, Шляпа, Жоня, Банши.
    private static readonly int[] TwitchAp = [3115, 3089, 3157, 3102, 3020, 4645];

    [STAThread]
    private static int Main()
    {
        TestRoot.Use("TrollPicks");   // своя папка вместо папки игрока — до всего остального
        Console.OutputEncoding = Encoding.UTF8;
        Log.FileDisabled = true;
        Loc.SetLanguage("ru");
        DataDragon.LoadFromCache("ru_RU");

        var db = RecommendationEngine.FindDb();
        if (db is null) { Console.WriteLine("базы нет — проверять нечего"); return 1; }
        using var engine = RecommendationEngine.Create(db, "emerald");
        engine.Mastery = new Dictionary<int, long>();
        Console.WriteLine($"бакет {engine.TierBucket}, патчи {engine.PatchDisplay}\n");

        // ── 1. Список ───────────────────────────────────────────────────────
        TrollPicks.LoadFromJson(Fixture());
        var twitch = TrollPicks.Find(Twitch, "adc");
        Check("список разобран: 8 саппортов и AP-Твич стрелком",
              TrollPicks.ForRole("support").Count == 8 && twitch is { IsBuild: true, Class: "ap" },
              $"{TrollPicks.Count} пиков");
        Check("у необычной сборки свой файл связки — сборка в нём тролля",
              twitch?.Stats?.Builds.FirstOrDefault()?.Items.SequenceEqual(TwitchAp) == true, "");

        var s = AppSettings.Current;

        // ── 2. Выключено / ранкед — обычный подбор ──────────────────────────
        s.DraftTroll = false;
        var plain = Ids(engine.Recommend(Draft(normal: true), 6));
        s.DraftTroll = true;
        var ranked = engine.Recommend(Draft(normal: false), 6);
        Console.WriteLine($"  обычный: {Names(plain)}");
        Check("настройка выключена — советы не из тролл-пиков",
              plain.Any(id => !SupportPool.Contains(id)), Names(plain));
        Check("ранкед с настройкой — тот же обычный подбор, без тега",
              Ids(ranked).SequenceEqual(plain) && !ranked.Any(HasTroll), Names(Ids(ranked)));

        // ── 3. Нормал с настройкой ──────────────────────────────────────────
        var troll = engine.Recommend(Draft(normal: true), 6);
        Console.WriteLine($"  тролль:  {Names(Ids(troll))}");
        Check("нормал — советы только из тролл-пиков роли, их шесть",
              troll.Count == 6 && troll.All(r => SupportPool.Contains(r.ChampionId)), Names(Ids(troll)));
        Check("у каждого первым — тег тролля",
              troll.All(r => r.Badges?.Tags.FirstOrDefault()?.Kind == "troll"),
              string.Join(", ", troll.Select(r => r.Badges?.Tags.FirstOrDefault()?.Text ?? "—")));
        // Тег — сама сборка (владелец, 09.12: «вместо „Тролль саппорт“ сразу
        // описывать билд»): класс словами, три ключевых предмета, вся сборка
        // и кейстоун. Без сборки в файле — «Тролль: саппорт» словами игрока.
        var all = engine.Recommend(Draft(normal: true), 8);
        PickTag? TagOf(int c) => all.FirstOrDefault(r => r.ChampionId == c)?.Badges?.Tags.FirstOrDefault();
        var kt = TagOf(Kennen);
        Check("тег — сборка: «Крит-сборка», три предмета на теге, вся сборка и кейстоун",
              kt is { Text: "Крит-сборка", KeyItems.Count: 3, Items.Count: 6, Keystone: 8229 },
              kt is null ? "Кеннена нет" : $"{kt.Text}, {kt.KeyItems.Count}/{kt.Items.Count}, {kt.Keystone}");
        Check("в подсказке — чем сборка необычна", kt?.Tip.Contains("1,9%") == true, kt?.Tip ?? "");
        Check("известная сборка сообщества — первой строкой подсказки, у прочих её нет",
              kt?.Tip.StartsWith(Loc.T("troll.tipMeme")) == true
              && TagOf(Teemo)?.Tip.Contains(Loc.T("troll.tipMeme")) == false, kt?.Tip.Split('\n')[0] ?? "");
        Check("без сборки в файле — «Тролль: саппорт»", TagOf(Veigar)?.Text == "Тролль: саппорт",
              TagOf(Veigar)?.Text ?? "Вейгара нет");
        double Pts(int c) => all.FirstOrDefault(r => r.ChampionId == c)?.Facts?.Parts?
            .Where(p => p.Key == "troll").Sum(p => p.Points) ?? double.NaN;
        Check("необычная сборка — надбавка больше, чем у обычной при той же редкости",
              Pts(Kennen) > Pts(Teemo) + 1, $"Кеннен {Pts(Kennen):0.0}, Тимо {Pts(Teemo):0.0}");
        var parts = troll.Select(r => r.Facts?.Parts ?? []).ToList();
        Check("в разборе по слагаемым — надбавка за редкость, сумма слагаемых — счёт",
              troll.Zip(parts).All(x => x.Second.Any(p => p.Key == "troll" && p.Points > 0)
                                        && Math.Abs(x.Second.Sum(p => p.Points) - x.First.Score) < 1e-6), "");
        // Сила в патче, наигранность и личный винрейт от драфта не зависят и
        // посчитаны на обычной сборке — в тролль-режиме их в счёте нет
        // (владелец, 09.12: «сила в патче вообще не должна влиять», «убери
        // наигранность — хочется играть на разных чемпионах»).
        Check("сила в патче, наигранность и личный винрейт в счёте тролля — 0",
              parts.All(ps => ps.Where(p => p.Key is "base" or "comfort" or "personal").All(p => p.Points == 0)),
              string.Join(" ", parts.Select(ps => ps.FirstOrDefault(p => p.Key == "base").Points.ToString("0.0"))));
        var fit = troll.Zip(parts).Select(x => x.First.Score - x.Second.Where(p => p.Key == "troll").Sum(p => p.Points)).ToList();
        Check("счёт — по драфту, а не одна редкость", fit.Distinct().Count() > 1 && fit.Any(f => Math.Abs(f) > 0.01),
              string.Join(" ", fit.Select(f => f.ToString("+0.00;−0.00"))));

        // Случайность игры (владелец, 09.12): своя в каждой игре, одна весь драфт.
        var luck = troll.Select(r => r.Facts?.Parts?.FirstOrDefault(p => p.Key == "luck").Points ?? double.NaN).ToList();
        var again = Ids(engine.Recommend(Draft(normal: true), 6));
        var orders = Enumerable.Range(2, 6).Select(g => string.Join(",", Ids(engine.Recommend(Draft(normal: true, gameId: g), 6)))).ToList();
        Check("случайность игры: в пределах ±3, тот же драфт — тот же порядок, в других играх порядок другой",
              luck.All(l => Math.Abs(l) <= 3.0001) && again.SequenceEqual(Ids(troll))
              && orders.Distinct().Count() > 1,
              $"добавки {string.Join(" ", luck.Select(l => l.ToString("+0.0;−0.0")))}, порядков в 6 играх {orders.Distinct().Count()}");

        // ── 4. Взятый союзником — не советуется ─────────────────────────────
        var taken = Ids(engine.Recommend(Draft(normal: true, allyMid: Kennen), 8));
        Check("Кеннен у союзника — в советах его нет", !taken.Contains(Kennen) && taken.Count > 0, Names(taken));

        // ── 5. Подбор по одному чемпиону (наведение, мой пик) ───────────────
        var one = engine.Recommend(Draft(normal: true), 1, [Teemo]).FirstOrDefault();
        var plainOne = engine.Recommend(Draft(normal: true), 1, [Lulu]).FirstOrDefault();
        Check("наведённый тролль — с тегом, обычный — без", one is not null && HasTroll(one)
              && plainOne is not null && !HasTroll(plainOne), "");

        // ── 6. ARAM ─────────────────────────────────────────────────────────
        Check("ARAM — не нормал: режим молчит", !TrollPicks.Active(Draft(normal: true) with { IsAram = true }), "");

        // ── 7. Панель рун и сборки ──────────────────────────────────────────
        Window(engine, twitch!);

        s.DraftTroll = false;
        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: тролл-пики — только в нормале, под драфт, со своей сборкой"
                                      : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    private static void Window(RecommendationEngine engine, TrollPick twitch)
    {
        var s = AppSettings.Current;
        s.DraftRunes = true;
        s.DraftWidth = 1400; s.DraftHeight = 900; s.DraftPlacement = "remember";
        s.DraftLeft = -32000; s.DraftTop = -32000;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var w = new OverlayWindow();
        ShowHidden(w);
        w.SetEngine(engine);
        Pump();

        var d = Draft(normal: true, me: Twitch, myPos: "bottom");
        w.UpdateRecommendations(engine.Recommend(d, 6), d, engine);
        Pump();
        var stats = TrollPicks.StatsAsync(twitch, CancellationToken.None).GetAwaiter().GetResult()!;
        Check("у руны и сборки тролля пометка тролля", stats.Troll == twitch, "");
        w.ShowRunes(stats, Twitch, DataDragon.Name(Twitch), "adc", null);
        Pump();
        var rows = Rows(w);
        Check("тролл-сборка — одна строка, без строки подбора под врагов",
              rows.Count == 1 && rows[0].Index == 0, $"строк {rows.Count}");
        Check("в подсказке строки — что это тролл-сборка и почему без подбора",
              rows.FirstOrDefault()?.TipHead == Loc.T("troll.buildTip"), rows.FirstOrDefault()?.TipHead ?? "");
        var title = ((TextBlock)w.FindName("RunesTitle")).Text;
        Check("заголовок панели — «Тролль: …»", title.StartsWith("Тролль"), title);
        Check("карточки подбора рун нет", RuneAi(w) is null, "");

        // Тег на карточке: три иконки ключевых предметов, в подсказке — вся
        // сборка с названиями и кейстоун.
        var ds = Draft(normal: true);
        w.HideRunes();
        w.UpdateRecommendations(engine.Recommend(ds, 8), ds, engine);
        Pump();
        // Полоса внизу — тролль-пики роли, а не обычный тир (владелец, 09.12:
        // «оставить только тролль-пики в этом режиме»).
        var strip = (((ItemsControl)w.FindName("RolePoolList")).ItemsSource as IEnumerable<TierCell>)?.ToList() ?? [];
        var stripTitle = ((TextBlock)w.FindName("RolePoolTitle")).Text;
        Check("полоса внизу — только тролль-пики роли, заголовок «Тролль-пики на роль…»",
              strip.Count == SupportPool.Length && strip.All(c => SupportPool.Contains(c.ChampionId))
              && stripTitle.StartsWith("Тролль-пики"),
              $"{stripTitle}: {string.Join(", ", strip.Select(c => DataDragon.Name(c.ChampionId)))}");
        // Пул игрока: в тролль-режиме его карточек нет, в обычном — есть
        // (сравнение: без него проверка ничего бы не доказывала).
        var pools = PoolStore.Current();
        var pool = new ChampPool { Name = "Тест", ByRole = new() { ["support"] = [Lulu, 267] } };   // Лулу, Нами
        pools.Pools.Add(pool);
        PoolStore.Persist();
        PoolStore.SetActive(PoolKind.Pool, pool.Id);
        w.UpdateRecommendations(engine.Recommend(ds, 8), ds, engine);
        Pump();
        bool PoolCards() => ((ItemsControl)w.FindName("FullRecList")).Items.OfType<FullRecCard>().Any(c => c.FromPool);
        var trollPool = PoolCards();
        AppSettings.Current.DraftTroll = false;
        w.UpdateRecommendations(engine.Recommend(ds, 8), ds, engine);
        Pump();
        var plainPool = PoolCards();
        AppSettings.Current.DraftTroll = true;
        w.UpdateRecommendations(engine.Recommend(ds, 8), ds, engine);
        Pump();
        Check("карточек «Твой пул» в тролль-режиме нет, в обычном — есть", !trollPool && plainPool,
              $"тролль {trollPool}, обычный {plainPool}");

        var tags = ((ItemsControl)w.FindName("FullRecList")).Items.OfType<FullRecCard>()
            .SelectMany(c => c.Tags).Where(t => t.Kind == "troll").ToList();
        var withBuild = tags.FirstOrDefault(t => t.BuildItems.Count > 0);
        Check("на карточке у тега тролля — три иконки, в подсказке сборка и кейстоун",
              withBuild is { KeyIcons.Count: 3, BuildItems.Count: 6, Keystone: not null },
              withBuild is null ? $"тегов тролля {tags.Count}, со сборкой нет"
                                : $"{withBuild.KeyIcons.Count} / {withBuild.BuildItems.Count}");

        // Обычный чемпион — строка подбора на месте (иначе проверка выше ничего
        // не доказывает).
        RunesClient.UseMock = true;
        var normal = RunesClient.GetAsync(Shen, "support", CancellationToken.None).GetAwaiter().GetResult()!;
        w.ShowRunes(normal, Shen, DataDragon.Name(Shen), "support", null);
        Pump();
        Check("у обычного чемпиона строка подбора есть (сравнение)", Rows(w).Any(r => r.Index == -1 || r.AiVis == Visibility.Visible),
              $"строк {Rows(w).Count}");
        RunesClient.UseMock = false;
        w.Close();
        app.Shutdown();
    }

    /// Список тролл-пиков в формате pipeline/export_troll.py.
    private static string Fixture()
    {
        double[] rare = [0.5, 0.7, 0.67, 0.85, 0.3, 0.2, 0.76, 0.4];
        // Сборка у всех, кроме Вейгара (файл старый — тег без сборки). У Тимо
        // и Кеннена одинаковая редкость, но сборка Кеннена необычна (1,0), а
        // Тимо — нет (0): надбавка за необычность должна их развести.
        string Build(int c, int i) => c == Veigar ? "" :
            $",\"build\":[3020,3118,6653,4645,3089,3157],\"key\":[3118,6653,4645],\"ks\":8229," +
            $"\"bcls\":\"{(c == Kennen ? "mk" : "ap")}\",\"roleCls\":{(c == Kennen ? "1.9" : "44.8")}," +
            $"\"champCls\":{(c == Kennen ? "1.1" : "98.0")},\"novel\":{(c == Kennen ? "1.0" : "0.0")}" +
            (c == Kennen ? ",\"meme\":true" : "");
        var support = string.Join(",", SupportPool.Select((c, i) =>
            $"{{\"c\":{c},\"r\":\"support\",\"kind\":\"role\",\"games\":{1000 + i * 300},\"wr\":46.5," +
            $"\"share\":2.5,\"roleShare\":0.04,\"rare\":{(c == Kennen ? "0.5" : rare[i].ToString(System.Globalization.CultureInfo.InvariantCulture))}" +
            Build(c, i) + "}"));
        var stats =
            $"{{\"champion\":{Twitch},\"role\":\"adc\",\"patches\":[\"16.23\"],\"games\":90000,\"wr\":50.2," +
            "\"keystones\":[{\"id\":8128,\"games\":5000,\"wr\":51.0,\"pick\":60.0,\"page\":{\"primary\":8100,\"sub\":8000," +
            "\"perks\":[8128,8143,8138,8135],\"secondary\":[9111,8014],\"shards\":[5005,5008,5001],\"games\":2000,\"wr\":51.5}}]," +
            "\"vs\":{},\"items\":[]," +
            $"\"builds\":[{{\"items\":[{string.Join(",", TwitchAp)}],\"core\":[3089,3115,3157],\"games\":4787,\"wr\":49.0,\"delta\":-1.2}}]," +
            "\"spells\":[{\"spells\":[4,7],\"games\":4000,\"wr\":50.0}]}";
        var build = $"{{\"c\":{Twitch},\"r\":\"adc\",\"kind\":\"build\",\"cls\":\"ap\",\"games\":4787,\"wr\":53.6," +
                    $"\"clsShare\":4.6,\"rare\":0.43,\"stats\":{stats}}}";
        return $"{{\"version\":1,\"patch\":\"16.23\",\"patches\":[\"16.22\",\"16.23\"],\"picks\":[{support},{build}]}}";
    }

    /// Драфт: я на поддержке (или кем скажут), у своих топ, лес и мид, враги взяли троих.
    private static DraftState Draft(bool normal, int me = 0, string myPos = "utility", int allyMid = 103, long gameId = 1)
    {
        var self = new DraftPlayer(0, me, 0, myPos, true);
        var team = new List<DraftPlayer>
        {
            self,
            new(1, Shen, 0, "top", false),
            new(2, 64, 0, "jungle", false),         // Ли Син
            new(3, allyMid, 0, "middle", false),    // Ари или кто скажут
            new(4, 0, 0, myPos == "utility" ? "bottom" : "utility", false),
        };
        int[] enemies = [54, 222, Thresh];          // Мальфит, Джинкс, Треш
        var their = enemies.Select((id, i) => new DraftPlayer(5 + i, id, 0, "", false)).ToList();
        return new DraftState(
            MyTeam: team, TheirTeam: their, MyTeamBans: [], TheirTeamBans: [],
            Me: self, MyPosition: myPos, DirectOpponent: null, ExposedToCounter: true,
            InBanPhase: false, Bench: [], IsAram: false,
            MyPickActionId: 7, MyPickInProgress: true, ActiveCells: [0],
            FirstPickCell: -1, MyBanActionId: -1, MyBanInProgress: false, IsNormal: normal, GameId: gameId);
    }

    private static bool HasTroll(Recommendation r) => r.Badges?.Tags.Any(t => t.Kind == "troll") == true;

    private static List<int> Ids(IReadOnlyList<Recommendation> recs) => [.. recs.Select(r => r.ChampionId)];

    private static string Names(IEnumerable<int> ids) => string.Join(", ", ids.Select(DataDragon.Name));

    private static List<OverlayWindow.BuildRowVm> Rows(Window w) =>
        (((ItemsControl)w.FindName("BuildList")).ItemsSource as IEnumerable<OverlayWindow.BuildRowVm>)?
        .ToList() ?? [];

    private static ContentPresenter? RuneAi(Window w) =>
        ((Grid)w.FindName("RuneGrid")).Children.OfType<ContentPresenter>()
            .FirstOrDefault(c => c.Content is OverlayWindow.RuneOptionVm { IsAi: true });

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

    private static void Pump()
    {
        for (var i = 0; i < 3; i++)
        {
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            Thread.Sleep(60);
        }
    }

    private static void Check(string what, bool ok, string detail)
    {
        Console.WriteLine($"  {(ok ? "ок " : "НЕТ")}  {what}{(detail.Length > 0 ? $" — {detail}" : "")}");
        if (!ok) _fails++;
    }
}
