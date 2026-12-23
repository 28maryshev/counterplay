using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Процент «вслепую» — шанс нарваться на контру, а не шанс, что она есть в пуле.
///
/// Игрок из Discord (07.12.2026): «76% у Юми» читается как «я нарвусь на
/// контру», а это шанс, что в пуле соперника из семи чемпионов контра
/// найдётся. Возьмёт её, по нашей же модели, половина (BLIND_COUNTER_RATE):
/// остальные берут что угодно по пикрейту и попадают в контру с долей контр q.
/// Шанс нарваться = 0,5 × шанс в пуле + 0,5 × q — у Юми около 47%. Теги
/// «надёжен» и «рискован» остаются на шансе в пуле, чтобы не перемерять
/// пороги (их держит tests/BlindPick).
///
/// Проверяется на живой базе (только чтение), по всем ролям: у каждой
/// карточки с тегом вслепую число на теге и в подсказке — шанс нарваться,
/// посчитанный из шанса в пуле (q восстанавливается обратно из 1 − (1 − q)^7),
/// и оно ниже шанса в пуле. У АДК и саппорта, пока их бот не выбран, тег — про
/// всю линию (с 22.12.2026): шанс нарваться хотя бы на одну контру из двух,
/// 1 − (1 − против своей роли)(1 − против дуо), каждая половина — из своего
/// шанса в пуле.
/// </summary>
internal static class Program
{
    private static int _fails;

    // Те же, что у движка (RecommendationEngine.Weights.cs): пул соперника и
    // доля тех, кто берёт контру.
    private const int Pool = 7;
    private const double Rate = 0.5;

    [STAThread]
    private static int Main()
    {
        TestRoot.Use("BlindChance");   // своя папка вместо папки игрока — до всего остального
        Console.OutputEncoding = Encoding.UTF8;
        Log.FileDisabled = true;
        Loc.SetLanguage("ru");
        DataDragon.LoadFromCache("ru_RU");

        // ── Пример игрока: 76% в пуле → ~47% нарваться ─────────────────────
        var yuumi = Face(0.76);
        Check("пример игрока: 76% в пуле — около 47% нарваться", Math.Abs(yuumi - 0.47) < 0.01, $"{100 * yuumi:F1}%");

        var dbPath = RecommendationEngine.FindDb();
        if (dbPath is null) { Console.WriteLine("базы нет — проверять нечего"); return 1; }
        using var engine = RecommendationEngine.Create(dbPath, "emerald");
        Console.WriteLine($"бакет {engine.TierBucket}, патчи {engine.PatchDisplay}\n");

        int[] bans = [117, 246, 235, 412, 54, 11, 25, 910, 157, 39];
        int seen = 0, botSeen = 0;
        foreach (var (role, pos) in new[] { ("top", "top"), ("jungle", "jungle"), ("mid", "middle"),
                                            ("adc", "bottom"), ("support", "utility") })
        {
            var cards = engine.Recommend(Draft(pos, bans), 200);
            var taken = bans.ToHashSet();
            var wrong = new List<string>();
            string? sample = null;
            foreach (var r in cards)
            {
                var tag = r.Badges?.Tags.FirstOrDefault(t => t.Kind == "blind");
                if (tag is null) continue;
                seen++;
                var b = engine.BlindWholeLane(r.ChampionId, role, taken);
                var duo = role == "adc" ? "support" : role == "support" ? "adc" : null;
                var want = 100 * (duo is null ? Face(b.Chance)
                    : Both(Face(engine.Blind(r.ChampionId, role, role, taken).Chance),
                           Face(engine.Blind(r.ChampionId, role, duo, taken).Chance)));
                if (duo is not null) botSeen++;
                double? onTag = Pct(tag.Text), onTip = Pct(tag.Tip);
                // Подсказка строки плана берёт Face и TypicalFace прямо из BlindRisk.
                if (Math.Abs(100 * b.Face - want) > 1e-6 || b.TypicalFace >= b.Typical || b.TypicalFace <= 0)
                    wrong.Add($"{DataDragon.Name(r.ChampionId)} (Face {100 * b.Face:F1}, типичный {100 * b.TypicalFace:F1} при {100 * b.Typical:F1} в пуле)");
                sample ??= $"{DataDragon.Name(r.ChampionId)}: в пуле {100 * b.Chance:F0}%, нарваться {want:F0}%, «{tag.Text}»";
                if (onTag is null || Math.Abs(onTag.Value - want) > 0.51 || onTip is null || Math.Abs(onTip.Value - want) > 0.51
                    || (b.Chance > 0.005 && want >= 100 * b.Chance))
                    wrong.Add($"{DataDragon.Name(r.ChampionId)} (тег {onTag}, подсказка {onTip}, нарваться {want:F1}, в пуле {100 * b.Chance:F1})");
            }
            Console.WriteLine($"  {role}: {sample ?? "тегов нет"}");
            Check($"{role}: на теге и в подсказке — шанс нарваться, ниже шанса в пуле", wrong.Count == 0,
                  wrong.Count == 0 ? "да" : string.Join(", ", wrong.Take(3)));
        }
        Check("тегов вслепую на живой базе хватает, чтобы было что сверять", seen >= 10, $"{seen}");
        Check("   и у АДК с саппортом (вся линия бота) — тоже", botSeen >= 4, $"{botSeen}");

        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: вслепую показан шанс нарваться на контру"
                                      : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    /// Шанс нарваться из шанса в пуле: q = 1 − (1 − шанс)^(1/7).
    private static double Face(double inPool)
    {
        var q = 1 - Math.Pow(1 - inPool, 1.0 / Pool);
        return Rate * inPool + (1 - Rate) * q;
    }

    // Хотя бы одна из двух независимых контр.
    private static double Both(double a, double b) => 1 - (1 - a) * (1 - b);

    private static double? Pct(string s)
    {
        var m = Regex.Match(s, @"(\d+)\s*%");
        return m.Success ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    private static DraftState Draft(string pos, int[] bans)
    {
        var me = new DraftPlayer(0, 0, 0, pos, true);
        return new DraftState(
            MyTeam: [me], TheirTeam: [], MyTeamBans: [], TheirTeamBans: bans,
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
