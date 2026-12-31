namespace Counterplay;

// Доска «Своих рун» — запись в клиент: «Сохранить расположение» и «Включить».
public sealed partial class SlotBoard
{
    /// Последнее сохранение поменяло руны в слоте, который «В игре», — на эти.
    public Loadouts.SavedRunes? Switched { get; private set; }

    /// <summary>
    /// «Сохранить расположение». Не принял клиент — расстановка остаётся на доске,
    /// можно нажать ещё раз. Поменяли страницы в самом клиенте — не пишем ничего и
    /// показываем его нынешние (<see cref="Sent.Changed"/>).
    /// </summary>
    /// <param name="bySync">Расстановка пришла с другого аккаунта, игрок сам
    /// ничего не сохранял: новой для остальных аккаунтов она не считается.</param>
    public async Task<Sent> SaveAsync(string? puuid, bool bySync = false)
    {
        Switched = null;
        if (_client() is not { } client) return Sent.NoClient;
        if (_seen is not { } before) return Sent.NoAnswer;
        Refresh();
        var want = Slots.ToArray();
        var coming = want.OfType<Loadouts.SavedRunes>().Where(p => !_fromClient.ContainsKey(p.Id)).ToList();
        // Сначала запас вместе со всем, что едет в клиент: оборвётся связь —
        // ни одной страницы не потеряно.
        var added = Reserve.Concat(coming).Select(p => p.Id).Where(id => !_known.Contains(id)).ToHashSet();
        Loadouts.Keep([.. Reserve, .. coming]);
        Written();

        var sent = await client.Write(before, [.. want.Select(p => p is null ? ((string, RunePage)?)null : (ClientName(p), p.ToPage()))]);
        var now = await client.Read();
        if (sent == Sent.Changed)
        {
            // Ничего не писали — и запас как был.
            Loadouts.Keep([], added);
            Take(now);
            FromDisk();
            return sent;
        }
        if (sent != Sent.Ok) { Refused(before, now, want, added); return sent; }
        // Принял, а что теперь в слотах, не сказал: копии остаются в запасе.
        if (now is null) return Sent.NoAnswer;
        Loadouts.Keep([], [.. coming.Select(p => p.Id)]);
        Take(now);
        FromDisk();
        if (bySync) Seen(puuid);
        else Loadouts.SaveArrangement(puuid, Lasting);
        // Слот, который «В игре», занят теперь другими рунами: играть будут с ними.
        if (Current >= 0 && Slots[Current] is { } on && before.Pages.FirstOrDefault(p => p.Current) is { } was
            && !Loadouts.Same(was.Page, on.ToPage())) Switched = on;
        Written();
        return Sent.Ok;
    }

    /// Клиент принял не всё. Расстановку не трогаем, а запас сверяем с тем, что в
    /// слотах на самом деле: чего там больше нет — лежит в запасе, что осталось —
    /// вторая копия не нужна.
    private void Refused(ClientSlots before, ClientSlots? now, Loadouts.SavedRunes?[] want, HashSet<string> added)
    {
        if (now is null)
        {
            // Молчит. Переехавшие страницы могли уже перезаписаться — кладём и их.
            var at = want.Select((p, i) => (p, i)).Where(x => x.p is { } p && _fromClient.TryGetValue(p.Id, out var c)
                && (x.i >= before.Pages.Count || before.Pages[x.i].Id != c.Id || !Loadouts.Same(c.Page, p.ToPage())));
            Loadouts.Keep([.. at.Select(x => x.p!)]);
        }
        else
        {
            var there = now.Pages.ToLookup(p => Loadouts.Print(p.Page));
            var lost = new List<Loadouts.SavedRunes>();
            var stayed = new List<string>();
            foreach (var p in Reserve.Concat(want.OfType<Loadouts.SavedRunes>()).Where(p => _fromClient.ContainsKey(p.Id)).ToList())
                if (there[Loadouts.Print(p.ToPage())].FirstOrDefault() is { } still)
                {
                    _fromClient[p.Id] = still;
                    if (added.Contains(p.Id)) stayed.Add(p.Id);
                }
                else
                {
                    _fromClient.Remove(p.Id);
                    lost.Add(p);
                }
            Loadouts.Keep(lost, stayed);
            _seen = now;
        }
        Written();
        Dirty = true;
    }

    /// «Включить» слот. Перестановка не сохранена — сначала сохраняем её: включить
    /// можно только то, что уже в клиенте.
    public async Task<Sent> EnableAsync(int slot, string? puuid)
    {
        if (slot < 0 || slot >= Slots.Length || Slots[slot] is not { } page) return Sent.Refused;
        if (Dirty)
        {
            if (await SaveAsync(puuid) is not Sent.Ok and var no) return no;
            slot = Array.FindIndex(Slots, p => p is not null && Loadouts.Same(p.ToPage(), page.ToPage()));
        }
        if (_client() is not { } client) return Sent.NoClient;
        if (slot < 0 || Slots[slot] is not { } at || !_fromClient.TryGetValue(at.Id, out var there)) return Sent.NoAnswer;
        var sent = await client.Enable(there.Id);
        if (sent == Sent.Ok) Current = slot;
        return sent;
    }
}
