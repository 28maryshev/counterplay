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
        HideMoved();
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
                SlotBoard? read = null;
                if (_ownRunes is { IsVisible: true } open)
                {
                    await open.ClientAgainAsync(reconnected: false);
                    known = open.Board.Online || Slots is null;
                }
                else
                {
                    if (_lastDraft is not null || _gameActive || Slots is null || LoadoutWindows.Open.Any()) return;
                    var board = read = new SlotBoard(() => Slots);
                    await board.ReadAsync();
                    if (mine != _following || _lastDraft is not null || LoadoutWindows.Open.Any()) return;   // пока читали, начался драфт
                    if (LoadoutSync.Run(this, board) is { } said) Log.Write($"руны с другого компьютера: {said.Text}");
                    known = board.Online && board.Slots.Any(p => p is not null);
                }
                if (known || left == 1)
                {
                    if (read is not null) ShowMoved(read);
                    return;
                }
                await Task.Delay(2000);
                if (mine != _following) return;
            }
        }
        catch (Exception ex) { Log.Write($"страницы рун аккаунта не прочитались: {ex.Message}"); }
    });

    // ── Что добавилось в запас ──────────────────────────────────────────────

    private MovedRunesWindow? _moved;

    /// Сейчас не до чтения: примите игру, драфт, матч, программа в трее.
    private bool Occupied => _lastDraft is not null || _draftSuppressed || _gameActive || _inTray || !IsVisible
        || WindowState == WindowState.Minimized
        || _phaseRaw is "ReadyCheck" or "ChampSelect" or "GameStart" or "InProgress" or "Reconnect" or "WaitingForStats";

    /// Страницы с других аккаунтов, о которых на этом ещё не говорили. Не вовремя —
    /// ждём следующего раза: зовут на каждой смене фазы.
    /// <param name="anyway">Песочница просит показать и посреди её драфта.</param>
    internal void ShowMoved(SlotBoard board, bool anyway = false)
    {
        if (!board.Online || !anyway && Occupied || LoadoutWindows.Open.Any()) return;
        if (_moved is { IsVisible: true } shown)
        {
            if (shown.Account == board.Account) return;
            HideMoved();
        }
        if (Loadouts.News() is not { Any: true } news) return;
        _moved = new MovedRunesWindow(board, news);
        _moved.OpenRunes += () => OpenOwnRunes();
        if (IsVisible) _moved.Owner = this;
        ShowLoadoutWindow(_moved);
    }

    /// Убрать с глаз, не считая прочитанным.
    private void HideMoved()
    {
        if (_moved is { IsVisible: true } w) w.CloseQuietly();
        _moved = null;
    }

    private int _following;
    private bool _loadoutsClosing;
}
