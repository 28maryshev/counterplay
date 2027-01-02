namespace Counterplay;

/// <summary>Клиент Лиги глазами окон со своими рунами: слоты прочитать, записать, включить.</summary>
public sealed record SlotsClient(
    Func<Task<ClientSlots?>> Read,
    Func<ClientSlots, IReadOnlyList<(string Name, RunePage Page)?>, Task<Sent>> Write,
    Func<long, Task<Sent>> Enable);

/// <summary>
/// Доска окна «Свои руны»: слоты аккаунта и запас, пока игрок их переставляет.
///
/// В клиент уходит только по <see cref="SaveAsync"/> (SlotBoard.Save.cs). Мест в
/// слотах ровно столько, сколько назвал клиент. Ни на одном шаге страница не
/// теряется: перед записью в клиент всё, что из слотов уходит, уже лежит в запасе
/// на диске, а из запаса убираем только то, что игрок удалил или клиент принял.
/// Чьи страницы в слотах, а чьи в запасе, решает Loadouts.Accounts.cs.
/// </summary>
public sealed partial class SlotBoard
{
    private readonly Func<SlotsClient?> _client;
    private ClientSlots? _seen;

    // Страницы, пришедшие из слотов: номер на доске → какой она была в клиенте.
    private readonly Dictionary<string, ClientPage> _fromClient = [];

    private HashSet<string> _known = [];   // страницы запаса, которые доска уже видела на диске
    private int _version;

    public SlotBoard(SlotsClient? client) : this(() => client) { }

    /// Клиент — каждый раз свежий: он перезапускается, пока окно открыто.
    public SlotBoard(Func<SlotsClient?> client)
    {
        _client = client;
        Reserve = [];
        FromDisk();
    }

    /// Слоты по порядку; null — слот пуст. Пусто — клиент не ответил.
    public Loadouts.SavedRunes?[] Slots { get; private set; } = [];
    public List<Loadouts.SavedRunes> Reserve { get; private set; }

    /// Переставили, а «Сохранить расположение» ещё не нажали.
    public bool Dirty { get; private set; }

    /// Чьи слоты на доске. Клиент пропал — чьи были последними.
    public string? Account { get; private set; }

    /// Клиент ответил: слоты известны.
    public bool Online => _seen is not null;

    public bool ReserveFull => Taken >= Loadouts.MaxReserve;

    /// Занято мест в запасе: основные других аккаунтов их не занимают.
    public int Taken => Loadouts.Taken(Reserve);

    /// Какой слот сейчас «в игре»; −1 — ни один.
    public int Current { get; private set; } = -1;

    public async Task ReadAsync()
    {
        Take(_client() is { } client ? await client.Read() : null);
        if (Online) Loadouts.DropCopies();
        FromDisk();
    }

    /// Начать с того, что на диске.
    private void FromDisk()
    {
        Reserve = [.. Loadouts.Reserve];
        Dirty = false;
        Written();
    }

    /// Диск и доска сейчас об одном и том же.
    private void Written()
    {
        _version = Loadouts.Version;
        _known = [.. Loadouts.Reserve.Select(p => p.Id)];
    }

    private void Take(ClientSlots? got)
    {
        _seen = got;
        _fromClient.Clear();
        Slots = new Loadouts.SavedRunes?[got?.Owned ?? 0];
        Current = -1;
        if (got is null) return;
        Account = got.Puuid;
        Loadouts.SeeSlots(got);
        for (var i = 0; i < got.Pages.Count && i < Slots.Length; i++)
        {
            var p = got.Pages[i];
            Slots[i] = Loadouts.SavedRunes.From(Plain(p.Name), p.Page);
            _fromClient[Slots[i]!.Id] = p;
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

    /// <summary>
    /// Запас поменяли мимо доски — «Применить руны» увело туда страницу, приехала
    /// синхронизация, сохранил «Быстрый выбор». Берём новое, перестановка остаётся.
    /// </summary>
    public bool Refresh()
    {
        if (_version == Loadouts.Version) return false;
        var disk = new Dictionary<string, Loadouts.SavedRunes>();
        foreach (var p in Loadouts.Reserve) disk.TryAdd(p.Id, p);
        Loadouts.SavedRunes Fresh(Loadouts.SavedRunes p) => disk.TryGetValue(p.Id, out var d) && d.At > p.At ? d : p;

        for (var i = 0; i < Slots.Length; i++) if (Slots[i] is { } p) Slots[i] = Fresh(p);
        var here = Slots.OfType<Loadouts.SavedRunes>().Concat(Reserve).Select(p => p.Id).ToHashSet();
        // Была на диске и пропала — её удалили. Из слота или ещё не записана — остаётся.
        Reserve = [.. Reserve.Where(p => disk.ContainsKey(p.Id) || _fromClient.ContainsKey(p.Id) || !_known.Contains(p.Id)).Select(Fresh),
                   .. disk.Values.Where(p => !here.Contains(p.Id))];
        Written();
        return true;
    }

    /// Временная страница: её завело «Применить руны», и игрок её не правил. Метка
    /// при ней остаётся — следующее «Применить руны» её заменит, — а другим
    /// аккаунтам в запас она не идёт.
    public bool IsTemp(Loadouts.SavedRunes? p) => p is not null && _fromClient.TryGetValue(p.Id, out var c)
        && c.Name.Contains(RunesImporter.PageMark) && Untouched(p, c);

    private static bool Untouched(Loadouts.SavedRunes p, ClientPage c) =>
        p.Name == Loadouts.Clip(Plain(c.Name)) && Loadouts.Same(p.ToPage(), c.Page);

    /// Как страница называется в клиенте: не правили — ровно как там и называлась.
    private string ClientName(Loadouts.SavedRunes p) =>
        _fromClient.TryGetValue(p.Id, out var c) && Untouched(p, c) ? c.Name : p.Name;

    // ── Перестановки ────────────────────────────────────────────────────────

    /// Из запаса в слот; прежняя страница слота занимает её место в запасе.
    public void Place(string id, int slot)
    {
        Refresh();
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
        Refresh();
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
        Refresh();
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
        Refresh();
        page.At = Loadouts.Now();
        var s = Array.FindIndex(Slots, p => p?.Id == page.Id);
        var r = Reserve.FindIndex(p => p.Id == page.Id);
        if (s >= 0 || r >= 0) Loadouts.Edited(page, inReserve: r >= 0);
        if (s >= 0) { Slots[s] = page; Dirty = true; return true; }
        if (r >= 0) Reserve[r] = page;
        else if (ReserveFull) return false;
        else Reserve.Insert(0, page);
        return SaveReserve();
    }

    public void Delete(string id)
    {
        Refresh();
        if (Reserve.Find(p => p.Id == id) is not { } page) return;
        Reserve.Remove(page);
        Loadouts.Remove(page);
        SaveReserve();
    }

    /// Страница доски по номеру: из слота или из запаса.
    public Loadouts.SavedRunes? Find(string id) =>
        Slots.OfType<Loadouts.SavedRunes>().Concat(Reserve).FirstOrDefault(p => p.Id == id);

    /// Другая страница запаса с теми же рунами.
    public Loadouts.SavedRunes? Twin(Loadouts.SavedRunes page) =>
        Reserve.Find(r => r.Id != page.Id && Loadouts.Same(r.ToPage(), page.ToPage()));

    private bool InReserve(Loadouts.SavedRunes page) =>
        Reserve.Any(r => Loadouts.Key(r) == Loadouts.Key(page));

    /// Запас на диск. Пока перестановка не сохранена, в клиенте всё по-старому:
    /// ушедшее из слота ещё там, а стоящее в слоте на доске — ещё в запасе.
    private bool SaveReserve()
    {
        var ok = Loadouts.Keep([.. Reserve.Where(p => !_fromClient.ContainsKey(p.Id))]);
        Written();
        return ok;
    }
}
