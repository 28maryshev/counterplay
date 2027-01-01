namespace Counterplay;

/// <summary>
/// Вариант сборки: через атаки (AD) или через магию (AP). Руны и предметы — одной сборкой (владелец, 01.01.2027: Ког'Мао через атаки получил руны
/// АП Ког'Мао — «предлагает руну под АП, а предметы под АД»).
///
/// Сбор хранит руны и предметы порознь, поэтому связь здесь — вывод, а не замер:
/// главная руна «от умений» у чемпиона, который играет через атаки, приписывается
/// другому варианту, только если такой вариант на роли собирают и его доля сходится
/// с долей руны. Не сходится (Тимо: предметы магические, а «Решительное наступление»
/// берут семь из десяти) — руна своя, и её не трогаем. Точная связка появится из
/// выборки матчей (pipeline/match_sample.py), там руны и предметы в одной строке.
///
/// Физические сборки между собой (крит, эффекты при атаке, летальность) не различаем:
/// проба на 10 тысячах драфтов отняла у Гарена Штормовой налёт, который он берёт в той
/// же сборке, и переодела Джина в трёх драфтах из четырёх из-за руны на 7% игр.
/// </summary>
public static class BuildPath
{
    public enum Path { Attacks, Magic }

    /// Чаще с этими рунами выигрывает тот, кто бьёт с руки…
    private static readonly int[] AttackKeys = [8008, 8005];
    /// …а с этими — тот, кто колдует: Пушинка, Комета, Штормовой налёт, Удар на
    /// опережение, Ледяной нарост, Прикосновение огня смерти. Прочие берут и те и другие.
    private static readonly int[] SpellKeys = [8214, 8229, 8230, 8369, 8351, 8992];

    /// Вариант есть, если его предмет покупают хотя бы в стольких % от самого ходового.
    private const double MinPath = 5;
    /// Доля чужих рун не больше доли чужих предметов во столько раз и не больше
    /// половины игр: иначе это руны самой основной сборки.
    private const double ShareSlack = 2.5, MaxForeign = 50;
    /// Другой вариант берём, когда он выигрывает чаще на столько п.п.; если у команды
    /// почти весь урон одного типа, а он даёт другой, — когда он просто не хуже.
    private const double Better = 1.0, Lopsided = 0.75;
    private const double MinAltPick = 10;

    /// Чей это предмет; null — общий (обувь, защита, бойцовский, смешанный урон).
    public static Path? Of(int item) => ItemFacts.Of(item) is not { } f ? null
        : f.Magical ? (f.Ad || f.AttackSpeed ? null : Path.Magic)
        : f.Health > 0 ? null
        : f.AttackSpeed || f.Crit ? Path.Attacks : null;

    /// Вариант сборки; null — смешанная или бойцовская, её ничем не ограничиваем.
    public static Path? Of(IReadOnlyList<int> items)
    {
        int N(Path p) => items.Count(i => Of(i) == p);
        int magic = N(Path.Magic), hits = N(Path.Attacks);
        if (magic >= 2 && hits <= (magic >= 3 ? 1 : 0)) return Path.Magic;
        return hits >= 2 && magic <= (hits >= 3 ? 1 : 0) ? Path.Attacks : null;
    }

    public static Path? Of(ChampStats s) => Main(s) is { } b ? Of(b.Items) : null;

    private static BuildData? Main(ChampStats s) => s.Builds.MaxBy(b => b.Winrate);

    /// Главные руны не для этой сборки.
    private static int[] Foreign(Path p) => p == Path.Attacks ? SpellKeys : AttackKeys;

    private static double Share(ChampStats s, Path p) => s.Items.Count == 0 ? 0
        : 100.0 * s.Items.Where(i => Of(i.Id) == p).Select(i => i.Games).DefaultIfEmpty().Max() / s.Items.Max(i => i.Games);

    /// Другой вариант, если на чемпионе его собирают; null — нет.
    private static Path? Other(ChampStats s, Path main)
    {
        var other = main == Path.Magic ? Path.Attacks : Path.Magic;
        return Share(s, other) >= MinPath ? other : null;
    }

    /// Главные руны, которые на этом чемпионе — от другого варианта сборки.
    public static IReadOnlySet<int> ForeignKeystones(ChampStats s)
    {
        if (s.Troll is not null || Of(s) is not { } main || Other(s, main) is not { } other) return new HashSet<int>();
        var ks = s.Keystones.Where(k => Foreign(main).Contains(k.Keystone)).ToList();
        if (ks.Count == 0 || ks.Count == s.Keystones.Count) return new HashSet<int>();
        var taken = ks.Sum(k => k.PickRate);
        double alt = Share(s, other), own = Math.Max(Share(s, main), 1);
        return taken <= MaxForeign && taken <= ShareSlack * 100 * alt / (alt + own)
            ? ks.Select(k => k.Keystone).ToHashSet() : new HashSet<int>();
    }

    /// Можно ли ставить предмет в эту сборку: чистую физическую магией не разбавляем,
    /// и наоборот.
    public static bool Mixes(IReadOnlyList<int> build, int item)
    {
        if (Of(build) is not { } p || Of(item) is not { } i) return true;
        var magic = p == Path.Magic;
        return magic == (i == Path.Magic) || build.Any(x => Of(x) is { } o && o == Path.Magic != magic);
    }

    /// Чем играть в этом драфте. Stats — те же данные, но с рунами и сборкой одного
    /// варианта; Why непустой — вариант сменили.
    public sealed record Pick(ChampStats Stats, Path? Path, bool Several, string Why)
    {
        public bool Switched => Why.Length > 0;
        /// «через магию (AP)» — для подсказок; пусто, когда вариант на роли один.
        public string Name => Path is { } p && (Several || Switched) ? Loc.T($"build.path{p}") : "";
    }

    /// <summary>
    /// Выбрать вариант под драфт, до рун и предметов. Сравниваются лучшие главные руны
    /// вариантов против этой линии: у руны «другого варианта» цифры как раз от тех, кто
    /// им играет. Поправка против соперника ужата играми этой руны против него: 341 игра
    /// всего против Мисс Фортуны — не повод переодевать Ког'Мао.
    /// </summary>
    public static Pick ForDraft(ChampStats s, int? opponent, int? duo, IReadOnlyList<int> allies,
                                Func<int, (double Phys, double Magic, double True)?> damageShare)
    {
        var main = Of(s);
        var foreign = ForeignKeystones(s);
        if (main is not { } m || foreign.Count == 0 || Other(s, m) is not { } other) return new(s, main, false, "");
        var same = new Pick(s, m, true, "");

        var alt = s with { Keystones = [.. s.Keystones.Where(k => foreign.Contains(k.Keystone))] };
        if (alt.Keystones.Sum(k => k.PickRate) < MinAltPick || Kit(s, other) is not { } kit) return same;
        alt = alt with { Builds = [kit] };

        double Score(ChampStats x) => RunesClient.Choices(x, opponent, int.MaxValue, duo)
            .Max(k => k.Winrate + k.VsDelta * k.VsKsGames / (k.VsKsGames + RunesClient.KeystoneEdgeWeight));
        var gain = Score(alt) - Score(s);

        double phys = 0, magic = 0;
        foreach (var a in allies.Where(a => a != s.ChampionId))
            if (damageShare(a) is { } d) { phys += d.Phys; magic += d.Magic; }
        var sum = phys + magic;
        var lacks = sum > 0 && (other == Path.Magic ? phys : magic) / sum >= Lopsided;
        // Руну редкого варианта берут немногие: разница должна быть больше двух ошибок.
        var noise = 2 * 50 / Math.Sqrt(Math.Max(1, alt.Keystones.Max(k => k.Games)));
        return gain >= Better + noise ? new(alt, other, true, Loc.T("build.pathBetter", gain.ToString("0.0")))
            : lacks && gain >= 0 ? new(alt, other, true, Loc.T(other == Path.Magic ? "build.pathNoMagic" : "build.pathNoPhys"))
            : same;
    }

    /// Набор другого варианта: его ходовые предметы, затем общие. Целиком такую сборку
    /// выгрузка не отдаёт, так что это подборка по частоте, а не сыгранный набор.
    private static BuildData? Kit(ChampStats s, Path p)
    {
        var own = s.Items.Where(i => Of(i.Id) == p && ItemFacts.Of(i.Id) is { Boots: false }).OrderByDescending(i => i.Games).ToList();
        if (own.Count < 3) return null;
        var boots = s.Items.Where(i => ItemFacts.Of(i.Id) is { Boots: true } && Of(i.Id) is var b && (b is null || b == p))
                           .OrderByDescending(i => i.Games).Take(1);
        var rest = s.Items.Where(i => ItemFacts.Of(i.Id) is { Boots: false } && Of(i.Id) is null).OrderByDescending(i => i.Games);
        int[] items = [.. own.Take(1).Concat(boots).Concat(own.Skip(1)).Concat(rest).Select(i => i.Id).Distinct().Take(6)];
        return items.Length < 6 ? null
            : new BuildData(items, [.. own.Take(3).Select(i => i.Id)], own[0].Games, own.Take(3).Average(i => i.Winrate), Main(s)!.Spells);
    }
}
