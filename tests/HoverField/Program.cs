using System.Text;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Наведённый союзником чемпион в поле соперника вслепую.
///
/// Игрок из Discord (07.12.2026): мид навёл Люкс — и риск Сенны на саппорте
/// упал с 34% до 21%, как будто Люкс уже взята или забанена. Наведение — ещё
/// не выбор: союзник может передумать, и соперник Люкс возьмёт. В синергии
/// наведённый с 22.11 весит долю (HOVER_TRUST), а поле соперника вслепую
/// убирало его целиком.
///
/// Проверяется на живой базе (только чтение): саппорт пикает первым, врагов
/// нет. Берётся саппорт, которому Люкс в поле соперника важнее всех (данные
/// меняются, имя не годится). Его «против оппонента» вслепую при наведённой
/// Люкс — между «Люкс свободна» и «Люкс взята», при взятой — как при взятой,
/// а в свой ход союзника (наведённый стоит в ChampionId) — как при наведении.
/// Самому игроку Люкс не советуется ни при наведении, ни при взятии.
/// </summary>
internal static class Program
{
    private static int _fails;

    private const int Lux = 99;

    [STAThread]
    private static int Main()
    {
        TestRoot.Use("HoverField");   // своя папка вместо папки игрока — до всего остального
        Console.OutputEncoding = Encoding.UTF8;
        Log.FileDisabled = true;
        Loc.SetLanguage("ru");
        DataDragon.LoadFromCache("ru_RU");

        var dbPath = RecommendationEngine.FindDb();
        if (dbPath is null) { Console.WriteLine("базы нет — проверять нечего"); return 1; }
        using var engine = RecommendationEngine.Create(dbPath, "emerald");
        Console.WriteLine($"бакет {engine.TierBucket}, патчи {engine.PatchDisplay}\n");

        var mid = new DraftPlayer(2, 0, 0, "middle", false);
        var free    = Cards(engine, Draft());
        var hovered = Cards(engine, Draft(mid with { PickIntentId = Lux }));
        var locked  = Cards(engine, Draft(mid with { ChampionId = Lux }));
        var ownTurn = Cards(engine, Draft(mid with { ChampionId = Lux }, active: [mid.CellId]));

        // Саппорт, у которого взятая Люкс сильнее всего меняет ожидание вслепую.
        var x = free.Keys.Where(id => locked.ContainsKey(id) && hovered.ContainsKey(id))
                    .OrderByDescending(id => Math.Abs(locked[id] - free[id])).First();
        double a = free[x], h = hovered[x], l = locked[x], t = ownTurn.GetValueOrDefault(x, double.NaN);
        Console.WriteLine($"  {DataDragon.Name(x)}: Люкс свободна {a:+0.000;-0.000}, наведена {h:+0.000;-0.000}, "
                          + $"взята {l:+0.000;-0.000}, в свой ход {t:+0.000;-0.000}\n");

        Check("взятая Люкс меняет ожидание вслепую — есть что сравнивать", Math.Abs(l - a) > 0.02,
              $"сдвиг {l - a:+0.000;-0.000}");
        Check("наведённая — не как взятая", Math.Abs(h - l) > 1e-6, $"{h:+0.000;-0.000} и {l:+0.000;-0.000}");
        Check("наведённая — между свободной и взятой", (h - a) * (l - h) > 0,
              $"{a:+0.000;-0.000} … {h:+0.000;-0.000} … {l:+0.000;-0.000}");
        var part = (h - a) / (l - a);
        Check("   и ближе к свободной: наведение — ещё не выбор", part is > 0.15 and < 0.65,
              $"доля сдвига {100 * part:F0}%");
        Check("в свой ход союзника (наведённый в ChampionId) — как наведённая", Math.Abs(t - h) < 1e-9,
              $"{t:+0.000;-0.000} и {h:+0.000;-0.000}");

        // Строка пула вне подбора (BlindFor, фаза объявления) — по тому же правилу.
        // Их бот не выбран — у саппорта вся линия (BlindBot, с 22.12.2026).
        var luxTaken = new HashSet<int> { Lux };
        var pool = engine.BlindFor(Draft(mid with { PickIntentId = Lux }), x, "support").Value;
        var want = engine.BlindBot(x, "support", "adc", luxTaken, [], luxTaken).Value;
        var full = engine.BlindBot(x, "support", "adc", luxTaken).Value;
        Check("строка пула (BlindFor) — наведённая долей, как в подборе",
              Math.Abs(pool - want) < 1e-12 && Math.Abs(pool - full) > 1e-6,
              $"{pool:+0.000;-0.000}, долей {want:+0.000;-0.000}, целиком {full:+0.000;-0.000}");

        Check("Люкс не советуется, пока её навёл союзник", !hovered.ContainsKey(Lux) && !ownTurn.ContainsKey(Lux), "");
        Check("и когда союзник её взял", !locked.ContainsKey(Lux), "");

        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: наведённый союзником убирается из поля соперника долей"
                                      : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    /// «Против оппонента» у карточек подбора: вслепую это ожидание против своей
    /// линии и их стрелка (у саппорта оба ещё не выбраны).
    private static Dictionary<int, double> Cards(RecommendationEngine engine, DraftState st) =>
        engine.Recommend(st, 400).Where(r => r.Blind).ToDictionary(r => r.ChampionId, r => r.DirectDelta);

    private static DraftState Draft(DraftPlayer? ally = null, List<int>? active = null)
    {
        var me = new DraftPlayer(0, 0, 0, "utility", true);
        List<DraftPlayer> mine = ally is null ? [me] : [me, ally];
        return new DraftState(
            MyTeam: mine, TheirTeam: [], MyTeamBans: [], TheirTeamBans: [],
            Me: me, MyPosition: "utility", DirectOpponent: null,
            ExposedToCounter: true, InBanPhase: false, Bench: [], IsAram: false,
            MyPickActionId: -1, MyPickInProgress: false, ActiveCells: active ?? [],
            FirstPickCell: -1, MyBanActionId: -1, MyBanInProgress: false);
    }

    private static void Check(string what, bool ok, string detail)
    {
        Console.WriteLine($"  [{(ok ? "ок" : "ПЛОХО")}] {what}  — {detail}");
        if (!ok) _fails++;
    }
}
