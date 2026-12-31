using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Counterplay;

/// <summary>
/// «До игры 0:24» в шапке окон со своими рунами и предметами: в финализации драфта
/// клиент сам начнёт игру, и окно закроется. Раньше финализации срок неизвестен —
/// ничего не показываем.
/// </summary>
internal static class DraftClock
{
    private static long _end;   // момент начала игры, UTC-тики; 0 — неизвестен

    /// Событие драфта. Зовут из цикла клиента, а рисуют окна — в своём потоке.
    public static void Set(DraftTimer t) => Interlocked.Exchange(ref _end,
        t is { Phase: "FINALIZATION", Infinite: false, LeftMs: > 0 } ? DateTime.UtcNow.AddMilliseconds(t.LeftMs).Ticks : 0);

    public static void Stop() => Interlocked.Exchange(ref _end, 0);

    /// Сколько секунд до игры; null — неизвестно.
    public static int? Left()
    {
        var end = Interlocked.Read(ref _end);
        var left = end == 0 ? 0 : (int)Math.Ceiling((end - DateTime.UtcNow.Ticks) / (double)TimeSpan.TicksPerSecond);
        return left > 0 ? left : null;
    }

    /// Отсчёт для шапки окна; остановится вместе с ним.
    public static TextBlock Face(Window w)
    {
        var t = LoadoutUi.Text("", 13, LoadoutUi.GoldText, bold: true);
        t.Margin = new Thickness(0, 0, 10, 0);
        t.Visibility = Visibility.Collapsed;
        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        void Show()
        {
            t.Visibility = Left() is null ? Visibility.Collapsed : Visibility.Visible;
            if (Left() is not { } s) return;
            t.Text = Loc.T("own.toGame", $"{s / 60}:{s % 60:00}");
            t.Foreground = s <= 10 ? LoadoutUi.Bad : LoadoutUi.GoldText;
        }
        tick.Tick += (_, _) => Show();
        w.Loaded += (_, _) => { Show(); tick.Start(); };
        w.Closed += (_, _) => tick.Stop();
        return t;
    }
}
