using System.Text.Json.Serialization;

namespace Counterplay;

// Журнал игр — смена сезона: граница, с которой счёт идёт заново, и ранг,
// который клиент ещё отдаёт за прошлый сезон.
//
// Игры не удаляются и не переписываются: всё, что видит игрок, считается от
// границы (InSeason). Поэтому переход нечем сломать дважды, а синхронизация,
// принёсшая старые игры с другого компьютера, счёт не меняет. Подбор пиков и
// банов (History, FoeGames, MateStats, RoleGames с wholeJournal) границы не
// знает: забывать ли ему прошлый сезон, владелец ещё решает (01.01.2027).
public static partial class SessionTracker
{
    /// <summary>
    /// Песочница: граница сезона вместо настоящей, unix-секунды; null — нет
    /// подмены. Ранг при ней — всегда ещё не полученный.
    /// </summary>
    public static long? SeasonPreview { get; set; }

    // Клиент обнулил ранг раньше даты — верим ему, но только рядом с ней:
    // пустой ответ клиента посреди сезона не должен ничего обнулять.
    private const long EarlyWindow = 3 * 86400;

    // Ранговая игра так близко к границе ещё не доказывает новый сезон: часы
    // серверов у нас приблизительные.
    private const long RankProofMargin = 3 * 3600;

    private const long FirstWeeks = 21 * 86400;

    /// За одну игру в начале сезона LP дают «much higher than +30» (Riot,
    /// Ranked Rush), предела не назвали. Больше этого — уже не игра.
    private const int MaxLpNewSeason = 400;

    private static long UnixNow => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// Граница нынешнего сезона для аккаунта; 0 — считаем всё, что есть.
    private static long SeasonStart(Account? acc)
    {
        if (SeasonPreview is { } p) return p;
        var now = UnixNow;
        var start = SeasonCalendar.Current(acc?.Region, now);
        if (acc?.EarlySeason is not { } early) return start;
        // Раннее обнуление относится к ближайшей границе — наступившей или нет.
        var date = start > 0 && early <= start && early >= start - EarlyWindow
            ? start : SeasonCalendar.Next(acc.Region, now);
        return date > 0 && early <= date && early >= date - EarlyWindow ? early : start;
    }

    /// Игра этого сезона. По началу: игра, начатая до полуночи, — ещё прошлого.
    private static bool InSeason(GameLog g, long start) => start <= 0 || (g.Start ?? g.Ts) >= start;

    /// Начало окна показа: дни из настроек (0 — весь сезон), но не раньше границы.
    private static long Since(int days, long start) =>
        Math.Max(start, days > 0 ? DateTimeOffset.UtcNow.AddDays(-days).ToUnixTimeSeconds() : 0);

    /// <summary>
    /// Идёт новый сезон, а до него игры были: экран говорит «счёт начат с
    /// нуля», а не «сыграй несколько игр», как новичку.
    /// </summary>
    private static bool StartedOver(Account acc, long start) =>
        start > 0 && acc.Queues.Values.Any(q => q.Games.Any(g => !InSeason(g, start)));

    /// Считается ли «всё время» от начала сезона — для подписи в окне пулов.
    public static bool CountsSeason
    {
        get
        {
            Gate.Wait();
            try { return JournalAccount(Load()) is { } a && StartedOver(a, SeasonStart(a)); }
            finally { Gate.Release(); }
        }
    }

    private static int Played(RankedCache? r) => r is null ? 0 : r.Wins + r.Losses;

    // Клиент отдал счёт меньше прежнего: чей, каким был и когда заметили.
    private static (string Account, Dictionary<string, RankedCache> Was, long At)? _drop;

    /// <summary>
    /// Обнулил ли клиент ранг раньше даты. Счёт побед и поражений внутри
    /// сезона не убывает, но на запуске клиент на миг отдаёт нули — поэтому
    /// верим со второго раза, не раньше чем через полминуты.
    /// Звать до того, как свежий ранг лёг в <c>acc.Ranked</c>.
    /// </summary>
    private static void NoteEarlyReset(string key, Account acc, IReadOnlyDictionary<string, Ranked> fresh, long now)
    {
        var next = SeasonCalendar.Next(acc.Region, now);
        if (next == 0 || now < next - EarlyWindow || acc.EarlySeason >= next - EarlyWindow) { _drop = null; return; }

        var was = _drop is { } d && d.Account == key ? d.Was : acc.Ranked;
        var fell = fresh.Any(kv => Played(was.GetValueOrDefault(kv.Key)) is var n and >= 5
                                   && kv.Value.Wins + kv.Value.Losses < n);
        if (!fell) { _drop = null; return; }
        if (_drop is not { } seen || seen.Account != key)
        {
            _drop = (key, new(acc.Ranked), now);
            return;
        }
        if (now - seen.At < 30) return;
        acc.EarlySeason = seen.At;
        // Прошлый ранг — тот, что был до обнуления, а не уже пустой.
        acc.Ranked = seen.Was;
        _drop = null;
        Log.Write("новый сезон: клиент обнулил ранг раньше даты");
    }

    /// <summary>
    /// Сам переход — один раз на границу: запомнить прошлый ранг и начать счёт
    /// LP заново (иначе падение до Iron IV легло бы на первую игру). Звать до
    /// того, как свежий ранг лёг в <c>acc.Ranked</c>.
    /// </summary>
    private static void EnterSeason(Account acc)
    {
        var start = SeasonStart(acc);
        if (start == 0 || acc.Season == start) return;
        acc.Season = start;
        acc.PastRanked = new(acc.Ranked);
        foreach (var key in QueuesRanked) GetQueue(acc, key).LastAbsLp = int.MinValue;
        Log.Write($"новый сезон: счёт с {DateTimeOffset.FromUnixTimeSeconds(start):yyyy-MM-dd HH:mm} UTC, "
                  + $"прежних игр в журнале — {acc.Queues.Values.Sum(q => q.Games.Count)}");
    }

    /// <summary>
    /// Ранг, который можно показать. Ранговые отключают на границе, а клиент
    /// ещё держит прошлый ранг и счёт; пока он тот же — ранга нет. Новый
    /// узнаётся по счёту, который стал меньше, или по ранговой игре после границы.
    /// </summary>
    private static Ranked SeasonRank(Account acc, string key, Ranked r)
    {
        var none = new Ranked(false, "", "", 0, 0, 0);
        if (SeasonPreview is not null) return none;
        var start = SeasonStart(acc);
        if (start == 0) return r;
        var past = (acc.Season == start ? acc.PastRanked : acc.Ranked)?.GetValueOrDefault(key);
        var played = r.Wins + r.Losses;
        // Прошлого ранга не знаем (программу поставили только что): счёт без
        // единой новой игры — старый, но так можно судить лишь в первые недели.
        if (Played(past) == 0 ? played == 0 || UnixNow > start + FirstWeeks : played < Played(past)) return r;
        return GetQueue(acc, key).Games.Any(g => InSeason(g, start + RankProofMargin)) ? r : none;
    }

    private static Dictionary<string, Ranked> SeasonRanks(Account acc, IReadOnlyDictionary<string, Ranked> raw) =>
        raw.ToDictionary(kv => kv.Key, kv => SeasonRank(acc, kv.Key, kv.Value));
}
