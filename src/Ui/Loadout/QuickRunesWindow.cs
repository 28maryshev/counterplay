using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Counterplay;

/// <summary>
/// «Быстрый выбор»: только руны, с пустого листа (владелец, 31.12): сперва деревья,
/// потом руны в них. Экспорт сразу
/// отправляет страницу в клиент и закрывает окно; «В слот» сохраняет её на аккаунт.
/// </summary>
internal sealed class QuickRunesWindow : Window
{
    private readonly RunePicker _picker;
    private readonly SlotBoard _board;
    private readonly string _name;
    private readonly Func<RunePage, Task<RunesResult>> _export;
    private readonly Border _go, _toSlot;
    private readonly WrapPanel _slots = new() { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _say = LoadoutUi.Text("", 13, LoadoutUi.Bad);
    private bool _busy;

    internal RunePicker Picker => _picker;

    public QuickRunesWindow(string champion, SlotsClient? client, Func<RunePage, Task<RunesResult>> export)
    {
        _export = export;
        _name = champion;
        _board = new SlotBoard(client);
        Title = Loc.T("own.quick");
        Background = new SolidColorBrush(PoolSettingsWindow.Bg);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        PoolUi.Apply(this);

        _picker = new RunePicker(new RuneDraft(RuneIcons.SlotOf, []));
        _picker.Changed += Refresh;
        _go = LoadoutUi.Button(Loc.T("own.export"), LoadoutUi.Look.CyanFull, () => _ = ExportAsync(), 44, 15);
        _toSlot = LoadoutUi.Button(Loc.T("own.toSlot"), LoadoutUi.Look.Gold, () => _ = ToggleSlotsAsync(), 44, 15);
        _toSlot.Margin = new Thickness(8, 0, 0, 0);

        var bar = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(_toSlot, Dock.Right);
        bar.Children.Add(_toSlot);
        bar.Children.Add(_go);
        var body = new StackPanel();
        body.Children.Add(_picker);
        body.Children.Add(bar);
        body.Children.Add(_slots);
        _say.Margin = new Thickness(2, 6, 0, 0);
        _say.Visibility = Visibility.Collapsed;
        body.Children.Add(_say);

        // Окно растянули — растёт всё сразу: иконки крупнее, попасть легче.
        var chrome = PoolUi.Chrome(this, Title, new Viewbox
        {
            Child = body, Stretch = Stretch.Uniform, Margin = new Thickness(16, 14, 16, 16),
            HorizontalAlignment = HorizontalAlignment.Center,
        }, resizable: true);
        Content = chrome;
        WindowScale.Apply(this, chrome, 700, 378, 430, 260, AppSettings.PlaceOf("quick"));
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Loaded += async (_, _) =>
        {
            await _board.ReadAsync();
            await RuneIcons.WarmAsync(CancellationToken.None);
            if (IsLoaded) _picker.Render();
        };
        Refresh();
    }

    private void Refresh()
    {
        LoadoutUi.Enable(_go, _picker.Draft.Complete);
        LoadoutUi.Enable(_toSlot, _picker.Draft.Complete);
        _say.Visibility = Visibility.Collapsed;
    }

    private void Say(string text, bool ok = false)
    {
        _say.Text = text;
        _say.Foreground = ok ? LoadoutUi.Green : LoadoutUi.Bad;
        _say.Visibility = Visibility.Visible;
    }

    private async Task ExportAsync()
    {
        if (_busy || !_picker.Draft.Complete) return;
        _busy = true;
        LoadoutUi.Enable(_go, false);
        var result = await _export(_picker.Draft.ToPage());
        _busy = false;
        if (result == RunesResult.Applied) { Close(); return; }
        LoadoutUi.Enable(_go, true);
        Say(Loc.T(result == RunesResult.ReserveFull ? "own.fullApply" : "runes.failed"));
    }

    private async Task ToggleSlotsAsync()
    {
        if (_slots.Visibility == Visibility.Visible) { _slots.Visibility = Visibility.Collapsed; return; }
        if (!_board.Online) await _board.ReadAsync();
        _slots.Children.Clear();
        for (var i = 0; i < _board.Slots.Length; i++)
        {
            var slot = i;
            Add(_board.Slots[i] is { } p ? $"{i + 1} · {p.Name}" : $"{i + 1}", () => _ = PutAsync(slot));
        }
        Add(Loc.T("own.toReserve"), ToReserve);
        _slots.Visibility = Visibility.Visible;

        void Add(string text, Action click)
        {
            var b = LoadoutUi.Button(text, LoadoutUi.Look.Gold, click, 36);
            b.Margin = new Thickness(0, 0, 6, 6);
            b.MaxWidth = 210;
            _slots.Children.Add(b);
        }
    }

    private string PageName(RunePage p) => $"{_name} - {RuneIcons.NameOf(p.Perks[0])}";

    private async Task PutAsync(int slot)
    {
        if (_busy || !_picker.Draft.Complete) return;
        var page = _picker.Draft.ToPage();
        if (!_board.Put(slot, Loadouts.SavedRunes.From(PageName(page), page))) { Say(Loc.T("own.full")); return; }
        _busy = true;
        var ok = await _board.SaveAsync(PoolStore.AccountPuuid);
        _busy = false;
        _slots.Visibility = Visibility.Collapsed;
        Say(ok ? Loc.T("own.savedToSlot", slot + 1) : Loc.T("runes.failed"), ok);
    }

    private void ToReserve()
    {
        if (!_picker.Draft.Complete) return;
        var page = _picker.Draft.ToPage();
        var ok = Loadouts.AddRunes(PageName(page), page);
        _slots.Visibility = Visibility.Collapsed;
        Say(Loc.T(ok ? "own.savedToReserve" : "own.full"), ok);
    }
}
