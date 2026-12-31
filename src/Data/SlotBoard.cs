namespace Counterplay;

/// <summary>Клиент Лиги глазами окон со своими рунами: слоты прочитать, записать, включить.</summary>
public sealed record SlotsClient(
    Func<Task<ClientSlots?>> Read,
    Func<ClientSlots, IReadOnlyList<(string Name, RunePage Page)?>, Task<bool>> Write,
    Func<long, Task<bool>> Enable);

/// <summary>
/// Доска окна «Свои руны»: слоты аккаунта и запас, пока игрок их переставляет.
///
/// В клиент уходит только по <see cref="SaveAsync"/>. Мест в слотах ровно
/// столько, сколько назвал клиент. Ни на одном шаге страница не теряется: перед
/// записью в клиент всё, что из слотов уходит, уже лежит в запасе на диске.
/// </summary>
public sealed class SlotBoard
{
    private readonly SlotsClient? _client;
    private ClientSlots? _seen;
    private readonly HashSet<string> _fromClient = [];   // номера страниц, пришедших из слотов

    public SlotBoard(SlotsClient? client)
    {
        _client = client;
        Reserve = [.. Loadouts.Reserve];
    }

    /// Слоты по порядку; null — слот пуст. Пусто — клиент не ответил.
    public Loadouts.SavedRunes?[] Slots { get; private set; } = [];
    public List<Loadouts.SavedRunes> Reserve { get; private set; }

    /// Переставили, а «Сохранить расположение» ещё не нажали.
    public bool Dirty { get; private set; }

    /// Клиент ответил: слоты известны.
    public bool Online => _seen is not null;

    public bool ReserveFull => Reserve.Count >= Loadouts.MaxReserve;

    /// Какой слот сейчас «в игре»; −1 — ни один.
    public int Current { get; private set; } = -1;

    public async Task ReadAsync()
    {
        var got = _client is null ? null : await _client.Read();
        Take(got);
        Reserve = [.. Loadouts.Reserve];
        Dirty = false;
    }

    private void Take(ClientSlots? got)
    {
        _seen = got;
        _fromClient.Clear();
        Slots = new Loadouts.SavedRunes?[got?.Owned ?? 0];
        Current = -1;
        if (got is null) return;
        for (var i = 0; i < got.Pages.Count && i < Slots.Length; i++)
        {
            var p = got.Pages[i];
            Slots[i] = Loadouts.SavedRunes.From(Plain(p.Name), p.Page);
            _fromClient.Add(Slots[i]!.Id);
            if (p.Current) Current = i;
        }
    }

    /// Название без нашей метки: с ней клиентская страница — временная, и
    /// следующее «Применить руны» её убрало бы.
    private static string Plain(string name)
    {
        var s = name.Replace($"- {RunesImporter.PageMark}", "").Replace(RunesImporter.PageMark, "").Trim(' ', '-');
        return s.Length > 0 ? s : name;
    }

    // ── Перестановки ────────────────────────────────────────────────────────

    /// Из запаса в слот; прежняя страница слота занимает её место в запасе.
    public void Place(string id, int slot)
    {
        var i = Reserve.FindIndex(p => p.Id == id);
        if (i < 0 || slot < 0 || slot >= Slots.Length) return;
        var page = Reserve[i];
        if (Slots[slot] is { } old) Reserve[i] = old; else Reserve.RemoveAt(i);
        Slots[slot] = page;
        if (Current == slot) Current = -1;
        Dirty = true;
    }

    public void Swap(int a, int b)
    {
        if (a == b || a < 0 || b < 0 || a >= Slots.Length || b >= Slots.Length) return;
        (Slots[a], Slots[b]) = (Slots[b], Slots[a]);
        Current = Current == a ? b : Current == b ? a : Current;
        Dirty = true;
    }

    /// Из слота в запас. false — запас полон или слот пуст.
    public bool ToReserve(int slot)
    {
        if (ReserveFull || slot < 0 || slot >= Slots.Length || Slots[slot] is not { } page) return false;
        Reserve.Insert(0, page);
        Slots[slot] = null;
        if (Current == slot) Current = -1;
        Dirty = true;
        return true;
    }

    /// Новая страница в слот (из «Быстрого выбора»). false — прежней некуда уйти.
    public bool Put(int slot, Loadouts.SavedRunes page)
    {
        if (slot < 0 || slot >= Slots.Length) return false;
        if (Slots[slot] is { } old && !InReserve(old))
        {
            if (ReserveFull) return false;
            Reserve.Insert(0, old);
        }
        Slots[slot] = page;
        if (Current == slot) Current = -1;
        Dirty = true;
        return true;
    }

    /// Правленая страница встаёт на своё место; незнакомая — новая, в запас.
    public bool Update(Loadouts.SavedRunes page)
    {
        page.At = Loadouts.Now();
        var s = Array.FindIndex(Slots, p => p?.Id == page.Id);
        if (s >= 0) { Slots[s] = page; Dirty = true; return true; }
        var r = Reserve.FindIndex(p => p.Id == page.Id);
        if (r >= 0) Reserve[r] = page;
        else if (ReserveFull) return false;
        else Reserve.Insert(0, page);
        return SaveReserve();
    }

    public void Delete(string id)
    {
        if (Reserve.RemoveAll(p => p.Id == id) > 0) SaveReserve();
    }

    private bool InReserve(Loadouts.SavedRunes page) =>
        Reserve.Any(r => Loadouts.Same(r.ToPage(), page.ToPage()));

    /// Запас на диск. Пока перестановка не сохранена, в клиенте всё по-старому,
    /// поэтому страница из запаса остаётся в нём, даже если на доске она в слоте.
    private bool SaveReserve() => Loadouts.KeepAll(
        [.. Reserve.Where(p => !_fromClient.Contains(p.Id)),
         .. Slots.OfType<Loadouts.SavedRunes>().Where(p => !_fromClient.Contains(p.Id) && WasReserve(p.Id))]);

    private static bool WasReserve(string id) => Loadouts.Reserve.Any(p => p.Id == id);

    // ── Клиент ──────────────────────────────────────────────────────────────

    /// <summary>
    /// «Сохранить расположение». true — клиент принял всё. Не принял — доска
    /// перечитана: на ней то, что в клиенте на самом деле, а не поместившееся
    /// лежит в запасе.
    /// </summary>
    /// <param name="bySync">Расстановка пришла с другого аккаунта, игрок сам
    /// ничего не сохранял: новой для остальных аккаунтов она не считается.</param>
    public async Task<bool> SaveAsync(string? puuid, bool bySync = false)
    {
        if (_client is null || _seen is null) return false;
        var before = _seen;
        var want = Slots.ToArray();
        // Сначала запас вместе со всем, что едет в клиент: оборвётся связь —
        // ни одной страницы не потеряно.
        Loadouts.KeepAll([.. Reserve, .. want.OfType<Loadouts.SavedRunes>().Where(p => !_fromClient.Contains(p.Id))]);
        var ok = await _client.Write(before,
            [.. want.Select(p => p is null ? ((string, RunePage)?)null : (p.Name, p.ToPage()))]);
        var now = await _client.Read();
        if (now is not null)
        {
            var there = now.Pages.Select(p => Loadouts.Print(p.Page)).ToHashSet();
            // Клиент принял меньше, чем просили, — оставшееся возвращаем в запас.
            var lost = want.OfType<Loadouts.SavedRunes>().Where(p => !there.Contains(Loadouts.Print(p.ToPage())));
            // Не принял ничего — в запасе не нужны копии того, что осталось в слотах.
            var reserve = ok ? Reserve : [.. Reserve.Where(p => !_fromClient.Contains(p.Id)
                                                                || !there.Contains(Loadouts.Print(p.ToPage())))];
            Loadouts.KeepAll([.. reserve, .. ok ? [] : lost.Where(p => reserve.All(r => r.Id != p.Id))]);
            Take(now);
        }
        else ok = false;
        Reserve = [.. Loadouts.Reserve];
        Dirty = false;
        if (!ok) return false;
        if (bySync) Loadouts.MarkSeen(puuid, Slots.Select(p => p?.ToPage()));
        else Loadouts.SaveArrangement(puuid, Slots);
        return true;
    }

    /// «Включить» слот. Перестановка не сохранена — сначала сохраняем её: включить
    /// можно только то, что уже в клиенте.
    public async Task<bool> EnableAsync(int slot, string? puuid)
    {
        if (_client is null || slot < 0 || slot >= Slots.Length || Slots[slot] is not { } page) return false;
        if (Dirty)
        {
            if (!await SaveAsync(puuid)) return false;
            slot = Array.FindIndex(Slots, p => p is not null && Loadouts.Same(p.ToPage(), page.ToPage()));
        }
        // Порядок слотов — порядок страниц в клиенте.
        if (slot < 0 || _seen is null || slot >= _seen.Pages.Count) return false;
        if (!await _client.Enable(_seen.Pages[slot].Id)) return false;
        Current = slot;
        return true;
    }

    // ── Расстановка с другого аккаунта ──────────────────────────────────────

    public Loadouts.SlotSync SyncFor(string? puuid) =>
        Online ? Loadouts.SyncFor(puuid, [.. Slots.Select(p => p?.ToPage())]) : Loadouts.SlotSync.Nothing;

    /// <summary>
    /// Взять сохранённую расстановку: её страницы — в слоты. Replace — вместо
    /// здешних, иначе — на свободные места, а лишнее в запас. false — запас полон.
    /// </summary>
    public bool TakeArrangement(bool replace)
    {
        var mine = Slots.OfType<Loadouts.SavedRunes>().ToList();
        var theirs = Loadouts.Arrangement.Select(p => Loadouts.SavedRunes.From(p.Name, p.ToPage())).ToList();
        bool In(List<Loadouts.SavedRunes> l, Loadouts.SavedRunes p) => l.Any(x => Loadouts.Same(x.ToPage(), p.ToPage()));

        var order = replace ? theirs : [.. mine, .. theirs.Where(p => !In(mine, p))];
        var extra = order.Skip(Slots.Length).Where(p => !InReserve(p)).ToList();
        if (Reserve.Count + extra.Count > Loadouts.MaxReserve) return false;
        if (replace) Loadouts.Backup(mine);
        Reserve.AddRange(extra);
        for (var i = 0; i < Slots.Length; i++) Slots[i] = i < order.Count ? order[i] : null;
        Dirty = true;
        return true;
    }

    /// Слоты стоят как после прошлой расстановки — обновить молча: новые страницы
    /// первыми, здешние — на оставшиеся места, не влезшие — в запас.
    public bool FollowArrangement()
    {
        var theirs = Loadouts.Arrangement.Select(p => Loadouts.SavedRunes.From(p.Name, p.ToPage())).ToList();
        var mine = Slots.OfType<Loadouts.SavedRunes>()
                        .Where(p => theirs.All(t => !Loadouts.Same(t.ToPage(), p.ToPage()))).ToList();
        var order = theirs.Concat(mine).ToList();
        var extra = order.Skip(Slots.Length).Where(p => !InReserve(p)).ToList();
        if (Reserve.Count + extra.Count > Loadouts.MaxReserve) return false;
        Reserve.AddRange(extra);
        for (var i = 0; i < Slots.Length; i++) Slots[i] = i < order.Count ? order[i] : null;
        Dirty = true;
        return true;
    }
}
