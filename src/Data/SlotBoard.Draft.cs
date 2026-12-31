namespace Counterplay;

// Доска «Своих рун» — черновик расстановки: снять и поставить обратно.
public sealed partial class SlotBoard
{
    private static string BaseOf(ClientSlots seen) =>
        string.Join(";", seen.Pages.Select(p => $"{p.Id}:{p.Name}:{Loadouts.Print(p.Page)}"));

    /// Несохранённая расстановка; null — всё сохранено.
    public LoadoutDrafts.LayoutDraft? Snapshot()
    {
        if (!Dirty || _seen is not { } seen) return null;
        return new()
        {
            Base = BaseOf(seen),
            Slots = [.. Slots.Select(p => p is null ? null : new LoadoutDrafts.Place
            {
                Client = _fromClient.TryGetValue(p.Id, out var c) ? seen.Pages.ToList().FindIndex(x => x.Id == c.Id) : -1,
                Page = p,
            })],
        };
    }

    /// Поставить расстановку поверх только что прочитанных слотов. false — в клиенте
    /// уже другие страницы, и она к ним не подходит.
    public bool Restore(LoadoutDrafts.LayoutDraft draft)
    {
        if (_seen is not { } seen || draft.Base != BaseOf(seen) || draft.Slots.Count != Slots.Length) return false;
        Refresh();
        var had = Slots.ToArray();
        var next = new Loadouts.SavedRunes?[had.Length];
        for (var i = 0; i < next.Length; i++)
        {
            if (draft.Slots[i] is not { Page: { } page } place) continue;
            if (place.Client >= 0 && place.Client < had.Length && had[place.Client] is { } own)
                next[i] = own.Name == page.Name && Loadouts.Same(own.ToPage(), page.ToPage())
                    ? own : Loadouts.SavedRunes.From(page.Name, page.ToPage(), own.Id);
            else next[i] = Reserve.Find(p => p.Id == page.Id) ?? page;
        }
        var placed = next.OfType<Loadouts.SavedRunes>().Select(p => p.Id).ToHashSet();
        Reserve = [.. had.OfType<Loadouts.SavedRunes>().Where(p => !placed.Contains(p.Id)), .. Reserve.Where(p => !placed.Contains(p.Id))];
        Slots = next;
        Current = Array.FindIndex(next, p => p is not null && _fromClient.TryGetValue(p.Id, out var c) && c.Current);
        Dirty = true;
        return true;
    }
}
