using System.Text;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Личный винрейт — по играм на этой роли, наигранность — по всем.
///
/// Игрок из Discord (07.12.2026): Маокай-саппорт получал прибавку «у тебя на
/// нём идёт» за победы в лесу. Личный винрейт считался по чемпиону на всех
/// ролях, хотя на другой линии это другая игра. Владелец: личный — по роли,
/// наигранность (владение чемпионом) — общая.
///
/// Подменная история песочницы (PreviewGames, у каждой игры моя роль): Маокай
/// в лесу 22–3, на саппорте 4–16; по всем ролям это 58%, «идёт». Проверяется:
/// на саппорте личное в минусе и значок «не идёт» с 20% на 20 играх; в лесу —
/// в плюсе с 88% на 25; наигранность на обеих ролях одна и та же.
/// База матчей — настоящая, только чтение.
/// </summary>
internal static class Program
{
    private static int _fails;

    private const int Maokai = 57;

    [STAThread]
    private static int Main()
    {
        TestRoot.Use("PersonalRole");   // своя папка вместо папки игрока — до всего остального
        Console.OutputEncoding = Encoding.UTF8;
        Log.FileDisabled = true;
        Loc.SetLanguage("ru");
        DataDragon.LoadFromCache("ru_RU");

        var dbPath = RecommendationEngine.FindDb();
        if (dbPath is null) { Console.WriteLine("базы нет — проверять нечего"); return 1; }
        using var engine = RecommendationEngine.Create(dbPath, "emerald");

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var games = new List<SessionTracker.PreviewGame>();
        void Add(string role, int n, int wins)
        {
            for (int i = 0; i < n; i++)
                games.Add(new SessionTracker.PreviewGame($"p{games.Count}", "союзник", "solo", Maokai, 0, role, "",
                                                         now - (games.Count + 1) * 3 * 3600, i < wins));
        }
        Add("jungle", 25, 22);
        Add("support", 20, 4);
        SessionTracker.PreviewGames = games;
        try
        {
            var sup = Card(engine, "utility");
            var jg  = Card(engine, "jungle");
            Console.WriteLine($"  саппорт: личное {sup.Personal:+0.00;-0.00}, наигранность {sup.Comfort:F2}, значки: {Icons(sup)}");
            Console.WriteLine($"  лес:     личное {jg.Personal:+0.00;-0.00}, наигранность {jg.Comfort:F2}, значки: {Icons(jg)}\n");

            Check("на саппорте личное в минусе: победы в лесу не в счёт", sup.Personal < 0, $"{sup.Personal:+0.00;-0.00}");
            Check("   значок «не идёт» — 20% на 20 играх",
                  sup.Icons.Any(i => i.Kind == "personalDown" && i.Tip.Contains("20%") && i.Tip.Contains("20 ")), Icons(sup));
            Check("в лесу личное в плюсе", jg.Personal > 0, $"{jg.Personal:+0.00;-0.00}");
            Check("   значок «идёт» — 88% на 25 играх",
                  jg.Icons.Any(i => i.Kind == "personalUp" && i.Tip.Contains("88%") && i.Tip.Contains("25 ")), Icons(jg));
            Check("   строка карточки «твой винрейт» — те же 88% на 25",
                  jg.Reasons.Any(s => s.Contains("88%") && s.Contains("25 ")), string.Join(" | ", jg.Reasons));
            Check("наигранность на обеих ролях одна: владение чемпионом общее",
                  Math.Abs(sup.Comfort - jg.Comfort) < 1e-9 && sup.Comfort > 0, $"{sup.Comfort:F2} и {jg.Comfort:F2}");
        }
        finally { SessionTracker.PreviewGames = null; }

        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: личный винрейт по роли, наигранность общая"
                                      : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    private sealed record Seen(double Personal, double Comfort, IReadOnlyList<PickIcon> Icons, IReadOnlyList<string> Reasons);

    private static Seen Card(RecommendationEngine engine, string pos)
    {
        var r = engine.Recommend(Draft(pos), 1, [Maokai]).Single();
        return new Seen(r.Facts!.Personal, r.Facts.Comfort, r.Badges?.Icons ?? [], [.. r.Reasons]);
    }

    private static string Icons(Seen s) =>
        string.Join("; ", s.Icons.Where(i => i.Kind.StartsWith("personal")).Select(i => $"{i.Kind}: {i.Tip}"));

    private static DraftState Draft(string pos)
    {
        var me = new DraftPlayer(0, 0, 0, pos, true);
        return new DraftState(
            MyTeam: [me], TheirTeam: [], MyTeamBans: [], TheirTeamBans: [],
            Me: me, MyPosition: pos, DirectOpponent: null,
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
