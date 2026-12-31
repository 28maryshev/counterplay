using System.Windows;

namespace Counterplay;

/// <summary>
/// Вопросы окон со своими рунами и предметами. Ответчики подменяются проверками:
/// настоящие окна вопросов в проверке остановили бы её навсегда.
/// </summary>
internal static class LoadoutAsk
{
    public static Func<Window, string, string, string, string, int?> Pick { get; set; } = Confirm.Pick;
    public static Func<Window, string, string, bool> Sure { get; set; } = Confirm.Ask;
    public static Action<Window, string, string> Tell { get; set; } = Confirm.Tell;

    /// Отложил ответ — до следующего запуска не переспрашиваем.
    private static bool _later;

    /// <summary>
    /// «На этом аккаунте уже есть другие предметы и руны»: добавить или заменить,
    /// и отдельно — точно ли (владелец, 31.12). null — передумал.
    /// </summary>
    public static bool? AddOrReplace(Window owner)
    {
        var title = Loc.T("own.syncTitle");
        if (Pick(owner, title, Loc.T("own.syncAsk"), Loc.T("own.syncAdd"), Loc.T("own.syncReplace")) is not { } what)
            return null;
        var replace = what == 1;
        return Sure(owner, title, Loc.T(replace ? "own.syncSureReplace" : "own.syncSureAdd")) ? replace : null;
    }

    /// С другого компьютера пришли руны и предметы, собранные отдельно от здешних.
    public static void Incoming(Window owner)
    {
        if (!Loadouts.HasIncoming || _later) return;
        if (AddOrReplace(owner) is not { } replace) { _later = true; return; }
        if (!Loadouts.Accept(replace)) { Tell(owner, Loc.T("own.syncTitle"), Loc.T("own.full")); _later = true; }
        else _ = SyncClient.AfterEditAsync(PoolStore.AccountPuuid, "свои руны и предметы");
    }
}
