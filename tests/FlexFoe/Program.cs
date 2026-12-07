using System.Text;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Флекс-враг при скрытых ролях — соперник по линии с шансом своей роли.
///
/// Игрок из Discord (07.12.2026): в соло/дуо роли врагов скрыты, враг взял
/// Люкс — а она и мид, и саппорт. Движок назначал её соперником мидера
/// целиком (враг с наибольшей долей моей роли, InferDirectOpponent; окно так
/// же раскладывало роли врагов и отдавало движку как настоящие), и весь список
/// строился «против Люкс», хотя в половине игр она на саппорте. Владелец:
/// смешивать по вероятности роли, без двух веток в окне — «против Люкс» с
/// весом её доли на моей роли, остальное как вслепую.
///
/// Проверяется на живой базе (только чтение), я на миде, у врагов одна Люкс:
/// (1) роль скрыта — слагаемые линии и прочих врагов у каждого кандидата ровно
///     P × «Люкс точно мид» + (1 − P) × «Люкс точно саппорт» (тогда мой
///     соперник ещё не выбран — вслепую), P — шанс Люкс на миде по долям её
///     ролей;
/// (2) роль угадана окном (RoleGuessed) — то же, что скрытая;
/// (3) соперник на карточке — Люкс (самый вероятный), а не ноль.
/// </summary>
internal static class Program
{
    private static int _fails;

    private const int Lux = 99;
    private static readonly string[] Roles = ["top", "jungle", "mid", "adc", "support"];

    [STAThread]
    private static int Main()
    {
        TestRoot.Use("FlexFoe");   // своя папка вместо папки игрока — до всего остального
        Console.OutputEncoding = Encoding.UTF8;
        Log.FileDisabled = true;
        Loc.SetLanguage("ru");
        DataDragon.LoadFromCache("ru_RU");

        var dbPath = RecommendationEngine.FindDb();
        if (dbPath is null) { Console.WriteLine("базы нет — проверять нечего"); return 1; }
        using var engine = RecommendationEngine.Create(dbPath, "emerald");
        Console.WriteLine($"бакет {engine.TierBucket}, патчи {engine.PatchDisplay}\n");

        // Шанс Люкс на миде: одна враг с неизвестной ролью — её доля мида
        // среди всех ролей (нулевая доля — не запрет, а 0,005, как у раскладки).
        var shares = Roles.ToDictionary(r => r, r => Math.Max(engine.RoleShare(Lux, r), 0.005));
        var p = shares["mid"] / shares.Values.Sum();
        Console.WriteLine($"  Люкс: {string.Join(", ", Roles.Select(r => $"{r} {engine.RoleShare(Lux, r):P0}"))}; "
                          + $"шанс на миде {p:P1}");
        Check("Люкс — правда флекс (мид от 25 до 85%)", p is > 0.25 and < 0.85, $"{p:P1}");

        var onMid = Cards(engine, Draft("middle"));
        var onSup = Cards(engine, Draft("utility"));
        var hidden = Cards(engine, Draft(""));

        // ── 1. Роль скрыта: смесь по шансу ─────────────────────────────────
        var wrong = new List<string>();
        foreach (var (id, h) in hidden)
        {
            if (!onMid.TryGetValue(id, out var m) || !onSup.TryGetValue(id, out var s)) continue;
            foreach (var key in new[] { "lane", "cross", "other" })
            {
                var want = p * Part(m, key) + (1 - p) * Part(s, key);
                if (Math.Abs(Part(h, key) - want) > 1e-6)
                    wrong.Add($"{DataDragon.Name(id)} {key} {Part(h, key):+0.000;-0.000} ≠ {want:+0.000;-0.000} "
                              + $"(мид {Part(m, key):+0.000;-0.000}, саппорт {Part(s, key):+0.000;-0.000})");
            }
        }
        Check("роль скрыта: линия и прочие враги — P × «Люкс на миде» + (1 − P) × «Люкс на саппорте»",
              wrong.Count == 0 && hidden.Count >= 20,
              wrong.Count == 0 ? $"да, {hidden.Count} кандидатов" : $"{wrong.Count} расходятся: {string.Join("; ", wrong.Take(3))}");

        // ── 2. Роль угадана окном: то же, что скрытая ──────────────────────
        var guessed = Cards(engine, Draft("middle", guessed: true));
        var diff = hidden.Keys.Where(id => !guessed.TryGetValue(id, out var g)
                                           || Math.Abs(g.Score - hidden[id].Score) > 1e-9).ToList();
        Check("роль угадана окном (Люкс поставлена на мид для показа) — счёт как при скрытой",
              diff.Count == 0 && guessed.Count == hidden.Count,
              diff.Count == 0 ? "да" : string.Join(", ", diff.Take(3).Select(id =>
                  $"{DataDragon.Name(id)} {(guessed.TryGetValue(id, out var g) ? g.Score : double.NaN):F3} ≠ {hidden[id].Score:F3}")));

        // ── 3. Соперник на карточке ─────────────────────────────────────────
        var shownOpp = hidden.Values.Select(r => r.Facts!.LaneOppId).Distinct().ToList();
        Check("на карточке соперник — Люкс", shownOpp.SequenceEqual([Lux]),
              string.Join(", ", shownOpp.Select(DataDragon.Name)));

        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: флекс-враг — по шансу своей роли"
                                      : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    private static double Part(Recommendation r, string key) =>
        (r.Facts?.Parts ?? []).Where(x => x.Key == key).Sum(x => x.Points);

    private static Dictionary<int, Recommendation> Cards(RecommendationEngine engine, DraftState draft) =>
        engine.Recommend(draft, 400).ToDictionary(r => r.ChampionId);

    private static DraftState Draft(string luxPos, bool guessed = false)
    {
        var me = new DraftPlayer(0, 0, 0, "middle", true);
        var lux = new DraftPlayer(5, Lux, 0, luxPos, false, RoleGuessed: guessed);
        return new DraftState(
            MyTeam: [me], TheirTeam: [lux], MyTeamBans: [], TheirTeamBans: [],
            Me: me, MyPosition: "middle", DirectOpponent: luxPos == "middle" ? lux : null,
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
