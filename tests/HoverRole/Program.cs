using System.Text;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Роль наведённого союзником чемпиона в банах.
///
/// Игрок из Discord (07.12.2026): мид когда-то навёл Браума — и баны стали
/// защищать Браума как мидера: роль наведённого бралась по позиции игрока.
/// Браума на миде почти не берут; скорее всего, игрок показывал саппорта или
/// думал о размене. Владелец: такой чемпион — на его обычной роли, историю
/// наведений и её вес не трогаем.
///
/// Проверяется на живой базе (только чтение), фаза банов, я на топе:
/// (1) Браум, наведённый мидом раньше, — те же баны с теми же очками, что
///     Браум, наведённый саппортом; (2) так же, когда мид наводит его прямо
///     сейчас; (3) флекс-чемпион, которого правда берут и в миде, и на
///     саппорте, остаётся на позиции наведшего: у мида и у саппорта баны
///     разные.
/// </summary>
internal static class Program
{
    private static int _fails;

    private const int Braum = 201;
    private const int MidCell = 2, SupCell = 4;

    [STAThread]
    private static int Main()
    {
        TestRoot.Use("HoverRole");   // своя папка вместо папки игрока — до всего остального
        Console.OutputEncoding = Encoding.UTF8;
        Log.FileDisabled = true;
        Loc.SetLanguage("ru");
        DataDragon.LoadFromCache("ru_RU");

        var dbPath = RecommendationEngine.FindDb();
        if (dbPath is null) { Console.WriteLine("базы нет — проверять нечего"); return 1; }
        using var engine = RecommendationEngine.Create(dbPath, "emerald");
        Console.WriteLine($"бакет {engine.TierBucket}, патчи {engine.PatchDisplay}\n");

        var midPick = engine.PickRates("mid").GetValueOrDefault(Braum);
        Check("Браума на миде почти не берут — есть что проверять", midPick < 0.5, $"{midPick:F2}% пиков мида");

        // ── 1. История наведений ────────────────────────────────────────────
        var byMid = Bans(engine, Draft(), new() { [MidCell] = [Braum] });
        var bySup = Bans(engine, Draft(), new() { [SupCell] = [Braum] });
        Console.WriteLine($"  Браум у мида:     {Show(byMid)}");
        Console.WriteLine($"  Браум у саппорта: {Show(bySup)}");
        Check("Браум, наведённый мидом раньше, — защищается как саппорт", Same(byMid, bySup), Diff(byMid, bySup));

        // ── 2. Наведение прямо сейчас ───────────────────────────────────────
        var nowMid = Bans(engine, Draft(midHover: Braum), null);
        var nowSup = Bans(engine, Draft(supHover: Braum), null);
        Check("и когда мид наводит его прямо сейчас", Same(nowMid, nowSup), Diff(nowMid, nowSup));

        // ── 3. Флекс на своей линии остаётся на позиции ─────────────────────
        var mid = engine.PickRates("mid");
        var sup = engine.PickRates("support");
        var flex = mid.Keys.Where(id => mid[id] >= 1.0 && sup.GetValueOrDefault(id) >= 1.0)
                      .OrderByDescending(id => Math.Min(mid[id], sup[id])).FirstOrDefault();
        if (flex == 0) Check("в базе есть флекс мид + саппорт", false, "нет");
        else
        {
            var fMid = Bans(engine, Draft(), new() { [MidCell] = [flex] });
            var fSup = Bans(engine, Draft(), new() { [SupCell] = [flex] });
            Console.WriteLine($"\n  {DataDragon.Name(flex)} (мид {mid[flex]:F1}%, саппорт {sup[flex]:F1}%):");
            Console.WriteLine($"    у мида:     {Show(fMid)}");
            Console.WriteLine($"    у саппорта: {Show(fSup)}");
            Check($"флекс {DataDragon.Name(flex)} у мида — мидер, у саппорта — саппорт", !Same(fMid, fSup), Diff(fMid, fSup));
        }

        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: наведённый не на своей линии защищается на своей обычной роли"
                                      : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    private static List<BanRec> Bans(RecommendationEngine e, DraftState s, Dictionary<int, HashSet<int>>? hist) =>
        [.. e.RecommendBans(s, hist, 10)];

    private static bool Same(List<BanRec> a, List<BanRec> b) =>
        a.Count == b.Count && a.Zip(b).All(x => x.First.ChampionId == x.Second.ChampionId
                                                && Math.Abs(x.First.Score - x.Second.Score) < 1e-9);

    private static string Diff(List<BanRec> a, List<BanRec> b) =>
        Same(a, b) ? "одинаково" : $"{Show(a)}  |  {Show(b)}";

    private static string Show(List<BanRec> r) =>
        string.Join(", ", r.Take(5).Select(x => $"{DataDragon.Name(x.ChampionId)} {x.Score:F2}"));

    private static DraftState Draft(int midHover = 0, int supHover = 0)
    {
        var me = new DraftPlayer(0, 0, 0, "top", true);
        List<DraftPlayer> mine =
        [
            me,
            new DraftPlayer(1, 0, 0, "jungle", false),
            new DraftPlayer(MidCell, 0, midHover, "middle", false),
            new DraftPlayer(3, 0, 0, "bottom", false),
            new DraftPlayer(SupCell, 0, supHover, "utility", false),
        ];
        return new DraftState(
            MyTeam: mine, TheirTeam: [], MyTeamBans: [], TheirTeamBans: [],
            Me: me, MyPosition: "top", DirectOpponent: null,
            ExposedToCounter: true, InBanPhase: true, Bench: [], IsAram: false,
            MyPickActionId: -1, MyPickInProgress: false, ActiveCells: [],
            FirstPickCell: -1, MyBanActionId: -1, MyBanInProgress: true);
    }

    private static void Check(string what, bool ok, string detail)
    {
        Console.WriteLine($"  [{(ok ? "ок" : "ПЛОХО")}] {what}  — {detail}");
        if (!ok) _fails++;
    }
}
