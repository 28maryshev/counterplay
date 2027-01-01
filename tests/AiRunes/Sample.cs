using System.IO;
using System.Text;
using System.Text.Json;
using Counterplay;
using Microsoft.Data.Sqlite;

namespace Counterplay.Tests;

/// <summary>
/// Правила предметов и «руны по длине игры» — на матчах, где видно всё сразу
/// (таблица match_sample, pipeline/match_sample.py; выжимка — ops/pull-sample.sh).
/// Отдельный режим: CP_SAMPLE=база, CP_SWEEP=папка файлов связок, CP_SWEEP_OUT — отчёт.
///
/// Вопрос к предмету: правда ли он помогает БОЛЬШЕ, когда есть то, против чего
/// правило его ставит. Просто сравнить винрейт с ним и без него нельзя: предмет
/// бывает сильным всегда, а поздний докупают те, кто уже выигрывает. Поэтому
/// внутри одного чемпиона, роли, числа предметов и длины игры считаются две
/// разницы «с ответом − без ответа»: когда задача есть и когда её нет. Правило
/// подтверждает разница этих разниц.
///
/// CP_SAMPLE=synth — проверка самого счёта: исходы придуманы на настоящих
/// драфтах (CP_DRAFTS), и заложенные поправки счёт обязан найти, а там, где
/// ничего не заложено, — ничего не найти.
/// </summary>
internal static class Sample
{
    private static readonly string[] Roles = ["top", "jungle", "mid", "adc", "support"];
    private const int Width = 16, Storm = 8236;
    private const double PlantedNeed = 0.04, PlantedAlways = 0.03, PlantedLate = 0.05;

    private sealed record Player(int Champ, string Role, int[] Items, int[] Perks);

    /// Игры и победы: [условие][есть предмет или руна].
    private sealed class Cell { public readonly double[,] G = new double[2, 2], W = new double[2, 2]; }

    private sealed record Effect(double On, double Off, double Diff, double Err, double Games);

    public static void Run(RecommendationEngine engine, string db, string dir, string outPath)
    {
        var files = Directory.GetFiles(dir, "*-*.json").Select(f => RunesClient.Parse(File.ReadAllText(f)))
            .Where(s => s.Builds.Count > 0).ToDictionary(s => (s.ChampionId, s.Role));
        HashSet<string> Needs(ChampStats s, int[] foes, int[] mates)
        {
            (int, string)[] Team(int[] ids) => [.. ids.Select((c, i) => (c, Roles[i]))];
            var pic = DraftPicture.Build(s, foes[Array.IndexOf(Roles, s.Role)], Team(mates), Team(foes),
                                         engine.TierBucket, engine.Tempo, engine.LaneLead);
            return [.. BuildAdvisor.Adapt(s, s.Builds[0], foes, mates, id => engine.DamageShare(id), pic).Needs];
        }

        var synth = db == "synth";
        var items = new Dictionary<(string, int, string, int, int), Cell>();
        var runes = new Dictionary<(int, string, int, int), Dictionary<int, double[,]>>();
        var n = 0;
        foreach (var (minutes, win100, all) in synth ? Synth(files, Needs) : Read(db))
        {
            n++;
            int[] a = [.. all.Take(5).Select(p => p.Champ)], b = [.. all.Skip(5).Select(p => p.Champ)];
            var len = minutes < 25 ? 0 : minutes < 35 ? 1 : 2;
            for (var i = 0; i < 10; i++)
            {
                var p = all[i];
                var win = i < 5 == win100 ? 1 : 0;
                // Руна: ряд и главная те же, чтобы сравнивать выбор, а не сборки целиком.
                if (len != 1)
                    for (var k = 0; k < 4 && p.Perks[k] != 0; k++)
                    {
                        var key = (p.Champ, p.Role, k == 0 ? 0 : p.Perks[0], k);
                        var row = runes.TryGetValue(key, out var r) ? r : runes[key] = [];
                        var c = row.TryGetValue(p.Perks[k], out var x) ? x : row[p.Perks[k]] = new double[2, 2];
                        c[len / 2, 0]++;
                        c[len / 2, 1] += win;
                    }
                // Меньше трёх предметов — сборки ещё нет.
                if (p.Items.Length < 3 || !files.TryGetValue((p.Champ, p.Role), out var s)) continue;
                var needs = i < 5 ? Needs(s, b, a) : Needs(s, a, b);
                foreach (var kind in BuildAdvisor.Kinds)
                {
                    var key = (kind, p.Champ, p.Role, p.Items.Length, len);
                    var c = items.TryGetValue(key, out var x) ? x : items[key] = new Cell();
                    var (on, has) = (needs.Contains(kind) ? 1 : 0, p.Items.Any(id => BuildAdvisor.Solves(id, kind)) ? 1 : 0);
                    c.G[on, has]++;
                    c.W[on, has] += win;
                }
            }
        }

        var byKind = BuildAdvisor.Kinds.ToDictionary(k => k, k => Pool(items.Where(x => x.Key.Item1 == k).Select(x => x.Value)));
        var byRune = runes.SelectMany(r => r.Value.Keys.Select(p => (Perk: p, Cell: Against(r.Value, p))))
            .GroupBy(x => x.Perk).ToDictionary(g => g.Key, g => Pool(g.Select(x => x.Cell)));
        var sb = new StringBuilder($"матчей: {n}\n\nПРЕДМЕТЫ: ответ на задачу против прочих предметов чемпиона, % побед\n");
        string Line(string name, Effect e) =>
            $"  {name,-26} когда нужно {e.On,6:+0.00;-0.00}  не нужно {e.Off,6:+0.00;-0.00}  разница {e.Diff,6:+0.00;-0.00} ± {e.Err:0.00}  "
            + (e.Err <= 0 ? "нет данных" : Math.Abs(e.Diff) < 2 * e.Err ? "не видно" : e.Diff > 0 ? "ПОМОГАЕТ" : "МЕШАЕТ") + $"  (игр {e.Games:N0})";
        foreach (var (k, e) in byKind.OrderByDescending(x => x.Value.Diff)) sb.AppendLine(Line(k, e));
        sb.AppendLine("\nРУНЫ: против прочих в том же ряду, игры от 35 минут минус игры до 25, % побед\n  («когда нужно» — долгая игра, «не нужно» — короткая)");
        foreach (var (p, e) in byRune.Where(x => x.Value.Games >= 500 || synth).OrderByDescending(x => x.Value.Diff))
            sb.AppendLine(Line(RuneIcons.NameOf(p) is { Length: > 0 } name ? name : p.ToString(), e));
        File.WriteAllText(outPath, sb.ToString());
        Console.WriteLine(sb);
        if (!synth) return;

        var (armor, storm) = (byKind["armor"], byRune[Storm]);
        Program.Check($"заложено +{PlantedNeed:P0} брони против физического урона — найдено",
            armor.Diff > 2 * armor.Err && Math.Abs(armor.Diff - 100 * PlantedNeed) < 3 * armor.Err, $"{armor.Diff:0.00} ± {armor.Err:0.00}");
        var mr = byKind["mr"];
        Program.Check($"защита от магии просто сильная (+{PlantedAlways:P0} всегда) — правилу это не засчитано",
            Math.Abs(mr.Diff) < 3 * mr.Err && mr.Off > 1, $"{mr.Diff:0.00} ± {mr.Err:0.00}, без задачи {mr.Off:0.00}");
        Program.Check($"заложено +{PlantedLate:P0} Буре в долгой игре — найдено",
            storm.Diff > 2 * storm.Err && Math.Abs(storm.Diff - 100 * PlantedLate) < 3 * storm.Err, $"{storm.Diff:0.00} ± {storm.Err:0.00}");
    }

    /// Руна против всех прочих своего ряда: [долгая игра][эта руна].
    private static Cell Against(Dictionary<int, double[,]> row, int perk)
    {
        var c = new Cell();
        foreach (var (p, x) in row)
            for (var len = 0; len < 2; len++)
            {
                c.G[len, p == perk ? 1 : 0] += x[len, 0];
                c.W[len, p == perk ? 1 : 0] += x[len, 1];
            }
        return c;
    }

    /// Разница разниц внутри каждой ячейки, сложенная по точности. Ячейки, где
    /// чего-то из четырёх нет, ничего сказать не могут.
    private static Effect Pool(IEnumerable<Cell> cells)
    {
        double sw = 0, on = 0, off = 0, games = 0;
        foreach (var c in cells)
        {
            double Var(int i) => 0.25 / c.G[i, 0] + 0.25 / c.G[i, 1];
            double Gap(int i) => c.W[i, 1] / c.G[i, 1] - c.W[i, 0] / c.G[i, 0];
            if (c.G.Cast<double>().Min() < 1) continue;
            var w = 1 / (Var(0) + Var(1));
            (sw, on, off) = (sw + w, on + w * Gap(1), off + w * Gap(0));
            games += c.G[1, 1];
        }
        return sw == 0 ? new(0, 0, 0, 0, 0)
            : new(100 * on / sw, 100 * off / sw, 100 * (on - off) / sw, 100 / Math.Sqrt(sw), games);
    }

    private static IEnumerable<(int Minutes, bool Win100, Player[] All)> Read(string db)
    {
        using var con = new SqliteConnection($"Data Source={db};Mode=ReadOnly");
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT minutes, win_team, players FROM match_sample";
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            var raw = (byte[])rd[2];
            int At(int i) => raw[2 * i] | raw[2 * i + 1] << 8;
            yield return (rd.GetInt32(0), rd.GetInt32(1) == 100, [.. Enumerable.Range(0, 10).Select(i => new Player(
                At(i * Width), Roles[i % 5],
                [.. Enumerable.Range(1, 6).Select(k => At(i * Width + k)).Where(x => x != 0)],
                [.. Enumerable.Range(7, 6).Select(k => At(i * Width + k))]))]);
        }
    }

    private static IEnumerable<(int, bool, Player[])> Synth(Dictionary<(int, string), ChampStats> files,
                                                            Func<ChampStats, int[], int[], HashSet<string>> needs)
    {
        var rnd = new Random(7);
        using var con = new SqliteConnection($"Data Source={Environment.GetEnvironmentVariable("CP_DRAFTS")};Mode=ReadOnly");
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT slots FROM drafts LIMIT " + (Environment.GetEnvironmentVariable("CP_DRAFTS_N") ?? "60000");
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            using var doc = JsonDocument.Parse(rd.GetString(0));
            var slots = doc.RootElement.EnumerateArray().ToDictionary(
                x => (x.GetProperty("t").GetInt32(), x.GetProperty("r").GetString()!), x => x.GetProperty("c").GetInt32());
            if (slots.Count != 10) continue;
            int[] a = [.. Roles.Select(r => slots[(100, r)])], b = [.. Roles.Select(r => slots[(200, r)])];
            var minutes = rnd.Next(18, 45);
            var p100 = 0.5;
            var all = new Player[10];
            for (var i = 0; i < 10; i++)
            {
                var (c, role) = ((i < 5 ? a : b)[i % 5], Roles[i % 5]);
                all[i] = new(c, role, [], new int[6]);
                if (!files.TryGetValue((c, role), out var s)) continue;
                int[] bag = [.. s.Items.Take(14).OrderBy(_ => rnd.Next()).Take(4).Select(x => x.Id)];
                int[] perks = [s.Keystones[0].Keystone, rnd.Next(2) == 0 ? Storm : 8237, 0, 0, 0, 0];
                all[i] = new(c, role, bag, perks);
                var need = i < 5 ? needs(s, b, a) : needs(s, a, b);
                var gain = (need.Contains("armor") && bag.Any(x => BuildAdvisor.Solves(x, "armor")) ? PlantedNeed : 0)
                           + (bag.Any(x => BuildAdvisor.Solves(x, "mr")) ? PlantedAlways : 0)
                           + (minutes >= 35 && perks[1] == Storm ? PlantedLate : 0);
                p100 += i < 5 ? gain : -gain;
            }
            yield return (minutes, rnd.NextDouble() < p100, all);
        }
    }
}
