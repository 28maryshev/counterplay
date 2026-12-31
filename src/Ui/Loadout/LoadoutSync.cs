using System.Windows;

namespace Counterplay;

/// <summary>
/// Страницы с другого аккаунта и с другого компьютера: взять молча или спросить.
/// Зовут сразу после входа в аккаунт и из окна «Свои руны». Посреди драфта не
/// спрашивает ничего, за раз — не больше одного вопроса; «Потом» и крестик ничего
/// не решают: спросим при следующем запуске или по кнопке в «Своих рунах».
/// </summary>
internal static class LoadoutSync
{
    private static bool _asking;
    private static bool _computerLater;
    private static string? _accountLater;

    /// Чем кончилось — строкой для игрока. null — делать было нечего.
    public sealed record Said(string Text, bool? Ok);

    /// Проверкам: забыть все «Потом».
    internal static void Forget() => (_computerLater, _accountLater, _asking) = (false, null, false);

    /// <param name="press">Игрок сам нажал «Взять страницы с другого аккаунта».</param>
    public static async Task<Said?> RunAsync(Window owner, SlotBoard board, string? puuid, bool press = false)
    {
        if (_asking) return null;
        var what = press ? Loadouts.SlotSync.Ask : board.SyncFor(puuid);
        if (LoadoutAsk.InDraft() && !press)
            return Loadouts.HasIncoming || what != Loadouts.SlotSync.Nothing ? new(Loc.T("own.syncWait"), null) : null;

        if (Loadouts.HasIncoming && !_computerLater && !press)
        {
            if (!owner.IsVisible) return null;
            if (Asked(() => LoadoutAsk.Computer(owner)) is not { } take) { _computerLater = true; return null; }
            if (!Loadouts.Accept(take)) { _computerLater = true; return new(Loc.T("own.full"), false); }
            _ = SyncClient.AfterEditAsync(PoolStore.AccountPuuid, "свои руны и предметы");
            board.Refresh();
            return null;
        }
        if (what == Loadouts.SlotSync.Nothing || board.Dirty) return null;

        if (what == Loadouts.SlotSync.Take)
        {
            if (!board.FollowArrangement()) return new(NoRoom(board, false), false);
        }
        else
        {
            if (!press && _accountLater == puuid || !owner.IsVisible) return null;
            var (here, there) = board.Differ();
            if (Asked(() => LoadoutAsk.Account(owner, here, there)) is not { } replace) { _accountLater = puuid; return null; }
            if (!board.TakeArrangement(replace)) { _accountLater = puuid; return new(NoRoom(board, replace), false); }
        }
        var sent = await board.SaveAsync(puuid, bySync: true);
        return sent == Sent.Ok ? new(Loc.T("own.synced"), true) : new(sent.Say("own.saveFailed"), false);
    }

    private static bool? Asked(Func<bool?> ask)
    {
        _asking = true;
        try { return ask(); }
        finally { _asking = false; }
    }

    /// Взять страницы нельзя, не потеряв своих: каким не хватило места в запасе.
    private static string NoRoom(SlotBoard board, bool replace)
    {
        var (names, need) = board.NoRoom(replace);
        return need > 0 ? Loc.T("own.noRoom", LoadoutUi.Names(names), need) : Loc.T("own.full");
    }
}
