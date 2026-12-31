using System.ComponentModel;
using System.Windows;

namespace Counterplay;

/// Окно со своими рунами или предметами: «Быстрый выбор», «Свои руны», «Настроить».
internal interface ILoadoutWindow
{
    /// Окно просили закрыть, а оно ещё сохраняет: закроется само, когда клиент ответит.
    bool Finishing { get; }

    /// Закрыть без вопросов: черновик уже на диске.
    void CloseQuietly();
}

/// <summary>
/// Три окна разом. Закрывая окно-хозяин, WPF закрывает принадлежащие ему окна молча:
/// их Closing не вызывается, и вопрос о несохранённом пропадал (К5). Поэтому хозяин
/// сперва закрывает их сам — каждое спросит за себя.
/// </summary>
internal static class LoadoutWindows
{
    public static IEnumerable<Window> Open => (System.Windows.Application.Current?.Windows.OfType<Window>() ?? [])
        .Where(w => w is ILoadoutWindow && w.IsVisible).ToList();

    /// Настройки и пулы: сначала закрыть окна, открытые из них.
    public static void Guard(Window host) => host.Closing += (_, e) => CloseOwned(host, e);

    public static void CloseOwned(Window host, CancelEventArgs e)
    {
        if (e.Cancel || LoadoutAsk.Quitting) return;
        foreach (var w in host.OwnedWindows.OfType<Window>().Where(w => w is ILoadoutWindow).ToList())
        {
            w.Close();
            if (!w.IsVisible) continue;   // IsLoaded у закрытого гаснет не сразу
            e.Cancel = true;   // «Остаться» или ещё сохраняет
            if (((ILoadoutWindow)w).Finishing) w.Closed += (_, _) => { if (((ILoadoutWindow)w).Finishing) host.Close(); };
            return;
        }
    }

    /// Началась игра: окна поверх неё ни к чему.
    public static void CloseAll()
    {
        foreach (var w in Open) ((ILoadoutWindow)w).CloseQuietly();
    }
}
