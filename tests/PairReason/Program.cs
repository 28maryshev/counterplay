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

        // ── «Подброс → ульт» — только под ульт Ясуо и не сам с собой ──────
        //
        // Игрок из Discord (07.12.2026): «почему записку про подброс получил
        // один Ёнэ?». Ёнэ стоял и в подбрасывающих, и в «ульт по
        // подброшенным», и связка загоралась на нём одном. А ульт Ёнэ
        // подбрасывает сам — подброса союзника ему не нужно.
        {
            var airName = Loc.T("combo.airborne.name");
            bool Air((int, string)[] team) =>
                TeamSynergies.Detect(team.ToList(), forAlly: true).Any(c => c.Name == airName);
            const int YoneId = 777, YasuoId = 157;
            Check("Ёнэ один — связки «подброс → ульт» нет", !Air([(YoneId, "mid")]), "");
            Check("   Ёнэ + Ясуо — есть: подброс Ёнэ под ульт Ясуо", Air([(YoneId, "top"), (YasuoId, "mid")]), "");
            Check("   Мальфит + Ёнэ — нет: Ёнэ подброса не ждёт", !Air([(Malphite, "top"), (YoneId, "mid")]), "");
            Check("   в паре тоже: Ёнэ с Мальфитом — не «подброс → ульт»",
                  TeamSynergies.ExplainPair(YoneId, Malphite, "top")?.Kind != "airborne"
                  && TeamSynergies.ExplainPair(Malphite, YoneId, "mid")?.Kind != "airborne", "");
            var self = DataDragon.GetAllIconUrls().Keys.Where(id => Air([(id, "mid")]))
                                 .Select(DataDragon.Name).ToList();
            Check("   ни один чемпион не даёт эту связку сам себе", self.Count == 0,
                  self.Count == 0 ? "да" : string.Join(", ", self));
        }

        // ── Сама связка распознаётся ───────────────────────────────────────
        var pair = TeamSynergies.ExplainPair(Malphite, Yasuo, "mid");
        Check("связка Мальфит+Ясуо распознана", pair is not null, pair?.Kind ?? "нет");
        if (pair is null) return Done();

        var db = RecommendationEngine.FindDb();
        if (db is null) { Console.WriteLine("базы нет — дальше проверять нечего"); return Done(); }

        using var engine = RecommendationEngine.Create(db, "emerald");

        // ── «Сетап для ганка» — тот же контроль, что тег «Жёсткий контроль» ──
        //
        // Игрок из Discord (07.12.2026): Тарик и Браум получают тег жёсткого
        // контроля, но не «сетап для ганка». Теги брали контроль из разных
        // мест: тег — из списка «без контроля в наборе» (HasHardCc), сетап —
        // из меток ChampionTags, которых у них нет.
        {
            // Ранняя сила подгружается из базы при первом подборе (EnsureTempo):
            // до него EarlyPower отвечает по меткам, и лесника выбрали бы не того.
            engine.Recommend(DraftWith("utility", []), 5);
            var jg = new[] { 121, 104, 2, 203, 76, 11 }   // Кха'Зикс, Грейвз, Олаф, Киндред, Нидали, Йи
                .FirstOrDefault(id => ChampionTraits.EarlyPower(id) >= 2 && !ChampionTraits.HasHardCc(id));
            Check("есть агрессивный лесник без контроля для сцены", jg != 0, jg == 0 ? "нет" : DataDragon.Name(jg));
            if (jg != 0)
            {
                var sup = engine.Recommend(DraftWith("utility", [(jg, "jungle")]), 400);
                bool Setup(Recommendation r) => r.Facts?.Structural.Any(x => x.Kind == "jgSetup") == true;
                foreach (var id in new[] { 44, 201 })   // Тарик, Браум
                {
                    var r = sup.FirstOrDefault(x => x.ChampionId == id);
                    Check($"{DataDragon.Name(id)}: жёсткий контроль — и сетап для ганка",
                          r is not null && ChampionTraits.HasHardCc(id) && Setup(r),
                          r is null ? "нет в подборе" : Setup(r) ? "да" : "сетапа нет");
                }
                var odd = sup.Where(r => r.Facts is not null && Setup(r) != ChampionTraits.HasHardCc(r.ChampionId))
                              .Select(r => DataDragon.Name(r.ChampionId)).ToList();
                Check("   у всех саппортов сетап ровно там, где жёсткий контроль", odd.Count == 0,
                      odd.Count == 0 ? $"да, {sup.Count} кандидатов" : string.Join(", ", odd.Take(8)));
            }
        }

        // ── Вомбо называет союзников, Сивир в нём нет ─────────────────────
        //
        // Игрок не мог представить вомбо Соны с Картусом, Сивир и Пантеоном:
        // подсказка говорила «в команде есть массовые ульты», никого не
        // называя, а ульт Сивир — ускорение, не урон по площади.
        {
            const int Karthus = 30, Sona = 37, Pantheon = 80, Sivir = 15, MissFortune = 21;
            var bot = engine.Recommend(DraftWith("bottom", [(Karthus, "jungle"), (Sona, "utility"), (Pantheon, "middle")]), 400);
            var mf = bot.FirstOrDefault(r => r.ChampionId == MissFortune);
            var text = mf?.Facts?.Structural.FirstOrDefault(x => x.Kind == "wombo").Text;
            Check("МФ с Картусом, Соной и Пантеоном — вомбо с именами",
                  text is not null && new[] { Karthus, Sona, Pantheon }.All(id => text.Contains(DataDragon.Name(id))),
                  text?[1..] ?? (mf is null ? "МФ нет в подборе" : "вомбо нет"));
            var sv = bot.FirstOrDefault(r => r.ChampionId == Sivir);
            Check("   Сивир в той же команде — не вомбо (ульт — ускорение)",
                  sv is not null && sv.Facts?.Structural.Any(x => x.Kind == "wombo") != true,
                  sv is null ? "Сивир нет в подборе" : "");
            var sona = engine.Recommend(DraftWith("utility", [(Karthus, "jungle"), (Sivir, "bottom"), (Pantheon, "middle")]), 400)
                             .FirstOrDefault(r => r.ChampionId == Sona);
            Check("   Сона с Картусом, Сивир и Пантеоном — вомбо нет: массовый ульт один",
                  sona is not null && sona.Facts?.Structural.Any(x => x.Kind == "wombo") != true,
                  sona is null ? "Соны нет в подборе" : "");
        }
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

    /// Драфт без врагов: я на позиции myPos, союзники — уже взяли.
    private static DraftState DraftWith(string myPos, (int Id, string Pos)[] allies)
    {
        var me = new DraftPlayer(0, 0, 0, myPos, true);
        var team = new List<DraftPlayer> { me };
        int cell = 1;
        foreach (var (id, pos) in allies) team.Add(new DraftPlayer(cell++, id, 0, pos, false));
        return new DraftState(
            MyTeam: team, TheirTeam: [], MyTeamBans: [], TheirTeamBans: [],
            Me: me, MyPosition: myPos, DirectOpponent: null, ExposedToCounter: false,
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
