using System.Net.Http;
using System.Text.Json;

namespace Counterplay;

/// Куда ведёт кнопка «Угости нас кофе»: игроку из ЕС — Donatello, остальным —
/// Ko-fi. Страну видит сайт по адресу запроса, программа её не узнаёт и не
/// хранит. Список стран — на сайте, меняется без выпуска.
///
/// Сайт присылает только имя сервиса, сами ссылки зашиты в окно: чужой ответ не
/// уведёт игрока на незнакомую страницу. Нет ответа или имя незнакомое — Ko-fi:
/// он принимает карты любой страны.
public static class DonatePage
{
    private const string Url = "https://counterplays.com/api/donate/page";

    private static bool _donatello;
    private static bool? _forced;

    public static bool Donatello => _forced ?? _donatello;

    /// Задать сервис руками — для проверок: пока задан, на сайт не ходим. null —
    /// снова как ответил сайт.
    public static void Use(bool? donatello) => _forced = donatello;

    /// Спрашивает сайт. true — сервис сменился и кнопку надо перерисовать.
    public static async Task<bool> RefreshAsync()
    {
        // Frozen — общий запрет проверкам ходить на сайт за донатами.
        if (_forced is not null || DonateGoal.Frozen) return false;
        var before = Donatello;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            _donatello = Read(await http.GetStringAsync(Url));
        }
        catch (Exception ex)
        {
            _donatello = false;
            Log.Write($"страница донатов не получена, остаётся Ko-fi: {ex.Message}");
        }
        return before != Donatello;
    }

    /// Ответ сайта {"page":"donatello"} → true; всё прочее — Ko-fi.
    public static bool Read(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("page", out var p)
                && p.ValueKind == JsonValueKind.String
                && p.GetString() == "donatello";
        }
        catch (JsonException) { return false; }
    }
}
