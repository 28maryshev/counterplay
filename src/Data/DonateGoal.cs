using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace Counterplay;

/// Цель сбора донатов — полоса под кнопкой «Угости нас кофе» на экране
/// ожидания: на что собираем и сколько уже собрано.
///
/// Цель задаётся в админке сайта, сумма растёт там же сама (Ko-fi и
/// Donatello сообщают о каждом донате сами; Patreon вписывается руками). Программа спрашивает
/// при запуске и раз в полчаса; последний ответ храним на диске, чтобы полоса
/// была на месте и без сети. Цели нет (сайт ответил пустым) — полосы нет,
/// кнопки остаются как были.
public static class DonateGoal
{
    private const string Url = "https://counterplays.com/api/donate";

    private static string CachePath => Path.Combine(AppPaths.Root, "donate-goal.json");

    /// Цель на языке интерфейса. Note — пояснение под кнопками; пусто —
    /// окно пишет обычное «Всегда бесплатно…».
    public sealed record Goal(string Id, string Title, string? Note,
                              decimal Raised, decimal Target, string Currency)
    {
        /// Доля собранного, от 0 до 1.
        public double Share => Target <= 0 ? 0 : Math.Clamp((double)(Raised / Target), 0, 1);

        public bool Reached => Raised >= Target;
    }

    private static string? _json;

    /// <summary>
    /// Не ходить на сайт. Нужно ПРОВЕРКАМ: они подставляют свою цель, а окно
    /// при открытии пошло бы за настоящей и затёрло подставленную. В работе
    /// всегда false.
    /// </summary>
    public static bool Frozen { get; set; }

    /// Что показывать сейчас. null — цели нет или ответ не разобрался.
    public static Goal? Current() => _json is null ? null : Read(_json);

    /// Подставить ответ сайта как есть — для проверок (вместе с Frozen).
    public static void Use(string? json) => _json = json;

    /// Читает сохранённый ответ — чтобы полоса была на месте ещё до сети.
    public static void LoadCached()
    {
        try
        {
            if (File.Exists(CachePath)) _json = File.ReadAllText(CachePath);
        }
        catch (Exception ex) { Log.Write($"цель сбора: кэш не прочитался — {ex.Message}"); }
    }

    /// Спрашивает сайт. true — показанное изменилось и полосу надо перерисовать.
    public static async Task<bool> RefreshAsync()
    {
        if (Frozen) return false;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            var json = await http.GetStringAsync(Url);
            // Пока шёл запрос, проверка могла подставить свою цель.
            if (Frozen) return false;

            // Ответ, который не разбирается как объект, не трогает прежний:
            // лучше вчерашняя сумма, чем пропавшая полоса.
            using (var doc = JsonDocument.Parse(json))
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;

            var before = Signature(Current());
            _json = json;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
                File.WriteAllText(CachePath, json);
            }
            catch { /* не записалось — в следующий раз спросим снова */ }

            var now = Current();
            var changed = before != Signature(now);
            if (changed)
                Log.Write(now is null
                    ? "цели сбора нет"
                    : $"цель сбора: {now.Raised} из {now.Target} {now.Currency} — {now.Title}");
            return changed;
        }
        catch (Exception ex)
        {
            // Сайт без этого адреса (404), база недоступна (503), нет сети —
            // остаётся то, что было.
            Log.Write($"цель сбора не получена: {ex.Message}");
            return false;
        }
    }

    private static string Signature(Goal? g) =>
        g is null ? "" : $"{g.Id}|{g.Title}|{g.Note}|{g.Raised}|{g.Target}|{g.Currency}";

    public static Goal? Read(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("goal", out var g)
                || g.ValueKind != JsonValueKind.Object) return null;

            var title = Pick(g, "title");
            if (string.IsNullOrWhiteSpace(title)) return null;

            if (!g.TryGetProperty("target", out var t) || !t.TryGetDecimal(out var target)
                || target <= 0) return null;
            var raised = g.TryGetProperty("raised", out var r) && r.TryGetDecimal(out var rv) && rv > 0
                ? rv : 0m;

            var currency = g.TryGetProperty("currency", out var c) && c.ValueKind == JsonValueKind.String
                ? (c.GetString() ?? "USD").ToUpperInvariant() : "USD";
            var id = g.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String
                ? i.GetString() ?? "" : "";

            return new Goal(id, title!, Pick(g, "note"), raised, target, currency);
        }
        catch (JsonException) { return null; }
    }

    /// Текст на языке интерфейса; нет перевода — английский, затем русский.
    private static string? Pick(JsonElement g, string field)
    {
        if (!g.TryGetProperty(field, out var texts) || texts.ValueKind != JsonValueKind.Object)
            return null;
        return new[] { Loc.Current, "en", "ru" }.Distinct()
            .Select(k => texts.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() : null)
            .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim();
    }

    /// Сумма для подписи: «$42», «€209». Копейки не показываем — полоса не
    /// бухгалтерия; собранное округляем вниз, чтобы не обещать лишнего.
    public static string Money(decimal amount, string currency, bool floor = false)
    {
        var n = floor ? Math.Floor(amount) : Math.Round(amount);
        var digits = n.ToString("#,0", CultureInfo.InvariantCulture);
        return currency switch
        {
            "USD" => "$" + digits,
            "EUR" => "€" + digits,
            "GBP" => "£" + digits,
            _ => digits + " " + currency
        };
    }
}
