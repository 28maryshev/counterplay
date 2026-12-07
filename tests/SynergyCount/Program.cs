using System.Globalization;
using System.Text;
using Counterplay;
using Microsoft.Data.Sqlite;

namespace Counterplay.Tests;

/// <summary>
/// Синергия пары считается по одной строке базы.
///
/// Игрок из Discord (07.12.2026): у Браума с Люцианом 2776 игр, а движок видит
/// 5552. Сборщик пишет пару дважды — каждый участник со своими союзниками, —
/// и строки зеркальные: (Браум, саппорт, Люциан, АДК) и (Люциан, АДК, Браум,
/// саппорт) с одними и теми же играми и победами. Запросы движка складывали
/// обе половины (`UNION ALL`), и синергия выглядела вдвое надёжнее, чем есть:
/// сглаживание и доверие по объёму считались по удвоенным играм.
///
/// Проверяется: (1) в базе правда зеркало — иначе одна строка была бы не всей
/// парой; (2) игры пары у движка равны одной строке — по ролям и без ролей.
/// </summary>
internal static class Program
{
    private static int _fails;

    [STAThread]
    private static int Main()
    {
        TestRoot.Use("SynergyCount");   // своя папка вместо папки игрока — до всего остального
        Console.OutputEncoding = Encoding.UTF8;
        Log.FileDisabled = true;
        Loc.SetLanguage("ru");
        DataDragon.LoadFromCache("ru_RU");

        var dbPath = RecommendationEngine.FindDb();
        if (dbPath is null) { Console.WriteLine("базы нет — проверять нечего"); return 1; }
        using var engine = RecommendationEngine.Create(dbPath, "emerald");
        var patches = engine.PatchDisplay.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var bucket = engine.TierBucket;
        Console.WriteLine($"бакет {bucket}, патчи {engine.PatchDisplay}\n");

        using var db = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly");
        db.Open();
        string In = string.Join(",", patches.Select(p => $"'{p}'"));
        // Вес патча — тот же, что у движка (PW): свежий 1,0, прошлый 0,6, прочие 0,3.
        string Pw = $"CASE patch WHEN '{patches[0]}' THEN 1.0 WHEN '{patches.ElementAtOrDefault(1)}' THEN 0.6 ELSE 0.3 END";

        // ── 1. Пара записана дважды, зеркально ─────────────────────────────
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = $@"
                SELECT COUNT(*), SUM(CASE WHEN b.games = a.games AND b.wins = a.wins THEN 1 ELSE 0 END)
                FROM synergy a LEFT JOIN synergy b
                  ON b.champion_id = a.ally_id AND b.role = a.ally_role AND b.ally_id = a.champion_id
                 AND b.ally_role = a.role AND b.tier_bucket = a.tier_bucket AND b.patch = a.patch
                WHERE a.tier_bucket = '{bucket}' AND a.patch IN ({In})";
            using var rd = cmd.ExecuteReader();
            rd.Read();
            long rows = rd.GetInt64(0), mirrored = rd.IsDBNull(1) ? 0 : rd.GetInt64(1);
            Check("в базе у каждой строки синергии есть зеркальная", rows > 0 && rows == mirrored,
                  $"{mirrored} из {rows}");
        }

        // ── 2. Игры пары у движка — одна строка ─────────────────────────────
        double Single(int m, string? mr, int f, string? fr)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = $@"
                SELECT COALESCE(SUM(games * {Pw}), 0) FROM synergy
                WHERE champion_id = {m} AND ally_id = {f}
                  {(mr is null ? "" : $"AND role = '{mr}'")} {(fr is null ? "" : $"AND ally_role = '{fr}'")}
                  AND tier_bucket = '{bucket}' AND patch IN ({In})";
            return Convert.ToDouble(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        const int Braum = 201, Lucian = 236;
        {
            var want = Single(Braum, "support", Lucian, "adc");
            var got = engine.PairStats(Braum, "support", Lucian, "adc").Games;
            Check("Браум + Люциан по ролям: игр столько, сколько в одной строке",
                  want > 0 && Math.Abs(got - want) <= 1, $"движок {got}, строка {want:F0}");
            var wantAny = Single(Braum, null, Lucian, null);
            var gotAny = engine.PairStats(Braum, null, Lucian, null).Games;
            Check("   без ролей — тоже одна строка на каждую пару ролей",
                  wantAny > 0 && Math.Abs(gotAny - wantAny) <= 1, $"движок {gotAny}, строки {wantAny:F0}");
        }

        // Самые частые пары саппорт + АДК: правило, а не один случай.
        var top = new List<(int S, int A)>();
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = $@"
                SELECT champion_id, ally_id FROM synergy
                WHERE role = 'support' AND ally_role = 'adc' AND tier_bucket = '{bucket}' AND patch IN ({In})
                GROUP BY champion_id, ally_id ORDER BY SUM(games) DESC LIMIT 20";
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) top.Add((rd.GetInt32(0), rd.GetInt32(1)));
        }
        var off = top.Where(p => Math.Abs(engine.PairStats(p.S, "support", p.A, "adc").Games
                                          - Single(p.S, "support", p.A, "adc")) > 1)
                     .Select(p => $"{DataDragon.Name(p.S)} + {DataDragon.Name(p.A)}").ToList();
        Check($"   у {top.Count} самых частых пар саппорт + АДК — так же", top.Count > 0 && off.Count == 0,
              off.Count == 0 ? "да" : string.Join(", ", off.Take(5)));

        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: синергия пары — по одной строке базы"
                                      : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    private static void Check(string what, bool ok, string detail)
    {
        Console.WriteLine($"  [{(ok ? "ок" : "ПЛОХО")}] {what}  — {detail}");
        if (!ok) _fails++;
    }
}
