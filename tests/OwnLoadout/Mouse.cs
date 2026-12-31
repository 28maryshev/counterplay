using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Counterplay;

namespace Counterplay.Tests;

// Списки под настоящей мышью. Событие, поднятое вручную (Press), отпускания не
// знает, а выпадающий список закрывался именно на нём. Поэтому нажатия здесь
// идут в очередь ввода WPF — туда же, куда их кладёт система: WPF сам ищет, что
// под курсором, и сам отдаёт отпускание окну, забравшему мышь. Курсор игрока не
// трогаем. Очередь закрытая, оттого рефлексия.
internal static partial class Program
{
    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;

    private static System.Windows.Point _mouse;   // точки экрана
    private static PresentationSource _under = null!;
    private static Window _home = null!;

    /// Навести на середину элемента.
    private static void Aim(FrameworkElement el)
    {
        _under = PresentationSource.FromVisual(el)!;
        _mouse = el.PointToScreen(new System.Windows.Point(el.ActualWidth / 2, el.ActualHeight / 2));
        Tell("None");
    }

    // Нажата ли кнопка, меню WPF спрашивает у Windows и по ответу пропускает первое
    // отпускание. Ставим её нажатой для своего потока — остальных это не касается.
    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] keys);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] keys);

    private static void Hold(bool on)
    {
        var keys = new byte[256];
        GetKeyboardState(keys);
        keys[1] = (byte)(on ? 0x80 : 0);   // VK_LBUTTON
        SetKeyboardState(keys);
    }

    private static void Down() { Hold(true); Tell("Button1Press"); }
    private static void Up() { Hold(false); Tell("Button1Release"); }

    private static void Tell(string what, bool move = true)
    {
        // Мышь забрал список — события получает его окно, где бы ни был курсор.
        var to = System.Windows.Input.Mouse.Captured is Visual v ? PresentationSource.FromVisual(v) ?? _under : _under;
        // Окно под курсором закрылось самим нажатием — отпускание достаётся тому, что под ним.
        if (to.RootVisual is null || to.IsDisposed) to = PresentationSource.FromVisual(_home)!;
        var root = (Visual)to.RootVisual;
        var at = to.CompositionTarget.TransformToDevice.Transform(root.PointFromScreen(_mouse));
        var core = typeof(UIElement).Assembly;
        var actions = core.GetType("System.Windows.Input.RawMouseActions")!;
        var report = Activator.CreateInstance(core.GetType("System.Windows.Input.RawMouseInputReport")!, Hidden, null,
            [System.Windows.Input.InputMode.Foreground, Environment.TickCount, to,
             Enum.Parse(actions, move ? $"Activate, AbsoluteMove, {what}" : what), (int)at.X, (int)at.Y, 0, IntPtr.Zero], null)!;
        var args = (System.Windows.Input.InputEventArgs)Activator.CreateInstance(
            core.GetType("System.Windows.Input.InputReportEventArgs")!, Hidden, null,
            [System.Windows.Input.Mouse.PrimaryDevice, report], null)!;
        args.RoutedEvent = (RoutedEvent)typeof(System.Windows.Input.InputManager).GetField("PreviewInputReportEvent", Hidden)!.GetValue(null)!;
        System.Windows.Input.InputManager.Current.ProcessInput(args);
    }

    // Между нажатием и отпусканием очередь не крутим: настоящий курсор стоит в другом
    // месте, и Windows успела бы сообщить кнопке, что мышь с неё ушла.
    private static void RealClick(FrameworkElement el) { Aim(el); Down(); Up(); Wait(0.15); }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetThreadDesktop(IntPtr desktop);

    // Что под курсором, WPF узнаёт у Windows: окно игрока, открытое в том же месте,
    // заслоняло нашу карточку, а наше почти прозрачное ловило бы его щелчки. Поэтому
    // проверка живёт на своём рабочем столе Windows — у каждого запуска он свой, его
    // не видно, и исчезает он вместе с процессом.
    private static void OnOwnDesktop(Action act)
    {
        Exception? broke = null;
        var t = new System.Threading.Thread(() =>
        {
            const uint all = 0x10000000;   // GENERIC_ALL
            var desk = CreateDesktop($"cp-test-{Environment.ProcessId}", 0, 0, 0, all, 0);
            if (desk == 0 || !SetThreadDesktop(desk))
                Console.WriteLine($"  свой рабочий стол не вышел ({Marshal.GetLastWin32Error()}) — проверяем на общем");
            try { act(); } catch (Exception ex) { broke = ex; }
        });
        t.SetApartmentState(System.Threading.ApartmentState.STA);
        t.Start();
        t.Join();
        if (broke is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(broke).Throw();
    }

    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(long at);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr wnd, out int process);

    /// Чьё окно Windows видит под курсором; пусто — наше.
    private static string Covered()
    {
        var top = WindowFromPoint(((long)(int)_mouse.Y << 32) | (uint)(int)_mouse.X);
        if (top == ((HwndSource)_under).Handle) return "";
        GetWindowThreadProcessId(top, out var id);
        var who = System.Diagnostics.Process.GetProcessById(id).ProcessName;
        var own = HwndSource.FromHwnd(top)?.RootVisual;
        who += " " + own + " «" + (own as Window)?.Title + "» " + (own is null ? "" : string.Join("|", All<TextBlock>(own).Take(4).Select(t => t.Text)));
        return $"под курсором {who} ({top}), своё {((HwndSource)_under).Handle}, над {System.Windows.Input.Mouse.DirectlyOver}, точка {_mouse}";
    }

    private static ContextMenu? OpenMenu() => PresentationSource.CurrentSources.OfType<HwndSource>()
        .Where(s => s.RootVisual is not null).SelectMany(s => All<ContextMenu>(s.RootVisual)).FirstOrDefault(m => m.IsOpen);

    private static void Lists(OverlayWindow w)
    {
        Console.WriteLine("списки под настоящей мышью:");
        // Совсем прозрачное окно система под курсором не находит. Два процента —
        // находит, а глазом не видно; у списков окна свои, прозрачность им своя.
        _home = w;
        const double faint = 0.02;
        w.Opacity = faint;
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent,
            new RoutedEventHandler((m, _) => ((ContextMenu)m).Opacity = faint));
        var btn = (Border)w.FindName("OwnItemsBtn");
        var list = (System.Windows.Controls.Primitives.Popup)w.FindName("OwnItemsPopup");
        var items = (StackPanel)w.FindName("OwnItemsList");
        list.Child.Opacity = faint;
        var first = Loadouts.SelectedFor(Shen)!;
        var second = ItemPagesWindow.Blank(Shen, "Вторая");
        Loadouts.SaveItems(second);
        w.RefreshOwnItems(); Wait(0.2);

        var pressed = 0;
        System.Windows.Input.MouseButtonEventHandler count = (_, _) => pressed++;
        btn.PreviewMouseLeftButtonDown += count;
        RealClick(btn);
        btn.PreviewMouseLeftButtonDown -= count;
        Check("нажатие дошло до кнопки", pressed == 1, $"{pressed}, под курсором {System.Windows.Input.Mouse.DirectlyOver}");
        Check("нажали и отпустили — список страниц открыт", list.IsOpen && items.Children.Count == 2);
        Wait(0.5);
        Check("и сам не закрывается", list.IsOpen);
        // Дальше без списка нельзя: нажатие мимо стало бы перетаскиванием окна и повисло.
        if (!list.IsOpen) { w.Opacity = 0; return; }
        RealClick((FrameworkElement)items.Children[0]);
        Check("страница из списка выбирается, список закрыт", !list.IsOpen && Loadouts.SelectedFor(Shen)!.Id == first.Id,
              Loadouts.SelectedFor(Shen)!.Name);
        Wait(0.4);
        RealClick(btn);
        var was = list.IsOpen;
        RealClick(btn);
        Check("повторное нажатие закрывает", was && !list.IsOpen);
        Wait(0.4);
        RealClick(btn);
        was = list.IsOpen;
        Aim(btn); Down(); Wait(0.6); Up(); Wait(0.15);
        Check("и медленное тоже", was && !list.IsOpen);
        Wait(0.4);
        RealClick(btn);
        was = list.IsOpen;
        RealClick((FrameworkElement)w.FindName("OwnItemsExport"));   // не по пустому месту: за него окно тащат
        Check("щелчок мимо закрывает", was && !list.IsOpen);
        Loadouts.RemoveItems(second.Id);
        w.RefreshOwnItems(); Wait(0.2);

        // Прочие списки окна, что открываются нажатием.
        var role = All<FrameworkElement>(w).FirstOrDefault(x => x is { IsVisible: true, Tag: int and >= 5 and < 10, Cursor: not null, ActualWidth: > 0 });
        Check("роль врага на экране есть", role is not null);
        if (role is not null)
        {
            RealClick(role);
            Check("список ролей врага остаётся открытым", OpenMenu() is not null);
            if (OpenMenu() is { } m2) m2.IsOpen = false;
        }
        Wait(0.3);
        list.Child.Opacity = 1;
        w.Opacity = 0;
    }
}
