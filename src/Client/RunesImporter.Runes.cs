namespace Counterplay;

/// <summary>Чем кончилось «Применить руны» и что при этом стало со страницами игрока.</summary>
/// <param name="ToReserve">Страница игрока, уступившая слот: она в запасе.</param>
/// <param name="Dropped">Недособранная страница, уступившая слот: в запас такие не берём.</param>
/// <param name="Back">Как вернуть слоты в прежний вид.</param>
public sealed record RunesSent(Sent Result, string? ToReserve = null, string? Dropped = null, RunesBack? Back = null)
{
    public static implicit operator RunesSent(Sent sent) => new(sent);
}

/// <summary>Слоты до «Применить руны»: что оттуда убрали и что поставили.</summary>
/// <param name="Added">Наша новая страница; 0 — не встала.</param>
/// <param name="ReserveId">Копия вытесненной страницы в запасе.</param>
/// <param name="Current">Включённая страница, если её саму не убирали.</param>
/// <param name="Puuid">Чьи слоты: на другом аккаунте возвращать нечего.</param>
public sealed record RunesBack(IReadOnlyList<ClientPage> Removed, long Added, string? ReserveId, long? Current, string? Puuid = null);

// «Применить руны»: своя временная страница в клиенте, с меткой Counterplay.
public static partial class RunesImporter
{
    /// <summary>
    /// Применить страницу рун. Страница игрока ради неё не пропадает никогда: уходит в
    /// запас, а запас полон — не применяем и просим освободить место (владелец, 31.12).
    /// Не вышло — возвращаем в слоты всё, что успели убрать.
    /// </summary>
    /// <param name="championId">0 — страница своя, и называется она <paramref name="name"/>.</param>
    /// <param name="name">Имя чемпиона.</param>
    public static Task<RunesSent> ApplyRunesAsync(
        LcuHttpClient http, RunePage page, int championId, string name, CancellationToken ct) =>
        RuneSlots.InTurnAsync(() => ApplyNowAsync(http, page, championId, name, ct), ct);

    /// «Вернуть»: слоты — как были до «Применить руны».
    public static Task<Sent> UndoRunesAsync(LcuHttpClient http, RunesBack back, CancellationToken ct) =>
        RuneSlots.InTurnAsync(async () => await PutBackAsync(http, back, ct) ? Sent.Ok : Sent.NoAnswer, ct);

    /// Выбраны все девять мест.
    private static bool Whole(RunePage p) => p.Primary != 0 && p.Sub != 0
        && p.Perks.Count == 4 && p.Secondary.Count == 2 && p.Shards.Count == 3
        && !p.Perks.Concat(p.Secondary).Concat(p.Shards).Contains(0);

    /// Кому уступить слот: странице, чья копия уже в запасе, потом последней
    /// невключённой, потом включённой. Недособранной — только когда других нет.
    private static ClientPage Victim(List<ClientPage> players)
    {
        var from = players.Where(p => Whole(p.Page)).ToList();
        if (from.Count == 0) from = players;
        return from.LastOrDefault(p => !p.Current && Loadouts.HasRunes(p.Page)) ?? from.LastOrDefault(p => Loadouts.HasRunes(p.Page))
            ?? from.LastOrDefault(p => !p.Current) ?? from[^1];
    }

    private static async Task<RunesSent> ApplyNowAsync(
        LcuHttpClient http, RunePage page, int championId, string name, CancellationToken ct)
    {
        var removed = new List<ClientPage>();
        string? kept = null, toReserve = null, dropped = null, puuid = null;
        long? current = null;

        // Не вышло — в слотах всё как было. Не вернулось — «клиент не ответил»:
        // страница игрока тогда остаётся в запасе.
        async Task<RunesSent> FailAsync(Sent why) =>
            removed.Count == 0 || await PutBackAsync(http, new(removed, 0, kept, current, puuid), ct) ? why : Sent.NoAnswer;

        async Task RemoveAsync(ClientPage p)
        {
            removed.Add(p);   // до ответа: клиент мог удалить и промолчать
            await http.DeleteAsync($"/lol-perks/v1/pages/{p.Id}", ct);
        }
        // Страница игрока на миг есть и в клиенте, и в запасе: за дубль её не принять.
        using var moving = Loadouts.Moving();
        try
        {
            // Не ответил клиент, сколько у него мест, — считаем, что два: меньше у
            // аккаунта не бывает, а больше положенного не заводим никогда. Не вошли
            // в аккаунт — не пишем вовсе.
            var (loggedOut, slots) = await RuneSlots.LookAsync(http, anyone: true, ct);
            if (loggedOut) return Sent.NoAnswer;
            puuid = slots?.Puuid;
            var owned = slots?.Owned ?? 2;
            var pages = slots?.Pages ?? [];
            current = pages.FirstOrDefault(p => p.Current)?.Id;

            // Свою прошлую страницу убираем (чтобы не плодить), прочие — слоты
            // игрока: понадобятся, только если места не хватит.
            var mine = pages.Where(p => p.Name.Contains(PageMark, StringComparison.Ordinal)).ToList();
            var players = pages.Except(mine).ToList();

            // Слот игрока уступает место, только когда иначе никак. Страница при
            // этом уходит в запас программы; не легла туда — слот не трогаем.
            async Task<Sent> FreeOneAsync()
            {
                var victim = Victim(players);
                if (!Whole(victim.Page)) dropped = victim.Name;
                else
                {
                    if (!Loadouts.HasRunes(victim.Page))
                    {
                        if (Loadouts.Reserve.Count >= Loadouts.MaxReserve) return Sent.ReserveFull;
                        if ((kept = Loadouts.StoreRunes(victim.Name, victim.Page)) is null) return Sent.Refused;
                    }
                    toReserve = victim.Name;
                }
                players.Remove(victim);
                await RemoveAsync(victim);
                return Sent.Ok;
            }
            // Место — раньше удаления своей страницы: отказ не меняет в клиенте ничего.
            if (players.Count >= owned && players.Count > 0
                && await FreeOneAsync() is not Sent.Ok and var refused) return refused;
            foreach (var p in mine) await RemoveAsync(p);

            // Имя чемпиона и название руны спрашиваем у клиента: страницу видно
            // в его окне рун, и на его языке. Своё берётся из языка программы, а
            // они совпадают не всегда — в английском клиенте заводилась страница
            // «Моргана - Казнь электричеством - Counterplay».
            var title = name;
            if (championId > 0)
                title = $"{await ClientChampionNameAsync(http, championId, ct) ?? name} - "
                        + (await ClientPerkNameAsync(http, page.Perks[0], ct) ?? RuneIcons.NameOf(page.Perks[0]));

            // Подпись: персонаж — название кейстоуна — Counterplay. Сразу активная.
            var payload = RuneSlots.Body($"{title} - {PageMark}", page, current: true);
            var (s, body) = await http.PostAsync("/lol-perks/v1/pages", payload, ct);
            // Слоты бывают заняты стандартными страницами Riot — освобождаем один
            // и пробуем ещё раз.
            if (s is >= 400 and < 500 && players.Count > 0 && toReserve is null && dropped is null)
            {
                if (await FreeOneAsync() is not Sent.Ok and var no) return await FailAsync(no);
                (s, body) = await http.PostAsync("/lol-perks/v1/pages", payload, ct);
            }
            RuneSlots.Took("POST", s, body);
            var sent = SentText.Of(ClientActionStats.Record(ClientActionStats.Runes, s));
            if (sent != Sent.Ok) return await FailAsync(sent);
            if (slots is not null) Loadouts.SeeSlots(slots with { Pages = [.. players] }, sure: true);
            return new(sent, toReserve, dropped, new(removed, RuneSlots.IdOf(body), kept, removed.Any(p => p.Current) ? null : current, puuid));
        }
        catch (Exception ex)
        {
            Log.Write($"руны не применились: {ex.Message}");
            ClientActionStats.Record(ClientActionStats.Runes, ClientActionStats.NoAnswer);
            return await FailAsync(SentText.Of(ex));
        }
    }

    /// <summary>
    /// Вернуть убранные страницы. Сверяемся с клиентом: удалилась ли страница,
    /// знает только он. Больше положенного не заводим. true — всё на месте, и копия
    /// из запаса больше не нужна.
    /// </summary>
    private static async Task<bool> PutBackAsync(LcuHttpClient http, RunesBack back, CancellationToken ct)
    {
        try
        {
            var (loggedOut, now) = await RuneSlots.LookAsync(http, anyone: true, ct);
            if (loggedOut || back.Puuid is not null && now?.Puuid is { } who && who != back.Puuid) return false;
            if (back.Added != 0)
            {
                await http.DeleteAsync($"/lol-perks/v1/pages/{back.Added}", ct);
                now = (await RuneSlots.LookAsync(http, anyone: true, ct)).Slots;
            }
            if (now is null) return false;
            var count = now.Pages.Count;
            var all = true;
            var stands = now.Pages.ToList();
            foreach (var p in back.Removed.Where(p => now.Pages.All(x => x.Id != p.Id)))
            {
                if (count >= now.Owned) { all = false; break; }
                var (s, _) = await http.PostAsync("/lol-perks/v1/pages", RuneSlots.Body(p.Name, p.Page, p.Current), ct);
                if (s is >= 200 and < 300) { count++; stands.Add(p); } else all = false;
            }
            if (back.Current is { } on && now.Pages.Any(p => p.Id == on && !p.Current)) await RuneSlots.EnableNowAsync(http, on, ct);
            if (all && back.ReserveId is { } id) Loadouts.Keep([], [id]);
            Loadouts.SeeSlots(now with { Pages = stands });
            return all;
        }
        catch (Exception ex)
        {
            Log.Write($"страницы рун не вернулись в слоты: {ex.Message}");
            return false;
        }
    }
}
