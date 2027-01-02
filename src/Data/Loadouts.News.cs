namespace Counterplay;

// Свои руны — что нового в запасе этого аккаунта: об этом игроку говорит окно
// «Руны с других аккаунтов» (MovedRunesWindow; владелец, 02.01.2027).
public static partial class Loadouts
{
    /// <param name="Added">Страницы запаса, о которых на этом аккаунте ещё не говорили.</param>
    /// <param name="Copies">Сколько повторов прежней версии сложили. Говорим один раз.</param>
    public sealed record RunesNews(IReadOnlyList<SavedRunes> Added, int Copies)
    {
        public bool Any => Added.Count > 0 || Copies > 0;
    }

    // Повторы, убранные с запуска программы: до сообщения о них.
    private static int _copies;

    /// Пришла ли страница не с этого аккаунта. Без хозяина — только из прежней общей
    /// расстановки: прочее лежало в запасе и раньше.
    private static bool FromElsewhere(SavedRunes r) => r.Account is { } whose ? whose != Here : r.Moved;

    public static RunesNews News()
    {
        if (Here is null) return new([], 0);
        var s = Load();
        HashSet<string> told = [.. s.Accounts.GetValueOrDefault(Here)?.Told ?? []];
        return new([.. Reserve.Where(r => FromElsewhere(r) && !told.Contains(Key(r)))], s.Tidied ? 0 : _copies);
    }

    /// Игрок прочитал и закрыл: об этих страницах на этом аккаунте больше не говорим.
    public static void Told(string account, RunesNews news)
    {
        var s = Load();
        if (!s.Accounts.TryGetValue(account, out var acc)) return;
        acc.Told = [.. acc.Told.Union(news.Added.Select(Key))];
        (s.Tidied, _copies) = (true, 0);
        Save();
    }

    /// Ник аккаунта, с которого страница; null — неизвестен.
    public static string? OwnerName(SavedRunes page) =>
        page.Account is { } id && Load().Accounts.GetValueOrDefault(id)?.Name is { Length: > 0 } n ? n : null;

    /// Песочнице: будто ни о чём ещё не говорили.
    internal static void ForgetTold()
    {
        var s = Load();
        foreach (var a in s.Accounts.Values) a.Told = [];
        s.Tidied = false;
        Save();
    }
}
