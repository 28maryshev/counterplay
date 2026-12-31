using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Смена сезона: всё, что видит игрок, начинается с нуля, а журнал остаётся.
///
/// Держит: до границы всё по-старому; после — пусто во всех очередях, хотя
/// клиент ещё отдаёт прошлый ранг; падение до Iron IV не ложится на игру, а
/// прибавка больше ста LP — ложится; синхронизация не возвращает старые цифры;
/// раннее обнуление в клиенте видно, а его случайные нули — нет; дата с сервера
/// двигает границу, и сдвиг вперёд возвращает прежние цифры. Подбор старые игры
/// помнит.
/// </summary>
internal static class Program
{
    private static int _fails;
    private const string Me = "TEST-season-me-00000000000000000000000000000000000000000000000000000";
    private const string Mate = "TEST-season-mate-000000000000000000000000000000000000000000000000000";
    private const string HistoryPath = "/lol-match-history/v1/products/lol/current-summoner/matches?begIndex=0&endIndex=20";
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly List<(long Id, int Queue, int Champ, bool Win, DateTimeOffset At)> Played = [];
    private static FakeLcu _lcu = null!;
    private static string Store => Path.Combine(AppPaths.Root, "session.json");

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        AppPaths.RootOverride = Path.Combine(Path.GetTempPath(), "counterplay-test-root", "NewSeason");
        Log.FileDisabled = true;
        using var lcu = _lcu = new FakeLcu(Me, "игрок", []);
        using var http = new LcuHttpClient(lcu.Credentials);
        async Task<SessionTracker.SessionData> Refresh()
        {
            SessionTracker.DropCache();
            return (await SessionTracker.RefreshAsync(http, CancellationToken.None))!;
        }
        try
        {
            Console.WriteLine("переход по дате:");
            Start(); Season(+1);
            Rank("DIAMOND", "II", 50, 100, 90);
            var v = await Refresh();
            Check("до границы — прежние цифры", v.Queues["solo"] is { Wins: 100, HasRank: true, RatingHistory.Count: > 5 }
                  && v.Queues["normal"].Wins + v.Queues["normal"].Losses == 30 && !v.NewSeason);

            Season(-1);
            v = await Refresh();
            Check("после границы пусто во всех очередях", v.NewSeason && v.Queues.Values.All(Empty), Show(v));
            Check("ранг и счёт прошлого сезона из клиента не показаны", !v.Queues["solo"].HasRank);
            Check("чемпионы, линии и связки пусты", SessionTracker.ChampStatsMap(0, "solo", "normal").Count == 0
                  && SessionTracker.PlayedChamps(0).Count == 0 && SessionTracker.RoleGames(null, 0).Count == 0
                  && SessionTracker.TopPairs(Mate).Count == 0);
            Check("с кем играли — помним", SessionTracker.TopPairs(Mate, 1, SessionTracker.WholeJournal).Count == 1);
            Check("подбор прошлые игры видит", SessionTracker.History(30, "solo", "normal").Played.Any()
                  && SessionTracker.RoleGames(null, 0, wholeJournal: true).Count > 0);
            Check("в журнале все игры", Games() == 80, $"{Games()}");

            Play(400, 222, true, -5);
            v = await Refresh();
            Check("первый нормал: 1–0", v.Queues["normal"] is { Wins: 1, Losses: 0, Last5.Count: 1 }, Show(v));
            Check("а ранговые по-прежнему пусты", Empty(v.Queues["solo"]));

            Console.WriteLine("\nIron IV и первые очки:");
            Play(420, 222, true, -4); Rank("IRON", "IV", 0, 1, 0);
            v = await Refresh();
            var solo = v.Queues["solo"];
            Check("ранг появился", solo is { HasRank: true, Tier: "Iron", Wins: 1, Losses: 0 }, Show(v));
            Check("падение на игру не легло", solo.Last5[0].LpDelta is null, $"{solo.Last5[0].LpDelta}");
            Check("график — с Iron, без обрыва", solo.RatingHistory.Count == 1 && solo.RatingHistory[0].AbsLp == 0);
            Play(420, 222, true, -3); Rank("IRON", "III", 50, 2, 0);
            v = await Refresh(); solo = v.Queues["solo"];
            Check("+150 за игру засчитаны", solo.Last5[0].LpDelta == 150, $"{solo.Last5[0].LpDelta}");
            Check("график растёт: 0 → 150", solo.RatingHistory.Select(p => p.AbsLp).SequenceEqual([0, 150]),
                  string.Join(",", solo.RatingHistory.Select(p => p.AbsLp)));
            v = await Refresh();
            Check("повторное обновление ничего не меняет", v.Queues["solo"].Last5[0].LpDelta == 150 && Games() == 83);

            await Sync(Refresh);

            Console.WriteLine("\nпадение с низкого ранга:");
            Start(); Season(+1); Rank("IRON", "III", 20, 30, 30); await Refresh();
            Season(-1); await Refresh();
            Play(420, 222, false, -2); Rank("IRON", "IV", 0, 0, 1);
            v = await Refresh();
            Check("Iron III → Iron IV не записано поражению", v.Queues["solo"] is { HasRank: true, Losses: 1 }
                  && v.Queues["solo"].Last5[0].LpDelta is null, $"{v.Queues["solo"].Last5[0].LpDelta}");

            Console.WriteLine("\nклиент обнулил раньше даты:");
            Start(); Season(+1); Rank("DIAMOND", "II", 50, 100, 90);
            await Refresh();
            Rank("", "", 0, 0, 0);
            v = await Refresh();
            Check("один пустой ответ — ещё не сезон", v.Queues["normal"].Wins > 0);
            Rank("DIAMOND", "II", 50, 100, 90); await Refresh();
            Rank("", "", 0, 0, 0); await Refresh(); Later();
            Rank("DIAMOND", "II", 50, 100, 90); v = await Refresh();
            Check("нули на миг ничего не обнулили", v.Queues["solo"].Wins == 100);
            Rank("", "", 0, 0, 0); await Refresh(); Later(); v = await Refresh();
            Check("обнуление держится — сезон начался", v.Queues.Values.All(Empty) && v.NewSeason, Show(v));
            var border = Border();
            Season(0);
            v = await Refresh();
            Check("дата наступила — второго перехода нет", v.Queues.Values.All(Empty) && border > 0 && Border() == border,
                  $"{border} → {Border()}");
            Start(); Season(+60); Rank("DIAMOND", "II", 50, 100, 90); await Refresh();
            Rank("", "", 0, 0, 0); await Refresh(); Later(); v = await Refresh();
            Check("посреди сезона пустой ранг статистику не трогает", v.Queues["normal"].Wins > 0);

            Console.WriteLine("\nдата с сервера:");
            Start(); SeasonCalendar.Override = null; Rank("DIAMOND", "II", 50, 100, 90);
            Learn(Now.AddDays(-1)); v = await Refresh();
            Check("дата из файла — переход", v.Queues.Values.All(Empty));
            Learn(Now.AddDays(+2)); v = await Refresh();
            Check("дату перенесли вперёд — цифры вернулись", v.Queues["solo"].Wins == 100 && v.Queues["normal"].Wins > 0);
            SeasonCalendar.Learn(JsonDocument.Parse("""{"seasons":["скоро"]}""").RootElement);
            SeasonCalendar.Learn(JsonDocument.Parse("""{"version":"x"}""").RootElement);
            v = await Refresh();
            Check("кривая дата и файл без даты ничего не меняют", v.Queues["solo"].Wins == 100);

            Console.WriteLine("\nпрограмму поставили в межсезонье:");
            Start(); File.Delete(Store); Season(-1); Rank("DIAMOND", "II", 50, 100, 90);
            Played.Add((42, 420, 222, true, Now.AddDays(-3)));
            v = await Refresh();
            Check("прошлый ранг не показан", Empty(v.Queues["solo"]), Show(v));
            Rank("IRON", "IV", 0, 1, 0); Play(420, 222, true, -2);
            v = await Refresh();
            Check("новый — показан", v.Queues["solo"] is { HasRank: true, Wins: 1, Last5.Count: 1 }, Show(v));
        }
        finally { SeasonCalendar.Override = null; Clean(); }
        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: новый сезон начинается с нуля, журнал цел" : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    /// Другой компьютер хранит прошлый сезон целиком — здесь его нет.
    private static async Task Sync(Func<Task<SessionTracker.SessionData>> refresh)
    {
        Console.WriteLine("\nсинхронизация:");
        using var server = new FakeSyncServer();
        SyncClient.EndpointOverride = server.Url;
        try
        {
            SyncPassword.Set("сезон-" + Guid.NewGuid().ToString("N"), Me);
            var mine = File.ReadAllText(Store);
            File.WriteAllText(Store, Body(extra: 25));
            Check("копия другого компьютера на сервере", (await SyncClient.SyncAsync(Me)).Ok);
            File.WriteAllText(Store, mine);
            var had = Games();
            Check("слияние прошло", (await SyncClient.SyncAsync(Me)).Ok && Games() == had + 25, $"{had} → {Games()}");
            var v = await refresh();
            Check("цифры те же: ранговые 2–0, нормалы 1–0",
                  v.Queues["solo"] is { Wins: 2, Losses: 0, Last5.Count: 2, RatingHistory.Count: 2 }
                  && v.Queues["normal"] is { Wins: 1, Losses: 0 }, Show(v));
        }
        finally { SyncPassword.Set("", Me); SyncClient.EndpointOverride = null; }
    }

    private static bool Empty(SessionTracker.QueueView q) =>
        q is { HasRank: false, Wins: 0, Losses: 0, Last5.Count: 0, WinrateHistory.Count: 0, RatingHistory.Count: 0 };

    private static string Show(SessionTracker.SessionData v) => string.Join("; ", v.Queues.Select(q =>
        $"{q.Key} {(q.Value.HasRank ? q.Value.Tier : "—")} {q.Value.Wins}–{q.Value.Losses} игр {q.Value.Last5.Count}"));

    /// Граница через столько дней от «сейчас» по часам компьютера.
    private static void Season(double days) => SeasonCalendar.Override = [DateTime.Now.AddDays(days)];

    private static void Learn(DateTimeOffset at) => SeasonCalendar.Learn(JsonDocument.Parse(
        $$"""{"seasons":["{{at.LocalDateTime:yyyy-MM-dd'T'HH:mm}}"]}""").RootElement);

    /// Обнуление замечено минуту назад (в жизни — прошлое обновление профиля).
    private static void Later()
    {
        var f = typeof(SessionTracker).GetField("_drop", BindingFlags.NonPublic | BindingFlags.Static)!;
        if (f.GetValue(null) is not { } d) return;
        d.GetType().GetField("Item3")!.SetValue(d, (long)d.GetType().GetField("Item3")!.GetValue(d)! - 60);
        f.SetValue(null, d);
    }

    private static void Play(int queue, int champ, bool win, double hours)
    {
        Played.Add((6_000_000_000 + Played.Count, queue, champ, win, Now.AddHours(hours)));
        History();
    }

    private static void History()
    {
        var games = new JsonArray([.. Played.OrderByDescending(g => g.At).Select(g => (JsonNode)new JsonObject
        {
            ["gameId"] = g.Id, ["queueId"] = g.Queue, ["gameCreation"] = g.At.ToUnixTimeMilliseconds(), ["gameDuration"] = 1800,
            ["participants"] = new JsonArray(new JsonObject
            { ["championId"] = g.Champ, ["stats"] = new JsonObject { ["win"] = g.Win } }),
            ["participantIdentities"] = new JsonArray(new JsonObject { ["player"] = new JsonObject { ["puuid"] = Me } }),
        })]);
        _lcu.Fixed[HistoryPath] = (200, new JsonObject { ["games"] = new JsonObject { ["games"] = games } }.ToJsonString());
    }

    private static void Rank(string tier, string div, int lp, int w, int l) =>
        _lcu.Fixed[$"/lol-ranked/v1/ranked-stats/{Me}"] = (200, new JsonObject
        {
            ["queueMap"] = new JsonObject
            {
                ["RANKED_SOLO_5x5"] = new JsonObject
                { ["tier"] = tier, ["division"] = div, ["leaguePoints"] = lp, ["wins"] = w, ["losses"] = l },
            }
        }.ToJsonString());

    private static void Start()
    {
        Clean();
        Played.Clear();
        History();
        File.WriteAllText(Store, Body());
    }

    private static void Clean()
    {
        try { Directory.Delete(AppPaths.Root, true); } catch { }
        Directory.CreateDirectory(AppPaths.Root);
        SessionTracker.DropCache();
    }

    /// Прошлый сезон: 40 соло, 30 нормалов, 10 ARAM и связка; все — от двух до сорока дней назад.
    private static string Body(int extra = 0)
    {
        JsonObject Queue(int n, int champ, bool ranked, int shift = 0) => new()
        {
            ["LastAbsLp"] = ranked ? 2650 : int.MinValue,
            ["Games"] = new JsonArray([.. Enumerable.Range(0, n).Select(i =>
            {
                var at = Now.AddDays(-2).AddHours(-(n - i) * 20 - shift).ToUnixTimeSeconds();
                var g = new JsonObject
                {
                    ["Ts"] = at + 1800, ["Start"] = at, ["Id"] = 5_000_000_000 + champ * 1000 + i, ["ChampionId"] = champ,
                    ["Win"] = i % 2 == 0, ["Wr"] = 52, ["Role"] = "support",
                };
                if (ranked) g["Lp"] = i % 2 == 0 ? 20 : -18;
                return (JsonNode)g;
            })])
        };
        var queues = new JsonObject
        {
            ["solo"] = Queue(40, 37, true), ["normal"] = Queue(30, 40, false), ["aram"] = Queue(10, 99, false),
        };
        if (extra > 0) queues["flex"] = Queue(extra, 63, true, shift: 7);
        return new JsonObject
        {
            ["LastAccount"] = Me,
            ["Accounts"] = new JsonObject
            {
                [Me] = new JsonObject
                {
                    ["Nick"] = "игрок", ["SelectedQueue"] = "solo", ["QueueChosen"] = true, ["Queues"] = queues,
                    ["Pairs"] = new JsonObject
                    {
                        [$"{Mate}|solo|37|222"] = new JsonObject
                        {
                            ["Name"] = "друг",
                            ["Won"] = new JsonArray(Now.AddDays(-3).ToUnixTimeSeconds(), Now.AddDays(-4).ToUnixTimeSeconds()),
                            ["Lost"] = new JsonArray(),
                        }
                    }
                }
            }
        }.ToJsonString();
    }

    private static int Games() => JsonNode.Parse(File.ReadAllText(Store))!["Accounts"]![Me]!["Queues"]!.AsObject()
        .Sum(q => q.Value!["Games"]!.AsArray().Count);

    private static long Border() => (long?)JsonNode.Parse(File.ReadAllText(Store))!["Accounts"]![Me]!["Season"] ?? 0;

    private static void Check(string what, bool ok, string got = "")
    {
        Console.WriteLine($"  {(ok ? "✓" : "✗")} {what}{(got.Length > 0 ? $" — {got}" : "")}");
        if (!ok) _fails++;
    }
}
