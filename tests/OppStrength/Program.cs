using System.Reflection;
using System.Text;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Сила соперника на живой линии — не часть контры.
///
/// Игрок из Discord (07.12.2026): против известного Блица редкий матчап
/// выглядит безопаснее частого. «Против оппонента» было (матчап − своя база) ×
/// g/(g + PAIR_CONF): сила соперника в патче сидит внутри разности и
/// усаживается к нулю вместе с контрой — у частой пары остаётся весь минус за
/// силу Блица, у редкой почти ничего. Вслепую (BlindMath.ExpectedWr) и в
/// калибровке (pipeline/calibrate.py) сила соперника вычитается, а на живой
/// линии — нет. Теперь — матчап минус ожидание пары по шансам из обеих баз.
///
/// Проверяется на живой базе (только чтение), мид против известного мида:
/// (1) число на карточке — ровно (матчап − ожидание по шансам) × доверие;
/// (2) у самого сильного и самого слабого мида средняя контра по кандидатам
///     почти одна: сила соперника её не сдвигает (было — на его силу ×
///     среднее доверие);
/// (3) подсветка врага при наведении (VersusDelta) — то же число.
/// </summary>
internal static class Program
{
    private static int _fails;

    private static readonly Type E = typeof(RecommendationEngine);
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;

    [STAThread]
    private static int Main()
    {
        TestRoot.Use("OppStrength");   // своя папка вместо папки игрока — до всего остального
        Console.OutputEncoding = Encoding.UTF8;
        Log.FileDisabled = true;
        Loc.SetLanguage("ru");
        DataDragon.LoadFromCache("ru_RU");

        var dbPath = RecommendationEngine.FindDb();
        if (dbPath is null) { Console.WriteLine("базы нет — проверять нечего"); return 1; }
        using var engine = RecommendationEngine.Create(dbPath, "emerald");
        Console.WriteLine($"бакет {engine.TierBucket}, патчи {engine.PatchDisplay}\n");

        double C(string name) => Convert.ToDouble(E.GetField(name, Any)!.GetValue(null));
        double Dl(double g, double w, double k) => (double)E.GetMethod("Delta", Any)!.Invoke(null, [g, w, k])!;
        (double G, double W) Raw(string m, params object[] a)
        {
            var t = ((double, double))E.GetMethod(m, Any)!.Invoke(engine, a)!;
            return (t.Item1, t.Item2);
        }
        double Base(int id, string role) { var (g, w) = Raw("RawBase", id, role); return g > 0 ? Dl(g, w, C("K")) : 0; }

        // Самый сильный и самый слабый мид из тех, кого правда берут (≥ 2% пиков).
        var picks = engine.PickRates("mid");
        var regular = picks.Where(kv => kv.Value >= 2.0).Select(kv => kv.Key).ToList();
        var strong = regular.MaxBy(id => Base(id, "mid"));
        var weak   = regular.MinBy(id => Base(id, "mid"));
        Console.WriteLine($"  сильный мид: {DataDragon.Name(strong)} {Base(strong, "mid"):+0.00;-0.00} пп, "
                          + $"слабый: {DataDragon.Name(weak)} {Base(weak, "mid"):+0.00;-0.00} пп");

        double Mean(int opp, out List<string> wrong)
        {
            var recs = engine.Recommend(Draft(opp), 400).Where(r => !r.Blind).ToList();
            wrong = [];
            foreach (var r in recs)
            {
                var my = Base(r.ChampionId, "mid");
                var (g, w) = Raw("RawMatchup", r.ChampionId, "mid", opp);
                var expect = (BlindMath.ExpectedWr(0.5 + my / 100, 0.5 + Base(opp, "mid") / 100) - 0.5) * 100;
                var want = g > 0 ? (Dl(g, w, C("K_PAIR")) - expect) * (g / (g + C("PAIR_CONF"))) : 0.0;
                if (Math.Abs(r.DirectDelta - want) > 1e-9)
                    wrong.Add($"{DataDragon.Name(r.ChampionId)} {r.DirectDelta:+0.000;-0.000} ≠ {want:+0.000;-0.000}");
                var hover = engine.VersusDelta(r.ChampionId, "mid", opp, "mid");
                if (Math.Abs(hover - r.DirectDelta) > 1e-9)
                    wrong.Add($"{DataDragon.Name(r.ChampionId)}: подсветка {hover:+0.000;-0.000}, карточка {r.DirectDelta:+0.000;-0.000}");
            }
            return recs.Count > 0 ? recs.Average(r => r.DirectDelta) : double.NaN;
        }

        var ms = Mean(strong, out var ws);
        var mw = Mean(weak, out var ww);
        Check($"против {DataDragon.Name(strong)}: на карточке и в подсветке — матчап минус ожидание по шансам",
              ws.Count == 0, ws.Count == 0 ? "да" : string.Join(", ", ws.Take(3)));
        Check($"против {DataDragon.Name(weak)}: так же", ww.Count == 0, ww.Count == 0 ? "да" : string.Join(", ", ww.Take(3)));
        Console.WriteLine($"  средняя контра кандидатов: против {DataDragon.Name(strong)} {ms:+0.00;-0.00}, "
                          + $"против {DataDragon.Name(weak)} {mw:+0.00;-0.00}");
        Check("сила соперника не сдвигает контру: средние почти одни", Math.Abs(ms - mw) < 0.4,
              $"разница {ms - mw:+0.00;-0.00} пп (сила соперников разнится на {Base(strong, "mid") - Base(weak, "mid"):F2})");

        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: контра на живой линии без силы соперника"
                                      : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    private static DraftState Draft(int opp)
    {
        var me = new DraftPlayer(0, 0, 0, "middle", true);
        var foe = new DraftPlayer(5, opp, 0, "middle", false);
        return new DraftState(
            MyTeam: [me], TheirTeam: [foe], MyTeamBans: [], TheirTeamBans: [],
            Me: me, MyPosition: "middle", DirectOpponent: foe,
            ExposedToCounter: true, InBanPhase: false, Bench: [], IsAram: false,
            MyPickActionId: -1, MyPickInProgress: false, ActiveCells: [],
            FirstPickCell: -1, MyBanActionId: -1, MyBanInProgress: false);
    }

    private static void Check(string what, bool ok, string detail)
    {
        Console.WriteLine($"  [{(ok ? "ок" : "ПЛОХО")}] {what}  — {detail}");
        if (!ok) _fails++;
    }
}
