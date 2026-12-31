using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Counterplay;

// Окно драфта — отправка своего в клиент: руны одним путём со всех кнопок,
// «Освободи место», «Вернуть» и сверка с тем, что включено в клиенте на самом деле.
public partial class OverlayWindow
{
    /// (руны, чемпион, его имя) → исход. Чемпион 0 — страница своя, под своим названием.
    public Func<RunePage, int, string, Task<RunesSent>>? ApplyRunesHandler { get; set; }

    /// Вернуть слоты в вид до «Применить руны».
    public Func<RunesBack, Task<Sent>>? UndoRunesHandler { get; set; }

    /// Подключить кнопки рун, предметов и заклинаний к клиенту. null — клиента нет.
    public void ConnectLoadouts(LcuHttpClient? http, CancellationToken ct)
    {
        Slots = http is null ? null : new SlotsClient(() => RuneSlots.ReadAsync(http, ct),
            (seen, want) => RuneSlots.WriteAsync(http, seen, want, ct), id => RuneSlots.EnableAsync(http, id, ct));
        ApplyRunesHandler = http is null ? null : (page, id, name) => RunesImporter.ApplyRunesAsync(http, page, id, name, ct);
        UndoRunesHandler = http is null ? null : back => RunesImporter.UndoRunesAsync(http, back, ct);
        ExportItemPageHandler = http is null ? null : (page, name) => RunesImporter.ExportItemPageAsync(http, page, name, ct);
        ApplySpellsHandler = http is null ? null : spells => RunesImporter.ApplySpellsAsync(http, spells, ct);
        ExportBuildHandler = http is null ? null : (core, full, alt, role, id, name) =>
            RunesImporter.ExportItemSetAsync(http, core, full, alt, role, id, name, ct);
        Dispatcher.InvokeAsync(() => _ = _ownRunes?.ClientAgainAsync());
    }

    // ── Руны в клиент ───────────────────────────────────────────────────────

    private int _runesSending;   // отправка идёт: второе нажатие не принимаем

    /// <summary>Отправить страницу рун: карточка, «Быстрый выбор» или «Включить» из запаса.</summary>
    /// <param name="from">Кнопка своих рун; null — страница с карточки.</param>
    /// <param name="title">Название своей страницы; null — подписать чемпионом.</param>
    private async Task<RunesSent> SendRunesAsync(RunePage page, string label, Border? from, string? title = null)
    {
        if (ApplyRunesHandler is null) return Sent.NoClient;
        var (champ, name) = (_runeChampId, _runeChampName);
        Sending(+1);
        RunesSent got;
        try { got = await ApplyRunesHandler(page, title is null ? champ : 0, title ?? name); }
        finally { Sending(-1); }
        if (title is null && champ != _runeChampId) return got;   // драфт ушёл дальше — ответ уже не про это

        if (got.Result == Sent.Ok) RunesApplied(page, label, from);
        ShowSent(got.Result, null, "own.refusedRunes");
        if (got.Result == Sent.Ok) ShowRunesStatus(AppliedText(got), WinBrush);
        if (got.Result == Sent.ReserveFull) AskForRoom(page, label, from, title);
        return got;
    }

    private void Sending(int by)
    {
        _runesSending += by;
        RenderApplyButton();
        if (_runesSending == 0) ClientRunesChanged();
    }

    /// «Применены», и куда делась страница, которая уступила слот.
    private static string AppliedText(RunesSent got) =>
        got.Dropped is { } lost ? Loc.T("own.appliedDropped", lost)
        : got.ToReserve is { } moved ? Loc.T("own.appliedMoved", moved)
        : Loc.T("runes.applied");

    private async void ApplyRunes_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (ApplyRunesHandler is null || _runesSending > 0 || _runeChoices.Count == 0 && !_appliedOwn) return;
        ShowRunesStatus(Loc.T("runes.applying"));
        // Выбрана своя страница — её и отправляем, а не карточку без рамки.
        if (_appliedOwn && _appliedRunes is { } own) { await SendOwnAgainAsync(own.Page, own.Label); return; }
        var ai = PageAt(_runeSelected) is not null && _runeSelected == _runeChoices.Count;
        var page = PageAt(_runeSelected) ?? _runeChoices[0].Page;
        await SendRunesAsync(page, ai ? "Counterplay AI" : RuneIcons.NameOf(page.Perks[0]), null);
    }

    /// Своя страница ещё в клиенте — копия вытеснила бы чужую: её только включаем.
    private async Task SendOwnAgainAsync(RunePage page, string label)
    {
        var from = _appliedFrom;
        Sending(+1);
        try
        {
            if (Slots is { } slots && await slots.Read() is { } now
                && now.Pages.Where(p => Loadouts.Same(p.Page, page)).OrderByDescending(p => p.Current).FirstOrDefault() is { } there)
            {
                var sent = there.Current ? Sent.Ok : await slots.Enable(there.Id);
                if (sent == Sent.Ok) RunesApplied(page, label, from);
                ShowSent(sent, "runes.applied");
                return;
            }
        }
        finally { Sending(-1); }
        await SendRunesAsync(page, label, from, from == OwnRunesBtn ? label : null);
    }

    // ── Запас полон ─────────────────────────────────────────────────────────

    /// Руны ждут, пока в запасе освободят место; удалили страницу — уходят сами.
    private void AskForRoom(RunePage page, string label, Border? from, string? title)
    {
        var why = title is null ? Loc.T("own.roomRunes", Loadouts.MaxReserve, _runeChampName)
                                : Loc.T("own.roomPage", Loadouts.MaxReserve, title);
        OpenOwnRunes().AskForRoom(why, async () =>
        {
            var got = await SendRunesAsync(page, label, from, title);
            if (got.Result == Sent.Ok && from == QuickRunesBtn) LoadoutDrafts.SetQuick(_runeChampId, null);
            return got;
        });
    }

    /// Место освободили и руны ушли: «Удалена «X». Вернуть».
    private void OfferBack(Loadouts.SavedRunes deleted, RunesBack? back)
    {
        ShowRunesStatus(Loc.T("own.deleted", deleted.Name), WinBrush);
        RunesUndo.Text = Loc.T("own.bringBack");
        RunesUndo.Visibility = Visibility.Visible;
        _bringBack = () => BringBackAsync(deleted, back);
    }

    private Func<Task>? _bringBack;

    private async void RunesUndo_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_bringBack is not { } act || _runesSending > 0) return;
        ShowRunesStatus(Loc.T("own.sending"));
        await act();
    }

    /// Вернуть и страницу в запас, и прежние руны в клиент.
    private async Task<bool> BringBackAsync(Loadouts.SavedRunes deleted, RunesBack? back)
    {
        if (back is not null && UndoRunesHandler is { } undo)
        {
            Sending(+1);
            Sent sent;
            try { sent = await undo(back); }
            finally { Sending(-1); }
            if (sent != Sent.Ok) { ShowSent(sent, null); return false; }
            (_appliedRunes, _appliedFrom, _appliedOwn) = (null, null, false);
        }
        Loadouts.Keep([deleted]);
        ShowRunesStatus(Loc.T("own.broughtBack", deleted.Name), WinBrush);
        if (_runeStats is not null) RenderRuneOptions(_lastOpponentId);
        return true;
    }

    // ── Что включено в клиенте ──────────────────────────────────────────────

    // Страница, которая сейчас «в игре» по словам клиента. _clientKnown — он
    // ответил; страницы нет — включена стандартная страница Riot.
    private ClientPage? _clientRunes;
    private bool _clientKnown;
    private int _clientAsk;

    /// То, что мы отправили, в клиенте и включено. Пока он не сказал обратного — да.
    private bool RunesLive => _appliedRunes is { } a
        && (!_clientKnown || _clientRunes is { } now && Loadouts.Same(now.Page, a.Page));

    /// Клиент сообщил о страницах рун. События идут пачкой — спросим, когда стихнут.
    public void ClientRunesChanged() => Dispatcher.InvokeAsync(() => _ = SeeClientRunesAsync(300, again: 3));

    private async Task SeeClientRunesAsync(int wait, int again)
    {
        var ask = ++_clientAsk;
        await Task.Delay(wait);
        // Посреди своей отправки в слотах полработы: спросим, когда кончится.
        if (ask != _clientAsk || _runesSending > 0 || _runeStats is null || Slots is not { } slots) return;
        var got = await slots.Read();
        if (ask != _clientAsk || _runesSending > 0) return;
        if (got is not { } now)
        {
            // Клиент занят и не ответил, а событий может больше не быть — переспросим.
            if (again > 0) await SeeClientRunesAsync(1000, again - 1);
            return;
        }
        var (was, live) = (_clientRunes, RunesLive);
        (_clientRunes, _clientKnown) = (now.Pages.FirstOrDefault(p => p.Current), true);
        if (_runeStats is null) return;
        if (live != RunesLive) RenderRuneOptions(_lastOpponentId);
        else if (was != _clientRunes) RenderApplyButton();
    }

    // Заклинания в моей строке сессии драфта: (D, F).
    private (int D, int F)? _clientSpells;

    /// Клиент сообщил, какие заклинания у меня стоят. Поменяли там — зелёное гаснет.
    public void SetClientSpells(int d, int f) => Dispatcher.InvokeAsync(() =>
    {
        if (d <= 0 || f <= 0 || _clientSpells == (d, f)) return;
        _clientSpells = (d, f);
        if (_spellsDone is not null) RenderSpells();
    });
}
