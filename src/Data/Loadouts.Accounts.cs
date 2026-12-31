using System.IO;
using System.Text.Json;

namespace Counterplay;

// Свои руны — аккаунты: слоты клиента у каждого свои, а расстановка общая.
public static partial class Loadouts
{
    /// Что делать с расстановкой на вошедшем аккаунте.
    public enum SlotSync { Nothing, Take, Ask }

    /// Отпечаток слотов: какие руны где стоят. Названия не в счёт.
    public static string LayoutPrint(IEnumerable<RunePage?> slots) =>
        string.Join(";", slots.Select(p => p is null ? "-" : Print(p)));

    /// Последняя сохранённая расстановка — с любого аккаунта.
    public static IReadOnlyList<SavedRunes> Arrangement => [.. Load().Slots];

    /// <summary>
    /// Расстановку сохранили на другом аккаунте — что с ней делать на этом.
    /// Слоты пусты или стоят как после прошлой расстановки — взять молча. Игрок
    /// держит здесь другие страницы — спросить: «на этом аккаунте уже есть другие».
    /// </summary>
    public static SlotSync SyncFor(string? puuid, IReadOnlyList<RunePage?> slots)
    {
        var s = Load();
        if (string.IsNullOrEmpty(puuid) || s.Slots.Count == 0) return SlotSync.Nothing;
        var acc = s.Accounts.GetValueOrDefault(puuid);
        if (acc?.Seen == s.SlotsRev) return SlotSync.Nothing;

        var here = slots.OfType<RunePage>().Select(Print).ToHashSet();
        if (s.Slots.All(p => here.Contains(Print(p.ToPage())))) return SlotSync.Nothing;   // всё уже здесь
        if (here.Count == 0 || acc is not null && acc.Layout == LayoutPrint(slots)) return SlotSync.Take;
        return SlotSync.Ask;
    }

    /// Аккаунт расстановку видел: больше о ней не спрашиваем.
    public static void MarkSeen(string? puuid, IEnumerable<RunePage?> slots)
    {
        if (string.IsNullOrEmpty(puuid)) return;
        var s = Load();
        s.Accounts[puuid] = new Account { Seen = s.SlotsRev, Layout = LayoutPrint(slots), At = Now() };
        Save();
    }

    /// «Сохранить расположение» — клиент принял эти страницы.
    public static void SaveArrangement(string? puuid, IReadOnlyList<SavedRunes?> slots)
    {
        var s = Load();
        var pages = slots.OfType<SavedRunes>().ToList();
        // Те же страницы на тех же местах — не новость для других аккаунтов.
        if (LayoutPrint(pages.Select(p => p.ToPage())) != LayoutPrint(s.Slots.Select(p => p.ToPage()))
            || !pages.Select(p => p.Name).SequenceEqual(s.Slots.Select(p => p.Name)))
        {
            s.Slots = pages;
            s.SlotsRev = NewId();
            s.SlotsAt = Now();
        }
        if (!string.IsNullOrEmpty(puuid))
            s.Accounts[puuid] = new Account
            { Seen = s.SlotsRev, Layout = LayoutPrint(slots.Select(p => p?.ToPage())), At = Now() };
        Save();
    }

    /// Копия перед «Заменить»: передумал — страницы не потеряны.
    public static void Backup(IReadOnlyList<SavedRunes> slots)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(FilePath + ".before-replace",
                JsonSerializer.Serialize(new { Store = Load(), ClientSlots = slots }));
        }
        catch (Exception ex) { Log.Write($"копия своих рун перед заменой не записалась: {ex.Message}"); }
    }
}
