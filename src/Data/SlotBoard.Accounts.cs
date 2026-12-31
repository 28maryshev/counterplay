namespace Counterplay;

// Доска «Своих рун» — расстановка, сохранённая на другом аккаунте.
public sealed partial class SlotBoard
{
    private enum How { Add, Replace, Follow }

    public Loadouts.SlotSync SyncFor(string? puuid) =>
        Online ? Loadouts.SyncFor(puuid, [.. Lasting.Select(p => p?.ToPage())]) : Loadouts.SlotSync.Nothing;

    /// Аккаунт расстановку видел: больше о ней не спрашиваем.
    public void Seen(string? puuid) => Loadouts.MarkSeen(puuid, Lasting.Select(p => p?.ToPage()));

    /// Страницы слотов, которых нет в расстановке с другого аккаунта, и её страницы,
    /// которых нет здесь. Второе пусто — брать оттуда нечего.
    public (IReadOnlyList<string> Here, IReadOnlyList<string> There) Differ()
    {
        var mine = Lasting.OfType<Loadouts.SavedRunes>().ToList();
        var theirs = Loadouts.Arrangement;
        static bool In(IEnumerable<Loadouts.SavedRunes> l, Loadouts.SavedRunes p) => l.Any(x => Loadouts.Same(x.ToPage(), p.ToPage()));
        return ([.. mine.Where(p => !In(theirs, p)).Select(p => p.Name)], [.. theirs.Where(p => !In(mine, p)).Select(p => p.Name)]);
    }

    /// Страницы в порядке слотов и те, которым в слотах места нет, — в запас.
    private (List<Loadouts.SavedRunes> Order, List<Loadouts.SavedRunes> Extra) Plan(How how)
    {
        static bool In(List<Loadouts.SavedRunes> l, Loadouts.SavedRunes p) => l.Any(x => Loadouts.Same(x.ToPage(), p.ToPage()));
        var mine = Lasting.OfType<Loadouts.SavedRunes>().ToList();
        var theirs = Loadouts.Arrangement.Select(p => Loadouts.SavedRunes.From(p.Name, p.ToPage())).ToList();
        List<Loadouts.SavedRunes> order = how == How.Add
            ? [.. mine, .. theirs.Where(p => !In(mine, p))]
            // Здешние — следом: заменённая страница не пропадает, а уходит в запас.
            : [.. theirs, .. mine.Where(p => !In(theirs, p))];
        var stand = how == How.Replace ? Math.Min(theirs.Count, Slots.Length) : Slots.Length;
        var extra = order.Skip(stand).Where(p => !InReserve(p)).ToList();
        // Временная — на то, что осталось; не влезла — в запасе ей делать нечего.
        order = [.. order.Take(stand)];
        return ([.. order, .. Slots.OfType<Loadouts.SavedRunes>().Where(IsTemp).Take(Slots.Length - order.Count)], extra);
    }

    /// Каким страницам не хватит места в запасе; Need — сколько там освободить.
    public (IReadOnlyList<string> Names, int Need) NoRoom(bool replace)
    {
        var extra = Plan(replace ? How.Replace : How.Add).Extra;
        var need = Reserve.Count + extra.Count - Loadouts.MaxReserve;
        return need > 0 ? ([.. extra.Select(p => p.Name)], need) : ([], 0);
    }

    /// <summary>
    /// Взять сохранённую расстановку: её страницы — в слоты. Replace — вместо
    /// здешних, а те в запас; иначе — на свободные места, а лишнее в запас.
    /// false — запас полон, на доске всё как было.
    /// </summary>
    public bool TakeArrangement(bool replace)
    {
        Refresh();
        if (replace) Loadouts.Backup([.. Slots.OfType<Loadouts.SavedRunes>()]);
        return Take(replace ? How.Replace : How.Add);
    }

    /// Слоты стоят как после прошлой расстановки — обновить молча: новые страницы
    /// первыми, здешние — на оставшиеся места, не влезшие — в запас.
    public bool FollowArrangement()
    {
        Refresh();
        return Take(How.Follow);
    }

    private bool Take(How how)
    {
        var (order, extra) = Plan(how);
        if (Reserve.Count + extra.Count > Loadouts.MaxReserve) return false;
        var on = Current >= 0 ? Slots[Current] : null;
        Reserve.AddRange(extra);
        for (var i = 0; i < Slots.Length; i++) Slots[i] = i < order.Count ? order[i] : null;
        Current = on is null ? -1 : Array.IndexOf(Slots, on);
        Dirty = true;
        return true;
    }
}
