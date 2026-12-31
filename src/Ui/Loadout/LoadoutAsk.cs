using System.Windows;

namespace Counterplay;

/// <summary>
/// Вопросы окон со своими рунами и предметами. Ответчики подменяются проверками:
/// настоящие окна вопросов в проверке остановили бы её навсегда.
/// </summary>
internal static class LoadoutAsk
{
    /// Несколько кнопок в ряд; крестик и Esc — null.
    public static Func<Window, string, string, string[], int?> Choose { get; set; } = Confirm.Choose;
    public static Func<Window, string, string, bool> Sure { get; set; } = Confirm.Ask;

    /// Идёт драфт: на вопросы времени нет, правки уходят в черновик.
    public static Func<bool> InDraft { get; set; } = () => false;

    /// Программа закрывается: спрашивать поздно, черновики уже на диске.
    public static bool Quitting { get; set; }

    public enum Leaving { Save, Drop, Stay }

    /// Уходят с несохранённым (В1). Крестик и Esc — остаться: нечаянное нажатие
    /// ничего не теряет.
    public static Leaving Leave(Window owner, string text, bool canSave = true)
    {
        string[] buttons = canSave
            ? [Loc.T("own.save"), Loc.T("own.dontSave"), Loc.T("own.stay")]
            : [Loc.T("own.dontSave"), Loc.T("own.stay")];
        var got = Choose(owner, owner.Title, text, buttons);
        return (got, canSave) switch
        {
            (0, true) => Leaving.Save,
            (1, true) or (0, false) => Leaving.Drop,
            _ => Leaving.Stay,
        };
    }

    /// На аккаунте свои страницы, с другого ждут его: true — заменить, false —
    /// добавить, null — потом.
    public static bool? Account(Window owner, IEnumerable<string> here, IEnumerable<string> there)
    {
        var (mine, theirs) = (LoadoutUi.Names(here), LoadoutUi.Names(there));
        return AddOrReplace(owner, Loc.T("own.syncAsk", mine, theirs), "own.syncAdd", "own.syncReplace",
                            Loc.T("own.syncSureAdd", theirs), Loc.T("own.syncSureReplace", mine));
    }

    /// На другом компьютере собрали своё, отдельно от здешнего.
    public static bool? Computer(Window owner)
    {
        var (runes, items, theirRunes, theirItems) = Loadouts.IncomingCounts;
        return AddOrReplace(owner, Loc.T("own.pcAsk", runes, items, theirRunes, theirItems), "own.pcAdd", "own.pcReplace",
                            Loc.T("own.pcSureAdd"), Loc.T("own.pcSureReplace", runes, items));
    }

    private static bool? AddOrReplace(Window owner, string text, string add, string replace, string sureAdd, string sureReplace)
    {
        var title = Loc.T("own.syncTitle");
        var what = Choose(owner, title, text, [Loc.T(add), Loc.T(replace), Loc.T("own.later")]);
        if (what is not (0 or 1)) return null;
        return Sure(owner, title, what == 1 ? sureReplace : sureAdd) ? what == 1 : null;
    }
}
