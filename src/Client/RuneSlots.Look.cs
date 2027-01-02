using System.Text.Json;

namespace Counterplay;

// Слоты рун — посмотреть: кто вошёл, что стоит и сколько мест клиент правда даст.
public static partial class RuneSlots
{
    /// Столько верим клиенту, что настройки ещё грузятся. Дольше — говорит не о том,
    /// а без слотов игрок остался бы навсегда.
    internal static TimeSpan NotReadyFor { get; set; } = TimeSpan.FromSeconds(20);

    /// Клиент обновляет счёт страниц чуть позже самих страниц: не сошлось — переспросить.
    private static readonly TimeSpan Recount = TimeSpan.FromMilliseconds(150);

    private static DateTime? _notReadySince;
    private static string _odd = "";

    // Аккаунт → (сколько страниц он называл, сколько поместилось на деле).
    private static readonly Dictionary<string, (int Given, int Fits)> Limits = [];

    /// Что стоит в слотах и чьи они. null — клиент не ответил или в аккаунт ещё не вошли.
    public static async Task<ClientSlots?> ReadAsync(LcuHttpClient http, CancellationToken ct) =>
        (await LookAsync(http, anyone: false, ct)).Slots;

    /// <summary>
    /// Прочитать слоты. Out — клиент прямо сказал, что в аккаунт не вошли: его
    /// страницам верить нельзя, и писать в него нельзя.
    /// </summary>
    /// <param name="anyone">Годятся и слоты неизвестно чьи: «Применить руны» в драфте.</param>
    internal static async Task<(bool Out, ClientSlots? Slots)> LookAsync(LcuHttpClient http, bool anyone, CancellationToken ct)
    {
        try
        {
            // Сначала — кто вошёл: до входа клиент отвечает 200 и на страницы.
            var (loggedOut, puuid, nick) = await WhoAsync(http, ct);
            if (loggedOut) return (true, null);
            if (!anyone && (puuid is null || !await ReadyAsync(http, ct))) return (false, null);

            if (await ShelfAsync(http, ct) is not { } shelf) return (false, null);
            if (shelf.Odd.Length > 0 && shelf.Odd != _odd)
            {
                await Task.Delay(Recount, ct);
                shelf = await ShelfAsync(http, ct) ?? shelf;
                if (shelf.Odd.Length > 0 && shelf.Odd != _odd) Log.Write($"страницы рун: {shelf.Odd}");
                _odd = shelf.Odd;
            }
            var got = new ClientSlots(Fits(shelf, puuid), shelf.Pages, puuid) { Given = shelf.Owned, Name = nick };
            Loadouts.SeeSlots(got);
            return (false, got);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Write($"слоты рун не прочитались: {ex.Message}");
            return (false, null);
        }
    }

    /// Кто вошёл. 404 — никто; прочие неудачи — неизвестно.
    private static async Task<(bool Out, string? Puuid, string? Name)> WhoAsync(LcuHttpClient http, CancellationToken ct)
    {
        var (s, body) = await http.GetAsync("/lol-summoner/v1/current-summoner", ct);
        if (s != 200) return (s == 404, null, null);
        using var doc = JsonDocument.Parse(body);
        string? Str(string name) => doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var p)
            && p.ValueKind == JsonValueKind.String && p.GetString() is { Length: > 0 } v ? v : null;
        return (false, Str("puuid"), Str("gameName"));
    }

    /// В аккаунт не вошли. Не ответил — не знаем: скажет сама запись.
    internal static async Task<bool> OutAsync(LcuHttpClient http, CancellationToken ct)
    {
        try { return (await WhoAsync(http, ct)).Out; }
        catch (Exception) when (!ct.IsCancellationRequested) { return false; }
    }

    /// Страницы рун лежат в настройках аккаунта, а те грузятся на секунду позже входа.
    /// Не готово — только явное «false»: адреса нет или ответ другой — верим страницам.
    private static async Task<bool> ReadyAsync(LcuHttpClient http, CancellationToken ct)
    {
        var (s, body) = await http.GetAsync("/lol-settings/v2/ready", ct);
        if (s != 200 || body.Trim() != "false") { _notReadySince = null; return true; }
        _notReadySince ??= DateTime.UtcNow;
        return DateTime.UtcNow - _notReadySince > NotReadyFor;
    }

    /// <param name="Hidden">Страницы, которые клиент считает, а в списке их нет.</param>
    /// <param name="Odd">Что со счётом не так — строкой в журнал; сошлось — пусто.</param>
    private sealed record Shelf(int Owned, int Hidden, bool? CanAdd, List<ClientPage> Pages, string Odd);

    private static async Task<Shelf?> ShelfAsync(LcuHttpClient http, CancellationToken ct)
    {
        var (inv, invBody) = await http.GetAsync("/lol-perks/v1/inventory", ct);
        if (inv != 200) return null;
        using var doc = JsonDocument.Parse(invBody);
        var r = doc.RootElement;
        if (!r.TryGetProperty("ownedPageCount", out var oc) || oc.ValueKind != JsonValueKind.Number) return null;
        var (s, body) = await http.GetAsync(Pages, ct);
        if (s != 200) return null;
        var pages = Own(body);
        var counted = r.TryGetProperty("customPageCount", out var cc) && cc.ValueKind == JsonValueKind.Number ? cc.GetInt32() : pages.Count;
        bool? canAdd = r.TryGetProperty("canAddCustomPage", out var ca) ? ca.ValueKind switch
        { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;
        var owned = Math.Max(0, oc.GetInt32());
        var odd = counted != pages.Count || canAdd == false && pages.Count < owned
            ? $"мест {owned}, клиент насчитал {counted}, в списке {pages.Count}, новую {(canAdd == false ? "не даёт" : "даёт")}; пропущены: {Skipped(body)}" : "";
        return new Shelf(owned, Math.Max(0, counted - pages.Count), canAdd, pages, odd);
    }

    /// Сколько страниц поместится. Названному числу верить нельзя: 02.01.2027 клиент
    /// называл десять, девять стояли, а десятую не брал — «Max pages reached».
    private static int Fits(Shelf shelf, string? puuid)
    {
        var stand = Math.Min(shelf.Owned, shelf.Pages.Count);
        if (shelf.CanAdd == false) return stand;
        var fits = Math.Max(stand, shelf.Owned - shelf.Hidden);
        if (puuid is not null && Limits.TryGetValue(puuid, out var l) && l.Given == shelf.Owned) fits = Math.Min(fits, Math.Max(stand, l.Fits));
        return fits;
    }

    private static void Limit(ClientSlots now, int fits)
    {
        if (now.Puuid is { } puuid) Limits[puuid] = (now.Given, fits);
    }

    private static bool NoPlace(int status, string body) => status is >= 400 and < 500
        && body.Contains("Max pages", StringComparison.OrdinalIgnoreCase);

    /// Принял ли клиент запись. Отказ — в журнал вместе с его словами: без них 02.01
    /// причину пришлось искать в журналах самого клиента.
    internal static bool Took(string what, int status, string body)
    {
        if (status is >= 200 and < 300) return true;
        Log.Write($"руны, {what}: клиент отказал, {status} {(body.Length > 200 ? body[..200] : body)}");
        return false;
    }

    /// Страницы, которые за страницы игрока не считаем: названия и пометки.
    private static string Skipped(string body)
    {
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return "—";
        string[] marks = ["isDeletable", "isEditable", "isTemporary", "isValid"];
        var res = doc.RootElement.EnumerateArray()
            .Where(p => p.TryGetProperty("isDeletable", out var d) && d.ValueKind == JsonValueKind.False)
            .Select(p => $"«{(p.TryGetProperty("name", out var n) ? n.ToString() : "")}» "
                + string.Join(" ", marks.Select(m => $"{m}={(p.TryGetProperty(m, out var v) ? v.ToString() : "?")}"))).ToList();
        return res.Count > 0 ? string.Join("; ", res) : "нет";
    }
}
