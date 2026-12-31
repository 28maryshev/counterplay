using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace Counterplay;

// «Свои руны» — правка страницы: тот же быстрый выбор в этом же окне, с названием.
internal sealed partial class OwnRunesWindow
{
    private bool _editing;
    private FrameworkElement? _editor;

    internal RunePicker? Picker { get; private set; }

    /// null — новая страница: на ходовой странице чемпиона, править быстрее, чем собирать.
    internal void Edit(Loadouts.SavedRunes? page)
    {
        if (page is null && _board.ReserveFull) { Say(Loc.T("own.full"), LoadoutUi.Bad); return; }
        _editing = true;
        _pick = null;
        var picker = Picker = new RunePicker(RunePicker.NewDraft(page?.ToPage() ?? _popular.FirstOrDefault(), _popular));
        var slot = page is null ? -1 : Array.FindIndex(_board.Slots, p => p?.Id == page.Id);

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var back = LoadoutUi.Button(Loc.T("own.back"), LoadoutUi.Look.Cyan, Back, 36);
        back.Margin = new Thickness(0, 0, 10, 0);
        head.Children.Add(back);
        if (page is not null && slot < 0)
        {
            // Удаление — со второго нажатия.
            var sure = false;
            Border del = null!;
            del = LoadoutUi.Button(Loc.T("own.delete"), LoadoutUi.Look.Plain, () =>
            {
                if (!sure) { sure = true; ((TextBlock)del.Child).Text = Loc.T("own.deleteSure"); return; }
                _board.Delete(page.Id);
                Back();
            }, 36);
            del.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(del, Dock.Right);
            head.Children.Add(del);
        }
        var where = LoadoutUi.Text(slot >= 0 ? Loc.T("own.slotN", slot + 1) : Loc.T("own.reserveWord"), 14, LoadoutUi.Cyan, bold: true);
        where.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(where, Dock.Right);
        head.Children.Add(where);
        var (box, name) = LoadoutUi.Input(Loc.T("own.name"), page?.Name ?? Loc.T("own.newName"));
        name.MaxLength = Loadouts.MaxName;
        head.Children.Add(box);

        var save = LoadoutUi.Button(Loc.T("own.save"), LoadoutUi.Look.CyanFull, () => _ = StoreAsync(page, name.Text, slot), 44, 15);
        var no = LoadoutUi.Button(Loc.T("own.cancel"), LoadoutUi.Look.Gold, Back, 44, 15);
        no.Margin = new Thickness(8, 0, 0, 0);
        var bar = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(no, Dock.Right);
        bar.Children.Add(no);
        bar.Children.Add(save);
        void Ready() => LoadoutUi.Enable(save, picker.Draft.Complete);
        picker.Changed += Ready;
        Ready();

        var body = new StackPanel();
        body.Children.Add(head);
        body.Children.Add(picker);
        body.Children.Add(bar);
        _editor = new Viewbox
        {
            Child = body, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center,
        };
        _pages.Visibility = Visibility.Collapsed;
        _root.Children.Insert(0, _editor);
    }

    private void Back()
    {
        if (_editor is not null) _root.Children.Remove(_editor);
        _editor = null;
        Picker = null;
        _editing = false;
        _pages.Visibility = Visibility.Visible;
        Render();
    }

    private async Task StoreAsync(Loadouts.SavedRunes? page, string name, int slot)
    {
        if (Picker is not { Draft.Complete: true } picker) return;
        name = name.Trim();
        // Сохранена одна правка слота — в клиент сразу. Если до неё что-то
        // переставляли, ждём «Сохранить расположение» вместе со всем остальным.
        var alone = !_board.Dirty;
        var ok = _board.Update(Loadouts.SavedRunes.From(name.Length > 0 ? name : Loc.T("own.noName"),
                                                        picker.Draft.ToPage(), page?.Id));
        Back();
        if (!ok) { Say(Loc.T("own.full"), LoadoutUi.Bad); return; }
        if (slot >= 0 && alone) await SaveAsync();
    }
}
