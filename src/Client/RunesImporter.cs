using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Counterplay;

/// <summary>
/// Импорт рун и набора предметов прямо в клиент LoL (через LCU).
///
/// Руны — RunesImporter.Runes.cs.
/// Предметы: набор появляется в магазине во время игры (вкладка «Наборы»).
/// </summary>
public static partial class RunesImporter
{
    // По этой метке узнаём свои страницы (и переиспользуем их вместо засорения).
    internal const string PageMark = "Counterplay";

    /// <summary>
    /// Навести чемпиона (hover) в клиенте — обратимо, ничего не лочит.
    /// Возвращает HTTP-код (0 — исключение) для диагностики.
    /// </summary>
    public static async Task<int> HoverChampionAsync(
        LcuHttpClient http, int actionId, int championId, CancellationToken ct)
    {
        // id действия начинается с 0 (кастомки!) — «нет действия» это -1.
        if (actionId < 0 || championId <= 0)
        {
            Log.Write($"навожу: нечего (действие={actionId}, чемпион={championId})");
            return 0;
        }
        try
        {
            // championId без completed — только наведение (пик не завершаем).
            var payload = JsonSerializer.Serialize(new { championId });
            var (s, b) = await http.PatchAsync($"/lol-champ-select/v1/session/actions/{actionId}", payload, ct);
            if (s is < 200 or >= 300) Log.Write($"навожу: действие {actionId} → {s}: {Trim(b)}");
            return s;
        }
        catch (Exception ex) { Log.Write($"навожу: сорвалось — {ex.Message}"); return 0; }
    }

    /// <summary>
    /// Залочить наведённого чемпиона (необратимо). Только в свой ход.
    /// Пробуем оба известных способа: PATCH completed=true, затем POST /complete.
    /// </summary>
    public static async Task<int> LockChampionAsync(
        LcuHttpClient http, int actionId, int championId, CancellationToken ct)
    {
        // id действия начинается с 0 (кастомки!) — «нет действия» это -1.
        if (actionId < 0 || championId <= 0)
        {
            Log.Write($"лочу: нечего (действие={actionId}, чемпион={championId})");
            return 0;
        }
        try
        {
            // Сначала наводим (на случай если ещё не наведён).
            var hover = JsonSerializer.Serialize(new { championId });
            await http.PatchAsync($"/lol-champ-select/v1/session/actions/{actionId}", hover, ct);

            // Способ 1: PATCH completed=true (работает в большинстве версий клиента).
            var done = JsonSerializer.Serialize(new { championId, completed = true });
            var (s1, b1) = await http.PatchAsync($"/lol-champ-select/v1/session/actions/{actionId}", done, ct);
            if (s1 is >= 200 and < 300)
            {
                Log.Write($"лочу: действие {actionId}, чемпион {championId} → {s1}");
                return s1;
            }
            Log.Write($"лочу: PATCH completed=true → {s1}: {Trim(b1)}");

            // Способ 2: POST .../complete с championId в теле.
            var (s2, b2) = await http.PostAsync(
                $"/lol-champ-select/v1/session/actions/{actionId}/complete", hover, ct);
            Log.Write($"лочу: POST /complete → {s2}{(s2 is >= 200 and < 300 ? "" : ": " + Trim(b2))}");
            return s2;
        }
        catch (Exception ex) { Log.Write($"лочу: сорвалось — {ex.Message}"); return 0; }
    }

    private static string Trim(string s) => s.Length > 200 ? s[..200] : s;

    /// <summary>
    /// Выставить саммонер-спеллы в champ select (вместе с рунами). Флеш — на
    /// привычной клавише: её помнит <see cref="FlashSide"/> по прошлым играм.
    /// Не помнит (история пуста) — как стоит в клиенте сейчас, нет и там — на D.
    /// </summary>
    public static async Task<Sent> ApplySpellsAsync(
        LcuHttpClient http, IReadOnlyList<int> spells, CancellationToken ct)
    {
        if (spells.Count < 2 || spells[0] <= 0 || spells[1] <= 0) return Sent.Refused;
        try
        {
            int a = spells[0], b = spells[1];
            // Прошлых игр с Флешем не видели — сторону берём из текущего выбора.
            if (FlashSide.Slot is null && (a == FlashSide.Flash || b == FlashSide.Flash)
                && await http.GetAsync("/lol-champ-select/v1/session/my-selection", ct) is (200, var body))
            {
                using var doc = JsonDocument.Parse(body);
                FlashSide.See(GetLong(doc.RootElement, "spell1Id"), GetLong(doc.RootElement, "spell2Id"));
            }
            (a, b) = FlashSide.Arrange(a, b);

            var payload = JsonSerializer.Serialize(new { spell1Id = a, spell2Id = b });
            var (ps, _) = await http.PatchAsync("/lol-champ-select/v1/session/my-selection", payload, ct);
            return SentText.Of(ClientActionStats.Record(ClientActionStats.Spells, ps));
        }
        catch (Exception ex)
        {
            ClientActionStats.Record(ClientActionStats.Spells, ClientActionStats.NoAnswer);
            return SentText.Of(ex);
        }
    }

    private static long GetLong(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;

    // Стартовые предметы. MATCH-V5 отдаёт только финальный инвентарь —
    // стартовые к концу игры проданы или выпиты, в статистике их нет, и с чего
    // начать, решает игрок. Поэтому в блоке все стартовые предметы линии с
    // зельями в любой роли (слово владельца 07.11), а ходовые для роли — первыми.
    //
    // Список ручной: признака «стартовый» в Data Dragon нет, а метку Lane носят
    // и Длинный меч, и предметы ARAM. tests/StarterItems сверяет список с Data
    // Dragon и падает на новом стартовом предмете, которого здесь нет.
    private static readonly int[] CommonStarters =
    [
        1055, 1086,         // Клинок Дорана, Лук Дорана
        1054, 1120,         // Щит Дорана, Шлем Дорана
        1056, 1082, 3070,   // Кольцо Дорана, Темная печать, Слеза богини
        2003, 2031,         // Зелье здоровья, Пополняемое зелье
    ];

    private static readonly int[] Potions = [2003, 2031];

    // С чего обычно начинают на роли — эти идут в блоке первыми. Питомцы леса,
    // Атлас мира и Уничтожитель — только своей роли: в чужих наборах они лишние
    // (владелец 07.11; Уничтожитель стрелку — 15.11). Питомцы 1105–1107 —
    // копии 1101–1103, которых клиент в наборах не показывает.
    private static int[] RoleStarters(string role) => role switch
    {
        "adc"     => [1055, 1086, 1083],     // + Уничтожитель
        "mid"     => [1056, 1082, 3070, 1055],
        "top"     => [1054, 1055, 1120],
        "support" => [3865],                 // Атлас мира
        "jungle"  => [1101, 1102, 1103],     // детёныши огневолка, ветролиса, травоящера
        _         => [],
    };

    // Свои для роли, затем зелья, затем прочие общие. Предмета нет в нынешнем
    // патче — не ставим: Riot убирает стартовые без предупреждения.
    internal static int[] StartItems(string role) =>
        RoleStarters(role).Concat(Potions).Concat(CommonStarters)
            .Distinct().Where(ItemIcons.InPatch).ToArray();

    /// <summary>
    /// Экспортировать набор предметов (виден в магазине в игре). Блоки:
    /// 1) стартовые предметы линии и зелья, ходовые для роли первыми;
    /// 2) промежуточные — компоненты готового билда;
    /// 3) CORE — готовые предметы сборки;
    /// 4) ситуативные — что ещё часто берут на чемпионе.
    /// </summary>
    // Язык клиента LoL. Спрашиваем один раз за запуск: сменить его можно только
    // с перезапуском самого клиента, а вместе с ним перезапустимся и мы.
    private static string? _clientLang;
    private static bool _clientLangAsked;

    private static async Task<string?> ClientLanguageAsync(LcuHttpClient http, CancellationToken ct)
    {
        if (_clientLangAsked) return _clientLang;
        _clientLangAsked = true;
        try
        {
            var (s, body) = await http.GetAsync("/riotclient/region-locale", ct);
            if (s != 200) return null;
            using var doc = JsonDocument.Parse(body);
            var locale = doc.RootElement.TryGetProperty("locale", out var l) ? l.GetString() : null;
            _clientLang = Loc.FromClientLocale(locale);   // "en_GB" → "en"
            Log.Write($"язык клиента: {locale ?? "?"} → {_clientLang ?? "наш"}");
        }
        catch { /* не ответил — подпишем на языке программы, как раньше */ }
        return _clientLang;
    }

    // Названия рун от клиента. Список маленький (сотня), берём целиком и один
    // раз: страница рун подписывается на каждый импорт, дёргать клиент каждый
    // раз незачем.
    private static Dictionary<int, string>? _clientPerks;

    private static async Task<string?> ClientPerkNameAsync(
        LcuHttpClient http, int perkId, CancellationToken ct)
    {
        if (_clientPerks is null)
        {
            _clientPerks = new Dictionary<int, string>();
            try
            {
                var (s, body) = await http.GetAsync("/lol-game-data/assets/v1/perks.json", ct);
                if (s == 200)
                {
                    using var doc = JsonDocument.Parse(body);
                    foreach (var p in doc.RootElement.EnumerateArray())
                        if (p.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number
                            && p.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } nm)
                            _clientPerks[id.GetInt32()] = nm;
                }
            }
            catch { /* не ответил — подпишем своим названием, как раньше */ }
        }
        return _clientPerks.TryGetValue(perkId, out var name) ? name : null;
    }

    /// Имя чемпиона так, как его называет сам клиент. null — не ответил.
    private static async Task<string?> ClientChampionNameAsync(
        LcuHttpClient http, int championId, CancellationToken ct)
    {
        if (championId <= 0) return null;
        try
        {
            var (s, body) = await http.GetAsync(
                $"/lol-game-data/assets/v1/champions/{championId}.json", ct);
            if (s != 200) return null;
            using var doc = JsonDocument.Parse(body);
            var name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() : null;
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch { return null; }
    }

    public static async Task<Sent> ExportItemSetAsync(
        LcuHttpClient http, IReadOnlyList<int> core, IReadOnlyList<int> full,
        IReadOnlyList<int> situational, string role, int championId, string championName,
        CancellationToken ct)
    {
        try
        {
            static object[] Items(IEnumerable<int> ids) =>
                ids.Select(i => (object)new { id = i.ToString(), count = 1 }).ToArray();

            object Block(string type, IEnumerable<int> ids) => new
            {
                type,
                showIfSummonerSpell = "",
                hideIfSummonerSpell = "",
                items = Items(ids),
            };

            // Промежуточные предметы — все компоненты готового билда (базовые →
            // продвинутые), кроме самих финальных предметов. Отдельным блоком.
            var fullSet = new HashSet<int>(full);
            var compSeq = new List<int>();
            var compSeen = new HashSet<int>();
            foreach (var item in full)
                foreach (var part in ItemIcons.WithComponents(item))
                    if (!fullSet.Contains(part) && compSeen.Add(part))
                        compSeq.Add(part);

            // CORE и ситуативные — только готовые предметы, без компонентов.
            var alt = situational.Distinct().ToList();

            // Подписи набора читает человек в магазине КЛИЕНТА, поэтому язык
            // берём у клиента, а не у нашего окна: они совпадают не всегда.
            var lang = await ClientLanguageAsync(http, ct);
            var blocks = new List<object>
            {
                Block(Loc.TIn(lang, "runes.startBlock"), StartItems(role)),
            };
            if (compSeq.Count > 0) blocks.Add(Block(Loc.TIn(lang, "runes.compBlock"), compSeq));
            if (full.Count > 0)    blocks.Add(Block(Loc.TIn(lang, "runes.coreBlock"), full));
            if (alt.Count > 0)     blocks.Add(Block(Loc.TIn(lang, "runes.altBlock"), alt));

            return await PutSetAsync(http, championId, championName, "", blocks, ct);
        }
        catch (Exception ex)
        {
            ClientActionStats.Record(ClientActionStats.Items, ClientActionStats.NoAnswer);
            return SentText.Of(ex);
        }
    }

    /// Экспортировать свою страницу предметов: разделы и количества — как игрок
    /// их расставил (окно «Настроить»).
    public static async Task<Sent> ExportItemPageAsync(
        LcuHttpClient http, Loadouts.ItemPage page, string championName, CancellationToken ct)
    {
        try
        {
            // Предмета больше нет в игре — не отправляем: игроку о нём скажет окно.
            var blocks = page.Sections.Where(s => s.Items.Any(i => ItemIcons.InPatch(i.Id))).Select(s => (object)new
            {
                type = s.Name, showIfSummonerSpell = "", hideIfSummonerSpell = "",
                items = s.Items.Where(i => ItemIcons.InPatch(i.Id)).Select(i => new { id = i.Id.ToString(), count = Math.Max(1, i.Count) }).ToArray(),
            }).ToList();
            return blocks.Count == 0 ? Sent.Refused
                : await PutSetAsync(http, page.Champ, championName, page.Name, blocks, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            ClientActionStats.Record(ClientActionStats.Items, ClientActionStats.NoAnswer);
            return SentText.Of(ex);
        }
    }

    /// Положить набор в клиент вместо прежнего нашего; чужие наборы остаются.
    private static async Task<Sent> PutSetAsync(LcuHttpClient http, int championId, string championName,
                                                       string pageName, List<object> blocks, CancellationToken ct)
    {
        var (ss, sbody) = await http.GetAsync("/lol-summoner/v1/current-summoner", ct);
        if (ss != 200)
        {
            // Без номера призывателя набор не положить — неудача на шаге «кто я».
            ClientActionStats.Record(ClientActionStats.Items, ss, "summoner");
            return Sent.NoAnswer;
        }
        using var sdoc = JsonDocument.Parse(sbody);
        var summonerId = sdoc.RootElement.GetProperty("summonerId").GetInt64();

        // Забираем существующие наборы: PUT кладёт список целиком. Не прочитали —
        // не пишем, иначе пропало бы всё, что игрок собрал сам.
        var (gs, gbody) = await http.GetAsync($"/lol-item-sets/v1/item-sets/{summonerId}/sets", ct);
        if (ReadSets(gs, gbody) is not { } have)
        {
            Log.Write($"наборы предметов не прочитались ({gs}) — ничего не меняем");
            ClientActionStats.Record(ClientActionStats.Items, gs == 200 ? ClientActionStats.NoAnswer : gs, "sets");
            return Sent.SetsUnread;
        }
        // Наш набор у чемпиона один: новый встаёт вместо прежнего. Своя страница
        // чужих чемпионов не трогает, а готовая сборка в клиенте одна на всех.
        var existing = have.Where(s => !OurSet(s, championId, ready: pageName.Length == 0));

        // Имя чемпиона спрашиваем у самого клиента: он знает его на своём
        // языке точно, а наше берётся из языка программы — в английском
        // клиенте набор назывался «Моргана - Counterplay».
        championName = await ClientChampionNameAsync(http, championId, ct) ?? championName;

        var mySet = new
        {
            associatedChampions = new[] { championId },
            associatedMaps = new[] { 11 },
            title = pageName.Length > 0 ? $"{championName} - {pageName} - {PageMark}" : $"{championName} - {PageMark}",
            type = "custom",
            map = "any",
            mode = "any",
            sortrank = 1,
            startedFrom = "blank",
            preferredItemSlots = Array.Empty<object>(),
            uid = Guid.NewGuid().ToString(),
            blocks = blocks.ToArray(),
        };

        var sets = new List<object>();
        foreach (var e in existing) sets.Add(JsonSerializer.Deserialize<object>(e.GetRawText())!);
        sets.Add(mySet);

        var payload = JsonSerializer.Serialize(new { accountId = 0, itemSets = sets, timestamp = 0 });
        var (ps, _) = await http.PutAsync($"/lol-item-sets/v1/item-sets/{summonerId}/sets", payload, ct);
        return SentText.Of(ClientActionStats.Record(ClientActionStats.Items, ps));
    }

    private static bool OurSet(JsonElement set, int championId, bool ready)
    {
        var title = set.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
        if (!title.Contains(PageMark, StringComparison.Ordinal)) return false;
        if (set.TryGetProperty("associatedChampions", out var ch) && ch.ValueKind == JsonValueKind.Array
            && ch.EnumerateArray().Any(c => c.TryGetInt32(out var id) && id == championId)) return true;
        // Готовая сборка: «Чемпион - Counterplay», без названия страницы посередине.
        return ready && title.Split(" - ").Length <= 2;
    }

    /// Наборы из ответа клиента. null — ответ не тот: сколько их, мы не знаем.
    private static List<JsonElement>? ReadSets(int status, string body)
    {
        if (status != 200) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("itemSets", out var arr) && arr.ValueKind == JsonValueKind.Array
                ? [.. arr.EnumerateArray().Select(s => s.Clone())] : null;
        }
        catch (JsonException) { return null; }
    }
}
