using System.IO;
using System.Text;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Руны и предметы — одним вариантом сборки (BuildPath). Повод — Ког'Мао (владелец,
/// 01.01.2027): «предлагает руну под АП, а предметы под АД». Правила — на придуманных
/// данных, Collect — на настоящих драфтах: у кого руны и предметы расходились раньше
/// (выбор без варианта) и что стало.
/// </summary>
internal static class Paths
{
    private const int Guinsoo = 3124, Runaan = 3085, Terminus = 3302, Kraken = 6672, Botrk = 3153,
        Shadowflame = 4645, Rabadon = 3089, Luden = 6655, Zhonya = 3157, Void = 3135, Storm = 4646;
    private const int LT = 8008, Phase = 8230, Comet = 8229, PTA = 8005;

    private sealed class Row { public int Runs, Before, After, Switched; public string Foreign = "", Why = ""; }
    private static readonly SortedDictionary<string, Row> Rows = [];

    private static readonly BuildData Hits = new([Guinsoo, 6675, Terminus, Runaan, Botrk, 6665], [Runaan, Guinsoo, Terminus], 5000, 56, []);

    /// Ког'Мао на боте: цифры с живой выгрузки, меняются доля и винрейт Штормового налёта.
    public static ChampStats Kog(double phase = 6.7, double phaseWr = 52.3, int ap = 14500, double lt = 80.9)
    {
        ItemStat I(int id, int g, double w = 50) => new(id, g, w);
        RuneChoice K(int id, double pick, double wr) => new(id, (int)(pick * 1000), wr, pick,
            new RunePage(8000, 8400, [id, 9111, 9103, 8299], [8429, 8451], [5005, 5008, 5001], 5000, wr), 0, 0);
        return new(
            96, "adc", "16.24", 129315,
            [K(LT, lt, 53.1), K(Phase, phase, phaseWr), K(PTA, 5.7, 52)],
            new Dictionary<int, (int, Dictionary<int, double>)>(), [Hits],
            [I(Guinsoo, 97609), I(6675, 58616, 50.6), I(Terminus, 57243), I(Runaan, 47987, 51), I(Botrk, 34006), I(Shadowflame, ap, 50.4),
             I(Rabadon, ap / 2), I(Zhonya, ap / 3, 51), I(Luden, ap / 4, 51.4), I(Void, ap / 5, 48.4), I(Storm, ap / 6, 50.2), I(3026, 1370, 50.8)]);
    }

    public static void Rules()
    {
        Console.WriteLine("вариант сборки:");
        int[] physTeam = [266, 64, 238, 11], mixed = [266, 64, 103, 99];
        (double, double, double)? Share(int id) => id is 103 or 99 or 111 ? (0.1, 0.9, 0) : (0.9, 0.1, 0);
        BuildPath.Pick For(ChampStats s, int[] team) => BuildPath.ForDraft(s, null, null, team, Share);

        var kog = Kog();
        Program.Check("Ког'Мао играет через атаки, Штормовой налёт — из другого варианта",
            BuildPath.Of(kog) == BuildPath.Path.Attacks && BuildPath.ForeignKeystones(kog).SetEquals([Phase]), string.Join(",", BuildPath.ForeignKeystones(kog)));
        var loud = Kog(phase: 12, phaseWr: 53.5);
        Program.Check("чужая руна не выходит первой, даже если выигрывает чаще на полпункта — ни в вариантах, ни в подборе",
            RunesClient.Choices(loud, null, int.MaxValue).All(k => k.Keystone != Phase) && !For(loud, mixed).Switched, "");
        var sw = For(Kog(phase: 12, phaseWr: 57), mixed);
        Program.Check("другой вариант выигрывает заметно чаще — меняется всё сразу: и руны, и предметы, с причиной",
            sw is { Switched: true, Path: BuildPath.Path.Magic, Name.Length: > 0 } && sw.Stats.Keystones.All(k => k.Keystone == Phase)
            && BuildPath.Of(sw.Stats.Builds[0].Items) == BuildPath.Path.Magic && sw.Stats.Builds[0].Items.Count == 6, sw.Why);
        Program.Check("у команды нет магии — другой вариант берём, когда он не хуже; хуже — нет",
            !For(kog, physTeam).Switched && For(loud, physTeam).Switched, For(loud, physTeam).Why);
        Program.Check("АП-предметов почти не покупают или руну берёт половина — руна своя, ничего не запрещаем",
            BuildPath.ForeignKeystones(Kog(ap: 2000)).Count == 0 && BuildPath.ForeignKeystones(Kog(phase: 60, lt: 30)).Count == 0, "");
        Program.Check("в сборку через атаки подбор не добавляет магический предмет, общий — можно",
            !BuildPath.Mixes(Hits.Items, Zhonya) && BuildPath.Mixes(Hits.Items, 3026) && BuildPath.Mixes(Hits.Items, Kraken), "");
    }

    /// Один драфт: было (руны без оглядки на сборку) и стало.
    public static void Count(ChampStats s, RuneAdvisor.Advice? was, RuneAdvisor.Advice now, BuildPath.Pick pick, IReadOnlyList<int> items)
    {
        var foreign = BuildPath.ForeignKeystones(s);
        if (foreign.Count == 0) return;
        var key = $"{DataDragon.Name(s.ChampionId)} ({s.Role})";
        if (!Rows.TryGetValue(key, out var r))
            r = Rows[key] = new Row { Foreign = $"{BuildPath.Of(s)}; чужие: " + string.Join(", ",
                s.Keystones.Where(k => foreign.Contains(k.Keystone)).Select(k => $"{RuneIcons.NameOf(k.Keystone)} {k.PickRate:0.#}%")) };
        r.Runs++;
        if (was is not null && foreign.Contains(was.Choice.Keystone)) r.Before++;
        if (pick.Switched) { r.Switched++; r.Why = pick.Why; }
        // Расхождение: предметы основного варианта при чужой руне или наоборот.
        var path = BuildPath.Of(items);
        if (foreign.Contains(now.Choice.Keystone) != (path is not null && path != BuildPath.Of(s))) r.After++;
    }

    public static void Write(StringBuilder sb)
    {
        sb.AppendLine($"══ варианты сборки: чемпионов с чужими главными рунами — {Rows.Count}, драфтов {Rows.Values.Sum(r => r.Runs)}, "
                      + $"расходились раньше {Rows.Values.Sum(r => r.Before)}, расходятся теперь {Rows.Values.Sum(r => r.After)}, сменили вариант {Rows.Values.Sum(r => r.Switched)}");
        foreach (var (k, r) in Rows.OrderByDescending(x => (double)x.Value.Before / x.Value.Runs).ThenByDescending(x => x.Value.Runs))
            sb.AppendLine($"  {k}: драфтов {r.Runs}, расходились {r.Before}, теперь {r.After}, вариант сменён {r.Switched} {r.Why} | {r.Foreign}");
        sb.AppendLine();
    }
}
