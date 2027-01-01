using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Картина драфта (DraftPicture): план на линию и на игру, сила по роли, руны и
/// осколки по цифрам чемпиона, Космическое знание, предметы по слабым местам —
/// и что новое в игре (чемпион без профиля, руна не из справочника) подбор не
/// ломает.
/// </summary>
internal static class Picture
{
    private const int Ashe = 22, Zed = 238, LT = 8008, Overgrowth = 8451;
    private const int Jack = 8316, Biscuits = 8345;

    private static PerkVsFoe Foe(params (int Perk, int G, int W)[] p) =>
        new(p.Sum(x => x.G), p.Sum(x => x.W), p.ToDictionary(x => x.Perk, x => (x.G, x.W)));

    public static void Run(RecommendationEngine engine)
    {
        Console.WriteLine("картина драфта:");
        // Наутилус, Малфит, Амуму начинают драку; Зед в миде, Джинкс — оппонент Эш.
        (int, string)[] engage = [(54, "top"), (32, "jungle"), (Zed, "mid"), (222, "adc"), (111, "support")];
        (int, string)[] allies = [(266, "top"), (64, "jungle"), (103, "mid"), (Ashe, "adc"), (412, "support")];
        DraftPicture Build(ChampStats s, string bucket = "emerald", int? opp = 222) =>
            DraftPicture.Build(s, opp, allies, engage, bucket, engine.Tempo);
        RuneAdvisor.Advice? Adapt(ChampStats s, DraftPicture? d) =>
            RuneAdvisor.Adapt(s, s.ChampionId, [.. engage.Select(e => e.Item1)], 222, [222],
                              id => engine.DamageShare(id), RuneIcons.SlotOf, d);
        var plain = Program.Ashe_([8444, Overgrowth]);

        // ── План ────────────────────────────────────────────────────────────
        ChampStats Lane(double v) => plain with { Vs = new Dictionary<int, (int, Dictionary<int, double>)> { [222] = (5000, new() { [LT] = v }) } };
        var (hold, press) = (Build(Lane(-3)), Build(Lane(3)));
        Program.Check("тяжёлая линия — терпим, лёгкая — давим, и план на игру за ней",
            hold.Lane == DraftPicture.Plan.Hold && press.Lane == DraftPicture.Plan.Press && hold.Lean > press.Lean,
            $"{hold.Trace} / {press.Trace}");
        Program.Check("низкий ранг играет дольше высокого", Build(plain, "silver").Lean > Build(plain, "master").Lean, "");
        Program.Check("лесник и те, кто начинает драку, видны; у Эш рывка нет",
            hold.Jungler == 32 && hold.Ganks && hold.Engagers >= 2 && hold.Immobile, hold.Trace);
        var byRole = new[] { "top", "jungle", "mid", "support" }.Select(r => engine.Tempo(54, r)).Distinct().Count();
        Program.Check("сила по длине игры — своя на каждой роли (Малфит)", byRole >= 3, $"разных {byRole}");

        // ── Руны по цифрам ──────────────────────────────────────────────────
        const int Bloodline = 9103, Alacrity = 9104, Triumph = 9111;
        var share = new Dictionary<int, double> { [Alacrity] = 60, [Bloodline] = 35, [Triumph] = 90, [8014] = 60, [8017] = 35 };
        ChampStats Legend(int g, int wins) => Program.Ashe_([8444, Overgrowth], share: share, perkVs: new()
        {
            [222] = Foe((Alacrity, 40000, 20000), (Bloodline, g, wins)),
        });
        var strong = Legend(40000, 21000);
        var byFig = Adapt(strong, Build(strong));
        Program.Check("с другой руной ряда выигрывают на 2,5% чаще — ставим, в причине цифры и игры без двойного счёта",
            byFig?.Swaps.Any(s => s.From == Alacrity && s.To == Bloodline && s.Why.Contains("2,5%")
                                  && s.Why.Contains(40000.ToString("N0"))) == true, Program.Show(byFig));
        var old = Adapt(strong, null);
        Program.Check("без картины драфта подбор прежний", old?.Swaps.All(s => s.To != Bloodline) == true, Program.Show(old));
        var few = Legend(300, 165);
        Program.Check("игр мало — руну не трогаем", Adapt(few, Build(few))?.Swaps.All(s => s.To != Bloodline) == true, "");

        // ── Космическое знание ──────────────────────────────────────────────
        ChampStats Insp(int jackWins) => Program.Ashe_([Biscuits, Jack], sub: 8300, subPick: new() { [8300] = 95 }, perkVs: new()
        {
            [222] = Foe((Jack, 40000, jackWins), (RuneAdvisor.CosmicInsight, 40000, 20000)),
        });
        var (even, jack) = (Insp(20000), Insp(21500));
        var cosmic = Adapt(even, Build(even));
        Program.Check("рывка нет, а драку начинают они — Космическое знание, причина словами",
            cosmic?.Choice.Page.Secondary.Contains(RuneAdvisor.CosmicInsight) == true, Program.Show(cosmic));
        var kept = Adapt(jack, Build(jack));
        Program.Check("…но если с прежней руной выигрывают заметно чаще — остаётся она",
            kept?.Choice.Page.Secondary.Contains(Jack) == true && kept.Kept.Any(k => k.To == Jack),
            string.Join("; ", kept?.Kept.Select(k => k.Data) ?? []));

        // ── Новое в игре ────────────────────────────────────────────────────
        var fresh = plain with { ChampionId = 99999 };
        Program.Check("чемпиона без профиля подбор не боится", Adapt(fresh, Build(fresh)) is not null, Build(fresh).Trace);
        var ks = plain.Keystones[0];
        var unknown = plain with { Keystones = [ks with { Keystone = 99998, Winrate = 60 }, ks with { PickRate = 50 }] };
        var safe = Adapt(unknown, Build(unknown));
        Program.Check("новая главная руна не из справочника — советуем лучшую из известных", safe?.Choice.Keystone == LT, Program.Show(safe));
        var odd = Program.Ashe_([8444, Overgrowth], share: new(share) { [99997] = 50 }, perkVs: new()
        {
            [222] = Foe((Alacrity, 40000, 20000), (99997, 40000, 24000)),
        });
        Program.Check("новая мелкая руна не из справочника — её не ставим, падения нет",
            Adapt(odd, Build(odd))?.Choice.Page.Perks.Contains(99997) == false, "");

        // ── Предметы ────────────────────────────────────────────────────────
        ItemFacts.LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
        // Орн, Седжуани и Наутилус начинают драку сами.
        (int, string)[] two = [(516, "top"), (113, "jungle"), (103, "mid"), (222, "adc"), (111, "support")];
        int[] ids = [.. two.Select(e => e.Item1)], mates = [.. allies.Select(a => a.Item1)];
        var items = plain with { Items = [.. new[] { 3031, 3006, 6672, 3094, 3036, 3072, 3026 }.Select(i => new ItemStat(i, 5000, 51))] };
        var baseBuild = new BuildData([6672, 3006, 3031, 3094, 3036, 3072], [6672, 3031], 5000, 51, []);
        var pic = DraftPicture.Build(items, 222, allies, two, "emerald", engine.Tempo);
        var i0 = BuildAdvisor.Adapt(items, baseBuild, ids, mates, id => engine.DamageShare(id));
        var i1 = BuildAdvisor.Adapt(items, baseBuild, ids, mates, id => engine.DamageShare(id), pic, plain.Keystones[0].Page);
        bool Angel(BuildAdvisor.Advice a) => a.Builds.Any(b => b.Items.Contains(3026));
        Program.Check("рывка нет, драку начинают они — в сборке Ангел-хранитель, и причина это говорит",
            Angel(i1) && i1.Builds[0].Reasons.Contains(Loc.T("build.immobile", pic.Engagers)),
            $"было {Angel(i0)}; {string.Join("; ", i1.Builds.FirstOrDefault()?.Reasons ?? [])}; {pic.Trace}");
    }
}
