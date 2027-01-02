namespace Counterplay;

// Доска «Своих рун» — запись в клиент: «Сохранить расположение» и «Включить».
public sealed partial class SlotBoard
{
    /// Последнее сохранение поменяло руны в слоте, который «В игре», — на эти.
    public Loadouts.SavedRunes? Switched { get; private set; }

    /// <summary>
    /// «Сохранить расположение». Не принял клиент — расстановка остаётся на доске,
    /// можно нажать ещё раз. Поменяли страницы в самом клиенте — не пишем ничего и
    /// показываем его нынешние (<see cref="Sent.Changed"/>). Мест в нём не хватило
    /// (<see cref="Sent.SlotsFull"/>) — нажимать ещё раз незачем: показываем, что
    /// встало, остальное лежит в запасе.
    /// </summary>
    public async Task<Sent> SaveAsync()
    {
        Switched = null;
        if (_client() is not { } client) return Sent.NoClient;
        if (_seen is not { } before) return Sent.NoAnswer;
        Sent sent;
        ClientSlots? show;
        // Всё, что едет, на время лежит и в запасе: за дубли это не принимать.
        using (Loadouts.Moving()) (sent, show) = await WriteAsync(client, before);
        if (show is null) return sent;

        Take(show);
        if (sent == Sent.Ok) Loadouts.SeeSlots(show, sure: true);
        Loadouts.DropCopies();
        FromDisk();
        // Слот, который «В игре», занят теперь другими рунами: играть будут с ними.
        if (sent == Sent.Ok && Current >= 0 && Slots[Current] is { } on && before.Pages.FirstOrDefault(p => p.Current) is { } was
            && !Loadouts.Same(was.Page, on.ToPage())) Switched = on;
        return sent;
    }

    /// Show — что показать на доске вместо расстановки игрока; null — она остаётся.
    private async Task<(Sent Sent, ClientSlots? Show)> WriteAsync(SlotsClient client, ClientSlots before)
    {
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
        switch (sent)
        {
            case Sent.Changed:
                Loadouts.Keep([], added);   // ничего не писали — и запас как был
                // Клиент молчит — слотов не знаем, показывать нечего.
                if (now is null) { Take(null); FromDisk(); }
                return (sent, now);
            case Sent.Ok when now is null:
                return (Sent.NoAnswer, null);   // принял, а что в слотах, не сказал: копии остаются в запасе
            case Sent.Ok:
                Loadouts.Keep([], [.. coming.Select(p => p.Id)]);
                return (sent, now);
            default:
                Refused(before, now, want, added);
                return (sent, sent == Sent.SlotsFull ? now : null);
        }
    }

    /// Клиент принял не всё. Расстановку не трогаем, а запас сверяем с тем, что в
    /// слотах на самом деле: чего там больше нет — лежит в запасе, что осталось или
    /// всё-таки встало — вторая копия не нужна.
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
            foreach (var p in Reserve.Concat(want.OfType<Loadouts.SavedRunes>()).ToList())
            {
                var here = there[Loadouts.Print(p.ToPage())];
                if (!_fromClient.ContainsKey(p.Id))
                {
                    // Ехала из запаса и доехала: теперь она страница клиента.
                    if (Reserve.Contains(p) || here.FirstOrDefault(c => Loadouts.Clip(Plain(c.Name)) == p.Name) is not { } landed) continue;
                    _fromClient[p.Id] = landed;
                    stayed.Add(p.Id);
                }
                else if (here.FirstOrDefault() is { } still)
                {
                    _fromClient[p.Id] = still;
                    if (added.Contains(p.Id)) stayed.Add(p.Id);
                }
                else
                {
                    _fromClient.Remove(p.Id);
                    lost.Add(p);
                }
            }
            Loadouts.Keep(lost, stayed);
            _seen = now;
        }
        Written();
        Dirty = true;
    }

    /// «Включить» слот. Перестановка не сохранена — сначала сохраняем её: включить
    /// можно только то, что уже в клиенте.
    public async Task<Sent> EnableAsync(int slot)
    {
        if (slot < 0 || slot >= Slots.Length || Slots[slot] is not { } page) return Sent.Refused;
        if (Dirty)
        {
            if (await SaveAsync() is not Sent.Ok and var no) return no;
            slot = Array.FindIndex(Slots, p => p is not null && Loadouts.Same(p.ToPage(), page.ToPage()));
        }
        if (_client() is not { } client) return Sent.NoClient;
        if (slot < 0 || Slots[slot] is not { } at || !_fromClient.TryGetValue(at.Id, out var there)) return Sent.NoAnswer;
        var sent = await client.Enable(there.Id);
        if (sent == Sent.Ok) Current = slot;
        return sent;
    }
}
