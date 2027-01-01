using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace Counterplay;

/// <summary>
/// Иконки и названия рун (Data Dragon runesReforged.json). Кэш на диске —
/// иконки не меняются, качать их каждый запуск незачем.
/// </summary>
public static partial class RuneIcons
{
    private sealed record RuneInfo(int Id, string Name, string IconPath, string Desc);

    // Короткое описание руны из Data Dragon приходит с HTML-разметкой
    // (<lol-uikit-tooltipped-keyword>, <br>) — чистим до человеческого текста.
    private static string StripHtml(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = System.Text.RegularExpressions.Regex.Replace(s, "<br\\s*/?>", " ");
        s = System.Text.RegularExpressions.Regex.Replace(s, "<[^>]+>", "");
        s = System.Net.WebUtility.HtmlDecode(s);
        return System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
    }

    /// Удаляет картинки прошлых патчей: их больше никто не попросит.
    private static void SweepOldCaches()
    {
        try
        {
            var root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Counterplay", "runes");
            if (!Directory.Exists(root)) return;
            foreach (var dir in Directory.GetDirectories(root))
                if (Path.GetFileName(dir) != _loadedVersion)
                    try { Directory.Delete(dir, recursive: true); } catch { }
            // Картинки, лежавшие в корне до разделения по патчам.
            foreach (var old in Directory.GetFiles(root, "*.png"))
                try { File.Delete(old); } catch { }
        }
        catch { /* не убралось — не беда, место копеечное */ }
    }

    private static readonly Dictionary<int, RuneInfo> Runes = new();
    private static readonly Dictionary<int, string> StyleNames = new();

    // Где руна стоит: дерево и ряд (0 — кейстоуны). Подбор рун меняет руну
    // только на соседку по ряду — иначе страница выйдет такой, какую клиент не
    // примет. Ряды берём из справочника, а не помним сами: Riot переставляет и
    // заменяет руны (Аннулирующая сфера стала Аксиомой с тем же номером).
    private static readonly Dictionary<int, (int Style, int Row)> Slots = new();
    private static readonly Dictionary<int, BitmapImage> Cache = new();

    // Деревья целиком, ряд за рядом в порядке клиента, — для окна «Выбрать самому».
    private static IReadOnlyList<(int Style, IReadOnlyList<IReadOnlyList<int>> Rows)> _trees = [];

    // Значки деревьев и осколков. Осколков в справочнике Riot нет — пути свои.
    // Имена у здоровья обманчивы: сердце со стрелкой (растёт с уровнем, 5001) —
    // HealthPlus, простое (5011) — HealthScaling (владелец, 01.01.2027).
    private static readonly Dictionary<int, string> Art = new()
    {
        [5001] = "perk-images/StatMods/StatModsHealthPlusIcon.png",
        [5005] = "perk-images/StatMods/StatModsAttackSpeedIcon.png",
        [5007] = "perk-images/StatMods/StatModsCDRScalingIcon.png",
        [5008] = "perk-images/StatMods/StatModsAdaptiveForceIcon.png",
        [5010] = "perk-images/StatMods/StatModsMovementSpeedIcon.png",
        [5011] = "perk-images/StatMods/StatModsHealthScalingIcon.png",
        [5013] = "perk-images/StatMods/StatModsTenacityIcon.png",
    };

    // Картинки кэшируем ПО ПАТЧУ: Riot их перерисовывает, и кэш без номера
    // патча держал бы старую картинку вечно. Папки прошлых патчей подчищаются
    // при загрузке — иначе они копились бы каждые две недели.
    private static string CacheDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Counterplay", "runes", _loadedVersion ?? "0");

    private static string? _loadedLocale;
    private static string? _loadedVersion;

    /// Загрузить справочник рун. Повторный вызов с другой локалью или после
    /// выхода патча перезагружает названия и описания: Riot правит их вместе с
    /// балансом, и держать прошлый текст — врать игроку.
    public static async Task LoadAsync(string locale, CancellationToken ct)
    {
        // Язык интерфейса — тоже в ключе: у украинского локаль Riot та же, что у
        // английского (en_US), а поверх неё ложится свой перевод
        // (RuneIcons.Translation.cs). Без языка в ключе переключение en → uk
        // перевод бы не наложило.
        var key = $"{locale}/{Loc.Current}";
        if (_loadedLocale == key && _loadedVersion == DataDragon.Version && Runes.Count > 0)
            return;
        _loadedLocale = key;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            // Номер патча берём общий, а не спрашиваем его ещё раз: он уже
            // получен при старте и обновляется вместе с остальными данными.
            var version = DataDragon.Version;
            _loadedVersion = version;
            SweepOldCaches();

            var json = await http.GetStringAsync(
                $"https://ddragon.leagueoflegends.com/cdn/{version}/data/{locale}/runesReforged.json", ct);

            using var doc = JsonDocument.Parse(json);
            var trees = new List<(int, IReadOnlyList<IReadOnlyList<int>>)>();
            foreach (var style in doc.RootElement.EnumerateArray())
            {
                var styleId = style.GetProperty("id").GetInt32();
                StyleNames[styleId] = style.GetProperty("name").GetString() ?? "";
                if (style.TryGetProperty("icon", out var si)) Art[styleId] = si.GetString() ?? "";
                var rows = new List<IReadOnlyList<int>>();
                var row = 0;
                foreach (var slot in style.GetProperty("slots").EnumerateArray())
                {
                    foreach (var rune in slot.GetProperty("runes").EnumerateArray())
                    {
                        var id = rune.GetProperty("id").GetInt32();
                        Slots[id] = (styleId, row);
                        Runes[id] = new RuneInfo(
                            id,
                            rune.GetProperty("name").GetString() ?? "",
                            rune.GetProperty("icon").GetString() ?? "",
                            StripHtml(rune.TryGetProperty("shortDesc", out var d) ? d.GetString() ?? "" : ""));
                    }
                    rows.Add([.. slot.GetProperty("runes").EnumerateArray().Select(r => r.GetProperty("id").GetInt32())]);
                    row++;
                }
                trees.Add((styleId, rows));
            }
            _trees = trees;
            ApplyTranslation(Loc.Current);
        }
        catch { /* офлайн — иконок не будет, панель обойдётся текстом */ }
    }

    /// Справочник загружен. Пока нет — панель рун не знает ни одной руны
    /// (см. <see cref="Known"/>), и разогрев повторяет загрузку.
    public static bool Loaded => Runes.Count > 0;

    public static string NameOf(int runeId) => Runes.GetValueOrDefault(runeId)?.Name ?? $"#{runeId}";

    /// Короткое описание руны своими словами (из Data Dragon, на языке интерфейса).
    public static string DescOf(int runeId) => Runes.GetValueOrDefault(runeId)?.Desc ?? "";

    /// Знаем ли мы такую руну. Riot убирает руны между сезонами (напр. Eyeball
    /// Collection) — старые id из статистики не должны светиться как «#8138».
    public static bool Known(int runeId) => Runes.ContainsKey(runeId);

    public static string StyleName(int styleId) => StyleNames.GetValueOrDefault(styleId, "");

    /// Дерево и ряд руны; null — такой руны в справочнике нет (или он не загружен).
    public static (int Style, int Row)? SlotOf(int runeId) =>
        Slots.TryGetValue(runeId, out var s) ? s : null;

    /// Деревья рун: дерево и его ряды (нулевой — кейстоуны).
    public static IReadOnlyList<(int Style, IReadOnlyList<IReadOnlyList<int>> Rows)> Trees => _trees;

    /// Осколок — под именем самой картинки: под номером у игрока до нового патча
    /// остались бы перепутанные сердца.
    private static string FileOf(int id) => Path.Combine(CacheDir,
        id is > 5000 and < 5100 && Art.TryGetValue(id, out var art) ? Path.GetFileName(art) : $"{id}.png");

    /// Докачать в фоне картинки всех рун, деревьев и осколков.
    public static Task WarmAsync(CancellationToken ct) => IconFiles.FetchAsync(
        Runes.Values.Where(r => r.IconPath.Length > 0).Select(r => (r.Id, r.IconPath))
            .Concat(Art.Select(a => (a.Key, a.Value))).ToList()
            .Select(x => (FileOf(x.Item1),
                          $"https://ddragon.leagueoflegends.com/cdn/img/{x.Item2}")), ct);

    /// Картинка руны, дерева или осколка — только с диска, без сети.
    public static BitmapImage? Cached(int id)
    {
        if (Cache.TryGetValue(id, out var img)) return img;
        if (IconFiles.Read(FileOf(id)) is not { } bmp) return null;
        return Cache[id] = bmp;
    }

    /// Иконка руны (с диска, иначе качаем и кэшируем).
    public static BitmapImage? Icon(int runeId)
    {
        if (Cache.TryGetValue(runeId, out var img)) return img;
        if (!Runes.TryGetValue(runeId, out var info) || info.IconPath.Length == 0) return null;

        try
        {
            Directory.CreateDirectory(CacheDir);
            var file = Path.Combine(CacheDir, $"{runeId}.png");
            if (!File.Exists(file))
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                var bytes = http.GetByteArrayAsync(
                    $"https://ddragon.leagueoflegends.com/cdn/img/{info.IconPath}").GetAwaiter().GetResult();
                File.WriteAllBytes(file, bytes);
            }

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(file);
            bmp.EndInit();
            bmp.Freeze();
            Cache[runeId] = bmp;
            return bmp;
        }
        catch { return null; }
    }
}
