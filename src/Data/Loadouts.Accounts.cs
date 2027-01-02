namespace Counterplay;

// Свои руны — чья страница. Слоты клиента у каждого аккаунта свои, а запас один на
// всех: в нём и страницы из слотов других аккаунтов (владелец, 02.01.2027).
public static partial class Loadouts
{
    /// Аккаунт, чьи слоты прочитали последними. null — клиент ещё не отвечал.
    public static string? Here { get; private set; }

    // Страницы, которые стоят в его слотах: в запасе им не место.
    private static HashSet<string> _standing = [];

    private static int _moving;

    /// Одна и та же страница — те же руны и то же название. Одни руны под разными
    /// названиями — страницы разные: терять название нельзя.
    internal static string Key(SavedRunes r) => Print(r.ToPage()) + "|" + r.Name;

    /// Основные страницы всех аккаунтов, как их видели в клиенте в последний раз.
    private static IEnumerable<SavedRunes> Mains(Store s) => s.Accounts.Values.SelectMany(a => a.Slots);

    private static bool IsMain(Store s, string id) => Mains(s).Any(r => r.Id == id);

    /// Основные страницы остальных аккаунтов, кроме убранных игроком из запаса.
    private static IEnumerable<SavedRunes> OthersMains(Store s) =>
        s.Accounts.Where(a => a.Key != Here).SelectMany(a => a.Value.Slots)
            .Where(r => !s.Deleted.TryGetValue(r.Id, out var gone) || gone < r.At);

    /// <summary>
    /// Слоты клиента прочитаны: запомнить, чьи они и что в них. Зовёт каждое чтение.
    /// Пустому ответу поверх известных страниц не верим: сразу после входа клиент
    /// их ещё не загрузил.
    /// </summary>
    /// <param name="sure">Слоты такими сделали мы сами: пусто — значит, пусто.</param>
    internal static void SeeSlots(ClientSlots got, bool sure = false)
    {
        if (got.Puuid is not { Length: > 0 } puuid) return;
        var moved = Here != puuid;
        Here = puuid;
        // Временная страница — копия на одну игру, за основную её не считаем.
        var pages = got.Pages.Where(p => !p.Name.Contains(RunesImporter.PageMark, StringComparison.Ordinal))
            .Select(p => SavedRunes.From(p.Name, p.Page)).ToList();
        var standing = pages.Select(Key).ToHashSet();
        moved |= !standing.SetEquals(_standing);
        _standing = standing;

        var s = Load();
        if (!s.Accounts.TryGetValue(puuid, out var acc)) s.Accounts[puuid] = acc = new Account();
        var left = acc.Slots.ToList();
        for (var i = 0; i < pages.Count; i++)
        {
            // Та же страница — тот же номер: по нему помним, что её убрали из запаса.
            if (left.Find(r => Key(r) == Key(pages[i])) is not { } was) continue;
            left.Remove(was);
            pages[i] = was;
        }
        var named = got.Name is { Length: > 0 } nick && acc.Name != nick;
        if (named) acc.Name = got.Name!;
        if ((pages.Count > 0 || sure) && !pages.Select(p => p.Id).SequenceEqual(acc.Slots.Select(p => p.Id)))
        {
            (acc.Slots, acc.SlotsAt) = (pages, Now());
            Save();
        }
        else if (named) Save();
        else if (moved) Touch();
    }

    /// <summary>
    /// Убрать из запаса копии того, что стоит в слотах этого аккаунта: они оставались от
    /// отказов клиента. Страница цела — она в клиенте и в его снимке. Запасную другого
    /// аккаунта не трогаем: у него она своя, здесь её просто не видно.
    /// </summary>
    internal static void DropCopies()
    {
        if (_moving > 0 || Here is null) return;
        var s = Load();
        var copies = s.Runes.Where(r => (r.Account is null || r.Account == Here) && _standing.Contains(Key(r))).ToList();
        if (copies.Count == 0) return;
        _copies += copies.Count(r => !r.Moved);   // переехавших игрок в запасе и не видел
        foreach (var r in copies) { s.Runes.Remove(r); s.Deleted[r.Id] = Now(); }
        Log.Write($"свои руны: из запаса убраны копии страниц, стоящих в слотах, — {copies.Count}");
        Save();
    }

    /// Сколько мест запаса занято. Основные других аккаунтов не в счёт: игрок их сюда не
    /// клал, и места из-за них освобождать не должен.
    internal static int Taken(IEnumerable<SavedRunes> pages)
    {
        var s = Load();
        return pages.Count(p => !IsMain(s, p.Id));
    }

    /// Страницы едут между запасом и клиентом: копия на диске сейчас — страховка, а не дубль.
    internal static IDisposable Moving() => new Move();

    private sealed class Move : IDisposable
    {
        private bool _over;
        public Move() => Interlocked.Increment(ref _moving);
        public void Dispose() { if (!_over) { _over = true; Interlocked.Decrement(ref _moving); } }
    }

    /// Проверкам: клиента ещё не видели.
    internal static void ForgetClient() => (Here, _standing, _copies) = (null, [], 0);

    /// <summary>
    /// Привести прежний файл к нынешнему виду. До 02.01.2027 расстановка была одна на все
    /// аккаунты: чья она, уже не узнать, поэтому её страницы — в запас, без хозяина.
    /// Одинаковые записи запаса складываем в одну.
    ///
    /// Зовут на каждое чтение файла, и на двух компьютерах итог обязан совпасть: время и
    /// номера — только из самого файла, иначе слияние гоняло бы правки по кругу.
    /// </summary>
    /// <returns>Сколько повторов сложили.</returns>
    private static int Settle(Store s)
    {
        FromSlots(s);
        var was = s.Runes.Count;
        // Сложенную отметкой «убрано» не помечаем: на другом компьютере игрок мог удалить
        // как раз ту копию, что осталась здесь, и пропали бы обе.
        foreach (var same in s.Runes.GroupBy(r => (r.Account, Key: Key(r))).Where(g => g.Count() > 1).ToList())
        {
            var stays = same.MinBy(r => r.Id, StringComparer.Ordinal);
            foreach (var extra in same.Where(r => r != stays).ToList()) s.Runes.Remove(extra);
        }
        return was - s.Runes.Count;
    }

    /// Страницы прежней общей расстановки — в запас. Отказ клиента ставил на такую страницу
    /// отметку «убрано» или отдавал её номер поправленной — тогда номер ей даём другой.
    private static void FromSlots(Store s)
    {
        var have = s.Runes.Select(Key).ToHashSet();
        foreach (var p in s.Slots.Where(p => have.Add(Key(p))))
        {
            while (s.Runes.Any(r => r.Id == p.Id) || s.Deleted.TryGetValue(p.Id, out var gone) && gone >= p.At) p.Id += "s";
            p.Moved = true;
            s.Runes.Add(p);
        }
        s.Slots = [];
    }

    /// <summary>
    /// Чьи прежние расстановки брать при слиянии. Пришедшую — только новее своей: давнюю с
    /// тех пор заменили, и вытесненное уже лежит в запасе. А ту же, что другая копия уже
    /// разобрала, не берём вовсе: вернулись бы страницы, которые игрок успел удалить.
    /// </summary>
    private static void PickSlots(Store a, Store b)
    {
        if (b.SlotsAt <= a.SlotsAt) b.Slots = [];
        if (a.SlotsRev == b.SlotsRev && a.SlotsAt == b.SlotsAt && b.SlotsAt > 0 && b.Settled) a.Slots = [];
    }

    /// Аккаунты двух копий файла. Прежняя версия программы снимок слотов выбрасывает:
    /// файл без него ничего о слотах не знает и наш не затирает.
    private static bool MergeAccounts(Store a, Store b)
    {
        var news = false;
        foreach (var (puuid, acc) in b.Accounts)
        {
            if (!a.Accounts.TryGetValue(puuid, out var own)) { a.Accounts[puuid] = acc; news = true; continue; }
            if (own.At < acc.At) { (own.Seen, own.Layout, own.At) = (acc.Seen, acc.Layout, acc.At); news = true; }
            if (acc.Told.Except(own.Told).ToList() is { Count: > 0 } told) { own.Told.AddRange(told); news = true; }
            if (own.Name.Length == 0 && acc.Name.Length > 0) { own.Name = acc.Name; news = true; }
            if (own.SlotsAt < acc.SlotsAt) { (own.Slots, own.SlotsAt) = (acc.Slots, acc.SlotsAt); news = true; }
        }
        return news;
    }

    /// Хозяин страницы, которого знает только одна из копий.
    private static void KeepOwners(Store a, Store b)
    {
        foreach (var r in a.Runes.Where(r => r.Account is null))
            if (b.Runes.Find(x => x.Id == r.Id) is { } same) (r.Account, r.Moved) = (same.Account, r.Moved || same.Moved);
    }
}
