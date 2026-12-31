using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Point = System.Windows.Point;

namespace Counterplay;

// «Свои руны» — перетаскивание страниц между слотами и запасом. Своё, а не
// системное DragDrop: то на время переноса останавливает весь поток окна, и
// драфт рядом замирал бы.
internal sealed partial class OwnRunesWindow
{
    /// Строка на экране: номер слота (−1 — запас) и её страница.
    private sealed record DragRow(Border Box, int Slot, Loadouts.SavedRunes? Page);

    private readonly List<DragRow> _rows = [];
    private readonly Canvas _ghostLayer = new() { IsHitTestVisible = false };
    private DragRow? _from, _hot;
    private Point _start;
    private Border? _ghost;

    private void WireDrag()
    {
        // Кнопки строки нажатие забирают себе (Handled), сюда доходит только сама строка.
        // Слушаем сами списки: выше них ScrollViewer, он забирает нажатие ради фокуса.
        foreach (var list in new[] { _slotList, _reserveList }) list.MouseLeftButtonDown += (_, e) =>
        {
            if (RowAt(e.GetPosition(this)) is not { Page: not null } r) return;
            _from = r;
            _start = e.GetPosition(this);
            e.Handled = true;
        };
        PreviewMouseMove += (_, e) =>
        {
            if (_from is null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
            var p = e.GetPosition(this);
            if (_ghost is null)
            {
                if ((p - _start).Length < 4) return;
                ShowGhost(_from.Page!);
                CaptureMouse();   // тут же присылает ещё одно движение: раньше оно заводило вторую карточку
            }
            var at = e.GetPosition(_ghostLayer);
            Canvas.SetLeft(_ghost!, at.X - 24);
            Canvas.SetTop(_ghost!, at.Y - 24);
            Aim(p);
        };
        PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_from is null) return;
            var dragged = _ghost is not null;
            var (from, p) = (_from, e.GetPosition(this));
            var to = RowAt(p);
            var overReserve = Over(_reserveList.Parent as FrameworkElement, p);
            EndDrag();
            if (!dragged) return;
            e.Handled = true;
            DropOn(from, to, overReserve);
        };
        LostMouseCapture += (_, _) => { if (_ghost is not null) EndDrag(); };
    }

    private void DropOn(DragRow from, DragRow? to, bool overReserve)
    {
        if (to is { Slot: >= 0 })
            if (from.Slot >= 0)
            {
                _board.Swap(from.Slot, to.Slot);
                if (from.Slot != to.Slot) Say(Loc.T("own.nowInSlot", from.Page!.Name, to.Slot + 1));
            }
            else PlaceAt(from.Page!.Id, to.Slot);
        else if (from.Slot >= 0 && to?.Page is { } other) PlaceAt(other.Id, from.Slot);   // обмен
        else if (from.Slot >= 0 && overReserve)
            if (_board.ToReserve(from.Slot)) Say(Loc.T("own.wentToReserve", from.Page!.Name));
            else Say(Loc.T("own.full"), LoadoutUi.Bad);
        Render();
    }

    private void ShowGhost(Loadouts.SavedRunes page)
    {
        _ghost = new Border
        {
            Child = Face(page), Background = LoadoutUi.BlockHead, BorderBrush = LoadoutUi.GoldText,
            BorderThickness = new Thickness(1.3), CornerRadius = new CornerRadius(9), Padding = new Thickness(6, 4, 12, 4),
        };
        _ghostLayer.Children.Add(_ghost);
    }

    /// Подсветить строку под курсором: из запаса в запас двигать незачем.
    private void Aim(Point p)
    {
        var to = RowAt(p);
        if (to?.Box == _from?.Box || to is { Slot: < 0 } && _from is { Slot: < 0 }) to = null;
        if (to?.Box == _hot?.Box) return;
        if (_hot is not null) _hot.Box.BorderThickness = new Thickness(1.3);
        _hot = to;
        if (_hot is not null) _hot.Box.BorderThickness = new Thickness(3);
    }

    private void EndDrag()
    {
        var had = _ghost is not null;
        if (_hot is not null) _hot.Box.BorderThickness = new Thickness(1.3);
        _ghostLayer.Children.Clear();
        (_from, _hot, _ghost) = (null, null, null);
        if (had && IsMouseCaptured) ReleaseMouseCapture();
    }

    private DragRow? RowAt(Point p) => _editing ? null : _rows.FirstOrDefault(r => Over(r.Box, p)
        // Строка, прокрученная за край своего списка, под курсором не лежит.
        && Over((r.Slot >= 0 ? _slotList : _reserveList).Parent as FrameworkElement, p));

    private bool Over(FrameworkElement? el, Point p)
    {
        if (el is not { IsVisible: true }) return false;
        var at = TranslatePoint(p, el);
        return at.X >= 0 && at.Y >= 0 && at.X <= el.ActualWidth && at.Y <= el.ActualHeight;
    }
}
