namespace Counterplay;

// Подбор рун — по картине всего драфта (DraftPicture). Владелец (01.01.2027):
// «понять, как про-игроки выбирают руны… и, зная врагов, реализовать умный
// подбор рун, учитывая всю ситуацию на драфте».
//
// Что добавлено к прежним правилам:
//   • кейстоун: у правил «кто против кого» есть измеренная сила (сдвиг ниже), и
//     она решает, пока игр этого кейстоуна против соперника мало; наберутся —
//     решают они;
//   • мелкие руны и осколки, о которых правила молчат, — по цифрам чемпиона:
//     берём ту, с которой он выигрывает заметно чаще против тех же соперников;
//   • план — драться на линии или пережить её и играть в лейт — решается первым
//     (DraftPicture.Goal) и выбирает из рун, по цифрам равных: сам по себе он по
//     матчам почти не меняет, какая руна выигрывает, и с цифрами не спорит;
//   • Космическое знание — тому, у кого нет рывка, против тех, кто начинает драку.
//
// Без картины (draft = null) подбор считает по-старому: так его сравнивают.
public static partial class RuneAdvisor
{
    public const int CosmicInsight = 8347;
    private const int ManaflowBand = 8226, PresenceOfMind = 8009, SuddenImpact = 8143, CheapShot = 8126;
    private const int Conqueror = 8010, PressTheAttack = 8005, LethalTempo = 8008, Electrocute = 8112,
                      DarkHarvest = 8128, Aery = 8214, Comet = 8229, PhaseRush = 8230, Grasp = 8437, Deathfire = 8992,
                      Fleet = 8021, FirstStrike = 8369, Hail = 9923;

    /// Сколько игр весит «руны одинаковы» в сравнении рун одного чемпиона.
    private const double FiguresWeight = 2500;

    /// С какой разницы, п.п. (уже ужатой), руну меняем по цифрам. Проверка на
    /// играх других патчей (01.01.2027, 248 замен): с той же главной руной и теми
    /// же остальными новая руна выигрывала чаще на 0,9–1,5 п.п.
    public const double MinFigures = 0.7;

    /// Реже этого руну по цифрам не ставим, %: у редкой руны свои игроки, и её
    /// винрейт — ещё и их мастерство.
    public const double MinFiguresShare = 10;
    private const double MinShardShare = 20;

    /// План на игру даёт руне «на долгую» перед руной «на начало» столько п.п.
    /// при полном Lean.
    private const double PlanBonus = 0.3;

    // Руны и осколки, которые раскрываются поздно и рано: Буря, Превосходство,
    // Разрастание, Кондиционирование; Ожог, Абсолютный фокус, Охотник за
    // сокровищами. Главные: Жатва, Первый удар, Прыть; Электрокуция, Атака, Град.
    private static readonly HashSet<int> LateRunes =
        [8236, 8210, 8451, 8429, ShardHealthScaling, DarkHarvest, FirstStrike, Fleet];
    private static readonly HashSet<int> EarlyRunes =
        [8237, 8233, 8135, ShardHealth, Electrocute, PressTheAttack, Hail];

    /// По цифрам руны равны — берём ту, что под план: она отстаёт не больше, чем
    /// на столько п.п. (ужатых), её берут не реже этой доли, %, и игр для
    /// сравнения хватает (FiguresWeight).
    private const double PlanTie = 0.25, PlanShare = 20;

    /// Сдвиги кейстоунов против складов соперника, п.п.: на сколько кейстоун
    /// против такого соперника лучше прочих кейстоунов того же чемпиона, чем
    /// против остальных соперников. Измерено по матчам 16.23–16.24;
    /// здесь только то, что видно сквозь шум. «Вплотную» — ближник
    /// с рывком, «издалека» — дальнобойный без рывка.
    private static readonly Dictionary<(string Foe, int Ks), double> LaneShift = new()
    {
        [("tank", Conqueror)] = 0.35, [("tank", LethalTempo)] = 0.37, [("tank", PressTheAttack)] = -0.37,
        [("tank", Electrocute)] = -0.52, [("tank", Comet)] = -0.47,
        [("diver", Conqueror)] = 0.32, [("diver", Aery)] = 0.34, [("diver", Grasp)] = 0.31,
        [("diver", Deathfire)] = 0.37, [("diver", Comet)] = -0.63, [("diver", PhaseRush)] = -0.62,
        [("poke", Comet)] = 0.50, [("poke", PhaseRush)] = 0.58, [("poke", Conqueror)] = -0.48,
        [("poke", Grasp)] = -0.60, [("poke", Aery)] = -0.28,
        [("slow", PhaseRush)] = 0.28,
    };

    /// То же у лесников: линии нет, и правила у них свои.
    private static readonly Dictionary<(string Foe, int Ks), double> JungleShift = new()
    {
        [("tank", Conqueror)] = 0.65, [("tank", DarkHarvest)] = -0.66,
        [("poke", DarkHarvest)] = 0.82, [("poke", Conqueror)] = -0.78,
    };

    /// Сдвиг кейстоуна против этого драфта и самый весомый довод «за».
    private static (double Shift, string Why) KeystonePrior(int ks, DraftPicture d)
    {
        var (sum, why, best) = (0.0, "", 0.0);
        void Add(double v, string reason)
        {
            sum += v;
            if (v > best) (best, why) = (v, reason);
        }
        if (d.Opponent is { } o && ChampProfiles.Of(o) is { } foe)
        {
            var table = d.Role == "jungle" ? JungleShift : LaneShift;
            foreach (var group in new[] { "tank", "diver", "poke", "slow" })
                if (foe.Is(group) && table.TryGetValue((group, ks), out var v))
                    Add(v, Loc.T(group switch
                    {
                        "tank"  => "runes.aiKsTank",
                        "diver" => ks == Aery ? "runes.aiKsDash" : "runes.aiKsMelee",
                        "poke"  => "runes.aiKsRange",
                        _       => "runes.aiKsSlow",
                    }, DataDragon.Name(o)));
        }
        // План на линию. Измерено на тех же матчах: на каждые 10% перевеса соперника
        // Прыть прибавляет 0,3, Смертельный темп теряет 0,25; в лесу Завоеватель
        // теряет 0,25 на каждые 5 п.п., на которые лесник сильнее поздно, чем рано.
        // У прочих главных рун влияния не видно.
        if (d.Role != "jungle" && d.LaneLead is { } lead)
        {
            var hard = Math.Clamp(-lead / 10, -1.5, 1.5);
            Add(ks switch { Fleet => 0.3, LethalTempo => -0.25, _ => 0 } * hard,
                Loc.T(hard > 0 ? "runes.aiKsHardLane" : "runes.aiKsGoodLane"));
        }
        if (d.Role == "jungle" && ks == Conqueror && d.Timer is { } timer)
            Add(-0.25 * Math.Clamp((timer.Late - timer.Early) / 5, -1.5, 1.5), Loc.T("runes.planEarly"));
        if (d.Goal != DraftPicture.Plan.Even)
            Add(Later(ks, d.Lean), Loc.T(d.Goal == DraftPicture.Plan.Scale ? "runes.planLate" : "runes.planEarly"));
        // Трое танков в команде: драки длинные, хотя на линии их и нет. Это на
        // глаз — матчей с рунами и полным составом вместе сбор не пишет.
        var tanks = d.Enemies.Count(e => e != d.Opponent && ChampionTraits.IsTanky(e));
        if (tanks >= 3) Add(ks switch { Conqueror => 0.2, Electrocute => -0.25, _ => 0 }, Loc.T("build.vsTank", tanks));
        return (sum, why);
    }

    /// Кейстоуны заново по порядку: к цифрам — сдвиг правила, ужатый играми
    /// этого кейстоуна против соперника. Why — правило, если решило оно.
    private static (IReadOnlyList<RuneChoice> All, string Why) ByDraft(
        IReadOnlyList<RuneChoice> all, DraftPicture d, List<string> trace)
    {
        var scored = all.Select(k =>
        {
            var (shift, why) = KeystonePrior(k.Keystone, d);
            // Редкую главную руну правило наверх не поднимает: её винрейт — ещё и
            // мастерство тех, кто её берёт, а страница собрана с десятков игр (Свейн
            // в миде получал Штормовой налёт против Синдры — его берут в 3% игр).
            if (k.PickRate < MinFiguresShare && shift > 0) (shift, why) = (0, "");
            var w = RunesClient.KeystoneEdgeWeight / (k.VsKsGames + RunesClient.KeystoneEdgeWeight);
            return (Choice: k, Shift: shift * w, Why: why);
        }).OrderByDescending(x => x.Choice.Winrate + x.Choice.VsDelta + x.Shift).ToList();
        if (scored.Any(x => x.Shift != 0))
            trace.Add("кейстоун по картине: " + string.Join(", ", scored.Where(x => x.Shift != 0)
                .Select(x => $"{Rune(x.Choice.Keystone)} {x.Shift:+0.00;-0.00}")));
        // Сменился не потому, что новый хорош, а потому, что прежний против
        // такого драфта слабее, — так и говорим.
        var why = scored[0].Choice.Keystone == all[0].Keystone ? ""
            : scored[0].Shift > 0 && scored[0].Why.Length > 0 ? scored[0].Why
            : Loc.T("runes.aiKsWorse", Rune(all[0].Keystone));
        return ([.. scored.Select(x => x.Choice)], why);
    }

    /// Сравнить две руны одного ряда на чемпионе против ОДНИХ И ТЕХ ЖЕ
    /// соперников: разница считается внутри каждого и складывается по объёму —
    /// иначе руна, которую берут в тяжёлые линии, выглядела бы слабой.
    /// prior — чего ждёт правило, п.п. (0 — ничего). null — игр нет.
    public static Evidence? CompareAll(ChampStats stats, int rune, int from, double prior = 0)
    {
        double n = 0, sum = 0;
        long total = 0;
        foreach (var v in stats.PerkVs.Values)
        {
            if (!v.Perks.TryGetValue(rune, out var a) || !v.Perks.TryGetValue(from, out var b)
                || a.Games == 0 || b.Games == 0) continue;
            var h = 2.0 * a.Games * b.Games / (a.Games + b.Games);
            n += h;
            sum += h * 100 * ((double)a.Wins / a.Games - (double)b.Wins / b.Games);
            total += a.Games + b.Games;
        }
        if (n <= 0) return null;
        var raw = sum / n;
        // На боте соперников двое, и каждая игра записана против обоих: это одна
        // игра, а не две.
        if (stats.Role is "adc" or "support") { n /= 2; total /= 2; }
        return new Evidence(raw, n, (n * raw + DataWeight * prior) / (n + DataWeight), from, (int)total);
    }

    /// Правила, которых по линии не сверить, — с общими цифрами чемпиона:
    /// «танков нет — Удар милосердия вместо Реванша» (у большинства Реванш
    /// выигрывает чаще и без танков) и Космическое знание.
    private static List<Need> CheckOnChampion(List<Need> needs, ChampStats stats, RunePage page,
                                              Func<int, (int Style, int Row)?> slotOf,
                                              List<string> trace, List<Swap> kept)
    {
        var onPage = page.Perks.Skip(1).Concat(page.Secondary).ToList();
        return [.. needs.Where(n =>
        {
            if (n.Rune is not (CoupDeGrace or CosmicInsight) || onPage.Contains(n.Rune)) return true;
            var from = slotOf(n.Rune) is { } slot ? onPage.FirstOrDefault(p => slotOf(p) == slot) : 0;
            if (from == 0 || CompareAll(stats, n.Rune, from, prior: 0.5) is not { } e) return true;
            trace.Add($"{Rune(n.Rune)} на чемпионе: {e.Raw:+0.0;-0.0;0.0}% к {Rune(from)} ({e.Total:N0} игр) → "
                      + (e.Mixed > 0 ? "ставим" : "не ставим"));
            if (e.Mixed > 0) return true;
            kept.Add(new Swap(n.Rune, from, n.Why)
            {
                Data = Loc.T("runes.dataKeptChamp", Rune(n.Rune), Pct(e.Raw), e.Total.ToString("N0")),
            });
            return false;
        })];
    }

    /// Космическое знание: уйти нечем, а драку начинают они — флэш нужен чаще.
    /// Вес малый: дерево ради него не меняем, только руну в своём ряду.
    private static Need? Cosmic(DraftPicture d, RunePage page, Func<int, (int Style, int Row)?> slotOf)
    {
        if (!d.Immobile || d.Engagers < 2 && !d.Ganks || slotOf(CosmicInsight) is not { } slot) return null;
        if (!page.Perks.Concat(page.Secondary).Any(p => slotOf(p) == slot)) return null;
        return new Need(CosmicInsight, 0.25, d.Engagers >= 2
            ? Loc.T("runes.cosmicEngage", d.Engagers) : Loc.T("runes.cosmicGank", DataDragon.Name(d.Jungler!.Value)));
    }

    /// Не подходит набору умений: цифры у такой руны — от тех редких сборок, под
    /// которые её и берут.
    private static bool Misfit(int rune, DraftPicture d) => d.Mine is { } p && rune switch
    {
        SuddenImpact => p.Immobile,
        CheapShot    => !p.Kit.Contains("slow") && !p.Kit.Contains("hardCc"),
        _            => false,
    };

    /// Мана кончается за пару кругов умений, а другой маны на странице нет.
    private static bool NeedsMana(int rune, DraftPicture d, IEnumerable<int> page) =>
        rune is ManaflowBand or PresenceOfMind && d.Mine is { ManaRounds: > 0 and < 2 }
        && !page.Any(p => p != rune && p is ManaflowBand or PresenceOfMind);

    private static double Later(int id, double lean) =>
        LateRunes.Contains(id) ? lean * PlanBonus / 2 : EarlyRunes.Contains(id) ? -lean * PlanBonus / 2 : 0;

    /// Руна под план: раскрывается тогда, когда мы собрались играть.
    private static bool Fits(int id, DraftPicture d) => d.Goal switch
    {
        DraftPicture.Plan.Scale => LateRunes.Contains(id),
        DraftPicture.Plan.Fight => EarlyRunes.Contains(id),
        _ => false,
    };

    /// Цифры рун равны, а под план подходит новая, а не прежняя.
    private static bool PlanWins(int id, int from, double score, double games, double share, DraftPicture d) =>
        Fits(id, d) && !Fits(from, d) && score >= -PlanTie && games >= FiguresWeight && share >= PlanShare;

    private static string PlanReason(DraftPicture d) =>
        Loc.T(d.Goal == DraftPicture.Plan.Scale ? "runes.planLateEqual" : "runes.planEarlyEqual");

    /// Руна того же ряда, с которой чемпион выигрывает заметно чаще, чем с from.
    /// Неудержимость не трогаем в обе стороны: её берут против контроля, и цифры
    /// у неё — о контроле.
    private static (int Rune, string Why)? ByFigures(
        int from, ChampStats stats, IReadOnlyDictionary<int, double>? share, IReadOnlyList<int> page,
        DraftPicture d, Func<int, (int Style, int Row)?> slotOf, List<string> trace)
    {
        if (share is null || from == Unflinching || slotOf(from) is not { } slot || NeedsMana(from, d, page)) return null;
        (int Rune, double Score, Evidence E)? best = null, tie = null;
        foreach (var (rune, pct) in share)
        {
            if (rune == from || rune == Unflinching || pct < MinFiguresShare || slotOf(rune) != slot
                || page.Contains(rune) || Misfit(rune, d)) continue;
            if (CompareAll(stats, rune, from) is not { } e || e.Games < MinCite) continue;
            var own = e.Raw * e.Games / (e.Games + FiguresWeight);
            if (PlanWins(rune, from, own, e.Games, pct, d) && (tie is null || own > tie.Value.Score)) tie = (rune, own, e);
            var score = own + Later(rune, d.Lean) - Later(from, d.Lean);
            if (e.Raw > 0 && score >= MinFigures && (best is null || score > best.Value.Score)) best = (rune, score, e);
        }
        if (best is not { } b)
        {
            if (tie is not { } p) return null;
            trace.Add($"под план: {Rune(p.Rune)} вместо {Rune(from)} — по цифрам равны ({p.E.Raw:+0.0;-0.0;0.0}%, {p.E.Total:N0} игр)");
            return (p.Rune, PlanReason(d));
        }
        trace.Add($"по цифрам: {Rune(b.Rune)} вместо {Rune(from)} — {b.E.Raw:+0.0}% ({b.E.Total:N0} игр, итог {b.Score:0.00})");
        return (b.Rune, Loc.T("runes.dataChamp", Pct(b.E.Raw), Rune(from), b.E.Total.ToString("N0")));
    }

    /// Осколки, о которых правило молчит (защитный — если оно не высказалось), —
    /// по цифрам чемпиона.
    private static void FillShards(List<int> shards, bool defenseSettled, DraftPicture d,
                                   List<Swap> swaps, List<string> trace)
    {
        foreach (var cell in new[] { 0, DefenseShard })
        {
            if (cell >= shards.Count || cell == DefenseShard && defenseSettled
                || ShardByFigures(cell, shards[cell], d, trace) is not { } f) continue;
            swaps.Add(new Swap(shards[cell], f.Shard, f.Why, true));
            shards[cell] = f.Shard;
        }
    }

    /// Осколок ячейки по цифрам чемпиона на роли — из тех, что на нём правда
    /// берут. Урона и защиты вперемешку не бывает: сравниваем внутри ячейки.
    private static (int Shard, string Why)? ShardByFigures(int cell, int from, DraftPicture d, List<string> trace)
    {
        if (ChampProfiles.Of(d.Me, d.Role)?.Shards is not { } cells || cells.Count <= cell
            || !cells[cell].TryGetValue(from, out var was)) return null;
        (int Id, double Score, double Raw, int Games)? best = null, tie = null;
        foreach (var (id, s) in cells[cell])
        {
            // Стойкость — только под контроль, правилом.
            if (id == from || id == ShardTenacity || s.Share < MinShardShare) continue;
            // Обе разницы — к самому ходовому осколку; игр — меньшая из сторон.
            var games = s.Games == 0 ? was.Games : was.Games == 0 ? s.Games : Math.Min(s.Games, was.Games);
            var raw = s.Diff - was.Diff;
            if (games < MinCite) continue;
            var own = raw * games / (games + FiguresWeight);
            if (PlanWins(id, from, own, games, s.Share, d)) tie = (id, own, raw, games);
            var score = own + Later(id, d.Lean) - Later(from, d.Lean);
            if (raw > 0 && score >= MinFigures && (best is null || score > best.Value.Score)) best = (id, score, raw, games);
        }
        if (best is not { } b)
        {
            if (tie is not { } p) return null;
            trace.Add($"осколок под план: {from}→{p.Id}, по цифрам равны ({p.Raw:+0.0;-0.0;0.0}%, {p.Games:N0} игр)");
            return (p.Id, PlanReason(d));
        }
        trace.Add($"осколок {from}→{b.Id}: {b.Raw:+0.0}% ({b.Games:N0} игр, итог {b.Score:0.00})");
        return (b.Id, Loc.T("runes.dataShard", Pct(b.Raw)));
    }
}
