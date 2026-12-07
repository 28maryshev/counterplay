using System.Reflection;
using System.Text;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Баланс урона — по замерам из матчей, с весом по объёму урона.
///
/// Игрок из Discord (07.12.2026): Алистар считается физиком, хотя 78% его урона
/// — магия, а Брэнд и Сорака весят в балансе одинаково. Тип брался из оценок
/// Data Dragon (attack против magic: у Алистара 6 против 5), и каждый чемпион
/// шёл за единицу. Владелец: баланс и дыры «нужен маг/физик» — по замерам
/// champion_damage с весом по объёму, нет замеров — метка Data Dragon.
///
/// Проверяется на живой базе (только чтение):
/// (1) Алистар и Гвен (по меткам физики, по урону маги) в магической команде
///     не получают прибавку «добавляет физический урон»;
/// (2) в магической команде штраф Брэнда за перекос — минимум вдвое больше,
///     чем у Сораки; в физической прибавка Брэнда больше;
/// (3) дыра «нужен маг» у команды Джинкс, Зед, Дариус, Треш есть (магии у
///     Треша мало), закрывает её Брэнд, а Сорака — нет.
/// Запасной путь без замеров (метки Data Dragon за единицу) держит tests/DamageMix:
/// он движок не собирает.
/// </summary>
internal static class Program
{
    private static int _fails;

    private const int Alistar = 12, Gwen = 887, Brand = 63, Lux = 99, Syndra = 134, Soraka = 16;
    private const int Jinx = 222, Zed = 238, Darius = 122, Thresh = 412;
    private static readonly int[] Enemies = [54, 113, 7, 51, 89];   // Мальфит и Седжуани — два танка

    [STAThread]
    private static int Main()
    {
        TestRoot.Use("DamageVolume");   // своя папка вместо папки игрока — до всего остального
        Console.OutputEncoding = Encoding.UTF8;
        Log.FileDisabled = true;
        Loc.SetLanguage("ru");
        DataDragon.LoadFromCache("ru_RU");

        var dbPath = RecommendationEngine.FindDb();
        if (dbPath is null) { Console.WriteLine("базы нет — проверять нечего"); return 1; }
        using var engine = RecommendationEngine.Create(dbPath, "emerald");
        Console.WriteLine($"бакет {engine.TierBucket}, патчи {engine.PatchDisplay}\n");

        foreach (var id in new[] { Alistar, Gwen, Brand, Soraka, Thresh })
            if (engine.DamageShare(id) is { } s)
                Console.WriteLine($"  {DataDragon.Name(id)}: физ {s.Phys:P0}, маг {s.Magic:P0}");
        Console.WriteLine();

        // ── 1. Метка «физик», урон магический ──────────────────────────────
        int[] mages = [Brand, Lux];
        foreach (var id in new[] { Alistar, Gwen })
        {
            var d = ItemValue.DamageBalance(id, mages, Enemies);
            Check($"{DataDragon.Name(id)} к Брэнду и Люкс — не «добавляет физический урон»",
                  !(d.Delta > 0 && d.Ad), Show(d));
        }

        // ── 2. Объём: Брэнд весит больше Сораки ─────────────────────────────
        var bStack = ItemValue.DamageBalance(Brand, [Lux, Syndra], Enemies);
        var sStack = ItemValue.DamageBalance(Soraka, [Lux, Syndra], Enemies);
        Check("к Люкс и Синдре штраф Брэнда минимум вдвое больше, чем у Сораки",
              bStack.Delta < 0 && -bStack.Delta >= 2 * Math.Max(0, -sStack.Delta),
              $"Брэнд {Show(bStack)}, Сорака {Show(sStack)}");

        int[] physical = [Jinx, Zed, Darius];
        var bBal = ItemValue.DamageBalance(Brand, physical, Enemies);
        var sBal = ItemValue.DamageBalance(Soraka, physical, Enemies);
        Check("к Джинкс, Зеду и Дариусу Брэнд разбавляет урон сильнее Сораки", bBal.Delta > sBal.Delta,
              $"Брэнд {Show(bBal)}, Сорака {Show(sBal)}");

        // ── 3. Дыра «нужен маг» ─────────────────────────────────────────────
        var (ad, ap) = ChampionDamage.Sum([Jinx, Zed, Darius, Thresh]);
        Console.WriteLine($"  Джинкс, Зед, Дариус, Треш: физики {ad:F2}, магии {ap:F2} средних чемпиона");
        var gaps = Gaps([Jinx, Zed, Darius, Thresh]);
        var needAp = gaps.FirstOrDefault(g => g.Kind == "needAp");
        Check("у Джинкс, Зеда, Дариуса и Треша — дыра «нужен маг»", needAp is not null,
              string.Join(", ", gaps.Select(g => g.Kind)));
        if (needAp is not null)
            Check("   её закрывает Брэнд, а Сорака — нет", needAp.Fills(Brand) && !needAp.Fills(Soraka),
                  $"Брэнд {needAp.Fills(Brand)}, Сорака {needAp.Fills(Soraka)}");

        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: баланс урона по замерам, с весом по объёму"
                                      : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    /// Дыры полной команды (myRole = null: все роли, без порога союзников).
    private static List<TeamGap> Gaps(int[] allies) =>
        (List<TeamGap>)typeof(RecommendationEngine)
            .GetMethod("TeamGaps", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [allies, Enemies, null])!;

    private static string Show((double Delta, bool Stack, bool Ad) d) =>
        $"{d.Delta:+0.00;-0.00}{(d.Stack ? " стак" : "")} {(d.Ad ? "физ" : "маг")}";

    private static void Check(string what, bool ok, string detail)
    {
        Console.WriteLine($"  [{(ok ? "ок" : "ПЛОХО")}] {what}  — {detail}");
        if (!ok) _fails++;
    }
}
