using System.Text.Json;

namespace Counterplay;

/// Страница рун в слоте клиента Лиги.
public sealed record ClientPage(long Id, string Name, RunePage Page, bool Current);

/// <summary>Слоты аккаунта: сколько страниц клиент правда даст поставить и что в них стоит.</summary>
/// <param name="Puuid">Чьи это слоты. null — клиент не сказал: доске такие не отдаём.</param>
public sealed record ClientSlots(int Owned, IReadOnlyList<ClientPage> Pages, string? Puuid = null)
{
    /// Сколько страниц у аккаунта по словам клиента — вместе с теми, которых в списке нет.
    internal int Given { get; init; } = Owned;

    /// Ник этого аккаунта, если клиент его назвал.
    internal string? Name { get; init; }
}

/// <summary>
/// Слоты рун клиента: прочитать, расставить свои страницы, включить одну.
///
/// Слотов ровно столько, сколько даёт аккаунт (RuneSlots.Look.cs), и никогда
/// больше: «риоты могут забанить» (владелец, 31.12). Не ответил клиент, сколько
/// их, — не пишем ничего. Новую страницу заводим, только пока своих меньше
/// этого числа; занятый слот переписываем на месте.
///
/// Пока в клиент не вошли, не пишем ничего: он показывает пустой аккаунт с 25
/// местами и записи принимает, а сохранить их ему некуда (02.01.2027).
///
/// Записи идут по одной (<see cref="InTurnAsync"/>): две сразу могли бы вдвоём
/// занять последний свободный слот или стереть страницу друг друга.
/// </summary>
public static partial class RuneSlots
{
    private const string Pages = "/lol-perks/v1/pages";

    private static readonly SemaphoreSlim Turn = new(1, 1);

    /// Любая запись страниц рун: слоты, «Включить», «Применить руны».
    internal static async Task<T> InTurnAsync<T>(Func<Task<T>> write, CancellationToken ct)
    {
        await Turn.WaitAsync(ct);
        try { return await write(); }
        finally { Turn.Release(); }
    }

    /// Собственные страницы игрока: стандартные страницы Riot слотов не занимают.
    internal static List<ClientPage> Own(string body)
    {
        var res = new List<ClientPage>();
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return res;
        foreach (var p in doc.RootElement.EnumerateArray())
        {
            if (!p.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number) continue;
            if (p.TryGetProperty("isDeletable", out var d) && d.ValueKind == JsonValueKind.False) continue;
            // Недособранная страница тоже занимает слот: пустые места — нули.
            var perks = p.TryGetProperty("selectedPerkIds", out var ids) && ids.ValueKind == JsonValueKind.Array
                ? ids.EnumerateArray().Select(x => x.TryGetInt32(out var v) ? v : 0).ToList() : [];
            while (perks.Count < 9) perks.Add(0);
            res.Add(new ClientPage(id.GetInt64(),
                p.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                new RunePage(Int(p, "primaryStyleId"), Int(p, "subStyleId"), perks[..4], perks[4..6], perks[6..9], 0, 0),
                p.TryGetProperty("current", out var c) && c.ValueKind == JsonValueKind.True));
        }
        return res;
    }

    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

    /// <summary>
    /// Расставить страницы по слотам: место в списке — номер слота, null — слот
    /// пуст. <paramref name="seen"/> — слоты, которые игрок видел: клиент с тех
    /// пор изменился — ничего не трогаем. Включённая страница остаётся включённой,
    /// даже если переехала.
    /// </summary>
    public static Task<Sent> WriteAsync(LcuHttpClient http, ClientSlots seen,
        IReadOnlyList<(string Name, RunePage Page)?> want, CancellationToken ct) =>
        InTurnAsync(() => WriteNowAsync(http, seen, want, ct), ct);

    /// Те же ли страницы. Одних номеров мало: страницу правят и в самом клиенте, а
    /// номер у неё прежний — мы бы молча затёрли правку.
    private static bool SamePages(ClientSlots a, ClientSlots b) => a.Pages.Count == b.Pages.Count
        && a.Pages.Zip(b.Pages).All(x => x.First.Id == x.Second.Id && x.First.Name == x.Second.Name
                                         && Loadouts.Same(x.First.Page, x.Second.Page));

    private static async Task<Sent> WriteNowAsync(LcuHttpClient http, ClientSlots seen,
        IReadOnlyList<(string Name, RunePage Page)?> want, CancellationToken ct)
    {
        try
        {
            if (await ReadAsync(http, ct) is not { } now) return Sent.NoAnswer;
            if (now.Puuid != seen.Puuid || !SamePages(now, seen)) return Sent.Changed;
            if (want.Count(w => w is not null) > now.Owned) return Sent.Changed;

            var current = now.Pages.FirstOrDefault(p => p.Current);
            var ids = new long[want.Count];
            var ok = true;
            // Сначала занятые слоты, потом освобождённые, новые страницы — последними.
            for (var i = 0; i < want.Count && i < now.Pages.Count; i++)
            {
                if (want[i] is not { } w) continue;
                var old = now.Pages[i];
                ids[i] = old.Id;
                if (old.Name == w.Name && Loadouts.Same(old.Page, w.Page)) continue;
                var (s, said) = await http.PutAsync($"{Pages}/{old.Id}", Body(w.Name, w.Page, old.Current), ct);
                ok &= Took("PUT", s, said);
            }
            var count = now.Pages.Count;
            for (var i = 0; i < now.Pages.Count; i++)
            {
                if (i < want.Count && want[i] is not null) continue;
                // Слот вне списка — лишний: больше положенного не держим, но и
                // не видев его, не удаляем.
                if (i >= want.Count) continue;
                var (s, said) = await http.DeleteAsync($"{Pages}/{now.Pages[i].Id}", ct);
                if (Took("DELETE", s, said)) count--; else ok = false;
            }
            for (var i = now.Pages.Count; i < want.Count; i++)
            {
                if (want[i] is not { } w) continue;
                if (count >= now.Owned) return Sent.SlotsFull;
                var (s, body) = await http.PostAsync(Pages, Body(w.Name, w.Page, current: false), ct);
                if (!Took("POST", s, body))
                {
                    // Места нет, хоть клиент и называл его: запомнить, сколько их на самом деле.
                    if (NoPlace(s, body)) { Limit(now, count); return Sent.SlotsFull; }
                    ok = false;
                    continue;
                }
                count++;
                ids[i] = IdOf(body);
            }

            if (current is not null)
            {
                var at = want.ToList().FindIndex(w => w is { } x && Loadouts.Same(x.Page, current.Page));
                if (at >= 0 && ids[at] != 0) await EnableNowAsync(http, ids[at], ct);
            }
            return ok ? Sent.Ok : Sent.Refused;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Write($"слоты рун не записались: {ex.Message}");
            return SentText.Of(ex);
        }
    }

    /// «Включить»: с этой страницей игрок и войдёт в игру.
    public static Task<Sent> EnableAsync(LcuHttpClient http, long id, CancellationToken ct) =>
        InTurnAsync(async () => await OutAsync(http, ct) ? Sent.NoAnswer : await EnableNowAsync(http, id, ct), ct);

    internal static async Task<Sent> EnableNowAsync(LcuHttpClient http, long id, CancellationToken ct)
    {
        try
        {
            var (s, _) = await http.PutAsync("/lol-perks/v1/currentpage", id.ToString(), ct);
            return SentText.Of(ClientActionStats.Record(ClientActionStats.Runes, s));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            ClientActionStats.Record(ClientActionStats.Runes, ClientActionStats.NoAnswer);
            return SentText.Of(ex);
        }
    }

    internal static string Body(string name, RunePage page, bool current) => JsonSerializer.Serialize(new
    {
        name, primaryStyleId = page.Primary, subStyleId = page.Sub,
        // Порядок важен: 4 основных (первый — ключевая), 2 вторичных, 3 осколка.
        selectedPerkIds = page.Perks.Concat(page.Secondary).Concat(page.Shards).ToArray(),
        current,
    });

    internal static long IdOf(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number ? id.GetInt64() : 0;
        }
        catch { return 0; }
    }
}
