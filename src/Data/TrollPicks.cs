using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Counterplay;

/// <summary>
/// Тролл-пик: чемпион не на своей роли (<see cref="Kind"/> = "role": Тимо
/// саппорт, Джин в лесу) или на своей, но со сборкой не своего класса ("build":
/// AP-Твич, летальный Сион). Цифры — из наших матчей, все ранги, окно патчей
/// выгрузки (pipeline/export_troll.py).
/// </summary>
public sealed record TrollPick(
    int ChampionId, string Role, string Kind,
    int Games,            // игр связки (role) или игр со сборкой этого класса (build)
    double Winrate,       // % побед тех же игр; у build завышен длиной игр — не показывать
    double Share,         // role: % игр чемпиона на этой роли
    double RoleShare,     // role: % игр роли
    string? Class,        // build: ap / ad / mk / tank / ench
    double ClassShare,    // build: % сборок чемпиона на роли этого класса
    double Rare,          // 0…1 — насколько редкий: движок чуть поднимает редких
    ChampStats? Stats)    // build: файл связки с этой сборкой вместо ходовой; role — null, берётся с сайта
{
    public bool IsBuild => Kind == "build";

    // Сборка — для карточки на этапе пиков (владелец, 09.12: «эти сборки
    // хотелось бы видеть на этапе пиков»). Пусто — файл старый.

    /// Сборка в порядке покупки.
    public IReadOnlyList<int> Build { get; init; } = [];

    /// Три предмета, ради которых она собирается (первые легендарные, без
    /// обуви) — иконки на теге карточки.
    public IReadOnlyList<int> KeyItems { get; init; } = [];

    /// Кейстоун первой страницы рун; 0 — нет.
    public int Keystone { get; init; }

    /// Класс сборки: ap / ad / mk / tank / ench; null — не определён.
    public string? BuildClass { get; init; }

    /// Насколько сборка необычна, 0…1: класс, который роль обычно не собирает
    /// (AP на стрелке), или сам чемпион на своей роли (крит-ТФ) — большее из
    /// двух. Движок поднимает необычные (W_TROLL_NOVEL).
    public double Novel { get; init; }

    /// Доля этого класса в сборках роли у всех чемпионов и в сборках чемпиона
    /// на его основной роли, % — для подсказки «чем необычна».
    public double RoleClassShare { get; init; }
    public double ChampClassShare { get; init; }

    /// Известная тролль-сборка сообщества (выгрузка COMMUNITY): в подсказке
    /// тега — строка об этом.
    public bool Meme { get; init; }
}

/// <summary>
/// Режим «Тролл-пики» (с 09.12.2026, по слову владельца): в нормалах вместо
/// обычного подбора — редкие пики и необычные сборки, которые всё же подходят
/// драфту. Список лежит на сайте одним файлом рядом со списком связок рун
/// (/api/stats/v1/troll.json) и обновляется с ним после каждой публикации.
///
/// Включается настройкой <see cref="AppSettings.DraftTroll"/> и только в
/// нормалах (<see cref="DraftState.IsNormal"/>): в ранкеде режима нет —
/// владелец, 09.12: «в ранкеды не надо».
/// </summary>
public static class TrollPicks
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    // Пики по роли базы (top/jungle/mid/adc/support). Подменяется целиком:
    // движок читает из другого потока.
    private static IReadOnlyDictionary<string, IReadOnlyList<TrollPick>> _byRole =
        new Dictionary<string, IReadOnlyList<TrollPick>>();

    /// Файл с сайта прочитан (пусть и пустой: 404 — тролл-пиков пока нет).
    public static bool Loaded { get; private set; }

    /// Патч выгрузки — для подписи и журнала.
    public static string Patch { get; private set; } = "";

    /// Откуда список: «сайт», «сайт: файла нет», «файл разработки», «макет» —
    /// для подсказки в песочнице.
    public static string Source { get; set; } = "";

    /// Сколько пиков всего — для журнала и проверок.
    public static int Count => _byRole.Values.Sum(l => l.Count);

    /// Тролл-режим в этом драфте: настройка включена, очередь — нормал, не
    /// ARAM, и список есть. Нет списка — обычный подбор, а не пустое окно.
    public static bool Active(DraftState draft) =>
        AppSettings.Current.DraftTroll && draft.IsNormal && !draft.IsAram && Count > 0;

    /// <summary>
    /// Случайная добавка тролль-пику в этом драфте, 0…1: от номера игры и
    /// чемпиона — своя в каждой игре и одна и та же весь драфт (порядок не
    /// прыгает на каждом событии). Владелец (09.12): одни и те же пики не
    /// должны стоять наверху каждую игру. Номера нет (кастомка, песочница без
    /// своего) — от Salt, случайного на запуск программы.
    /// </summary>
    public static double Luck(long gameId, int champ)
    {
        var x = unchecked((ulong)(gameId != 0 ? gameId : Salt) ^ (ulong)champ * 0x9E3779B97F4A7C15UL);
        // splitmix64: одинаковый на любой машине и в любой версии .NET.
        x += 0x9E3779B97F4A7C15UL;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        x ^= x >> 31;
        return (x >> 11) * (1.0 / (1UL << 53));
    }

    /// Основа Luck без номера игры; проверки ставят своё.
    public static long Salt { get; set; } = Random.Shared.NextInt64();

    /// Тролл-пики роли (роль базы). Нет — пусто.
    public static IReadOnlyList<TrollPick> ForRole(string dbRole) =>
        _byRole.TryGetValue(dbRole, out var l) ? l : [];

    /// Тролл-пик этого чемпиона на этой роли; null — чемпион на роли обычный.
    public static TrollPick? Find(int champ, string dbRole) =>
        ForRole(dbRole).FirstOrDefault(p => p.ChampionId == champ);

    /// <summary>
    /// Скачать список. true — прочитан (или файла на сайте нет: тролл-пиков
    /// пока не выгружали, повторять незачем). false — сеть: повторит разогрев.
    /// Зовут разогрев на запуске, сторож патчей раз в три часа и песочница.
    /// Для разработки до выкладки — файл из COUNTERPLAY_TROLL_FILE.
    /// </summary>
    public static async Task<bool> LoadAsync(CancellationToken ct)
    {
        var dev = Environment.GetEnvironmentVariable("COUNTERPLAY_TROLL_FILE");
        if (!string.IsNullOrEmpty(dev) && File.Exists(dev))
        {
            LoadFromJson(await File.ReadAllTextAsync(dev, ct));
            Source = "файл разработки";
            Log.Write($"тролл-пики: {Count} из файла разработки");
            return true;
        }
        if (RunesClient.UseMock) { LoadMock(); Source = "макет"; return true; }
        try
        {
            using var resp = await Http.GetAsync($"{RunesClient.StatsBaseUrl}/troll.json", ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                Loaded = true;
                Source = "сайт: файла нет";
                return true;
            }
            resp.EnsureSuccessStatusCode();
            var before = Patch;
            LoadFromJson(await resp.Content.ReadAsStringAsync(ct));
            Source = "сайт";
            if (Patch != before) Log.Write($"тролл-пики: {Count}, патч {Patch}");
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return false; }
    }

    /// Разбор troll.json (формат — pipeline/export_troll.py). Проверки и
    /// дымовая кладут сюда свой список.
    public static void LoadFromJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var list = new List<TrollPick>();
        foreach (var p in root.GetProperty("picks").EnumerateArray())
        {
            double D(string name) => p.TryGetProperty(name, out var v) ? v.GetDouble() : 0;
            List<int> Ids(string name) => p.TryGetProperty(name, out var v)
                ? [.. v.EnumerateArray().Select(x => x.GetInt32())] : [];
            var build = BuildData.HeartFirst(Ids("build"));
            var key = Ids("key");
            // Первый в сборке — первый и на теге, даже если стоял в ней пятым.
            if (key.Count > 0 && build.Contains(BuildData.Heartsteel) && !key.Contains(BuildData.Heartsteel))
                key[^1] = BuildData.Heartsteel;
            list.Add(new TrollPick(
                p.GetProperty("c").GetInt32(),
                p.GetProperty("r").GetString()!,
                p.GetProperty("kind").GetString()!,
                p.GetProperty("games").GetInt32(),
                D("wr"), D("share"), D("roleShare"),
                p.TryGetProperty("cls", out var c) ? c.GetString() : null,
                D("clsShare"), D("rare"),
                p.TryGetProperty("stats", out var s) ? RunesClient.Parse(s.GetRawText()) : null)
            {
                Build = build,
                KeyItems = BuildData.HeartFirst(key),
                Keystone = (int)D("ks"),
                BuildClass = p.TryGetProperty("bcls", out var bc) ? bc.GetString() : null,
                Novel = D("novel"),
                RoleClassShare = D("roleCls"),
                ChampClassShare = D("champCls"),
                Meme = p.TryGetProperty("meme", out var mm) && mm.ValueKind == JsonValueKind.True,
            });
        }
        _byRole = list.GroupBy(p => p.Role)
                      .ToDictionary(g => g.Key, g => (IReadOnlyList<TrollPick>)g.ToList());
        Patch = root.TryGetProperty("patch", out var pt) ? pt.GetString() ?? "" : "";
        Loaded = true;
    }

    /// <summary>
    /// Руны и сборка тролл-пика для панели. У сборки вида build файл связки
    /// уже в списке (ходовая сборка в нём заменена необычной); у роли — тот
    /// же файл связки с сайта, что и в обычном режиме. Пометка
    /// <see cref="ChampStats.Troll"/> — окну: подбора под состав нет, он
    /// вернул бы сборку к обычной.
    /// </summary>
    public static async Task<ChampStats?> StatsAsync(TrollPick pick, CancellationToken ct)
    {
        var stats = pick.Stats ?? await RunesClient.GetAsync(pick.ChampionId, pick.Role, ct);
        return stats is null ? null : stats with { Troll = pick };
    }

    /// Песочница: несколько знакомых тролл-пиков на каждую роль (все — офф-роли,
    /// руны и сборки — файлы связок с сайта, без сети — макет RunesClient).
    /// Зовут, когда списка нет ни на сайте, ни файлом выгрузки.
    public static void LoadMock()
    {
        (string Role, int[] Champs)[] mock =
        [
            ("top",     [202, 222, 147, 26, 20, 50]),   // Джин, Джинкс, Серафина, Зилеан, Нуну, Свейн
            ("jungle",  [202, 17, 86, 29, 63, 105]),    // Джин, Тимо, Гарен, Твич, Брэнд, Физз
            ("mid",     [86, 54, 17, 27, 20, 23]),      // Гарен, Мальфит, Тимо, Синджед, Нуну, Триндамир
            ("adc",     [85, 17, 223, 14, 74, 8]),      // Кеннен, Тимо, Таам Кенч, Сион, Хеймер, Владимир
            ("support", [17, 22, 202, 85, 86, 14]),     // Тимо, Эш, Джин, Кеннен, Гарен, Сион
        ];
        _byRole = mock.ToDictionary(m => m.Role, m => (IReadOnlyList<TrollPick>)m.Champs
            .Select((c, i) => new TrollPick(c, m.Role, "role", 900 - i * 100, 47.5, 1.2, 0.05, null, 0, 0.8, null))
            .ToList());
        Patch = "16.13";
        Loaded = true;
    }
}
