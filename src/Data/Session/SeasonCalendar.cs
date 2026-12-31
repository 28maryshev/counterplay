using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Counterplay;

/// <summary>
/// Когда начинается новый сезон — граница, с которой статистика игрока
/// считается заново (см. <c>SessionTracker.Season</c>).
///
/// Граница — конец прошлого ранкед-сезона, а не старт следующего: дату конца
/// Riot называет, а старт — нет, и ранговых игр между ними не бывает.
///
/// Дат две: встроенная и список <c>seasons</c> из data-version.json — файла,
/// который программа и так спрашивает ради версии базы. Riot перенёс дату —
/// меняется файл, а не программа. Ответ лежит на диске, чтобы без сети граница
/// не прыгала обратно.
/// </summary>
public static class SeasonCalendar
{
    // Местное время сервера игрока. Сезон 2026 кончается 06.01.2027 в 23:59
    // (патчноут 26.24).
    private static readonly DateTime[] BuiltIn = [new(2027, 1, 7, 0, 0, 0)];

    private static string CachePath => Path.Combine(AppPaths.Root, "seasons.json");

    private static readonly object Lock = new();
    private static (string Path, DateTime[]? Dates)? _cached;

    /// Свои даты вместо встроенных и скачанных. Ставят ТОЛЬКО проверки.
    public static IReadOnlyList<DateTime>? Override { get; set; }

    // Часы серверов от UTC в январе. Ошибка в час-два безвредна: ранговых игр
    // у границы нет. Незнакомый сервер — часы компьютера: играют обычно дома.
    private static readonly Dictionary<string, double> UtcOffset = new(StringComparer.OrdinalIgnoreCase)
    {
        ["EUW"] = 1, ["EUNE"] = 1, ["TR"] = 3, ["RU"] = 3, ["ME"] = 3, ["ME1"] = 3,
        ["NA"] = -8, ["BR"] = -3, ["LAN"] = -6, ["LA1"] = -6, ["LAS"] = -3, ["LA2"] = -3,
        ["OCE"] = 11, ["OC1"] = 11, ["KR"] = 9, ["JP"] = 9, ["SG"] = 8, ["SEA"] = 8,
        ["PH"] = 8, ["TW"] = 8, ["TENCENT"] = 8, ["TH"] = 7, ["VN"] = 7,
    };

    private static IReadOnlyList<DateTime> Dates()
    {
        if (Override is { } o) return o;
        lock (Lock)
        {
            if (_cached is not { } c || c.Path != CachePath)
            {
                DateTime[]? saved = null;
                try { if (File.Exists(CachePath)) saved = Parse(File.ReadAllText(CachePath)); }
                catch (Exception e) { Log.Write($"даты сезонов не прочитались: {e.Message}"); }
                _cached = c = (CachePath, saved);
            }
            return c.Dates ?? BuiltIn;
        }
    }

    /// Последняя наступившая граница, unix-секунды; 0 — ни одной.
    public static long Current(string? region, long now) =>
        Dates().Select(d => ToUnix(d, region)).Where(t => t <= now).DefaultIfEmpty(0).Max();

    /// Ближайшая будущая граница; 0 — неизвестна.
    public static long Next(string? region, long now) =>
        Dates().Select(d => ToUnix(d, region)).Where(t => t > now).DefaultIfEmpty(0).Min();

    private static long ToUnix(DateTime local, string? region)
    {
        var offset = region is not null && UtcOffset.TryGetValue(region, out var h)
            ? TimeSpan.FromHours(h) : TimeZoneInfo.Local.GetUtcOffset(local);
        return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), offset).ToUnixTimeSeconds();
    }

    /// <summary>
    /// Даты из data-version.json: <c>"seasons": ["2027-01-07T00:00"]</c>, все
    /// границы, нужные программе (список заменяет встроенный целиком). Поля нет
    /// или оно кривое — остаёмся при том, что знаем.
    /// </summary>
    public static void Learn(JsonElement manifest)
    {
        try
        {
            if (manifest.ValueKind != JsonValueKind.Object
                || !manifest.TryGetProperty("seasons", out var s)) return;
            var body = s.GetRawText();
            if (Parse(body) is not { } dates)
            {
                Log.Write("даты сезонов с сервера не разобрались — остаются прежние");
                return;
            }
            lock (Lock)
            {
                if (_cached is { } c && c.Path == CachePath && c.Dates is { } had && had.SequenceEqual(dates)) return;
                _cached = (CachePath, dates);
                Directory.CreateDirectory(AppPaths.Root);
                File.WriteAllText(CachePath, body);
            }
            SessionTracker.DropCache();
            Log.Write($"даты сезонов с сервера: {string.Join(", ", dates.Select(d => d.ToString("yyyy-MM-dd HH:mm")))}");
        }
        catch (Exception e) { Log.Write($"даты сезонов с сервера не сохранились: {e.Message}"); }
    }

    /// null — не список дат, пустой или хоть одна дата не читается.
    private static DateTime[]? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            var dates = new List<DateTime>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.String
                    || !DateTime.TryParseExact(e.GetString(), "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture,
                                               DateTimeStyles.None, out var d)
                    || d.Year is < 2027 or > 2100) return null;
                dates.Add(d);
            }
            return dates.Count > 0 ? [.. dates.Order()] : null;
        }
        catch (JsonException) { return null; }
    }
}
