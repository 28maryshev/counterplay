using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace Counterplay;

/// <summary>
/// Заклинания призывателя Ущелья: номера, названия, картинки (Data Dragon
/// summoner.json). Список берём у Riot, а не держим свой.
/// </summary>
public static class SpellIcons
{
    private sealed record Info(string Name, string File);

    private static Dictionary<int, Info> _all = [];
    private static readonly Dictionary<int, BitmapImage> Cache = [];
    private static string? _key;

    // Порядок в сетке: сначала те, что берут чаще.
    private static readonly int[] Order = [4, 14, 12, 7, 6, 3, 21, 1, 11];

    // По патчу, как у предметов: Riot картинки перерисовывает.
    private static string Root => Path.Combine(AppPaths.Root, "spells");
    private static string CacheDir => Path.Combine(Root, DataDragon.Version);

    private static void SweepOldCaches()
    {
        try
        {
            if (!Directory.Exists(Root)) return;
            foreach (var dir in Directory.GetDirectories(Root))
                if (Path.GetFileName(dir) != DataDragon.Version) Directory.Delete(dir, recursive: true);
        }
        catch { /* не убралось — место копеечное */ }
    }

    public static bool Loaded => _all.Count > 0;

    public static IReadOnlyList<int> Ids =>
        [.. _all.Keys.OrderBy(id => Array.IndexOf(Order, id) is >= 0 and var i ? i : 99).ThenBy(id => id)];

    public static string NameOf(int id) => _all.GetValueOrDefault(id)?.Name ?? "";

    /// Справочник и картинки. Повторный вызов на том же языке и патче — ничего.
    public static async Task LoadAsync(string locale, CancellationToken ct)
    {
        var key = $"{locale}/{DataDragon.Version}";
        if (_key == key && Loaded) return;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            var ver = DataDragon.Version;
            using var doc = JsonDocument.Parse(await http.GetStringAsync(
                $"https://ddragon.leagueoflegends.com/cdn/{ver}/data/{locale}/summoner.json", ct));
            var map = new Dictionary<int, Info>();
            foreach (var s in doc.RootElement.GetProperty("data").EnumerateObject())
            {
                var v = s.Value;
                if (!v.GetProperty("modes").EnumerateArray().Any(m => m.GetString() == "CLASSIC")) continue;
                if (!int.TryParse(v.GetProperty("key").GetString(), out var id)) continue;
                map[id] = new Info(v.GetProperty("name").GetString() ?? "",
                                   v.GetProperty("image").GetProperty("full").GetString() ?? "");
            }
            await IconFiles.FetchAsync(map.Values.Select(i => (Path.Combine(CacheDir, i.File),
                $"https://ddragon.leagueoflegends.com/cdn/{ver}/img/spell/{i.File}")), ct);
            SweepOldCaches();
            _all = map;
            _key = key;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Write($"заклинания призывателя не загрузились: {ex.Message}");
        }
    }

    /// Картинка с диска; сеть отсюда не трогаем — зовут с отрисовки.
    public static BitmapImage? Icon(int id)
    {
        if (Cache.TryGetValue(id, out var img)) return img;
        if (_all.GetValueOrDefault(id) is not { } i || IconFiles.Read(Path.Combine(CacheDir, i.File), 64) is not { } bmp)
            return null;
        return Cache[id] = bmp;
    }
}
