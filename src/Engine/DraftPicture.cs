namespace Counterplay;

/// <summary>
/// Картина драфта для Counterplay AI — одна на подбор рун и предметов. Так
/// рассуждает сильный игрок до выбора рун: что будет на линии (давлю, терплю),
/// кто придёт её ломать, чья команда сильнее в долгой игре.
///
/// <see cref="Lean"/> — итог одним числом: −1 — играть от начала игры, +1 — на
/// долгую. По матчам (01.01.2027) сила по длине игры почти не меняет, какая
/// мелкая руна выигрывает, поэтому Lean — довесок, когда цифры рун равны, а не
/// главный довод.
/// </summary>
public sealed record DraftPicture(
    int Me, string Role, int? Opponent, int? Jungler,
    IReadOnlyList<int> Allies, IReadOnlyList<int> Enemies)
{
    public enum Plan { Even, Press, Hold }

    /// На сколько чаще обычного чемпион выигрывает против этого оппонента, п.п.; null — данных нет.
    public double? LaneDelta { get; init; }
    public Plan Lane { get; init; }

    /// Насколько моя команда сильнее их в долгой игре, чем в короткой, п.п.
    /// (сумма по чемпионам на их ролях); null — данных не хватает.
    public double? TeamLate { get; init; }
    public double Lean { get; init; }

    /// Сколько врагов сами начинают драку.
    public int Engagers { get; init; }
    /// Вражеский лесник приходит рано или сам начинает драку.
    public bool Ganks { get; init; }

    public ChampProfiles.Profile? Mine => ChampProfiles.Of(Me);
    public bool Immobile => Mine is { Immobile: true };

    /// Разбор для песочницы.
    public string Trace =>
        $"картина: линия {(LaneDelta is { } l ? l.ToString("+0.0;-0.0;0.0") : "—")} ({Lane switch { Plan.Press => "давим", Plan.Hold => "терпим", _ => "ровно" }}), "
        + $"лесник {(Jungler is { } j ? DataDragon.Name(j) + (Ganks ? " (приходит рано или начинает драку)" : "") : "не известен")}, "
        + $"начинают драку {Engagers}, долгая игра {(TeamLate is { } t ? t.ToString("+0.0;-0.0;0.0") : "—")}, итог {Lean:+0.00;-0.00;0.00} (плюс — на долгую)"
        + (Mine is null ? "; профиля чемпиона нет" : Immobile ? "; рывка нет" : "");

    // Линия — давим или терпим — от стольких п.п. Меньше — обе стороны играют ровно.
    private const double LaneEdge = 1.5;

    // Разница команд, при которой темп даёт свою половину Lean целиком, п.п.:
    // у одного чемпиона «поздно минус рано» — обычно до 5.
    private const double TempoFull = 12;

    /// <summary>Собрать картину. Роли — как в базе (top, jungle, mid, adc, support); пустая — не известна.</summary>
    public static DraftPicture Build(
        ChampStats stats, int? opponent, IReadOnlyList<(int Id, string Role)> allies,
        IReadOnlyList<(int Id, string Role)> enemies, string bucket,
        Func<int, string, (double Early, double Mid, double Late)?> tempo)
    {
        var me = stats.ChampionId;
        var opp = opponent is { } o && o != 0 ? o : (int?)null;
        // Поправки кейстоунов против оппонента ужаты к самой линии — средняя и есть линия.
        double? lane = opp is { } x && stats.Vs.TryGetValue(x, out var vs) && vs.Deltas.Count > 0
            ? vs.Deltas.Values.Average() : null;
        var plan = lane >= LaneEdge ? Plan.Press : lane <= -LaneEdge ? Plan.Hold : Plan.Even;

        var jungler = enemies.FirstOrDefault(e => e.Role == "jungle").Id;
        var mine = allies.Where(a => a.Id != 0 && a.Id != me).Append((Id: me, stats.Role)).ToList();
        double? Late(IReadOnlyList<(int Id, string Role)> team)
        {
            var t = team.Where(p => p.Id != 0).Select(p => tempo(p.Id, p.Role)).ToList();
            return t.Count == 5 && t.All(v => v is not null) ? t.Sum(v => v!.Value.Late - v.Value.Early) : null;
        }
        double? late = Late(mine) is { } a5 && Late(enemies) is { } e5 ? a5 - e5 : null;

        // Тяжёлая линия — руны на потом, лёгкая — давить сейчас. Низкие ранги
        // играют дольше, высокие — короче.
        var lean = plan switch { Plan.Hold => 0.5, Plan.Press => -0.5, _ => 0 }
                   + Math.Clamp((late ?? 0) / TempoFull, -0.5, 0.5)
                   + bucket.ToLowerInvariant() switch
                   {
                       "iron" or "bronze" or "silver" or "gold" => 0.2,
                       "master" or "grandmaster" or "challenger" => -0.2,
                       _ => 0,
                   };
        return new DraftPicture(me, stats.Role, opp, jungler == 0 ? null : jungler,
                                [.. mine.Select(m => m.Id)], [.. enemies.Select(e => e.Id).Where(e => e != 0)])
        {
            LaneDelta = lane, Lane = plan, TeamLate = late, Lean = Math.Clamp(lean, -1, 1),
            Engagers = enemies.Count(e => e.Id != 0 && ChampionTraits.Initiator(e.Id)),
            Ganks = jungler != 0 && (ChampionTraits.Initiator(jungler) || ChampionTraits.EarlyPower(jungler) >= 3),
        };
    }
}
