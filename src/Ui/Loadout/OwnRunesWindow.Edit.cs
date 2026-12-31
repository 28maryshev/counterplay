using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using TextBox = System.Windows.Controls.TextBox;

namespace Counterplay;

// «Свои руны» — правка страницы: тот же быстрый выбор в этом же окне, с названием.
internal sealed partial class OwnRunesWindow
{
    private bool _editing;
    private FrameworkElement? _editor;
    private Loadouts.SavedRunes? _edited;   // какую страницу правят; null — новая
    private TextBox? _name;
    private string _was = "";               // какой страница была: правили ли её
    private readonly TextBlock _editSay = LoadoutUi.Text("", 13, LoadoutUi.Bad);

    internal RunePicker? Picker { get; private set; }

    private string EditName => _name?.Text.Trim() is { Length: > 0 } n ? n : Loc.T("own.noName");
    private string EditPrint => $"{_name?.Text.Trim()}|{Loadouts.Print(Picker!.Draft.ToPage())}";
    private bool EditChanged => _editing && EditPrint != _was;

    private LoadoutDrafts.PageDraft EditDraft(bool open) => new()
    { Id = _edited?.Id, Was = _edited, Page = Loadouts.SavedRunes.From(EditName, Picker!.Draft.ToPage()), Open = open };

    /// null — новая страница: пустая, как «Быстрый выбор».
    internal void Edit(Loadouts.SavedRunes? page)
    {
        if (page is null && _board.ReserveFull) { Say(Loc.T("own.full"), LoadoutUi.Bad); return; }
        _editing = true;
        _pick = null;
        _edited = page;
        var picker = Picker = new RunePicker(page is null
            ? new RuneDraft(RuneIcons.SlotOf, []) : RunePicker.NewDraft(page.ToPage(), _popular));
        var slot = page is null ? -1 : Array.FindIndex(_board.Slots, p => p?.Id == page.Id);

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var back = LoadoutUi.Button(Loc.T("own.back"), LoadoutUi.Look.Cyan, () => _ = BackAsync(), 36);
        back.Margin = new Thickness(0, 0, 10, 0);
        head.Children.Add(back);
        if (page is not null && slot < 0)
        {
            var del = LoadoutUi.Delete(() =>
            {
                _board.Delete(page.Id);
                CloseEditor();
                OfferDeleted(page);
            });
            del.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(del, Dock.Right);
            head.Children.Add(del);
        }
        var where = LoadoutUi.Text(slot >= 0 ? Loc.T("own.slotN", slot + 1) : Loc.T("own.reserveWord"), 14, LoadoutUi.Cyan, bold: true);
        where.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(where, Dock.Right);
        head.Children.Add(where);
        (var box, _name) = LoadoutUi.Input(Loc.T("own.name"), page?.Name ?? Loc.T("own.newName"));
        _name.MaxLength = Loadouts.MaxName;
        head.Children.Add(box);
        _was = EditPrint;

        // Правили раньше и не сохранили — продолжаем с того же места.
        if (LoadoutDrafts.Edit is { } draft && TargetOf(draft)?.Id == page?.Id)
        {
            picker.Draft.Restore(draft.Page.ToPage());
            picker.Render();
            _name.Text = draft.Page.Name;
        }

        var save = LoadoutUi.Button(Loc.T("own.save"), LoadoutUi.Look.CyanFull, () => _ = StoreAsync(), 44, 15);
        var no = LoadoutUi.Button(Loc.T("own.cancel"), LoadoutUi.Look.Gold, CloseEditor, 44, 15);
        no.Margin = new Thickness(8, 0, 0, 0);
        var bar = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(no, Dock.Right);
        bar.Children.Add(no);
        bar.Children.Add(save);
        void Ready()
        {
            LoadoutUi.Enable(save, picker.Draft.Complete);
            _editSay.Text = "";
            Remember();
        }
        picker.Changed += Ready;
        _name.TextChanged += (_, _) => Remember();
        Ready();

        var body = new StackPanel();
        body.Children.Add(head);
        body.Children.Add(picker);
        body.Children.Add(bar);
        (_editSay.Parent as System.Windows.Controls.Panel)?.Children.Remove(_editSay);
        body.Children.Add(_editSay);
        _editor = new Viewbox
        {
            Child = body, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center,
        };
        _pages.Visibility = Visibility.Collapsed;
        _root.Children.Insert(0, _editor);
    }

    /// «← Назад» и Esc: правили — спросить. В драфте не спрашиваем, правка ждёт в
    /// черновике под тем же карандашом.
    private async Task BackAsync()
    {
        if (!EditChanged) { CloseEditor(); return; }
        if (LoadoutAsk.InDraft())
        {
            var draft = EditDraft(open: false);
            CloseEditor();
            LoadoutDrafts.Edit = draft;
            return;
        }
        switch (AskEdit())
        {
            case LoadoutAsk.Leaving.Save: await StoreAsync(); break;
            case LoadoutAsk.Leaving.Drop: CloseEditor(); break;
        }
    }

    /// Закрыть правку. Черновик с ней — тоже: сохранено или отменено.
    private void CloseEditor()
    {
        LoadoutDrafts.Edit = null;
        if (_editor is not null) _root.Children.Remove(_editor);
        (_editor, Picker, _edited, _name) = (null, null, null, null);
        _editing = false;
        _pages.Visibility = Visibility.Visible;
        Render();
    }

    /// Сохранить правку. false — не вышло, она на экране или ждёт в слоте.
    private async Task<bool> StoreAsync()
    {
        if (Picker is not { Draft.Complete: true } picker) return false;
        var slot = _edited is null ? -1 : Array.FindIndex(_board.Slots, p => p?.Id == _edited.Id);
        // Сохранена одна правка слота — в клиент сразу. Если до неё что-то
        // переставляли, ждём «Сохранить расположение» вместе со всем остальным.
        var alone = !_board.Dirty;
        var fresh = Loadouts.SavedRunes.From(EditName, picker.Draft.ToPage(), _edited?.Id);
        if (slot < 0 && _board.Twin(fresh) is { } twin && (_edited is null || !Loadouts.Same(_edited.ToPage(), fresh.ToPage())))
        {
            _editSay.Text = Loc.T("own.already", twin.Name);
            return false;
        }
        if (!_board.Update(fresh))
        {
            _editSay.Text = Loc.T("own.full");
            return false;
        }
        _search.Text = "";   // иначе сохранённая не видна: её отсеял бы прежний поиск
        CloseEditor();
        return slot < 0 || !alone || await SaveAsync();
    }
}
