using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Counterplay;

// Журнал игр — ранг и LP: абсолютные очки, прогресс в дивизионе, вид для экрана.
public static partial class SessionTracker
{
    // ── Абсолютный LP (сквозь промо/демоушены) ──────────────────────────────

    private static readonly Dictionary<string, int> TierBase = new()
    {
        ["IRON"] = 0, ["BRONZE"] = 400, ["SILVER"] = 800, ["GOLD"] = 1200,
        ["PLATINUM"] = 1600, ["EMERALD"] = 2000, ["DIAMOND"] = 2400,
        ["MASTER"] = 2800, ["GRANDMASTER"] = 2800, ["CHALLENGER"] = 2800
    };

    private static readonly Dictionary<string, int> DivIndex = new()
    {
        ["IV"] = 0, ["III"] = 1, ["II"] = 2, ["I"] = 3
    };

    /// История рейтинга за месяц. Абсолютных значений мы не храним — только
    /// дельты за игру, поэтому идём от ТЕКУЩЕГО ранга назад, вычитая дельты: так
    /// последняя точка всегда совпадает с тем, что показывает клиент, а
    /// накопленная погрешность (игры без дельты) остаётся в прошлом.
    /// Игры — только этого сезона: дельты прошлого к новому рангу не ведут.
    private static List<LpPoint> RatingPoints(IReadOnlyList<GameLog> played, Ranked r)
    {
        if (!r.HasRank) return [];
        var from = DateTimeOffset.UtcNow.AddDays(-RatingDays).ToUnixTimeSeconds();
        var games = played.Where(g => g.Ts >= from && g.Lp is not null).ToList();
        var now = AbsLp(r.Tier, r.Div, r.Lp);

        // Дельт ещё нет (только поставили программу) — ранг-то известен: одна
        // точка на своём месте вместо надписи «сыграй игры» (решение владельца,
        // 24.10). Дальше линия растёт от неё.
        if (games.Count == 0) return [new LpPoint(DateTime.Now, now)];

        var pts = new List<LpPoint>(games.Count + 1)
            { new(DateTimeOffset.FromUnixTimeSeconds(games[^1].Ts).LocalDateTime, now) };

        var lp = now;
        for (int i = games.Count - 1; i >= 0; i--)
        {
            lp -= games[i].Lp ?? 0;
            pts.Add(new LpPoint(DateTimeOffset.FromUnixTimeSeconds(games[i].Ts).LocalDateTime, lp));
        }
        pts.Reverse();
        return pts;
    }

    /// <summary>
    /// Сезонный винрейт после каждой из прошлых игр (по возрастанию времени):
    /// от нынешнего счёта клиента назад, вычитая исход каждой игры. null — счёта
    /// нет (отборочные) или игр больше, чем в нём: часть истории из прошлого
    /// сезона, и назад счёт не идёт.
    /// </summary>
    private static double[]? SeasonWrBefore(IReadOnlyList<HistEntry> past, Ranked r)
    {
        int w = r.Wins, l = r.Losses;
        if (past.Count == 0 || w + l < past.Count) return null;
        var wr = new double[past.Count];
        for (int i = past.Count - 1; i >= 0; i--)
        {
            if (w + l == 0) return null;
            wr[i] = 100.0 * w / (w + l);
            if (past[i].Win) w--; else l--;
            if (w < 0 || l < 0) return null;
        }
        return wr;
    }

    private static int AbsLp(string tier, string div, int lp)
    {
        var t = TierBase.GetValueOrDefault(tier.ToUpperInvariant(), 2000);
        var d = DivIndex.GetValueOrDefault(div.ToUpperInvariant(), 0);
        return t >= 2800 ? t + lp : t + d * 100 + lp;
    }

    private static int ProgressPct(string tier, int lp)
    {
        var t = tier.ToUpperInvariant();
        if (t is "MASTER" or "GRANDMASTER" or "CHALLENGER")
            return Math.Clamp((int)(lp / 200.0 * 100), 0, 100);
        return Math.Clamp(lp, 0, 100);
    }

    private static string Cap(string s) =>
        string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s[1..].ToLowerInvariant();

    // ── Обновление ──────────────────────────────────────────────────────────

    private sealed record Ranked(bool HasRank, string Tier, string Div, int Lp, int Wins, int Losses);

    /// <param name="EndSec">Конец игры (начало + длительность); 0 — неизвестен.</param>
    private sealed record HistEntry(long GameId, string Queue, int ChampionId, bool Win, long CreatedSec,
                                    long EndSec = 0);

    /// 7) Представления по очередям — из журнала аккаунта, ранга и истории
    /// клиента. Отдельно от обновления, потому что тот же экран нужен песочнице
    /// без клиента (<see cref="StoredView"/>).
    private static SessionData BuildView(Account acc, string nick,
        IReadOnlyDictionary<string, Ranked> ranked, IReadOnlyList<HistEntry> history)
    {
        var views = new Dictionary<string, QueueView>();
        var start = SeasonStart(acc);
        foreach (var key in QueueKeys)
        {
            var q = GetQueue(acc, key);
            var games = q.Games.Where(g => InSeason(g, start)).ToList();
            var last5 = games.AsEnumerable().Reverse().Take(5)
                .Select(g => new RecentGame(g.ChampionId, g.Win, g.Lp)).ToList();
            if (last5.Count == 0) // свежая установка — показать хотя бы иконки из истории
                last5 = history.Where(h => h.Queue == key && h.CreatedSec >= start).Take(5)
                    .Select(h => new RecentGame(h.ChampionId, h.Win, null)).ToList();
            // Окно графика — три месяца, но не меньше пяти последних игр
            // (ChartWindow): старое отваливается само, а игры из истории старше
            // окна всё равно дают линию.
            var chartFrom = DateTimeOffset.UtcNow.AddDays(-ChartDays).ToUnixTimeSeconds();
            var ranked2 = key is "solo" or "flex";

            // Порог «не рисуем, пока мало игр» нужен только там, где винрейт
            // считаем сами (нормал/ARAM): на первых матчах он скачет от 0 до
            // 100 и навсегда растягивает шкалу. У ранговых значения приходят из
            // клиента и достоверны с первой секунды.
            var points = !ranked2 && games.Count < MinGamesForChart
                ? []
                : ChartWindow(
                    (ranked2 ? games.Select(g => (g.Ts, g.Wr)) : RunningWr(games))
                        .Select(g => new WrPoint(DateTimeOffset.FromUnixTimeSeconds(g.Ts).LocalDateTime, g.Wr))
                        .ToList(),
                    p => p.Date, DateTimeOffset.FromUnixTimeSeconds(chartFrom).LocalDateTime);

            // Опора ранговых — первой точкой, чтобы линия шла от того винрейта,
            // с которым человек пришёл, а не от первой сыгранной игры.
            // Только если опора раньше игр: игры, добитые из истории при первом
            // запуске, старше её, и опора первой точкой ломала порядок по времени
            // (их винрейт и так сезонный, см. SeasonWrBefore).
            var anchorAt = DateTimeOffset.FromUnixTimeSeconds(q.AnchorTs).LocalDateTime;
            if (ranked2 && q.AnchorTs >= Math.Max(chartFrom, start) && points.Count > 0 && anchorAt <= points[0].Date)
                points.Insert(0, new WrPoint(anchorAt, q.AnchorWr));

            if (key is "solo" or "flex")
            {
                var r = SeasonRank(acc, key, ranked[key]);
                var g = r.Wins + r.Losses;
                views[key] = new QueueView(
                    r.HasRank, Cap(r.Tier), r.Div, r.Lp,
                    r.HasRank ? ProgressPct(r.Tier, r.Lp) : 0,
                    r.Wins, r.Losses, g > 0 ? 100.0 * r.Wins / g : 0,
                    last5, points, RatingPoints(games, r));
            }
            else
            {
                int w = games.Count(x => x.Win), l = games.Count - w;
                views[key] = new QueueView(
                    false, "", "", 0, 0, w, l,
                    games.Count > 0 ? 100.0 * w / games.Count : 0,
                    last5, points, []);
            }
        }

        var selected = QueueKeys.Contains(acc.SelectedQueue) ? acc.SelectedQueue : "solo";
        return new SessionData(nick, selected, views, StartedOver(acc, start));
    }

    /// <summary>
    /// Винрейт нормалов и ARAM после каждой игры — по играм этой очереди,
    /// заново при каждом показе, со сглаживанием к 50% (<see cref="SmoothWr"/>).
    ///
    /// Не по числу, сохранённому в записи при игре: оно бывает кривым. Игры,
    /// добитые из истории на новом компьютере, сохраняли винрейт без
    /// сглаживания (первая победа — 100%), а сведённые копии и игры с другого
    /// компьютера считались по чужому числу игр. Ранговым это не нужно: их
    /// число — сезонный винрейт из клиента.
    /// </summary>
    private static IEnumerable<(long Ts, double Wr)> RunningWr(IEnumerable<GameLog> games)
    {
        int wins = 0, n = 0;
        foreach (var g in games.OrderBy(g => g.Ts))
        {
            n++;
            if (g.Win) wins++;
            yield return (g.Ts, SmoothWr(wins, n));
        }
    }

    /// <summary>
    /// Окно графика: точки не старше <paramref name="since"/>, но не меньше
    /// <see cref="MinGamesForChart"/> последних. Точки — по возрастанию времени.
    ///
    /// Одно правило и для журнала (90 дней), и для показа (30/90 из настроек).
    /// Голое «не старше» оставляло пустой график при живой истории: на новом
    /// компьютере все игры из клиента были старше окна, и вместо линии стояло
    /// «график появится с пятой игры» над «В:2 - П:6» (владелец, 13.11). А после
    /// перерыва первая новая игра сжимала линию в одну точку.
    /// </summary>
    public static List<T> ChartWindow<T>(IReadOnlyList<T> points, Func<T, DateTime> date, DateTime since)
    {
        var first = 0;
        while (first < points.Count && date(points[first]) < since) first++;
        first = Math.Min(first, Math.Max(0, points.Count - MinGamesForChart));
        return points.Skip(first).ToList();
    }

    // ── Песочница: мои настоящие данные ─────────────────────────────────────
    //
    // Песочница работает без клиента, поэтому аккаунта у трекера в ней нет:
    // журнал игр и личный винрейт читаются с последнего аккаунта сами, а
    // связки и экран профиля — нет. Ниже — как дать ей и то и другое, ничего
    // не записывая.

    /// Аккаунт, с которым программа работала в последний раз (puuid).
    public static string? LastAccountKey
    {
        get
        {
            Gate.Wait();
            try { return Load().LastAccount; }
            finally { Gate.Release(); }
        }
    }

    /// Песочница: связки и личный винрейт читать с аккаунта из журнала (true;
    /// по умолчанию — с последнего) или снова считать, что клиента нет (false).
    public static void UseStoredAccount(bool on, string? account = null)
    {
        _account = on ? account ?? LastAccountKey : null;
        DropCache();
    }

    /// <summary>
    /// Экран профиля по тому, что лежит на диске: ник, журнал игр, график и
    /// ранг из последнего снимка. Клиента не спрашивает и ничего не пишет.
    /// null — на диске нет ни одного аккаунта.
    /// </summary>
    /// <param name="account">Чей экран: puuid из журнала; по умолчанию — последний аккаунт.</param>
    public static SessionData? StoredView(string? account = null)
    {
        Gate.Wait();
        try
        {
            var store = Load();
            if ((account ?? store.LastAccount) is not { Length: > 0 } key
                || !store.Accounts.TryGetValue(key, out var acc)) return null;
            var ranked = new Dictionary<string, Ranked>
            {
                ["solo"] = FromCache(acc.Ranked.GetValueOrDefault("solo")),
                ["flex"] = FromCache(acc.Ranked.GetValueOrDefault("flex")),
            };
            return BuildView(acc, acc.Nick ?? "", ranked, []);
        }
        finally { Gate.Release(); }
    }

    /// <summary>
    /// Аккаунты в журнале на этом компьютере: puuid и ник. Песочнице — показать
    /// экран любого из них (например, аккаунта без ранговых игр). Только чтение.
    /// </summary>
    public static IReadOnlyList<(string Key, string Nick)> StoredAccounts()
    {
        Gate.Wait();
        try
        {
            return Load().Accounts
                .Select(kv => (kv.Key, kv.Value.Nick ?? kv.Key[..Math.Min(8, kv.Key.Length)]))
                .OrderBy(a => a.Item2, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        finally { Gate.Release(); }
    }

    /// <summary>
    /// Аккаунт, у которого в журнале больше всего игр; null — журнал пуст.
    /// По нему синхронизация решает, чей пароль, когда это не запомнено
    /// (<c>SyncClient.OwnerOf</c>).
    /// </summary>
    public static string? BusiestAccount() => KnownAccounts().FirstOrDefault();

    /// Аккаунты, с которых играли, — у кого в журнале больше игр, тот первым.
    public static IReadOnlyList<string> KnownAccounts()
    {
        Gate.Wait();
        try
        {
            return [.. Load().Accounts
                .Select(kv => (kv.Key, Games: kv.Value.Queues.Values.Sum(q => q.Games.Count)))
                .Where(a => a.Games > 0)
                .OrderByDescending(a => a.Games)
                .Select(a => a.Key)];
        }
        finally { Gate.Release(); }
    }

    private static Ranked FromCache(RankedCache? c) =>
        c is null ? new Ranked(false, "", "", 0, 0, 0)
                  : new Ranked(c.HasRank, c.Tier, c.Div, c.Lp, c.Wins, c.Losses);
}
