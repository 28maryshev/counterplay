using System.Windows;
using System.Windows.Input;

namespace Counterplay;

// Окно драфта — судьба окон своих рун и предметов: игра началась, аккаунт
// сменился, программу закрывают или обновляют.
public partial class OverlayWindow
{
    /// Последнее из окон закрыли.
    public event Action? LoadoutsClosed;

    /// Открыто хоть одно. Спрашивает обновление — из своего потока.
    public bool LoadoutOpen
    {
        get
        {
            if (Dispatcher.HasShutdownStarted) return false;
            try { return Dispatcher.Invoke(() => LoadoutWindows.Open.Any()); }
            catch (TaskCanceledException) { return false; }   // окно закрыли, пока спрашивали
        }
    }

    /// Выйти из программы: спрашивать о несохранённом поздно, оно в черновиках.
    internal static void Quit()
    {
        LoadoutAsk.Quitting = true;
        System.Windows.Application.Current.Shutdown();
    }

    /// Началась игра — окна прячем вместе с остальным, даже если само окно драфта
    /// настройкой оставлено (В7). Правки ждут в черновиках.
    private void LoadoutsForGame()
    {
        OwnItemsPopup.IsOpen = false;
        LoadoutWindows.CloseAll();
    }

    private void LoadoutClosed()
    {
        if (LeftBar.Visibility == Visibility.Visible) ShowLeftovers();
        // Окно ещё в списке открытых: смотрим, когда оно уйдёт.
        if (_loadoutsClosing) return;   // закрыли несколько сразу — скажем один раз
        _loadoutsClosing = true;
        Dispatcher.InvokeAsync(() =>
        {
            _loadoutsClosing = false;
            if (!LoadoutWindows.Open.Any()) LoadoutsClosed?.Invoke();
        });
    }

    // ── После игры ──────────────────────────────────────────────────────────

    /// «Остались несохранённые правки» — после игры, пока их не сохранили или не выбросили.
    private void ShowLeftovers()
    {
        var name = LoadoutDrafts.Edit?.Page.Name
                   ?? (LoadoutDrafts.HasRunes ? Loc.T("own.layout") : LoadoutDrafts.FirstItems?.Name);
        LeftBar.Visibility = name is null || LoadoutWindows.Open.Any() ? Visibility.Collapsed : Visibility.Visible;
        LeftText.Text = name is null ? "" : Loc.T("own.leftover", name);
        LeftOpen.Text = Loc.T("own.open");
    }

    private void LeftOpen_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        LeftBar.Visibility = Visibility.Collapsed;
        if (LoadoutDrafts.HasRunes) OpenOwnRunes();
        else if (LoadoutDrafts.FirstItems is { } page) ShowItemPages(page.Champ, DataDragon.Name(page.Champ), Starter(page.Champ).Page, null, page);
    }

    // ── Аккаунт ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Вошли в аккаунт — запомнить, какие страницы у него в слотах: на другом они
    /// окажутся в запасе, даже если «Свои руны» ни разу не открыли. В клиент не пишем
    /// ничего. Сразу после входа он страниц ещё не отдаёт или показывает ни одной —
    /// переспрашиваем, и зовут ещё на каждой смене фазы. В драфте и в игре не делаем
    /// ничего.
    /// </summary>
    public void FollowAccount() => Dispatcher.InvokeAsync(async () =>
    {
        var mine = ++_following;   // позвали снова — прежний круг больше не нужен
        try
        {
            for (var left = 5; left > 0; left--)
            {
                bool known;
                if (_ownRunes is { IsVisible: true } open)
                {
                    await open.ClientAgainAsync(reconnected: false);
                    known = open.Board.Online || Slots is null;
                }
                else
                {
                    if (_lastDraft is not null || _gameActive || Slots is null || LoadoutWindows.Open.Any()) return;
                    var board = new SlotBoard(() => Slots);
                    await board.ReadAsync();
                    if (mine != _following || _lastDraft is not null || LoadoutWindows.Open.Any()) return;   // пока читали, начался драфт
                    if (LoadoutSync.Run(this, board) is { } said) Log.Write($"руны с другого компьютера: {said.Text}");
                    known = board.Online && board.Slots.Any(p => p is not null);
                }
                if (known || left == 1) return;
                await Task.Delay(2000);
                if (mine != _following) return;
            }
        }
        catch (Exception ex) { Log.Write($"страницы рун аккаунта не прочитались: {ex.Message}"); }
    });

    private int _following;
    private bool _loadoutsClosing;
}
