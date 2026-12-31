using System.ComponentModel;
using System.Windows;

namespace Counterplay;

// «Свои руны» — черновик и закрытие: ничего несохранённого не пропадает молча.
internal sealed partial class OwnRunesWindow : ILoadoutWindow
{
    private bool _started;      // слоты прочитаны и черновик на месте — до этого его не переписываем
    private bool _quiet;
    private bool _closeAfter;   // просили закрыть, пока шло сохранение

    public bool Finishing => _closeAfter;

    public void CloseQuietly()
    {
        _quiet = true;
        Close();
    }

    /// Поставить на место то, что осталось с прошлого раза.
    private void RestoreDrafts()
    {
        _started = true;
        if (_board.Online && LoadoutDrafts.LayoutOf(Puuid) is { } layout && !_board.Restore(layout))
        {
            LoadoutDrafts.SetLayout(Puuid, null);
            Say(Loc.T("own.layoutStale"), LoadoutUi.Bad);
        }
        Render();
        if (LoadoutDrafts.Edit is { Open: true } edit && !_editing) Edit(TargetOf(edit));
    }

    /// Какую страницу правили. У страниц слотов номера каждый раз новые — ищем и по
    /// содержимому. null — новую, или той больше нет: правка станет новой страницей.
    private Loadouts.SavedRunes? TargetOf(LoadoutDrafts.PageDraft d) =>
        d.Id is null ? null : d.Was is { } was ? SlotLike(was) : _board.Find(d.Id);

    /// Несохранённое — на диск. Зовётся после каждой правки: свет может погаснуть.
    private void Remember()
    {
        if (!_started) return;
        if (_editing) LoadoutDrafts.Edit = EditChanged ? EditDraft(open: true) : null;
        if (_board.Online) LoadoutDrafts.SetLayout(Puuid, _board.Snapshot());
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // В драфте на вопросы времени нет: правки уже в черновике, окно откроют — они на месте.
        if (_quiet || LoadoutAsk.Quitting || LoadoutAsk.InDraft()) return;
        if (_busy)
        {
            e.Cancel = _closeAfter = true;
            return;
        }
        if (EditChanged)
            switch (AskEdit())
            {
                case LoadoutAsk.Leaving.Stay: e.Cancel = true; _closeAfter = false; return;
                case LoadoutAsk.Leaving.Save: e.Cancel = _closeAfter = true; _ = StoreAndCloseAsync(); return;
                default: CloseEditor(); break;
            }
        if (!_board.Dirty) return;
        switch (LoadoutAsk.Leave(this, Loc.T("own.unsaved")))
        {
            case LoadoutAsk.Leaving.Stay: e.Cancel = true; _closeAfter = false; break;
            // Закроемся, когда клиент ответит: откажет — расстановка останется на экране.
            case LoadoutAsk.Leaving.Save: e.Cancel = _closeAfter = true; _ = SaveAsync(); break;
            default: LoadoutDrafts.SetLayout(Puuid, null); break;
        }
    }

    private LoadoutAsk.Leaving AskEdit()
    {
        var full = Picker!.Draft.Complete;
        return LoadoutAsk.Leave(this, Loc.T(full ? "own.runesUnsaved" : "own.runesUnfinished", EditName), full);
    }

    private async Task StoreAndCloseAsync()
    {
        if (!await StoreAsync()) _closeAfter = false;
        else if (_closeAfter) Finish(true);   // страница ушла в запас, с клиентом не говорили
    }

    /// Работа с клиентом кончилась. Просили закрыть — закрываемся, если вышло.
    private void Finish(bool ok)
    {
        if (!_closeAfter) return;
        if (!ok) { _closeAfter = false; return; }
        // Клиент мог ответить раньше, чем кончился наш же Closing, а закрывать окно
        // изнутри него нельзя. Close спросит о том, что ещё не сохранено.
        Dispatcher.InvokeAsync(Close);
    }
}
