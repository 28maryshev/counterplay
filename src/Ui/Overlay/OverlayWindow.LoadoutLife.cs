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
    /// Вошли в аккаунт — руны с другого переезжают сразу, а не когда откроют «Свои
    /// руны» (Р3): пустые слоты заполняем молча, занятые — спрашиваем. Клиент сразу
    /// после входа страниц ещё не отдаёт, поэтому зовут и на каждой смене фазы. В
    /// драфте и в игре не делаем ничего.
    /// </summary>
    public void FollowAccount() => Dispatcher.InvokeAsync(async () =>
    {
        if (_ownRunes is { IsVisible: true } open) await open.ClientAgainAsync(reconnected: false);
        if (_followingAccount || _lastDraft is not null || _gameActive || Slots is null || LoadoutWindows.Open.Any()) return;
        _followingAccount = true;
        try
        {
            var board = new SlotBoard(() => Slots);
            await board.ReadAsync();
            if (_lastDraft is not null || LoadoutWindows.Open.Any()) return;   // пока читали, начался драфт
            if (await LoadoutSync.RunAsync(this, board, PoolStore.AccountPuuid) is { } said)
                Log.Write($"руны с другого аккаунта: {said.Text}");
        }
        catch (Exception ex) { Log.Write($"руны с другого аккаунта не переехали: {ex.Message}"); }
        finally { _followingAccount = false; }
    });

    private bool _followingAccount;
    private bool _loadoutsClosing;
}
