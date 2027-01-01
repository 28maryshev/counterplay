namespace Counterplay;

// Первое решение картины: драться на линии или пережить её и играть в лейт.
// Владелец (01.01.2027): «ты не всегда можешь просто контрпикнуть героя… нужно
// понимать, будешь ли ты драться на линии и брать более агрессивные руны или
// будешь идти в лейт и брать на скейлинг»; «командные таймеры… применить к
// линии и понимать, когда ты сильнее и когда слабее».
//
// Считается для любого драфта, и без контрпика, и пока соперник не известен
// (тогда — против среднего героя роли). Проверено на матчах 16.23–16.24: сам по
// себе план почти не меняет, какая руна выигрывает, — поэтому он выбирает из
// рун, по цифрам равных, и с цифрами чемпиона не спорит (RuneAdvisor.Draft.cs).
public sealed partial record DraftPicture
{
    public enum Plan { Even, Fight, Scale }

    /// Отрезок игры — те же три, что у таймера команд.
    public enum Span { Early, Mid, Late }

    public Plan Goal { get; init; }

    /// На сколько чаще линию выигрываю я, чем соперник, % игр; на боте — среднее
    /// двух пар. null — данных нет.
    public double? LaneLead { get; init; }

    /// Моя сила минус сила соперника по отрезкам, п.п.; на боте — двое на двое.
    public (double Early, double Mid, double Late)? Timer { get; init; }

    /// Когда я сильнее соперника; null — по отрезкам мы равны.
    public Span? Best { get; init; }

    // Линия ровная, пока перевес меньше стольких % игр; таймер — пока «поздно
    // минус рано» меньше стольких п.п. По частым парам примерно поровну «сильнее»,
    // «слабее» и «ровно».
    private const double LeadEdge = 5, TimerEdge = 2, SpanEdge = 1;

    // Линия и таймер ровные — решают команды, если разница темпа от стольких п.п.
    private const double TeamEdge = 5;

    public bool LaneStrong => LaneLead >= LeadEdge;
    public bool LaneWeak => LaneLead <= -LeadEdge;
    private double Later => Timer is { } t ? t.Late - t.Early : 0;

    /// Решение и его итог одним числом — по собранным линии, таймеру и командам.
    private DraftPicture Decide(string bucket)
    {
        var (late, early) = (Later >= TimerEdge, Later <= -TimerEdge);
        var goal = LaneStrong ? Plan.Fight                       // сильнее на линии — преимущество брать сейчас
            : LaneWeak ? early ? Plan.Even : Plan.Scale          // слабее на линии — пережить
            : early ? Plan.Fight : late ? Plan.Scale
            : TeamLate <= -TeamEdge ? Plan.Fight : TeamLate >= TeamEdge ? Plan.Scale : Plan.Even;
        // Низкие ранги играют дольше, высокие — короче.
        var rank = bucket.ToLowerInvariant() switch
        {
            "iron" or "bronze" or "silver" or "gold" => 0.15,
            "master" or "grandmaster" or "challenger" => -0.15,
            _ => 0,
        };
        var lean = goal switch { Plan.Scale => 0.6, Plan.Fight => late ? -0.3 : -0.6, _ => 0 }
                   + Math.Clamp((TeamLate ?? 0) / TempoFull, -1, 1) * 0.25 + rank;
        Span? best = null;
        if (Timer is { } t)
        {
            var top = Math.Max(t.Early, Math.Max(t.Mid, t.Late));
            if (top >= SpanEdge) best = top == t.Early ? Span.Early : top == t.Late ? Span.Late : Span.Mid;
        }
        return this with { Goal = goal, Best = best, Lean = Math.Clamp(lean, -1, 1) };
    }

    /// Перевес на линии и таймер: я (на боте — с напарником) против соперника.
    /// Кого-то не знаем — на его месте средний герой роли: у того всё по нулям.
    private static (double? Lead, (double, double, double)? Timer) LaneOf(
        int me, string role, int? opp, IReadOnlyList<(int Id, string Role)> allies, IReadOnlyList<(int Id, string Role)> enemies,
        Func<int, string, (double Early, double Mid, double Late)?> tempo, Func<int, int?, string, double?> lead)
    {
        var pairs = new List<(int Me, int? Foe, string Role)> { (me, opp, role) };
        if (role is "adc" or "support")
        {
            var other = role == "adc" ? "support" : "adc";
            int? At(IReadOnlyList<(int Id, string Role)> team) =>
                team.FirstOrDefault(p => p.Role == other && p.Id != 0 && p.Id != me).Id is var id and not 0 ? id : null;
            if (At(allies) is { } mate && At(enemies) is { } foe) pairs.Add((mate, foe, other));
        }
        var leads = pairs.Select(p => lead(p.Me, p.Foe, p.Role)).ToList();
        double? l = leads.Any(x => x is null) ? null : leads.Average();

        (double, double, double)? timer = null;
        if (pairs.All(p => tempo(p.Me, p.Role) is not null))
        {
            var d = pairs.Select(p =>
            {
                var (a, b) = (tempo(p.Me, p.Role)!.Value, p.Foe is { } f ? tempo(f, p.Role) ?? default : default);
                return (E: a.Early - b.Early, M: a.Mid - b.Mid, L: a.Late - b.Late);
            }).ToList();
            timer = (d.Average(x => x.E), d.Average(x => x.M), d.Average(x => x.L));
        }
        return (l, timer);
    }

    private static string SpanName(Span s) =>
        Loc.T(s switch { Span.Early => "comp.tempoEarly", Span.Mid => "comp.tempoMid", _ => "comp.tempoLate" });

    /// Решение одной короткой фразой — первым в подсказке подбора.
    public string PlanHead => Loc.T((Goal, Role == "jungle") switch
    {
        (Plan.Fight, false) => "runes.planFight",
        (Plan.Fight, true)  => "runes.planFightJungle",
        // Пережидать нечего, если линия не тяжёлая, — и в лесу.
        (Plan.Scale, false) when LaneWeak => "runes.planScale",
        (Plan.Scale, _)     => "runes.planScaleCalm",
        _                   => "runes.planEven",
    });

    /// Коротко на самой карточке, под знаком; пусто — план ровный.
    public string PlanTag => Goal switch
    {
        Plan.Fight => Loc.T(Role == "jungle" ? "runes.planTagFightJungle" : "runes.planTagFight"),
        Plan.Scale => Loc.T("runes.planTagScale"), _ => "",
    };

    /// Почему так и на каком отрезке я сильнее.
    public string PlanWhy
    {
        get
        {
            var parts = new List<string>();
            if (LaneLead is not null && Role != "jungle")
                parts.Add(Opponent is { } o
                    ? Loc.T(LaneStrong ? "runes.planLaneGood" : LaneWeak ? "runes.planLaneBad" : "runes.planLaneEven", DataDragon.Name(o))
                    : Loc.T(LaneStrong ? "runes.planOwnGood" : LaneWeak ? "runes.planOwnBad" : "runes.planOwnEven"));
            if (Best is { } s)
                parts.Add(Loc.T(Opponent is null ? "runes.planOwnSpan" : "runes.planSpan", SpanName(s)));
            // Решили команды: линия и таймер ровные.
            if (Goal != Plan.Even && !LaneStrong && !LaneWeak && Math.Abs(Later) < TimerEdge)
                parts.Add(Loc.T(Goal == Plan.Scale ? "runes.planTeamLate" : "runes.planTeamEarly"));
            return string.Join("; ", parts);
        }
    }
}
