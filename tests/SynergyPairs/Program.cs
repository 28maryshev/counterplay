using System.Reflection;
using System.Text;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Синергия по парам ролей — напарник по линии весит больше прочих.
///
/// Игрок из Discord (07.12.2026): синергия саппорта со стрелком должна весить
/// больше, чем с топом. Движок клал синергию в счёт одним пулом со всеми
/// союзниками и одним весом W_SYNERGY: пункт синергии со стрелком у саппорта
/// стоил столько же, сколько с топом. Замер по исходам (pipeline/calibrate.py
/// --synergy, изумруд 16.23) подтвердил игрока: у пары АДК+саппорт пункт
/// синергии — 0,52 пп победы, у прочих девяти пар вместе 0,11. Владелец:
/// «подтвердится — веса по парам ролей, как у контр».
///
/// Проверяется на живой базе (только чтение), у врагов пусто, у меня один
/// союзник с выбранным чемпионом. Для каждой пары ролей (моя, его) — наклон
/// «очки синергии в счёте» по «показанной синергии» через кандидатов (прямая
/// со свободным сдвигом: в счёте дельта пары чистая, без силы союзника, а
/// показанная её содержит — это одинаковый сдвиг всем кандидатам):
/// (1) у саппорта союзник-АДК весит минимум втрое больше любого другого,
///     у АДК саппорт — минимум вдвое (на старой схеме все наклоны равны);
/// (2) каждый наклон — вес пары из движка (SynWeight) × громкость синергии
///     без врагов (1,5 / 1,2) с точностью до разницы сглаживаний пула и пары
///     (0,9–1,25); у пары с весом 0 очков нет.
/// </summary>
internal static class Program
{
    private static int _fails;

    // Типичный чемпион на каждую роль — союзник в сцене.
    private static readonly (string Db, string Lcu, int Champ)[] Seats =
    [
        ("top", "top", 122),        // Дариус
        ("jungle", "jungle", 64),   // Ли Син
        ("mid", "middle", 103),     // Ари
        ("adc", "bottom", 222),     // Джинкс
        ("support", "utility", 412) // Треш
    ];

    private const double LOUD = 1.5 / 1.2;   // W_SYN_MAX / W_SYNERGY: врагов нет

    [STAThread]
    private static int Main()
    {
        TestRoot.Use("SynergyPairs");   // своя папка вместо папки игрока — до всего остального
        Console.OutputEncoding = Encoding.UTF8;
        Log.FileDisabled = true;
        Loc.SetLanguage("ru");
        DataDragon.LoadFromCache("ru_RU");

        var dbPath = RecommendationEngine.FindDb();
        if (dbPath is null) { Console.WriteLine("базы нет — проверять нечего"); return 1; }
        using var engine = RecommendationEngine.Create(dbPath, "emerald");
        Console.WriteLine($"бакет {engine.TierBucket}, патчи {engine.PatchDisplay}\n");

        var synWeight = typeof(RecommendationEngine)
            .GetMethod("SynWeight", BindingFlags.NonPublic | BindingFlags.Static)!;
        double W(string a, string b) => (double)synWeight.Invoke(null, [a, b])!;

        var ratio = new Dictionary<(string Me, string Ally), double>();
        foreach (var me in Seats)
        {
            var line = new List<string>();
            foreach (var ally in Seats)
            {
                if (ally.Db == me.Db) continue;
                var r = Slope(engine, me.Lcu, ally.Lcu, ally.Champ, out var n);
                ratio[(me.Db, ally.Db)] = r;
                line.Add($"{ally.Db} {r:F2} (вес {LOUD * W(me.Db, ally.Db):F2}, {n})");
            }
            Console.WriteLine($"  я {me.Db,-8}: {string.Join("  ", line)}");
        }
        Console.WriteLine();

        // ── 1. Напарник по линии весит больше ──────────────────────────────
        var supOthers = Seats.Where(s => s.Db is not ("support" or "adc")).Select(s => ratio[("support", s.Db)]).ToList();
        Check("у саппорта пункт синергии со стрелком минимум втрое дороже, чем с любым другим",
              supOthers.All(o => ratio[("support", "adc")] >= 3 * Math.Max(o, 0.01)),
              $"АДК {ratio[("support", "adc")]:F2}, прочие {string.Join(", ", supOthers.Select(o => o.ToString("F2")))}");
        var adcOthers = Seats.Where(s => s.Db is not ("support" or "adc")).Select(s => ratio[("adc", s.Db)]).ToList();
        Check("у стрелка пункт синергии с саппортом минимум вдвое дороже, чем с любым другим",
              adcOthers.All(o => ratio[("adc", "support")] >= 2 * Math.Max(o, 0.01)),
              $"саппорт {ratio[("adc", "support")]:F2}, прочие {string.Join(", ", adcOthers.Select(o => o.ToString("F2")))}");

        // ── 2. Каждая пара — своим весом ────────────────────────────────────
        var off = new List<string>();
        foreach (var ((me, ally), r) in ratio)
        {
            var want = LOUD * W(me, ally);
            var ok = want == 0 ? Math.Abs(r) < 0.01 : r / want is >= 0.9 and <= 1.25;
            if (!ok) off.Add($"{me}+{ally} {r:F2} при весе {want:F2}");
        }
        Check("очки синергии каждой пары — её вес (SynWeight) × громкость", off.Count == 0,
              off.Count == 0 ? $"да, {ratio.Count} пар" : string.Join("; ", off));

        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: синергия — по парам ролей"
                                      : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    /// Наклон прямой «очки синергии» по «показанная синергия» (наименьшие
    /// квадраты со сдвигом) через кандидатов, у которых есть совместные игры.
    private static double Slope(RecommendationEngine engine, string myPos, string allyPos, int allyChamp, out int n)
    {
        var me = new DraftPlayer(0, 0, 0, myPos, true);
        var ally = new DraftPlayer(1, allyChamp, 0, allyPos, false);
        var draft = new DraftState(
            MyTeam: [me, ally], TheirTeam: [], MyTeamBans: [], TheirTeamBans: [],
            Me: me, MyPosition: myPos, DirectOpponent: null,
            ExposedToCounter: true, InBanPhase: false, Bench: [], IsAram: false,
            MyPickActionId: -1, MyPickInProgress: false, ActiveCells: [],
            FirstPickCell: -1, MyBanActionId: -1, MyBanInProgress: false);

        var pts = engine.Recommend(draft, 400)
            .Where(r => r.SynergyDelta != 0)
            .Select(r => (X: r.SynergyDelta, Y: Part(r, "synergy"))).ToList();
        n = pts.Count;
        if (n < 5) return double.NaN;
        var mx = pts.Average(p => p.X);
        var my = pts.Average(p => p.Y);
        return pts.Sum(p => (p.X - mx) * (p.Y - my)) / pts.Sum(p => (p.X - mx) * (p.X - mx));
    }

    private static double Part(Recommendation r, string key) =>
        (r.Facts?.Parts ?? []).Where(x => x.Key == key).Sum(x => x.Points);

    private static void Check(string what, bool ok, string detail)
    {
        Console.WriteLine($"  [{(ok ? "ок" : "ПЛОХО")}] {what}  — {detail}");
        if (!ok) _fails++;
    }
}
