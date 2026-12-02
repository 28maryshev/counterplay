using System.Text;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Связка с союзником доходит до карточки как довод «за».
///
/// Владелец навёл Мальфита при Ясуо в команде и не увидел ни слова про подброс
/// с ультом. Причина нашлась в двух местах сразу:
///
///   1. Движок добавлял подпись о связке БЕЗ знака, а отбор доводов в
///      интерфейсе первым делом выбрасывает нейтральные — «не говорят ни за,
///      ни против». Связка отсеивалась даже не как общая.
///   2. Со знаком её съел бы следующий отсев: текст дословно одинаков у всех
///      подкидывающих кандидатов (Мальфит, Грагас, Чо'Гат), а общими считаются
///      доводы, встречающиеся у 60% списка.
///
/// Проверяется ПЕРВОЕ — то, что делает движок: подпись есть и помечена как
/// несменяемый довод «за». Второе (исключение для таких доводов при отсеве
/// общих) проверкой не покрыто: рисование карточек оказалось не по зубам —
/// строки доводов не достаются из дерева окна. Это записано и в журнале.
/// </summary>
internal static class Program
{
    private static int _fails;

    private const int Malphite = 54, Yasuo = 157;

    [STAThread]
    private static int Main()
    {
        TestRoot.Use("PairReason");   // своя папка вместо папки игрока — до всего остального
        Console.OutputEncoding = Encoding.UTF8;
        Log.FileDisabled = true;
        Loc.SetLanguage("ru");

        // Справочник Riot нужен для дальности автоатаки: без него все чемпионы
        // выглядят ближними, и проверка ниже прошла бы впустую.
        if (!DataDragon.LoadFromCache("ru_RU"))
            Console.WriteLine("  (справочника чемпионов нет — дальность не проверяем)");
        else

        // ── «Бьёт с дистанции» говорим только про дальних ──────────────────
        //
        // Владелец: «Люкс и Насус. Насус не бьёт с дистанции». И правда:
        // правило «инициатор + дальний урон» принимало тег `scale`, а он про
        // позднюю игру, а не про дальность. У Насуса 125 единиц — палка в упор.
        //
        // Тег `poke` при этом дальностью НЕ проверяется: он авторский и значит
        // размен умениями (Гангпланк, Гнар, Джейс бьют в упор, а достают
        // издалека), так что проверка это тоже стережёт.
        {
        foreach (var (a, b, want) in new[]
                 {
                     (99, 75,  false),  // Люкс + Насус — Насус в упор
                     (54, 11,  false),  // Мальфит + Мастер Йи
                     (54, 222, true),   // Мальфит + Джинкс — вот это дальний
                     (89, 96,  true),   // Леона + Ког'Мао
                 })
        {
            var link = TeamSynergies.ExplainPair(a, b, "");
            Check($"«с дистанции» {(want ? "есть" : "нет")}: {DataDragon.Name(a)} + {DataDragon.Name(b)}",
                  (link?.Kind == "frontline") == want, link?.Text ?? "связки нет");
        }

        // Ни один ближний не должен попадать в эту связку через `scale`.
        var wrong = DataDragon.GetAllIconUrls().Keys
            .Where(id => !DataDragon.IsRanged(id) && !ChampionTags.Has(id, "poke")
                         && TeamSynergies.ExplainPair(54, id, "")?.Kind == "frontline")
            .Select(DataDragon.Name).ToList();
        Check("ближних в «бьёт с дистанции» нет", wrong.Count == 0,
              wrong.Count == 0 ? "да" : string.Join(", ", wrong.Take(6)));

        // ── «Ты заходишь» — только тем, кто правда заходит ─────────────────
        //
        // Та же болезнь с другой стороны той же строки: «заходом» считался
        // ЛЮБОЙ жёсткий контроль, и в карточке Люкс стояло «Ты заходишь»,
        // хотя она кидает связывание из тыла. По одному `hard_cc` сюда
        // проходили 16 чемпионов, которые не заходят вовсе.
        foreach (var (a, b, kind, want) in new[]
                 {
                     (99,  222, "frontline",     false), // Люкс + Джинкс — Люкс не заходит
                     (89,  96,  "frontline",     true),  // Леона + Ког'Мао — вот это заход
                     (254, 222, "frontline",     true),  // Вай + Джинкс — дайв тоже заход
                     (99,  37,  "double_engage", false), // Люкс + Сона — двойного захода нет
                     (89,  54,  "double_engage", true),  // Леона + Мальфит — есть
                 })
        {
            var link = TeamSynergies.ExplainPair(a, b, "");
            Check($"«{kind}» {(want ? "есть" : "нет")}: {DataDragon.Name(a)} + {DataDragon.Name(b)}",
                  (link?.Kind == kind) == want, link?.Text ?? "связки нет");
        }

        // Никто без `engage`/`dive` не должен объявляться заходящим.
        var notEngagers = DataDragon.GetAllIconUrls().Keys
            .Where(id => !ChampionTags.Has(id, "engage") && !ChampionTags.Has(id, "dive"))
            .Where(id => TeamSynergies.ExplainPair(id, 222, "") is { Kind: "frontline" }
                      || TeamSynergies.ExplainPair(id, 89, "") is { Kind: "double_engage" })
            .Select(DataDragon.Name).ToList();
        Check("не заходящих в «заходе» нет", notEngagers.Count == 0,
              notEngagers.Count == 0 ? "да" : string.Join(", ", notEngagers.Take(6)));
        }

        // ── Связка Калисты держится на её саппорте ─────────────────────────
        //
        // Владелец: «Калиста делает связку обычно только с саппортом и
        // закидывает его». Клятвенный выбирается в начале игры и всегда тот,
        // кто стоит с ней на линии. Правило же брало любого союзника с заходом,
        // и в пару к ней попадал топ-лейнер, которого она никогда не бросит.
        const int Kalista = 429, Maokai = 57, Soraka = 16;
        bool HasKalistaCombo((int, string)[] team) =>
            TeamSynergies.Detect(team.ToList(), forAlly: true)
                         .Any(c => c.ChampionIds.Contains(Kalista));

        Check("Калиста + заход на саппорте — связка есть",
              HasKalistaCombo([(Kalista, "adc"), (Maokai, "support"), (54, "top")]), "");
        Check("   тот же заход на ТОПЕ — связки нет",
              !HasKalistaCombo([(Kalista, "adc"), (Maokai, "top"), (Soraka, "support")]), "");
        Check("   саппорт без захода — связки нет",
              !HasKalistaCombo([(Kalista, "adc"), (Soraka, "support"), (54, "top")]), "");

        // ── Сама связка распознаётся ───────────────────────────────────────
        var pair = TeamSynergies.ExplainPair(Malphite, Yasuo, "mid");
        Check("связка Мальфит+Ясуо распознана", pair is not null, pair?.Kind ?? "нет");
        if (pair is null) return Done();

        var db = RecommendationEngine.FindDb();
        if (db is null) { Console.WriteLine("базы нет — дальше проверять нечего"); return Done(); }

        using var engine = RecommendationEngine.Create(db, "emerald");
        var recs = engine.Recommend(Draft(), 20);

        var malph = recs.FirstOrDefault(r => r.ChampionId == Malphite);
        Check("Мальфит попал в подбор", malph is not null,
              malph is null ? "нет" : $"оценка {malph.Score:F1}");
        if (malph is null) return Done();

        var line = malph.Reasons.FirstOrDefault(r => r.Contains("ультует") || r.Contains("подброс"));
        Check("в доводах есть связка с Ясуо", line is not null,
              line is null ? string.Join(" | ", malph.Reasons) : line[1..]);
        if (line is null) return Done();

        // Знак решает судьбу строки в интерфейсе: без него её выбрасывают как
        // нейтральную, а с обычным «за» — как общую для многих кандидатов.
        Check("помечена как несменяемый довод",
              line[0] == RecommendationEngine.SIGN_KEY,
              line[0] == RecommendationEngine.SIGN_KEY  ? "да"
              : line[0] == RecommendationEngine.SIGN_GOOD ? "нет, обычное «за»"
              : line[0] == RecommendationEngine.SIGN_BAD  ? "нет, «против»" : "нет, без знака");

        // ── Цифра в подписи и кружок у союзника говорят одно ──────────────
        //
        // Цифра: остальные доводы в карточке её приводят, и связка без неё
        // выглядела голословной — «выгодно», а насколько, непонятно. Пишется
        // она от +0,3 — с того же порога зажигается кружок у союзника.
        //
        // Кружок берётся из PairSynergy, а она смотрела синергию ПО ВСЕМ РОЛЯМ
        // сразу: у Мальфита пара с Ясуо на топе давала +1,26, а вместе с его
        // лесом и саппортом выходило −0,22, и кружок не зажигался при плюсе в
        // карточке. Роли ОБЕ: своя и союзника — сайдбар передаёт ровно их.
        //
        // Проверяем ВСЕХ кандидатов со связкой, а не одну пару: насколько
        // пара сильна, решают данные. С переходом сборщика на все ранги
        // Мальфит+Ясуо в изумруде стала +0,23 — без цифры и без кружка, и
        // это тоже согласие. Ломается проверка только на споре двух мест.
        var wide = engine.Recommend(Draft(), 200);
        int withNum = 0, linked = 0;
        foreach (var r in wide)
        {
            var key = r.Reasons.FirstOrDefault(x => x.Length > 0 && x[0] == RecommendationEngine.SIGN_KEY
                                                    && TeamSynergies.ExplainPair(r.ChampionId, Yasuo, "mid") is { } ex
                                                    && x[1..].StartsWith(ex.Text, StringComparison.Ordinal));
            if (key is null) continue;
            linked++;
            var num  = System.Text.RegularExpressions.Regex.Match(key, @"\(([+-]\d+[.,]\d)%\)");
            var ring = engine.PairSynergy(r.ChampionId, "top", Yasuo, "mid");
            var who  = DataDragon.Name(r.ChampionId);
            if (!num.Success)
            {
                Check($"{who}: без цифры — и кружок не горит", ring < 0.3, $"кружок {ring:+0.00;-0.00}");
                continue;
            }
            withNum++;
            var said = double.Parse(num.Groups[1].Value.Replace(',', '.'),
                                    System.Globalization.CultureInfo.InvariantCulture);
            Check($"{who}: цифра {num.Groups[1].Value} — кружок горит и с тем же числом",
                  said > 0 && ring >= 0.3 && Math.Abs(ring - said) < 0.1,
                  $"кружок {ring:+0.00;-0.00}, подпись {said:+0.0;-0.0}");
        }
        Check("кандидатов со связкой с Ясуо хватает для сверки", linked >= 3, $"{linked}");
        // Путь с цифрой должен хоть раз пройти, иначе сверка выше проверяла
        // только молчание. Если в базе ни одной связки от +0,3 — сцену менять.
        Check("   и хоть у одного прибавка заметна — цифра стоит", withNum > 0, $"{withNum} из {linked}");

        // ── Кружки у ВРАГОВ тоже считают по ролям ─────────────────────────
        //
        // Число у вражеского портрета берётся из VersusDelta. Там роль врага
        // участвует: сперва кросс-ролевая таблица (моя роль против ЕГО роли),
        // и лишь если по паре нет данных — откат на противостояние по линии.
        // Проверяем по последствию: тот же враг, названный мидером и топером,
        // обязан дать разные числа.
        //
        // Пара выбрана НАРОЧНО: Йоне(топ) против Зеда — кросс top-mid 4992 игры,
        // а same-role top всего 416. Числа обязаны разойтись. У Мальфита с Ясуо
        // они случайно совпали (Ясуо и на топе встречается), и проверка на такой
        // паре ничего бы не значила.
        const int Yone = 777, Zed = 238;
        var asMid = engine.VersusDelta(Yone, "top", Zed, "mid");
        var asTop = engine.VersusDelta(Yone, "top", Zed, "top");
        Check("роль врага меняет его число", Math.Abs(asMid - asTop) > 0.05,
              $"против мидера {asMid:+0.00;-0.00}, против топера {asTop:+0.00;-0.00}");

        // Роль неизвестна (блайнд, соло-дуо) — молчать нельзя, берём по линии.
        var unknown = engine.VersusDelta(Yone, "top", Zed, "");
        Check("   без роли откат на противостояние по линии",
              Math.Abs(unknown - asTop) < 0.001, $"{unknown:+0.00;-0.00}");

        return Done();
    }

    /// Драфт: я на топе, Ясуо в миду, вражеский топ известен.
    private static DraftState Draft()
    {
        var me    = new DraftPlayer(0, 0, 0, "top", true);
        var yasuo = new DraftPlayer(1, Yasuo, 0, "middle", false);
        var enemy = new DraftPlayer(5, 23, 0, "top", false);   // Триндамир
        return new DraftState(
            MyTeam: [me, yasuo], TheirTeam: [enemy], MyTeamBans: [], TheirTeamBans: [],
            Me: me, MyPosition: "top", DirectOpponent: enemy, ExposedToCounter: false,
            InBanPhase: false, Bench: [], IsAram: false,
            MyPickActionId: -1, MyPickInProgress: false, ActiveCells: [],
            FirstPickCell: -1, MyBanActionId: -1, MyBanInProgress: false);
    }

    private static int Done()
    {
        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: связка доходит до карточки как довод «за»"
                                      : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    private static void Check(string what, bool ok, string detail)
    {
        Console.WriteLine($"  [{(ok ? "ок" : "ПЛОХО")}] {what}  — {detail}");
        if (!ok) _fails++;
    }
}
