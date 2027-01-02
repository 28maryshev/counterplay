using System.Windows;

namespace Counterplay;

/// <summary>
/// Руны и предметы, собранные на другом компьютере отдельно от здешних: добавить или
/// заменить, решает игрок. Зовут после входа в аккаунт и из окна «Свои руны». Посреди
/// драфта не спрашивает ничего; «Потом» и крестик ничего не решают: спросим при
/// следующем запуске.
///
/// О страницах с другого аккаунта здесь не спрашивают: они просто лежат в запасе
/// (Loadouts.Accounts.cs; владелец, 02.01.2027).
/// </summary>
internal static class LoadoutSync
{
    private static bool _asking;
    private static bool _later;

    /// Чем кончилось — строкой для игрока. null — делать было нечего.
    public sealed record Said(string Text, bool? Ok);

    /// Проверкам: забыть «Потом».
    internal static void Forget() => (_later, _asking) = (false, false);

    public static Said? Run(Window owner, SlotBoard board)
    {
        if (_asking || !Loadouts.HasIncoming) return null;
        if (LoadoutAsk.InDraft()) return new(Loc.T("own.pcWait"), null);
        if (_later || !owner.IsVisible) return null;
        if (Asked(() => LoadoutAsk.Computer(owner)) is not { } take) { _later = true; return null; }
        if (!Loadouts.Accept(take)) { _later = true; return new(Loc.T("own.full"), false); }
        _ = SyncClient.AfterEditAsync(PoolStore.AccountPuuid, "свои руны и предметы");
        board.Refresh();
        return null;
    }

    private static bool? Asked(Func<bool?> ask)
    {
        _asking = true;
        try { return ask(); }
        finally { _asking = false; }
    }
}
