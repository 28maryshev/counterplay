using System.IO;
using System.Text.Json;

namespace Counterplay;

// Свои руны и предметы — слияние с другим компьютером.
public static partial class Loadouts
{
    private static string IncomingPath => Path.Combine(Dir, "loadouts.incoming.json");

    /// <summary>
    /// Слить две копии. Conflict — это разные хозяйства: собирали порознь, и
    /// складывать их молча нельзя — решает игрок (<see cref="Incoming"/>).
    /// </summary>
    internal static (string Body, bool Conflict) Merge(string mine, string theirs)
    {
        Store a, b;
        try { a = ParseRaw(mine); } catch { return (theirs, false); }
        try { b = ParseRaw(theirs); } catch { return (mine, false); }
        if (b.Empty && b.Lineage != a.Lineage) return (MergeAccounts(a, b) ? JsonSerializer.Serialize(a) : mine, false);
        if (a.Empty && b.Lineage != a.Lineage) return (MergeAccounts(b, a) ? JsonSerializer.Serialize(b) : theirs, false);
        var takesTheirs = b.Absorbed.Contains(a.Lineage) && !a.Absorbed.Contains(b.Lineage);
        if (a.Lineage != b.Lineage && !takesTheirs && !a.Absorbed.Contains(b.Lineage)) return (theirs, true);

        var before = JsonSerializer.Serialize(a);
        PickSlots(a, b);
        FromSlots(a);
        FromSlots(b);
        a.Absorbed = [.. a.Absorbed.Union(b.Absorbed)];
        if (takesTheirs) a.Lineage = b.Lineage;
        foreach (var (id, at) in b.Deleted)
            if (!a.Deleted.TryGetValue(id, out var own) || own < at) a.Deleted[id] = at;
        KeepOwners(a, b);
        KeepOwners(b, a);
        a.Runes = Newest(a.Runes, b.Runes, a.Deleted, r => r.Id, r => r.At);
        a.Items = Newest(a.Items, b.Items, a.Deleted, p => p.Id, p => p.At);
        foreach (var (champ, id) in b.Selected)
            if (!a.Selected.TryGetValue(champ, out var own) || a.Items.All(p => p.Id != own)) a.Selected[champ] = id;
        if (b.SlotsAt > a.SlotsAt) (a.SlotsRev, a.SlotsAt) = (b.SlotsRev, b.SlotsAt);
        MergeAccounts(a, b);
        Settle(a);
        var after = JsonSerializer.Serialize(a);
        // Нового нет — свой текст байт в байт: проход не должен переписывать файл.
        return (after == before ? mine : after, false);
    }

    private static List<T> Newest<T>(List<T> a, List<T> b, Dictionary<string, long> deleted,
                                     Func<T, string> id, Func<T, long> at)
    {
        var res = new List<T>(a);
        foreach (var x in b)
        {
            var i = res.FindIndex(y => id(y) == id(x));
            if (i < 0) res.Add(x);
            else if (at(x) > at(res[i])) res[i] = x;
        }
        res.RemoveAll(x => deleted.TryGetValue(id(x), out var gone) && gone >= at(x));
        return res;
    }

    /// Чужая копия ждёт решения игрока.
    internal static void Hold(string body)
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(IncomingPath, body);
        Touch();
    }

    /// Спорная копия больше не нужна: её приняли или разобрались на другом компьютере.
    internal static void DropIncoming()
    {
        try { File.Delete(IncomingPath); } catch { /* занят — спросим ещё раз */ }
    }

    /// С другого компьютера пришли руны и предметы, собранные отдельно от здешних.
    public static bool HasIncoming => File.Exists(IncomingPath);

    /// Сколько страниц рун и предметов здесь и в пришедшей копии.
    public static (int Runes, int Items, int TheirRunes, int TheirItems) IncomingCounts
    {
        get
        {
            var (a, b) = (Load(), new Store());
            try { b = Parse(File.ReadAllText(IncomingPath)); } catch { /* скажет Accept */ }
            return (a.Runes.Count, a.Items.Count, b.Runes.Count, b.Items.Count);
        }
    }

    /// <summary>
    /// Решение игрока: добавить пришедшее к своему или заменить своё пришедшим.
    /// false — не помещается в запас (добавлять некуда) или не прочиталось.
    /// </summary>
    public static bool Accept(bool replace)
    {
        Store b;
        try { b = Parse(File.ReadAllText(IncomingPath)); }
        catch (Exception ex)
        {
            Log.Write($"пришедшие руны не прочитались: {ex.Message}");
            return false;
        }
        var a = Load();
        if (replace) { Backup(); MergeAccounts(b, a); _store = b; }
        else
        {
            var runes = b.Runes.Concat(a.Runes.Where(r => b.Runes.All(x => Key(x) != Key(r)))).ToList();
            if (runes.Count > MaxReserve) return false;
            // Своё переезжает в общее хозяйство: дальше компьютеры сливаются молча.
            b.Runes = runes;
            b.Items = [.. b.Items, .. a.Items.Where(p => b.Items.All(x => x.Champ != p.Champ || x.Print() != p.Print()))];
            foreach (var (champ, id) in a.Selected) b.Selected[champ] = id;
            MergeAccounts(b, a);
            _store = b;
        }
        // Что не взяли, помечаем убранным: старая копия лежит ещё в строках других
        // аккаунтов, и без отметки замена вернулась бы оттуда обратно. А взятое,
        // которое здесь когда-то убирали, — свежим, чтобы не пропало по той отметке.
        var (now, kept) = (Now(), b.Runes.Select(r => r.Id).Concat(b.Items.Select(p => p.Id)).ToHashSet());
        foreach (var id in a.Runes.Select(r => r.Id).Concat(a.Items.Select(p => p.Id)).Where(id => !kept.Contains(id)))
            b.Deleted[id] = now;
        foreach (var r in b.Runes.Where(r => a.Deleted.ContainsKey(r.Id))) r.At = now + 1;
        foreach (var p in b.Items.Where(p => a.Deleted.ContainsKey(p.Id))) p.At = now + 1;
        b.Absorbed = [.. b.Absorbed.Union(a.Absorbed).Append(a.Lineage).Where(l => l != b.Lineage).Distinct()];
        if (!Save()) return false;
        DropIncoming();
        return true;
    }

    /// Копия перед «Заменить»: передумал — страницы не потеряны.
    private static void Backup()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath + ".before-replace", JsonSerializer.Serialize(new { Store = Load() }));
        }
        catch (Exception ex) { Log.Write($"копия своих рун перед заменой не записалась: {ex.Message}"); }
    }
}
