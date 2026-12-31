using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Counterplay;

/// <summary>
/// Иконки контр-предметов (фикс. набор из ItemValue.CounterItems). Грузятся один
/// раз при старте с Data Dragon, кэшируются на диск (%APPDATA%\Counterplay\items).
/// </summary>
public static class ItemIcons
{
    // Набор = все предметы, что может вернуть ItemValue.CounterItems. Список
    // берём ИЗ НЕГО, а не переписываем сюда: пока он был отдельной строкой, у
    // нового предмета не оказывалось иконки — и он молча пропадал из показа.
    public static readonly int[] Ids = ItemValue.All;
    private static readonly Dictionary<int, ImageSource> _icons = new();

    // Картинки кэшируем ПО ПАТЧУ: Riot их перерисовывает, а кэш по одному id
    // держал бы прошлую картинку вечно.
    private static string CacheDir() => Path.Combine(
        AppPaths.Root, "items", DataDragon.Version);

    /// Чистит картинки прошлых патчей — их больше никто не попросит.
    private static void SweepOldCaches()
    {
        try
        {
            var root = Path.Combine(
                AppPaths.Root, "items");
            if (!Directory.Exists(root)) return;
            foreach (var dir in Directory.GetDirectories(root))
                if (Path.GetFileName(dir) != DataDragon.Version)
                    try { Directory.Delete(dir, recursive: true); } catch { }
            // То, что лежало в корне до разделения по патчам.
            foreach (var old in Directory.GetFiles(root, "*.png"))
                try { File.Delete(old); } catch { }
        }
        catch { /* не убралось — место копеечное */ }
    }

    public static async Task PreloadAsync(CancellationToken ct)
    {
        var ver = DataDragon.Version;
        var cacheDir = CacheDir();
        try { Directory.CreateDirectory(cacheDir); } catch { }
        SweepOldCaches();

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        foreach (var id in Ids)
        {
            try
            {
                var path = Path.Combine(cacheDir, $"{id}.png");
                byte[] bytes;
                if (File.Exists(path))
                {
                    bytes = await File.ReadAllBytesAsync(path, ct);
                }
                else
                {
                    bytes = await http.GetByteArrayAsync(
                        $"https://ddragon.leagueoflegends.com/cdn/{ver}/img/item/{id}.png", ct);
                    try { await File.WriteAllBytesAsync(path, bytes, ct); } catch { }
                }
                using var ms = new MemoryStream(bytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.StreamSource = ms;
                bmp.DecodePixelWidth = 48;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                _icons[id] = bmp;
            }
            catch { /* нет иконки — не критично */ }
        }
    }

    public static ImageSource? Get(int id) => _icons.TryGetValue(id, out var img) ? img : null;

    // Названия предметов + карта компонентов (из чего собирается). Грузим один раз.
    private static Dictionary<int, string>? _names;
    // Что предмет делает — текстом, на языке игрока. Для подсказки при наведении:
    // по одной иконке не вспомнить, что даёт Кинжал павшего короля, а сборка из
    // шести незнакомых значков ничего не объясняет.
    private static Dictionary<int, string> _descs = new();
    // Сырая разметка описания: из неё делается раскрашенная подсказка.
    private static Dictionary<int, string> _raw = new();
    // Она же по-английски. Нужна, чтобы опознать характеристику и поставить
    // рядом нужный значок: «50 силы умений» — это просто текст, а вот в
    // английской строке того же номера видно, что это Ability Power. Порядок
    // строк у Riot одинаков во всех языках.
    private static Dictionary<int, string> _rawEn = new();
    // Цена: столько же во всех языках, поэтому берём заодно с названиями.
    private static Dictionary<int, int> _cost = new();
    private static Dictionary<int, int[]> _from = new();   // id → прямые компоненты

    // Что продаёт магазин Ущелья: номер → метки Riot. Список окна «Настроить».
    private static IReadOnlyDictionary<int, string[]> _shop = new Dictionary<int, string[]>();

    private static string? _namesLocale;
    private static string? _namesVersion;

    /// Названия предметов загружены.
    public static bool NamesLoaded => _names is { Count: > 0 };

    /// Названия, описания и ЦЕНЫ предметов. Перечитываем и при смене языка, и
    /// при выходе патча: Riot правит цены и характеристики вместе с балансом,
    /// и показывать прошлые — врать игроку.
    public static async Task LoadNamesAsync(string locale, CancellationToken ct)
    {
        // Пустой список — это неудача прошлой попытки (нет сети), а не «уже
        // загружено»: иначе повтор из разогрева проходил бы мимо.
        if (_namesLocale == locale && _namesVersion == DataDragon.Version && NamesLoaded)
            return;
        _namesLocale = locale;
        _namesVersion = DataDragon.Version;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            var json = await http.GetStringAsync(
                $"https://ddragon.leagueoflegends.com/cdn/{DataDragon.Version}/data/{locale}/item.json", ct);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var map = new Dictionary<int, string>();
            var descs = new Dictionary<int, string>();
            var raw = new Dictionary<int, string>();
            var cost = new Dictionary<int, int>();
            var from = new Dictionary<int, int[]>();
            var shop = new Dictionary<int, string[]>();
            foreach (var it in doc.RootElement.GetProperty("data").EnumerateObject())
            {
                if (!int.TryParse(it.Name, out var id)) continue;
                if (it.Value.TryGetProperty("name", out var n)) map[id] = n.GetString() ?? "";
                if (it.Value.TryGetProperty("description", out var d))
                {
                    raw[id] = d.GetString() ?? "";
                    descs[id] = CleanDesc(raw[id]);
                }
                if (it.Value.TryGetProperty("gold", out var g)
                    && g.TryGetProperty("total", out var tot) && tot.TryGetInt32(out var price))
                    cost[id] = price;
                if (it.Value.TryGetProperty("from", out var f) && f.ValueKind == JsonValueKind.Array)
                    from[id] = f.EnumerateArray()
                                .Select(x => int.TryParse(x.GetString(), out var c) ? c : 0)
                                .Where(c => c > 0).ToArray();
                if (InShop(id, it.Value)) shop[id] = Tags(it.Value);
            }
            _names = map;
            _descs = descs;
            _raw = raw;
            _rawEn = locale == "en_US" ? raw : await LoadEnglishAsync(http, ct);
            _cost = cost;
            _from = from;
            // Копии под тем же названием и ценой (питомцы леса) — одна, первая.
            _shop = shop.OrderBy(kv => kv.Key).DistinctBy(kv => (map.GetValueOrDefault(kv.Key), cost.GetValueOrDefault(kv.Key)))
                        .ToDictionary(kv => kv.Key, kv => kv.Value);
        }
        catch { _names = new Dictionary<int, string>(); }
    }

    private static string[] Tags(JsonElement v) =>
        v.TryGetProperty("tags", out var l) && l.ValueKind == JsonValueKind.Array
            ? [.. l.EnumerateArray().Select(x => x.GetString() ?? "")] : [];

    /// Можно ли купить на Ущелье. Копии для других режимов имеют шестизначные
    /// номера; предметы одного чемпиона и улучшения Орна в магазине не лежат.
    private static bool InShop(int id, JsonElement v)
    {
        static bool False(JsonElement v, string what) =>
            v.TryGetProperty(what, out var x) && x.ValueKind == JsonValueKind.False;

        if (id >= 100_000 || False(v, "inStore")) return false;
        if (v.TryGetProperty("hideFromAll", out var h) && h.ValueKind == JsonValueKind.True) return false;
        if (!v.TryGetProperty("maps", out var maps) || !maps.TryGetProperty("11", out var m)
            || m.ValueKind != JsonValueKind.True) return false;
        if (!v.TryGetProperty("gold", out var g) || False(g, "purchasable")) return false;
        return !v.TryGetProperty("requiredChampion", out _) && !v.TryGetProperty("requiredAlly", out _);
    }

    /// Предметы магазина Ущелья и метки Riot. Пусто — справочник не загружен.
    public static IReadOnlyDictionary<int, string[]> Shop => _shop;

    /// Английское описание с разметкой: по нему узнаём характеристики на любом языке.
    public static string EnglishOf(int id) => _rawEn.GetValueOrDefault(id, "");

    /// Докачать в фоне картинки предметов.
    public static Task WarmAsync(IEnumerable<int> ids, CancellationToken ct)
    {
        var dir = CacheDir();
        return IconFiles.FetchAsync(ids.Distinct().ToList().Select(id => (Path.Combine(dir, $"{id}.png"),
            $"https://ddragon.leagueoflegends.com/cdn/{DataDragon.Version}/img/item/{id}.png")), ct);
    }

    /// Картинка предмета — только с диска, без сети.
    public static ImageSource? Cached(int id)
    {
        if (_icons.TryGetValue(id, out var img)) return img;
        if (IconFiles.Read(Path.Combine(CacheDir(), $"{id}.png"), 48) is not { } bmp) return null;
        return _icons[id] = bmp;
    }

    /// Английские описания — только ради опознания характеристик. Не загрузились
    /// (нет сети) — значки просто не появятся, текст останется на месте.
    private static async Task<Dictionary<int, string>> LoadEnglishAsync(
        HttpClient http, CancellationToken ct)
    {
        try
        {
            var json = await http.GetStringAsync(
                $"https://ddragon.leagueoflegends.com/cdn/{DataDragon.Version}/data/en_US/item.json", ct);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var map = new Dictionary<int, string>();
            foreach (var it in doc.RootElement.GetProperty("data").EnumerateObject())
                if (int.TryParse(it.Name, out var id)
                    && it.Value.TryGetProperty("description", out var d))
                    map[id] = d.GetString() ?? "";
            return map;
        }
        catch { return new Dictionary<int, string>(); }
    }

    public static string NameOf(int id) => _names?.GetValueOrDefault(id) ?? $"#{id}";

    /// Предмет есть в нынешнем патче. Названия ещё не загружены (нет сети) —
    /// не знаем, и считаем, что есть: лишний значок лучше пустого блока.
    public static bool InPatch(int id) => _names is not { Count: > 0 } || _names.ContainsKey(id);

    /// Описание предмета на языке игрока. Пусто — описания нет (или ещё не
    /// загрузились): подсказка тогда покажет одно название.
    public static string DescOf(int id) => _descs.GetValueOrDefault(id, "");

    /// Описание кусками с цветом — для подсказки при наведении.
    public static IReadOnlyList<ItemDesc.Part> DescPartsOf(int id) =>
        ItemDesc.Parse(_raw.GetValueOrDefault(id, ""), _rawEn.GetValueOrDefault(id, ""));

    /// Цена предмета. 0 — неизвестна (или предмет бесплатный).
    public static int CostOf(int id) => _cost.GetValueOrDefault(id, 0);

    /// Riot отдаёт описание разметкой: «&lt;stats&gt;45 Сила умений&lt;/stats&gt;
    /// &lt;passive&gt;Освящение&lt;/passive&gt;&lt;br&gt;Лечение союзника…». Переводим её в
    /// обычный текст: характеристики отдельной строкой, каждое свойство с новой,
    /// а сказку про происхождение предмета выбрасываем — в подсказке она только
    /// занимает место.
    private static string CleanDesc(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";

        var s = Regex.Replace(raw, "<flavorText>.*?</flavorText>", "",
                              RegexOptions.Singleline | RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
        // Начало блока — с новой строки: иначе характеристики и свойства
        // сливаются в одно предложение.
        s = Regex.Replace(s, "<(stats|passive|active|rules)>", "\n", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, "<[^>]+>", " ");
        s = System.Net.WebUtility.HtmlDecode(s);
        // Пробелов от разметки много, и без чистки текст выглядит рваным.
        s = Regex.Replace(s, @"[ \t]+", " ");
        s = Regex.Replace(s, @" ?\n ?", "\n");
        s = Regex.Replace(s, @"\n{3,}", "\n\n");
        return s.Trim();
    }

    /// <summary>
    /// Предмет со всеми компонентами по порядку сборки: базовые → готовый.
    /// Для «поэтапной» покупки в наборе (Слеза → … → Манамьюн).
    /// </summary>
    public static IReadOnlyList<int> WithComponents(int id)
    {
        var acc = new List<int>();
        var seen = new HashSet<int>();
        void Add(int x)
        {
            if (!seen.Add(x)) return;
            if (_from.TryGetValue(x, out var parts))
                foreach (var c in parts) Add(c);
            acc.Add(x);   // компоненты идут перед готовым предметом
        }
        Add(id);
        return acc;
    }

    /// <summary>
    /// Иконка любого предмета — грузим по требованию (билд из статистики может
    /// содержать что угодно, заранее весь список не выкачаешь). Кэш на диске.
    /// </summary>
    public static ImageSource? GetOrLoad(int id)
    {
        if (_icons.TryGetValue(id, out var cached)) return cached;
        try
        {
            var cacheDir = CacheDir();
            Directory.CreateDirectory(cacheDir);
            var path = Path.Combine(cacheDir, $"{id}.png");

            byte[] bytes;
            if (File.Exists(path))
            {
                bytes = File.ReadAllBytes(path);
            }
            else
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                bytes = http.GetByteArrayAsync(
                    $"https://ddragon.leagueoflegends.com/cdn/{DataDragon.Version}/img/item/{id}.png")
                    .GetAwaiter().GetResult();
                try { File.WriteAllBytes(path, bytes); } catch { }
            }

            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = ms;
            bmp.DecodePixelWidth = 48;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            _icons[id] = bmp;
            return bmp;
        }
        catch { return null; }
    }
}
