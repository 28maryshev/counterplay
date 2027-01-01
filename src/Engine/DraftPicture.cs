namespace Counterplay;

/// <summary>
/// Картина драфта для Counterplay AI — одна на подбор рун и предметов. Так
/// рассуждает сильный игрок до выбора рун: драться на линии или пережить её и
/// играть в лейт (<see cref="Goal"/>, DraftPicture.Plan.cs), кто придёт линию
/// ломать, чья команда сильнее в долгой игре.
///
/// <see cref="Lean"/> — итог одним числом: −1 — играть от начала игры, +1 — на
/// долгую. По матчам (01.01.2027) сила по длине игры почти не меняет, какая
/// мелкая руна выигрывает, поэтому Lean — довесок, когда цифры рун равны, а не
/// главный довод.
/// </summary>
public sealed partial record DraftPicture(
    int Me, string Role, int? Opponent, int? Jungler,
    IReadOnlyList<int> Allies, IReadOnlyList<int> Enemies)
{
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
        $"план: {Goal switch { Plan.Fight => "драться", Plan.Scale => "пережить и в лейт", _ => "ровно" }} ({PlanWhy}); "
        + $"перевес на линии {Num(LaneLead)}, я минус соперник до 25 / 25–35 / после 35: "
        + (Timer is { } v ? $"{Num(v.Early)} / {Num(v.Mid)} / {Num(v.Late)}, " : "—, ")
        + $"лесник {(Jungler is { } j ? DataDragon.Name(j) + (Ganks ? " (приходит рано или начинает драку)" : "") : "не известен")}, "
        + $"начинают драку {Engagers}, долгая игра {Num(TeamLate)}, итог {Lean:+0.00;-0.00;0.00} (плюс — на долгую)"
        + (Mine is null ? "; профиля чемпиона нет" : Immobile ? "; рывка нет" : "");

    private static string Num(double? v) => v?.ToString("+0.0;-0.0;0.0") ?? "—";

    // Разница команд, при которой темп даёт свою долю Lean целиком, п.п.:
    // у одного чемпиона «поздно минус рано» — обычно до 5.
    private const double TempoFull = 12;

    /// <summary>Собрать картину. Роли — как в базе (top, jungle, mid, adc, support);
    /// пустая — не известна. lead — перевес на линии; не задан — из профилей.</summary>
    public static DraftPicture Build(
        ChampStats stats, int? opponent, IReadOnlyList<(int Id, string Role)> allies,
        IReadOnlyList<(int Id, string Role)> enemies, string bucket,
        Func<int, string, (double Early, double Mid, double Late)?> tempo,
        Func<int, int?, string, double?>? lead = null)
    {
        var me = stats.ChampionId;
        var opp = opponent is { } o && o != 0 ? o : (int?)null;
        var jungler = enemies.FirstOrDefault(e => e.Role == "jungle").Id;
        var mine = allies.Where(a => a.Id != 0 && a.Id != me).Append((Id: me, stats.Role)).ToList();
        double? Late(IReadOnlyList<(int Id, string Role)> team)
        {
            var t = team.Where(p => p.Id != 0).Select(p => tempo(p.Id, p.Role)).ToList();
            return t.Count == 5 && t.All(v => v is not null) ? t.Sum(v => v!.Value.Late - v.Value.Early) : null;
        }
        double? late = Late(mine) is { } a5 && Late(enemies) is { } e5 ? a5 - e5 : null;

        var (laneLead, timer) = LaneOf(me, stats.Role, opp, mine, enemies, tempo, lead ?? ChampProfiles.LaneLead);
        return new DraftPicture(me, stats.Role, opp, jungler == 0 ? null : jungler,
                                [.. mine.Select(m => m.Id)], [.. enemies.Select(e => e.Id).Where(e => e != 0)])
        {
            LaneLead = laneLead, Timer = timer, TeamLate = late,
            Engagers = enemies.Count(e => e.Id != 0 && ChampionTraits.Initiator(e.Id)),
            Ganks = jungler != 0 && (ChampionTraits.Initiator(jungler) || ChampionTraits.EarlyPower(jungler) >= 3),
        }.Decide(bucket);
    }
}
