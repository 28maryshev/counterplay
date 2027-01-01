using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Counterplay;

/// <summary>Страница рун: деревья, перки, осколки — ровно то, что принимает LCU.</summary>
public sealed record RunePage(
    int Primary, int Sub,
    IReadOnlyList<int> Perks,      // 4 основных (первый — кейстоун)
    IReadOnlyList<int> Secondary,  // 2 вторичных
    IReadOnlyList<int> Shards,     // 3 осколка
    int Games, double Winrate);

/// <summary>Вариант рун для кнопки в панели.</summary>
public sealed record RuneChoice(
    int Keystone, int Games, double Winrate, double PickRate,
    RunePage Page, double VsDelta, int VsGames)
{
    // Как часто при этом кейстоуне берут каждую руну, % (выгрузка с 19.11).
    // Подбор рун меняет руну только на ту, что на этом чемпионе играют. null —
    // файл старый, долей в нём нет.

    /// Руны основного дерева — от всех игр кейстоуна.
    public IReadOnlyDictionary<int, double>? Share { get; init; }

    /// Руны вторичного дерева — от игр с этим вторичным деревом. Осколков в
    /// долях нет: их меняют под состав на любом чемпионе.
    public IReadOnlyDictionary<int, IReadOnlyDictionary<int, double>>? SubShare { get; init; }

    /// Сами вторичные деревья — от игр кейстоуна (с 19.11): подбор меняет
    /// дерево только на то, что с этим кейстоуном играют.
    public IReadOnlyDictionary<int, double>? SubPick { get; init; }

    /// Насколько кейстоун против этого оппонента лучше прочих кейстоунов, п.п.
    /// VsDelta — это и сама линия, и руна: Шае против Зиггса тяжело с любыми
    /// (Темп −2,4, Завоеватель −2,3, Натиск −2,2), и «−2,3» о Завоевателе не
    /// говорит ничего. VsEdge — его поправка минус средняя поправка прочих;
    /// 0 — своей поправки нет или сравнить не с чем.
    public double VsEdge { get; init; }

    /// Игры ЭТОГО кейстоуна против оппонента по линии (с 07.12.2026). VsGames —
    /// игры против оппонента со всеми кейстоунами, и «(N игр)» в подсказке
    /// кейстоуна по нему говорило не о нём (письмо игрока: «хочу число для
    /// этой руны»). 0 — своих игр против оппонента нет или файл старый.
    public int VsKsGames { get; init; }
}

/// <summary>
/// Сборка: 6 слотов. Core — предметы, которые реально играли ВМЕСТЕ (у них и
/// винрейт); остальные — ходовые докупки, которыми набор добит до шести.
/// </summary>
/// Ходовой предмет чемпиона на этой роли — из чего подбирается ответ составу.
public sealed record ItemStat(int Id, int Games, double Winrate);

public sealed record BuildData(
    IReadOnlyList<int> Items, IReadOnlyList<int> Core, int Games, double Winrate,
    IReadOnlyList<int> Spells)
{
    // Правило порядка — здесь, а не в местах показа: так его получают и сборки
    // с сайта, и тролл-пики, и подбор под состав (with { Items = … }), и всё,
    // что уходит из них в клиент.
    private readonly IReadOnlyList<int> _items = HeartFirst(Items), _core = HeartFirst(Core);
    public IReadOnlyList<int> Items { get => _items; init => _items = HeartFirst(value); }
    public IReadOnlyList<int> Core { get => _core; init => _core = HeartFirst(value); }

    /// Сердце стали.
    public const int Heartsteel = 3084;

    /// <summary>
    /// Сердце стали есть в сборке — оно первое (владелец, 31.12): здоровье оно
    /// копит всю игру, поэтому каждый купленный раньше него предмет ему в минус. Остальные
    /// предметы порядка не меняют. Свои страницы игрока сюда не попадают.
    /// </summary>
    public static IReadOnlyList<int> HeartFirst(IReadOnlyList<int> items) =>
        items.Count > 1 && items[0] != Heartsteel && items.Contains(Heartsteel)
            ? [Heartsteel, .. items.Where(i => i != Heartsteel)] : items;
}

/// <summary>Пара заклинаний призывателя и как с ней играют. Порядок не значит ничего.</summary>
public sealed record SpellPair(int A, int B, int Games, double Winrate);

/// <summary>Данные по связке чемпион+роль (то, что отдаёт сервер).</summary>
public sealed record ChampStats(
    int ChampionId, string Role, string Patch, int Games,
    IReadOnlyList<RuneChoice> Keystones,
    IReadOnlyDictionary<int, (int Games, Dictionary<int, double> Deltas)> Vs,
    IReadOnlyList<BuildData> Builds,    // ходовая и, если есть, вторая; предметы в порядке покупки
    IReadOnlyList<ItemStat> Items)      // ходовые предметы чемпиона — материал для подбора под врагов
{
    /// Пары заклинаний, которые на чемпионе берут чаще всего (до трёх).
    public IReadOnlyList<SpellPair> SpellPairs { get; init; } = [];

    /// Что из заклинаний берут против каких врагов. null — базы ещё не набралось.
    public SpellVs? SpellVs { get; init; }

    /// Поправки кейстоунов против ВТОРОГО бот-лейнера врага (выгрузка с
    /// 20.11): у стрелка — против вражеского саппорта, у саппорта — против
    /// стрелка. Vs — против прямого оппонента (той же роли). Линия на боте два
    /// на два, и владелец (20.11): «руны на боте должны учитывать пики двух
    /// врагов». Пусто — не бот или данных ещё нет.
    public IReadOnlyDictionary<int, (int Games, Dictionary<int, double> Deltas)> VsDuo { get; init; } =
        new Dictionary<int, (int, Dictionary<int, double>)>();

    /// Как чемпион выигрывает с каждой мелкой руной против каждого соперника
    /// по линии (выгрузка с 20.11, сбор — с 19.11): по ним подбор рун сверяет
    /// правила «против наскока — Костяная броня» с цифрами. Пусто — данных нет.
    public IReadOnlyDictionary<int, PerkVsFoe> PerkVs { get; init; } = new Dictionary<int, PerkVsFoe>();

    /// Игры каждого кейстоуна против каждого оппонента по линии: оппонент →
    /// кейстоун → игры (из того же «vs», с 07.12.2026). Поправки в Vs уже
    /// ужаты к линии, и по ним игр кейстоуна не восстановить.
    public IReadOnlyDictionary<int, IReadOnlyDictionary<int, int>> VsKeystoneGames { get; init; } =
        new Dictionary<int, IReadOnlyDictionary<int, int>>();

    /// Тролл-пик (режим «Тролл-пики», TrollPicks): панель показывает его руны
    /// и сборку как есть — без подбора под состав, который вернул бы сборку
    /// к обычной. null — обычная связка.
    public TrollPick? Troll { get; init; }
}

/// Игры против одного соперника по линии: всего и с каждой ходовой мелкой
/// руной (реже 3% игр чемпиона — не выгружаются).
public sealed record PerkVsFoe(int Games, int Wins, IReadOnlyDictionary<int, (int Games, int Wins)> Perks);

/// <summary>
/// Клиент статистики рун/билдов. Данные лежат на сервере готовыми JSON
/// (counterplays.com/api/stats), кэшируются Cloudflare и в памяти процесса.
///
/// Запрос идёт ОДИН раз за драфт (когда чемпион выбран), а не на каждый ховер,
/// поэтому сеть тут не мешает. Плюс предзагрузка: как только движок посчитал
/// рекомендации, тянем данные для топ-кандидатов заранее — к моменту пика они
/// уже в памяти.
///
/// Чего нет в манифесте — того нет и в интерфейсе: фичи включаются сами, когда
/// на сервере накопится достаточная выборка.
/// </summary>
public static class RunesClient
{
    private const string LiveUrl = "https://counterplays.com/api/stats/v1";

    /// <summary>
    /// Подменить сервер. Нужно ПРОВЕРКАМ: они поднимают у себя крошечный сервер
    /// и гасят его, когда надо изобразить пропавшую сеть. В работе всегда null.
    /// </summary>
    public static string? BaseUrlOverride { get; set; }

    private static string BaseUrl => BaseUrlOverride ?? LiveUrl;

    /// Адрес выгрузок (v1) — им же берётся список тролл-пиков (TrollPicks).
    internal static string StatsBaseUrl => BaseUrl;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };
    private static readonly Dictionary<string, ChampStats?> Cache = new();
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static HashSet<string>? _available;   // "157-mid" — что есть на сервере
    private static Dictionary<int, string> _mainRole = new();  // champ → основная роль
    private static string? _patch;

    /// Тестовый режим (dotnet run test): реальных рун в базе ещё нет, поэтому
    /// панель наполняем правдоподобными моками — чтобы обкатать вид и импорт.
    public static bool UseMock { get; set; }

    /// <summary>
    /// Подтянуть манифест (что доступно). true — загрузился. Тихо: нет сети —
    /// прежний список, если он был, остаётся в силе.
    ///
    /// Зовут трое: разогрев на запуске (повторяет, пока не выйдет), сторож
    /// патчей раз в три часа (руны нового патча сайт выкладывает не в день
    /// патча) и пик, если списка всё ещё нет (<see cref="EnsureManifestAsync"/>).
    /// </summary>
    public static async Task<bool> LoadManifestAsync(CancellationToken ct)
    {
        if (UseMock) { _patch = "16.13"; _available = null; return true; }

        _manifestTriedAt = DateTime.UtcNow;
        try
        {
            var json = await Http.GetStringAsync($"{BaseUrl}/manifest.json", ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var patch = root.GetProperty("patch").GetString();
            var available = root.GetProperty("available").EnumerateArray()
                                .Select(x => x.GetString()!).ToHashSet();
            var mainRole = new Dictionary<int, string>();
            if (root.TryGetProperty("mainRole", out var mr))
                foreach (var p in mr.EnumerateObject())
                    mainRole[int.Parse(p.Name)] = p.Value.GetString()!;

            // Сменился патч рун — файлы связок прошлого патча из памяти долой:
            // в ключе кэша патча нет, и без этого панель до перезапуска
            // показывала бы прошлые руны.
            if (_patch is not null && patch != _patch)
            {
                await Gate.WaitAsync(ct);
                try { Cache.Clear(); }
                finally { Gate.Release(); }
                _items.Clear();
            }

            // Список целиком готов — только теперь подменяем: пик читает его
            // из другого потока и не должен застать половину.
            _mainRole = mainRole;
            _patch = patch;
            _available = available;
            return true;
        }
        catch { return false; }
    }

    // Когда последний раз спрашивали список: пик зовёт EnsureManifestAsync на
    // каждое событие драфта, и без паузы сайт засыпали бы запросами.
    private static DateTime _manifestTriedAt = DateTime.MinValue;
    private static readonly TimeSpan RetryGap = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Список связок — к моменту пика. Не загрузился на запуске (не было сети)
    /// или ещё не успел (программу открыли посреди драфта) — спрашиваем тут же,
    /// не дожидаясь разогрева. Раньше в обоих случаях панель рун не появлялась
    /// до перезапуска программы.
    /// </summary>
    public static async Task<bool> EnsureManifestAsync(CancellationToken ct)
    {
        if (ManifestLoaded) return true;
        if (DateTime.UtcNow - _manifestTriedAt < RetryGap) return false;
        return await LoadManifestAsync(ct);
    }

    /// Загрузился ли манифест. Отличает «связки нет в данных» от «мы вообще не
    /// знаем, что есть на сервере» — снаружи это выглядит одинаково.
    public static bool ManifestLoaded => UseMock || _available is not null;

    /// Есть ли данные по связке (иначе панель не показываем).
    public static bool Has(int champ, string role) =>
        UseMock || _available?.Contains($"{champ}-{role}") == true;

    /// <summary>
    /// Роль для показа рун. Если клиент раскрыл позицию (ranked/normal draft) —
    /// берём её. Если нет (custom games, блайнд) — основную роль чемпиона из
    /// данных: руны почти не зависят от того, куда встал соперник.
    /// </summary>
    public static string? ResolveRole(int champ, string lcuRole)
    {
        if (UseMock) return string.IsNullOrEmpty(lcuRole) ? "mid" : lcuRole;
        if (!string.IsNullOrEmpty(lcuRole) && Has(champ, lcuRole)) return lcuRole;
        return _mainRole.GetValueOrDefault(champ);   // null → данных по чемпиону нет
    }

    /// <summary>
    /// Данные по связке. null — нет данных или сети.
    ///
    /// В памяти остаётся только то, что пришло. «Нет» не запоминается: раньше
    /// моргнувшая сеть или предзагрузка до списка связок оставляли чемпиона без
    /// рун до перезапуска программы. Не пришло — следующий вызов спросит снова,
    /// но не раньше чем через несколько секунд (предзагрузка зовёт часто).
    /// </summary>
    public static async Task<ChampStats?> GetAsync(int champ, string role, CancellationToken ct)
    {
        if (UseMock) return Mock(champ, role);

        var key = $"{champ}-{role}";
        await Gate.WaitAsync(ct);
        try
        {
            if (Cache.TryGetValue(key, out var cached)) return cached;
        }
        finally { Gate.Release(); }

        var patch = _patch;
        if (!Has(champ, role) || patch is null) return null;
        if (_failedAt.TryGetValue(key, out var failed) && DateTime.UtcNow - failed < RetryGap)
            return null;

        ChampStats stats;
        try
        {
            var json = await Http.GetStringAsync($"{BaseUrl}/{patch}/{key}.json", ct);
            stats = Parse(json);
        }
        catch
        {
            // Сеть моргнула — панель пока не появится, спросим ещё.
            _failedAt[key] = DateTime.UtcNow;
            return null;
        }
        _failedAt.TryRemove(key, out _);

        await Gate.WaitAsync(ct);
        try { if (patch == _patch) Cache[key] = stats; }
        finally { Gate.Release(); }
        if (stats is { Items.Count: > 0 })
        {
            _items[key] = stats.Items.Select(i => i.Id).ToHashSet();
            ItemsLoaded?.Invoke();
        }
        return stats;
    }

    // ── Ходовые предметы: отдельно и без ожидания ────────────────────────
    //
    // Контр-предметы в карточке пика рисуются синхронно, посреди отрисовки, и
    // ждать сеть там нельзя. Поэтому то, что уже загрузилось, лежит здесь
    // отдельным слепком: спросил — либо есть, либо нет.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, HashSet<int>> _items = new();

    // Когда связка последний раз не пришла — пауза перед следующей попыткой.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _failedAt = new();

    /// Позвать, когда подъехали предметы очередного чемпиона: вид, нарисованный
    /// раньше, про них не знал и его стоит пересобрать.
    public static Action? ItemsLoaded;

    /// <summary>
    /// Ходовые предметы чемпиона на роли — ТОЛЬКО из памяти, без сети.
    /// null — ещё не загрузились или данных нет вовсе; звать с этим значением
    /// надо осторожно: «не знаем» и «не собирает» это разные вещи.
    /// </summary>
    public static IReadOnlyCollection<int>? CachedItems(int champ, string role) =>
        _items.TryGetValue($"{champ}-{role}", out var v) ? v : null;

    /// <summary>
    /// Предзагрузка по парам «чемпион + роль». Кандидаты все на одной роли, а
    /// вот у врагов роли разные, и одной на всех тут не обойтись.
    /// </summary>
    public static void PrefetchRoles(IEnumerable<(int Champ, string Role)> pairs, CancellationToken ct)
    {
        foreach (var (champ, lcuRole) in pairs)
        {
            if (champ == 0) continue;
            var role = ResolveRole(champ, lcuRole);
            if (role is null) continue;
            if (CachedItems(champ, role) is not null) continue;
            var c = champ; var r = role;
            _ = Task.Run(() => GetAsync(c, r, ct), ct);
        }
    }

    /// Предзагрузка для кандидатов (чтобы к моменту пика данные уже были).
    public static void Prefetch(IEnumerable<int> champs, string role, CancellationToken ct)
    {
        foreach (var c in champs.Take(3))
        {
            var champ = c;
            _ = Task.Run(() => GetAsync(champ, role, ct), ct);
        }
    }

    // ── Моки для тестового режима ────────────────────────────────────────
    // Правдоподобные страницы рун реальных деревьев: Точность, Доминирование,
    // Колдовство. Цифры выдуманы — это стенд для UI, а не рекомендация.
    private static ChampStats Mock(int champ, string role)
    {
        var rnd = new Random(champ * 31 + role.GetHashCode());
        double W(double b) => Math.Round(b + rnd.NextDouble() * 3 - 1.5, 1);

        RuneChoice Make(int keystone, int primary, int sub, int[] perks, int[] second, double wr, double pick, int games)
            => new(keystone, games, W(wr), pick,
                   new RunePage(primary, sub, perks, second, [5008, 5008, 5001], games / 2, W(wr)),
                   0, 0);

        // Набор зависит от чемпиона: с одинаковыми рунами на всех песочница
        // бесполезна — на ней не видно ни разницы между чемпионами, ни того, как
        // панель ведёт себя на самом деле.
        var tags = DataDragon.ClassTags(champ);
        // Класс важнее оценки урона: у Riot в описании Браума «магии» больше, чем
        // «атаки», и проверка на мага утаскивала танка-саппорта в набор с Кометой
        // и Аери. Сначала смотрим, кто он по роли, и только потом — чем бьёт.
        var style = tags.Contains("Tank") || tags.Contains("Support") ? "tank"
                  : DataDragon.IsApChampion(champ) ? "ap"
                  : "ad";

        var list = style switch
        {
            // Колдовство: Аери / Комета / Электрокинетик
            "ap" => new List<RuneChoice>
            {
                Make(8214, 8200, 8300, [8214, 8226, 8210, 8237], [8306, 8345], 52.0, 44, 4310),
                Make(8229, 8200, 8100, [8229, 8226, 8210, 8237], [8139, 8135], 51.3, 33, 3120),
                Make(8112, 8100, 8200, [8112, 8143, 8136, 8135], [8226, 8210], 50.4, 16, 1580),
            },
            // Стойкость: Хватка / Последствия / Хранитель
            "tank" => new List<RuneChoice>
            {
                Make(8437, 8400, 8300, [8437, 8446, 8429, 8451], [8306, 8345], 52.6, 48, 5010),
                Make(8439, 8400, 8200, [8439, 8446, 8429, 8451], [8226, 8210], 51.8, 29, 2870),
                Make(8465, 8400, 8100, [8465, 8446, 8473, 8242], [8139, 8135], 50.7, 15, 1490),
            },
            // Точность: Завоеватель / Первый удар / Град клинков
            _ => new List<RuneChoice>
            {
                Make(8010, 8000, 8100, [8010, 9111, 9104, 8014], [8139, 8135], 52.4, 46, 4820),
                Make(8005, 8000, 8200, [8005, 9111, 9104, 8014], [8226, 8210], 51.1, 31, 3240),
                Make(9923, 8100, 8000, [9923, 8143, 8136, 8135], [9111, 8014], 50.2, 14, 1470),
            },
        };

        // Поправки против «оппонента» — тоже мок, но в правдоподобных пределах.
        var vs = new Dictionary<int, (int, Dictionary<int, double>)>();
        foreach (var opp in new[] { 122, 238, 157, 86, 92 })
            vs[opp] = (rnd.Next(60, 260), new Dictionary<int, double>
            {
                [8010] = Math.Round(rnd.NextDouble() * 4 - 2, 1),
                [8112] = Math.Round(rnd.NextDouble() * 4 - 2, 1),
                [8369] = Math.Round(rnd.NextDouble() * 4 - 2, 1),
            });

        // Сборки по 6 слотов: core (реально сыгранный набор) + докупки.
        // Предметы — тоже по типу чемпиона: подбор под состав врагов выбирает
        // только из того, что чемпион реально собирает, и на общем списке его
        // было бы не проверить.
        var itemPool = style switch
        {
            "ap"   => new[] { 3020, 6653, 3157, 3089, 3135, 4645, 3165, 3111, 3102, 3116, 3152, 3137 },
            "tank" => new[] { 3047, 3111, 3068, 3075, 3110, 3143, 3193, 3065, 3001, 3050, 3084, 8020 },
            _      => new[] { 3006, 3031, 6673, 3072, 3036, 3026, 3047, 6672, 3153,
                              3033, 3095, 3156, 3161, 6676, 3143, 3139 },
        };
        // Порядок полки — свой у каждого чемпиона. Иначе все маги в песочнице
        // получают одну и ту же сборку, и подбор под состав выглядит поломанным:
        // разница между строками есть, а между чемпионами нет.
        //
        // Ситуативные предметы (магзащита, броня, срез лечения, пробивание)
        // уводим в хвост: в боевых данных стандартная сборка редко содержит их
        // все сразу, а если они попадают в первые шесть слотов, подбору просто
        // нечего добавить — он молчит, и кажется, что он сломан.
        bool Situational(int id)
        {
            var f = ItemFacts.Of(id);
            return f is not null && (f.AntiHeal || f.PercentPen || f.Tenacity
                                     || f.Armor >= 30 || f.MagicResist >= 30);
        }
        itemPool = itemPool
            .OrderBy(Situational)
            .ThenBy(x => (x * 7 + champ * 13) % 101)
            .ToArray();

        // Вторая сборка есть не у всех: у чётных чемпионов (Шен) — есть, у
        // нечётных (Браум) — нет, и песочница показывает оба вида панели.
        // Предметы — в порядке покупки, и докупка стоит между предметами ядра,
        // как в живых данных: ходовой предмет часто берут раньше редкого из ядра.
        var six = new Func<int, int[]>(shift => itemPool.Skip(shift).Take(6).ToArray());
        int[] Core(int[] s) => [s[0], s[2], s[3]];
        var builds = new List<BuildData>
        {
            new(six(0), Core(six(0)), 1830, W(53.7), [4, 12]),
        };
        if (champ % 2 == 0)
            builds.Add(new(six(6), Core(six(6)), 1240, W(52.9), [4, 12]));
        // Ходовые предметы для песочницы: те же, что в сборках выше, — чтобы
        // подбор под состав было на чём проверить без сети.
        var mockItems = itemPool
            .Select((id, i) => new ItemStat(id, 900 - i * 40, W(52.0 - i * 0.1)))
            .ToList();
        return new ChampStats(champ, role, "16.13", 9530, list, vs, builds, mockItems)
        {
            SpellPairs = [new(4, 12, 6100, W(52.0)), new(4, 14, 2300, W(51.4)), new(4, 3, 700, W(50.6))],
        };
    }

    /// Разбор JSON сервера (формат — pipeline/export_runes.py).
    public static ChampStats Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;

        var keystones = new List<RuneChoice>();
        foreach (var k in r.GetProperty("keystones").EnumerateArray())
        {
            var p = k.GetProperty("page");
            var page = new RunePage(
                p.GetProperty("primary").GetInt32(),
                p.GetProperty("sub").GetInt32(),
                p.GetProperty("perks").EnumerateArray().Select(x => x.GetInt32()).ToList(),
                p.GetProperty("secondary").EnumerateArray().Select(x => x.GetInt32()).ToList(),
                p.GetProperty("shards").EnumerateArray().Select(x => x.GetInt32()).ToList(),
                p.GetProperty("games").GetInt32(),
                p.GetProperty("wr").GetDouble());

            keystones.Add(new RuneChoice(
                k.GetProperty("id").GetInt32(),
                k.GetProperty("games").GetInt32(),
                k.GetProperty("wr").GetDouble(),
                k.GetProperty("pick").GetDouble(),
                page, 0, 0)
            {
                Share = k.TryGetProperty("share", out var sh) ? Shares(sh) : null,
                SubShare = k.TryGetProperty("subShare", out var ss)
                    ? ss.EnumerateObject().ToDictionary(
                        x => int.Parse(x.Name), x => Shares(x.Value))
                    : null,
                SubPick = k.TryGetProperty("subPick", out var sp) ? Shares(sp) : null,
            });
        }

        // Поправки кейстоунов против соперников: vs — против прямого
        // оппонента, vsDuo — против второго бот-лейнера (с 20.11).
        Dictionary<int, (int, Dictionary<int, double>)> Deltas(string name)
        {
            var map = new Dictionary<int, (int, Dictionary<int, double>)>();
            if (r.TryGetProperty(name, out var el))
                foreach (var pair in el.EnumerateObject())
                {
                    var ks = pair.Value.GetProperty("keystones").EnumerateArray()
                        .Select(d => (d.GetProperty("id").GetInt32(),
                                      d.TryGetProperty("games", out var g) ? g.GetInt32() : 0,
                                      d.GetProperty("delta").GetDouble()))
                        .ToList();
                    map[int.Parse(pair.Name)] = (pair.Value.GetProperty("games").GetInt32(), ToLane(ks));
                }
            return map;
        }
        var vs = Deltas("vs");

        // Игры кейстоунов против каждого оппонента — для подписей «(N игр)».
        Dictionary<int, IReadOnlyDictionary<int, int>> KsGames(string name)
        {
            var map = new Dictionary<int, IReadOnlyDictionary<int, int>>();
            if (r.TryGetProperty(name, out var el))
                foreach (var pair in el.EnumerateObject())
                    map[int.Parse(pair.Name)] = pair.Value.GetProperty("keystones").EnumerateArray()
                        .Where(d => d.TryGetProperty("games", out _))
                        .ToDictionary(d => d.GetProperty("id").GetInt32(), d => d.GetProperty("games").GetInt32());
            return map;
        }

        var spellsEl = r.GetProperty("spells");
        var spells = spellsEl.GetArrayLength() > 0
            ? spellsEl[0].GetProperty("spells").EnumerateArray().Select(x => x.GetInt32()).ToList()
            : new List<int>();
        var pairs = spellsEl.EnumerateArray()
            .Select(s => (Ids: s.GetProperty("spells").EnumerateArray().Select(x => x.GetInt32()).ToList(), El: s))
            .Where(s => s.Ids.Count >= 2)
            .Select(s => new SpellPair(s.Ids[0], s.Ids[1],
                s.El.TryGetProperty("games", out var g) ? g.GetInt32() : 0,
                s.El.TryGetProperty("wr", out var w) ? w.GetDouble() : 0))
            .ToList();

        // Ходовая сборка и вторая — только с меткой alt: её ставит выгрузка,
        // когда вторая правда другая и выигрывает на тысячах игр. В файлах до
        // 02.11 вторыми шли сборки, отличавшиеся двумя предметами, хоть с 46%
        // побед, — без метки такие не показываем.
        var builds = r.GetProperty("builds").EnumerateArray()
            .Where((b, i) => i == 0 || b.TryGetProperty("alt", out var alt) && alt.ValueKind == JsonValueKind.True)
            .Take(2)
            .Select(b => new BuildData(
                b.GetProperty("items").EnumerateArray().Select(x => x.GetInt32()).ToList(),
                b.TryGetProperty("core", out var c)
                    ? c.EnumerateArray().Select(x => x.GetInt32()).ToList()
                    : [],
                b.GetProperty("games").GetInt32(),
                b.GetProperty("wr").GetDouble(),
                spells))
            .ToList();

        var items = r.TryGetProperty("items", out var itemsEl)
            ? itemsEl.EnumerateArray()
                .Select(i => new ItemStat(i.GetProperty("id").GetInt32(),
                                          i.GetProperty("games").GetInt32(),
                                          i.GetProperty("wr").GetDouble()))
                .ToList()
            : [];

        return new ChampStats(
            r.GetProperty("champion").GetInt32(),
            r.GetProperty("role").GetString()!,
            r.GetProperty("patches")[0].GetString()!,
            r.GetProperty("games").GetInt32(),
            keystones, vs, builds, items) { VsDuo = Deltas("vsDuo"), PerkVs = PerkVs(r), VsKeystoneGames = KsGames("vs"), SpellPairs = pairs, SpellVs = SpellVs.Parse(r) };
    }

    /// "perkVs": {"<соперник>": {"g": игры, "w": победы, "p": {"<руна>": [игры, победы]}}}.
    private static Dictionary<int, PerkVsFoe> PerkVs(JsonElement r)
    {
        var map = new Dictionary<int, PerkVsFoe>();
        if (!r.TryGetProperty("perkVs", out var el)) return map;
        foreach (var foe in el.EnumerateObject())
        {
            var perks = foe.Value.GetProperty("p").EnumerateObject().ToDictionary(
                x => int.Parse(x.Name), x => (x.Value[0].GetInt32(), x.Value[1].GetInt32()));
            map[int.Parse(foe.Name)] = new PerkVsFoe(
                foe.Value.GetProperty("g").GetInt32(), foe.Value.GetProperty("w").GetInt32(), perks);
        }
        return map;
    }

    /// Ужатие объёмом в выгрузке: delta = сырая × игры / (игры + K).
    private const double VsTemper = 50;   // export_runes.K

    /// Сколько игр весит «кейстоуны против этого соперника одинаковы» — для
    /// отличия кейстоуна от общей поправки линии. Разброс разницы винрейтов на
    /// n играх — около 50/√n пунктов, настоящее отличие кейстоунов против
    /// одного соперника — пункт-два: на ~600 играх шум и отличие сравниваются.
    /// До 21.11 тут было 50 (как в выгрузке) — и у Соны против Амуму Комета на
    /// 28 играх (+2,3) выходила первой мимо Пушинки на 298 (−5,3): владелец —
    /// «вчера на Соне я видел Комету в кейстоунах». По файлам сайта на 21.11:
    /// при 50 соперники меняли выбор кейстоуна в 31% сочетаний, на горстке игр
    /// (меньше 100 у выбранного) — в 12,7%; при 600 — в 11% и 2,7%.
    public const double KeystoneEdgeWeight = 600;

    /// <summary>
    /// Поправки кейстоунов против одного соперника — ужатые к линии, а не к
    /// нулю. Выгрузка ужимает каждую объёмом своих игр к нулю. Но поправка — в
    /// основном сама линия: Кай'Се против Треша тяжело с любым кейстоуном
    /// (Темп −4,8 на 358 играх), и кейстоун с горсткой игр (Натиск: +0,5 на 13)
    /// выходил «на пять пунктов лучше» только оттого, что про него почти ничего
    /// не известно (владелец, 20.11: «хочу, чтобы в релизе руны отрабатывали как
    /// надо» — нашлось на настоящих файлах). Здесь сырые поправки
    /// восстанавливаются; общая для линии — средняя по играм, ужатая всеми
    /// играми против соперника; отличие кейстоуна от неё — ужатое его играми
    /// с весом <see cref="KeystoneEdgeWeight"/>. Без игр у кейстоуна (файлы до
    /// выгрузки игр) — как есть.
    /// </summary>
    public static Dictionary<int, double> ToLane(IReadOnlyList<(int Id, int Games, double Delta)> ks)
    {
        if (ks.Count == 0 || ks.Any(k => k.Games <= 0))
            return ks.ToDictionary(k => k.Id, k => k.Delta);
        var raw = ks.Select(k => (k.Id, k.Games, Raw: k.Delta * (k.Games + VsTemper) / k.Games)).ToList();
        double total = raw.Sum(k => k.Games);
        var lane = raw.Sum(k => k.Raw * k.Games) / total;
        var laneShrunk = lane * total / (total + VsTemper);
        return raw.ToDictionary(k => k.Id, k => laneShrunk + (k.Raw - lane) * k.Games / (k.Games + KeystoneEdgeWeight));
    }

    /// {"8017": 33.2, …} → руна → доля.
    private static IReadOnlyDictionary<int, double> Shares(JsonElement e) =>
        e.EnumerateObject().ToDictionary(x => int.Parse(x.Name), x => x.Value.GetDouble());

    /// <summary>
    /// Итоговые варианты для панели: база + поправка на оппонента.
    ///
    /// Поправка ДОБАВЛЯЕТСЯ к базовому винрейту, а не заменяет его: пары
    /// матчапов тонкие (~60 игр на патч), чистый винрейт по ним был бы шумом.
    /// На сервере дельта уже темперирована объёмом выборки.
    /// </summary>
    /// Реже этого кейстоун на роли вариантом не показываем, % игр связки.
    public const double MinKeystonePick = 2.0;

    /// Вариантов два: третье место панели — подбор рун под состав
    /// (<see cref="RuneAdvisor"/>).
    /// duoId — второй бот-лейнер врага (у стрелка — саппорт, у саппорта —
    /// стрелок): его поправка прибавляется к поправке против оппонента. Окно
    /// вариантов его не передаёт — там заголовок «против оппонента»; передаёт
    /// подбор рун.
    public static IReadOnlyList<RuneChoice> Choices(ChampStats s, int? opponentId, int count = 2,
                                                    int? duoId = null)
    {
        var (direct, vsGames) = Against(s.Vs, opponentId);
        var (duo, duoGames) = Against(s.VsDuo, duoId);

        // Поправка против соперника — в основном сама линия, одна на все
        // кейстоуны. Кейстоуну без своей поправки (игр с ним против этого
        // соперника мало) — средняя по прочим, а не ноль: иначе на тяжёлой
        // линии он выходил бы на пару пунктов лучше только из-за пустоты.
        // Соперников на боте двое — поправки складываются.
        static double Fill(Dictionary<int, double> d, int ks) =>
            d.TryGetValue(ks, out var x) ? x : d.Count > 0 ? d.Values.Average() : 0;
        double Delta(int ks) => Fill(direct, ks) + Fill(duo, ks);
        bool Own(int ks) => direct.ContainsKey(ks) || duo.ContainsKey(ks);

        // Кейстоун, который на роли почти не берут, вариантом не бывает. Его
        // отсекает и выгрузка (MIN_KEYSTONE_SHARE), но файлы до 19.11 и кэш
        // Cloudflare ещё держат такие: у Эш стрелком первой стояла Хватка
        // нежити на 0,04% игр. Если ходовых нет вовсе — берём что есть.
        var common = s.Keystones.Where(k => k.PickRate >= MinKeystonePick).ToList();
        var pool = common.Count > 0 ? common : s.Keystones;
        // Руны другого варианта сборки к этой не ставим: их цифры — от тех, кто
        // собирает другие предметы (BuildPath).
        var foreign = BuildPath.ForeignKeystones(s);
        if (foreign.Count > 0 && pool.Any(k => !foreign.Contains(k.Keystone)))
            pool = [.. pool.Where(k => !foreign.Contains(k.Keystone))];
        // Чем кейстоун лучше прочих против этих соперников.
        double Edge(int ks) =>
            Own(ks) && pool.Count > 1
                ? Delta(ks) - pool.Where(k => k.Keystone != ks).Average(k => Delta(k.Keystone))
                : 0;
        var scored = pool
            .Select(k => k with
            {
                VsDelta = Delta(k.Keystone),
                // Игры против оппонента по линии. До 07.12.2026 сюда прибавлялись
                // игры против второго бот-лейнера, и одна игра шла дважды: в ней
                // встречаешь обоих.
                VsGames = vsGames,
                VsKsGames = opponentId is { } o && s.VsKeystoneGames.TryGetValue(o, out var kg)
                    ? kg.GetValueOrDefault(k.Keystone) : 0,
                VsEdge = Edge(k.Keystone),
            })
            .OrderByDescending(k => k.Winrate + k.VsDelta)
            .ToList();

        if (scored.Count <= count) return scored;

        // Не только винрейт: самый ХОДОВОЙ кейстоун обязан быть в паре. Иначе
        // можно показать экзотику с высоким винрейтом на малой выборке и не
        // показать то, что реально играют 60% людей.
        var picked = new List<RuneChoice> { scored[0] };
        var meta = scored.OrderByDescending(k => k.PickRate).First();
        if (meta.Keystone != picked[0].Keystone) picked.Add(meta);

        foreach (var k in scored)
        {
            if (picked.Count >= count) break;
            if (picked.Any(p => p.Keystone == k.Keystone)) continue;
            picked.Add(k);
        }

        return picked.OrderByDescending(k => k.Winrate + k.VsDelta).ToList();
    }

    /// Поправки кейстоунов против одного соперника и число игр против него.
    private static (Dictionary<int, double> Deltas, int Games) Against(
        IReadOnlyDictionary<int, (int Games, Dictionary<int, double> Deltas)> map, int? id) =>
        id is { } x && map.TryGetValue(x, out var v) ? (v.Deltas, v.Games) : ([], 0);
}
