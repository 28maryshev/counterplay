using System.IO;
using System.Text;
using System.Text.Json;
using Counterplay;
using Microsoft.Data.Sqlite;

namespace Counterplay.Tests;

/// <summary>
/// Подбор рун и предметов на настоящих драфтах: было (без картины драфта) и
/// стало — отдельный режим проверки. CP_DRAFTS=база с таблицей drafts,
/// CP_SWEEP=папка файлов связок, CP_DRAFTS_N — сколько драфтов, CP_SWEEP_OUT —
/// отчёт. Из драфта берётся каждый из десяти. Считает, как часто совет
/// изменился и чем, ищет недопустимые страницы и падения, пишет примеры с
/// полным разбором.
/// </summary>
internal static class Drafts
{
    private sealed class Tally
    {
        public int Runs, Any, Keystone, Minor, Shard, Tree, Items;
        public Dictionary<string, int> Swaps = [], Plans = [];
        public int ByPlan;
        public Dictionary<string, (int N, double Sum, int Worse)> ItemCost = [];
        public Dictionary<string, int> Losing = [];
        public int Adapted;
    }

    public static void Run(RecommendationEngine engine, string db, string dir, int count, string outPath)
    {
        var files = new Dictionary<(int, string), ChampStats>();
        foreach (var f in Directory.GetFiles(dir, "*-*.json"))
        {
            var s = RunesClient.Parse(File.ReadAllText(f));
            files[(s.ChampionId, s.Role)] = s;
        }
        var tally = new SortedDictionary<string, Tally>();
        var odd = new List<string>();
        var examples = new SortedDictionary<string, List<string>>();
        Func<int, (double, double, double)?> share = id => engine.DamageShare(id);

        using var con = new SqliteConnection($"Data Source={db};Mode=ReadOnly");
        con.Open();
        using var cmd = con.CreateCommand();
        // Каждый k-й по порядку записи: выборка ровная и от запуска к запуску одна.
        cmd.CommandText = "SELECT slots FROM drafts WHERE rowid % (SELECT MAX(1, MAX(rowid)/@n) FROM drafts) = 0 LIMIT @n";
        cmd.Parameters.AddWithValue("@n", count);
        using var rd = cmd.ExecuteReader();
        var drafts = 0;
        while (rd.Read())
        {
            drafts++;
            using var doc = JsonDocument.Parse(rd.GetString(0));
            var all = doc.RootElement.EnumerateArray()
                .Select(x => (Team: x.GetProperty("t").GetInt32(), Role: x.GetProperty("r").GetString()!, Id: x.GetProperty("c").GetInt32())).ToList();
            foreach (var me in all)
            {
                if (!files.TryGetValue((me.Id, me.Role), out var s)) continue;
                var allies = all.Where(p => p.Team == me.Team).Select(p => (p.Id, p.Role)).ToList();
                var foes = all.Where(p => p.Team != me.Team).Select(p => (p.Id, p.Role)).ToList();
                var ids = foes.Select(p => p.Id).ToList();
                var opp = foes.FirstOrDefault(p => p.Role == me.Role).Id;
                int[] lane = me.Role switch
                {
                    "jungle" => [],
                    "adc" or "support" => [.. foes.Where(p => p.Role is "adc" or "support").Select(p => p.Id)],
                    _ => [opp],
                };
                var label = $"{DataDragon.Name(me.Id)} ({me.Role}) против {DataDragon.Name(opp)}; враги: {string.Join(", ", ids.Select(DataDragon.Name))}";
                try
                {
                    var was = RuneAdvisor.Adapt(s, me.Id, ids, opp, lane, share, RuneIcons.SlotOf);
                    var pic = DraftPicture.Build(s, opp, allies, foes, engine.TierBucket, engine.Tempo, engine.LaneLead);
                    // Без сборки вариант не виден — так руны выбирались до BuildPath.
                    var apart = RuneAdvisor.Adapt(s with { Builds = [] }, me.Id, ids, opp, lane, share, RuneIcons.SlotOf, pic);
                    var duo = me.Role is "adc" or "support" ? lane.FirstOrDefault(f => f != opp) : 0;
                    var pick = BuildPath.ForDraft(s, opp, duo == 0 ? null : duo, [.. allies.Select(a => a.Id)], share);
                    var now = RuneAdvisor.Adapt(pick.Stats, me.Id, ids, opp, lane, share, RuneIcons.SlotOf, pic);
                    if (now is not null && pick.Stats.Builds.Count > 0)
                    {
                        var b0 = pick.Stats.Builds.MaxBy(b => b.Winrate)!;
                        Paths.Count(s, apart, now, pick, BuildAdvisor.Adapt(pick.Stats, b0, ids, [.. allies.Select(a => a.Id)], share, pic, now.Choice.Page)
                            .Builds.FirstOrDefault()?.Items ?? b0.Items);
                    }
                    if (was is null || now is null) { if (was is null != now is null) odd.Add(label + ": подбор есть только в одном"); continue; }
                    Count(tally, s, me.Role, label, was, now, pic, allies, ids, share, odd, examples);
                }
                catch (Exception e) { odd.Add($"{label}: {e.GetType().Name} {e.Message} {e.StackTrace?.Split('\n')[0]}"); }
            }
        }
        Write(outPath, drafts, tally, odd, examples);
    }

    private static void Count(SortedDictionary<string, Tally> tally, ChampStats s, string role, string label,
        RuneAdvisor.Advice was, RuneAdvisor.Advice now, DraftPicture pic, List<(int Id, string Role)> allies,
        List<int> ids, Func<int, (double, double, double)?> share, List<string> odd,
        SortedDictionary<string, List<string>> examples)
    {
        var t = tally.TryGetValue(role, out var x) ? x : tally[role] = new Tally();
        t.Runs++;
        t.Plans[pic.PlanHead] = t.Plans.GetValueOrDefault(pic.PlanHead) + 1;
        if (now.Swaps.Any(w => w.Why == Loc.T("runes.planLateEqual") || w.Why == Loc.T("runes.planEarlyEqual"))) t.ByPlan++;
        var (a, b) = (was.Choice.Page, now.Choice.Page);
        if (!Sweep.Legal(b)) odd.Add(label + ": недопустимая страница");
        var ks = was.Choice.Keystone != now.Choice.Keystone;
        var minor = !ks && !a.Perks.Concat(a.Secondary).ToHashSet().SetEquals(b.Perks.Concat(b.Secondary));
        var shard = !ks && !a.Shards.SequenceEqual(b.Shards);
        if (ks) t.Keystone++;
        if (minor) t.Minor++;
        if (shard) t.Shard++;
        if (!ks && a.Sub != b.Sub) t.Tree++;
        void Add(string k) => t.Swaps[k] = t.Swaps.GetValueOrDefault(k) + 1;
        if (ks) Add($"{RuneIcons.NameOf(was.Choice.Keystone)} ⇒ {RuneIcons.NameOf(now.Choice.Keystone)}");
        else
        {
            foreach (var r in b.Perks.Concat(b.Secondary).Except(a.Perks.Concat(a.Secondary)))
                Add($"{a.Perks.Concat(a.Secondary).Where(o => RuneIcons.SlotOf(o) == RuneIcons.SlotOf(r)).Select(RuneIcons.NameOf).FirstOrDefault() ?? "другой ряд"} → {RuneIcons.NameOf(r)}");
            for (var i = 0; i < b.Shards.Count; i++)
                if (a.Shards[i] != b.Shards[i]) Add($"осколок {i + 1}: {a.Shards[i]} → {b.Shards[i]}");
        }

        var items = false;
        string itemText = "";
        if (s.Builds.Count > 0)
        {
            var mates = allies.Select(p => p.Id).ToList();
            var i0 = BuildAdvisor.Adapt(s, s.Builds[0], ids, mates, share);
            var i1 = BuildAdvisor.Adapt(s, s.Builds[0], ids, mates, share, pic, b);
            // Во сколько побед обходится замена: общий винрейт нового предмета на
            // чемпионе минус прежнего. Минус — правило обязано его отыграть.
            if (i1.Swaps.Count > 0) t.Adapted++;
            foreach (var (kind, from, to) in i1.Swaps)
                if (BuildAdvisor.ItemEdge(s, to) is { } e1 && BuildAdvisor.ItemEdge(s, from) is { } e0)
                {
                    var c = t.ItemCost.GetValueOrDefault(kind);
                    t.ItemCost[kind] = (c.N + 1, c.Sum + e1 - e0, c.Worse + (e1 - e0 < -2 ? 1 : 0));
                    var pair = $"{DataDragon.Name(s.ChampionId)}: {ItemIcons.NameOf(from)} → {ItemIcons.NameOf(to)} ({kind}, {e1 - e0:0.0})";
                    if (e1 - e0 < -2) t.Losing[pair] = t.Losing.GetValueOrDefault(pair) + 1;
                }
            var (l0, l1) = (i0.Builds.FirstOrDefault()?.Items ?? s.Builds[0].Items, i1.Builds.FirstOrDefault()?.Items ?? s.Builds[0].Items);
            items = !l0.SequenceEqual(l1);
            if (l1.Count(i => ItemFacts.Of(i) is { Boots: true }) > 1) odd.Add(label + ": две пары обуви");
            if (items)
            {
                t.Items++;
                itemText = $"\n   предметы было:  {string.Join(", ", l0.Select(ItemIcons.NameOf))}\n   предметы стало: {string.Join(", ", l1.Select(ItemIcons.NameOf))}\n   причины: {string.Join("; ", i1.Builds.FirstOrDefault()?.Reasons ?? [])}";
            }
        }
        if (!(ks || minor || shard || items)) return;
        t.Any++;
        var list = examples.TryGetValue(role, out var l) ? l : examples[role] = [];
        if (list.Count >= 12 || t.Any % 7 != 1) return;
        string Page(RunePage p) => string.Join(", ", p.Perks.Concat(p.Secondary).Select(RuneIcons.NameOf)) + " | " + string.Join(",", p.Shards);
        list.Add($"{label}\n   было:  {Page(a)}\n   стало: {Page(b)}\n   почему: {now.KeystoneWhy}; "
                 + string.Join("; ", now.Swaps.Select(w => $"{(w.Shard ? w.To.ToString() : RuneIcons.NameOf(w.To))} — {w.Why}"))
                 + (now.Kept.Count > 0 ? "\n   " + string.Join("; ", now.Kept.Select(k => k.Data)) : "")
                 + $"\n   {pic.Trace}{itemText}");
    }

    private static void Write(string outPath, int drafts, SortedDictionary<string, Tally> tally, List<string> odd,
                              SortedDictionary<string, List<string>> examples)
    {
        static string P(int a, int b) => b == 0 ? "—" : $"{100.0 * a / b:0.0}%";
        var sb = new StringBuilder($"Драфтов {drafts}\n");
        foreach (var (role, t) in tally)
        {
            sb.AppendLine($"\n── {role}: советов {t.Runs}, изменилось {P(t.Any, t.Runs)}; главная руна {P(t.Keystone, t.Runs)}, мелкие {P(t.Minor, t.Runs)}, осколки {P(t.Shard, t.Runs)}, дерево {P(t.Tree, t.Runs)}, предметы {P(t.Items, t.Runs)}");
            sb.AppendLine($"   планы: {string.Join(", ", t.Plans.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {P(k.Value, t.Runs)}"))}; руна или осколок под план: {P(t.ByPlan, t.Runs)}");
            sb.AppendLine($"   сборка под драфт отличается от стандартной: {P(t.Adapted, t.Runs)}");
            sb.AppendLine("   замены на проигрывающий: " + string.Join("; ", t.Losing.OrderByDescending(k => k.Value).Take(12).Select(k => $"{k.Key} ×{k.Value}")));
            sb.AppendLine("   замены предметов (доля советов, средняя цена, хуже на 2+): " + string.Join("; ", t.ItemCost.OrderByDescending(k => k.Value.N)
                .Select(k => $"{k.Key} {P(k.Value.N, t.Runs)} {k.Value.Sum / k.Value.N:+0.0;-0.0} {P(k.Value.Worse, k.Value.N)}")));
            sb.AppendLine("   " + string.Join("; ", t.Swaps.OrderByDescending(k => k.Value).Take(22).Select(k => $"{k.Key} {k.Value}")));
        }
        Paths.Write(sb);
        sb.AppendLine($"\nСТРАННОСТИ: {odd.Count}");
        foreach (var o in odd.Take(30)) sb.AppendLine("  " + o);
        foreach (var (role, list) in examples)
        {
            sb.AppendLine($"\n══ примеры: {role}");
            foreach (var e in list) sb.AppendLine("• " + e);
        }
        File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
        Console.WriteLine($"  прогон по драфтам: {outPath}");
    }
}
