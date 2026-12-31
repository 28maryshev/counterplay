using System.Windows;
using System.Windows.Controls;

namespace Counterplay;

// «Свои руны» — «Включить» прямо из запаса и «Освободи место»: руны ждут, пока
// игрок удалит одну страницу полного запаса, и уходят в клиент сами.
internal sealed partial class OwnRunesWindow
{
    /// Отправить страницу тем же путём, что «Применить руны»: (руны, название).
    internal Func<RunePage, string, Task<RunesSent>>? Send { get; set; }

    /// Страницу удалили, руны ушли, окно закрылось: «Вернуть» покажет панель драфта.
    public event Action<Loadouts.SavedRunes, RunesBack?>? MadeRoom;

    /// «Вернуть» удалённую страницу и прежние руны в клиенте.
    internal Func<Loadouts.SavedRunes, RunesBack?, Task<bool>>? BringBack { get; set; }

    private Func<Task<RunesSent>>? _roomSend;   // руны, которым не хватило места
    private readonly TextBlock _roomText = LoadoutUi.Text("", 14, LoadoutUi.GoldText, bold: true);
    private readonly Border _roomBar = new()
    {
        Visibility = Visibility.Collapsed, Background = LoadoutUi.GoldDim, BorderBrush = LoadoutUi.Gold,
        BorderThickness = new Thickness(1.3), CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 10),
    };
    private readonly ContentControl _undo = new() { Margin = new Thickness(10, 0, 0, 0) };

    /// «Применить руны» не нашло места в запасе.
    /// <param name="send">Отправить ещё раз, когда место появится.</param>
    internal void AskForRoom(string why, Func<Task<RunesSent>> send)
    {
        _room = true;
        _roomSend = send;
        _pick = null;
        _roomText.Text = why;
        _roomText.TextWrapping = TextWrapping.Wrap;
        _roomBar.Child = _roomText;
        _roomBar.Visibility = Visibility.Visible;
        Say("");
        if (_editing) _ = BackAsync(); else Render();
    }

    /// Чемпион сменился или драфт кончился: отложенные руны уже ни к чему.
    internal void ForgetRoom()
    {
        if (!_room) return;
        LeaveRoom();
        if (!_editing) Render();
    }

    private void LeaveRoom()
    {
        (_room, _roomSend) = (false, null);
        _roomBar.Visibility = Visibility.Collapsed;
    }

    private async Task MakeRoomAsync(Loadouts.SavedRunes page)
    {
        if (_busy || _roomSend is not { } send) return;
        _roomSend = null;
        Lock(true);
        Say(Loc.T("own.sending"));
        _board.Delete(page.Id);
        var got = await send();
        if (got.Result == Sent.Ok) await RereadAsync();
        // Клиент не принял — удаляли зря: страница снова в запасе.
        else Loadouts.Keep([page]);
        Lock(false);
        if (got.Result != Sent.Ok)
        {
            if (_room) _roomSend ??= send;
            Say(got.Result.Say("own.refusedRunes"), LoadoutUi.Bad);
            _board.Refresh();
            Render();
            return;
        }
        LeaveRoom();
        Render();
        if (LoadoutAsk.InDraft())
        {
            MadeRoom?.Invoke(page, got.Back);
            CloseQuietly();
        }
        else Offer(Loc.T("own.deleted", page.Name), async () =>
        {
            var ok = BringBack is { } back && await back(page, got.Back);
            await RereadAsync();
            Say(Loc.T(ok ? "own.broughtBack" : "own.noAnswer", page.Name), ok ? LoadoutUi.Green : LoadoutUi.Bad);
        });
    }

    /// Слоты заново: мимо доски в клиенте что-то поменялось. Перестановку не трогаем.
    private async Task RereadAsync()
    {
        if (!_board.Dirty) await _board.ReadAsync();
    }

    /// Строка внизу с «Вернуть»; следующая строка её сменит.
    private void Offer(string text, Func<Task> undo)
    {
        Say(text);
        _undo.Content = LoadoutUi.Button(Loc.T("own.bringBack"), LoadoutUi.Look.Cyan, async () =>
        {
            if (_busy) return;
            Lock(true);
            Say(Loc.T("own.sending"));
            await undo();
            Lock(false);
            if (!_editing) Render();
        }, 32);
    }

    private Loadouts.SavedRunes? _deleted;   // удалили в этом окне — можно вернуть

    private void OfferDeleted(Loadouts.SavedRunes page)
    {
        _deleted = page;
        Offer(Loc.T("own.pageDeleted", page.Name), () =>
        {
            if (_board.ReserveFull) { Say(Loc.T("own.full"), LoadoutUi.Bad); return Task.CompletedTask; }
            _deleted = null;
            Loadouts.Keep([page]);
            _board.Refresh();
            Say(Loc.T("own.pageBack", page.Name), LoadoutUi.Green);
            return Task.CompletedTask;
        });
    }

    /// «Включить» в запасе (Р1): слоты не переставляем, страница встаёт временной.
    private async Task EnableReserveAsync(Loadouts.SavedRunes page)
    {
        if (_busy || Send is not { } send) return;
        // Такая уже стоит в слоте — её и включаем, копия заняла бы ещё один.
        var stands = Array.FindIndex(_board.Slots, p => p is not null && Loadouts.Same(p.ToPage(), page.ToPage()));
        if (stands >= 0) { await EnableAsync(stands); return; }
        Lock(true);
        Say(Loc.T("own.sending"));
        // Перестановку сперва сохраняем, как и «Включить» в слоте: потом слоты уже другие.
        var saved = _board.Dirty ? await _board.SaveAsync(Puuid) : Sent.Ok;
        var got = saved == Sent.Ok ? await send(page.ToPage(), page.Name) : saved;
        if (got.Result == Sent.Ok) await RereadAsync();
        Lock(false);
        if (got.Result != Sent.ReserveFull)
            Say(got.Result != Sent.Ok ? got.Result.Say(saved == Sent.Ok ? "own.refusedRunes" : "own.saveFailed")
                : got.ToReserve is { } moved ? Loc.T("own.wentToReserve", moved) : "",
                got.Result == Sent.Ok ? LoadoutUi.Muted : LoadoutUi.Bad);
        Render();
        if (got.Result == Sent.Ok && LoadoutAsk.InDraft()) CloseQuietly();
        Finish(got.Result == Sent.Ok);
    }
}
