using System.Windows;
using System.Windows.Media;

namespace Counterplay;

/// <summary>
/// Куда класть и откуда брать геометрию окна. Пара действий, чтобы
/// <see cref="WindowScale"/> не знал, в какой именно настройке она живёт.
/// </summary>
public sealed record WindowPlace(
    Func<(double L, double T, double W, double H)> Read,
    Action<double, double, double, double> Write);

/// <summary>
/// Масштаб отдельных окон — тот же, что у оверлея: выбор человека
/// («Мелкий / Обычный / Крупный») × подгонка под разрешение клиента LoL.
///
/// Нужен потому, что окна пулов живут своей жизнью: оверлей масштабирует себя
/// сам, а настройки пулов, редактор и выбор чемпионов открывались всегда в одном
/// размере. На клиенте 1024×576 они выглядели громадными, на 1920×1080 —
/// мелкими, хотя человек один раз сказал, какой размер ему нужен.
///
/// Растёт и содержимое, и само окно: масштабировать одно без другого — значит
/// получить либо поля по краям, либо полосы прокрутки на ровном месте.
/// </summary>
static class WindowScale
{
    /// <summary>
    /// Привязать окно к масштабу. <paramref name="baseW"/>/<paramref name="baseH"/>
    /// и минимумы задаются в «единичном» размере — тут их умножат.
    ///
    /// <paramref name="remember"/> — необязательная память места и размера: окно
    /// открывается там, где его оставили в прошлый раз.
    /// </summary>
    public static void Apply(Window w, FrameworkElement root,
                             double baseW, double baseH, double minW, double minH,
                             WindowPlace? remember = null)
    {
        // SourceInitialized, а не Loaded: окно уже знает свой DPI, но ещё не
        // показано — человек не увидит, как оно прыгает в нужный размер.
        w.SourceInitialized += (_, _) =>
        {
            var k = AppSettings.Current.FontScale * OverlayWindow.ClientScaleFor(w);
            root.LayoutTransform = Math.Abs(k - 1.0) < 0.01 ? Transform.Identity : new ScaleTransform(k, k);

            // Больше рабочего стола окно не делаем: при «крупном» на маленьком
            // экране оно иначе вылезает за край вместе с кнопками.
            var areas = Areas(w);
            var host = HostRect(w);
            var (l, t, ww, hh) = remember?.Read() ?? default;
            var known = ww > 0 && hh > 0;            // иначе ещё ни разу не двигали
            // Ширина — та, с какой окно откроется: запомненная меньше минимума поджимается
            // ниже, и судить по ней «за экраном» значило бы потерять место.
            var place = new Rect(l, t, Math.Max(ww, minW * k), Math.Max(hh, 0));
            // Место принимаем, только если оно ещё на экране: монитор могли
            // отключить, и окно уехало бы туда, откуда его не достать мышью.
            var fits = known && OnScreen(place, areas);
            // Экран — тот, где окно встанет, а не основной: на втором мониторе он другой.
            var area = fits ? Monitors.Nearest(place, areas) : host is { } at ? Monitors.Nearest(at, areas) : SystemParameters.WorkArea;
            var maxW = Math.Max(320, area.Width  - 40);
            var maxH = Math.Max(240, area.Height - 40);
            w.MinWidth  = Math.Min(minW * k, maxW);
            w.MinHeight = Math.Min(minH * k, maxH);
            w.Width     = Math.Min(baseW * k, maxW);
            w.Height    = Math.Min(baseH * k, maxH);

            if (!known) return;

            // Не отбрасываем, а поджимаем под нынешние границы. Масштаб зависит
            // от разрешения клиента LoL: человек поменял его — и запомненный
            // размер может оказаться меньше нового минимума. Отбрасывать из-за
            // этого и место, и размер значило бы забыть всё из-за пары пикселей.
            w.Width  = Math.Clamp(ww, w.MinWidth, maxW);
            w.Height = Math.Clamp(hh, w.MinHeight, maxH);

            // Шапка была бы не на мониторе — ставим по центру окна драфта.
            if (!fits)
            {
                if (host is not { } h) return;
                (l, t) = (Math.Clamp(h.X + (h.Width - w.Width) / 2, area.Left, Math.Max(area.Left, area.Right - w.Width)),
                          Math.Clamp(h.Y + (h.Height - w.Height) / 2, area.Top, Math.Max(area.Top, area.Bottom - w.Height)));
            }
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = l;
            w.Top  = t;
        };

        if (remember is not null) Remember(w, remember);
    }

    /// <summary>
    /// Писать место и размер, как только человек ОТПУСТИЛ окно, и ещё раз при
    /// закрытии.
    ///
    /// Раньше писали только при закрытии: «закрытие случается, когда окно уже
    /// поставили как хотели». Но программа кончается и при открытом окне —
    /// снятый процесс, перезапуск после обновления, остановленный `dotnet run`, —
    /// и растянутое окно открывалось прежним (владелец, 19.11). Теперь пишем
    /// через паузу после последнего движения: пока тянут, таймер
    /// перезапускается, и файл пишется один раз, а не на каждый пиксель.
    /// </summary>
    private static void Remember(Window w, WindowPlace remember)
    {
        void Save()
        {
            // У свёрнутого и развёрнутого окна Left/Top врут (у свёрнутого
            // это −32000). Спрашиваем размер, с которым оно вернётся.
            var r = w.WindowState == WindowState.Normal
                ? new Rect(w.Left, w.Top, w.Width, w.Height)
                : w.RestoreBounds;
            if (double.IsNaN(r.Width) || r.Width <= 0 || r.Height <= 0) return;
            if (!OnScreen(r, Areas(w))) return;
            // То же, что уже лежит, — файл не трогаем.
            var (l, t, ww, hh) = remember.Read();
            if (Math.Abs(l - r.X) < 0.5 && Math.Abs(t - r.Y) < 0.5 &&
                Math.Abs(ww - r.Width) < 0.5 && Math.Abs(hh - r.Height) < 0.5) return;
            remember.Write(r.X, r.Y, r.Width, r.Height);
        }

        var pause = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        pause.Tick += (_, _) => { pause.Stop(); Save(); };
        void Moved(object? s, EventArgs e) { pause.Stop(); pause.Start(); }

        // Слушаем только после показа: до него размер ставим мы сами (из
        // памяти или по умолчанию), и записывать это обратно незачем.
        w.Loaded += (_, _) =>
        {
            w.SizeChanged += Moved;
            w.LocationChanged += Moved;
        };
        w.Closing += (_, _) => { pause.Stop(); Save(); };
    }

    /// <summary>
    /// Видна ли шапка хоть на одном мониторе настолько, чтобы окно схватить.
    /// Меряем по каждому, а не по общему прямоугольнику: у мониторов разной высоты
    /// в нём есть углы, которых ни на одном экране нет.
    /// </summary>
    private static bool OnScreen(Rect r, IReadOnlyList<Rect> areas) => areas.Any(a =>
        Math.Min(r.Right, a.Right) - Math.Max(r.Left, a.Left) > 100 && r.Top > a.Top - 50 && r.Top < a.Bottom - 80);

    /// Рабочие области мониторов в координатах окна.
    private static IReadOnlyList<Rect> Areas(Window w)
    {
        var to = PresentationSource.FromVisual(w)?.CompositionTarget?.TransformToDevice;
        return Monitors.WorkAreas(to?.M11 ?? 1, to?.M22 ?? 1);
    }

    /// Где хозяин окна, а без него — окно драфта. null — на экране их нет.
    private static Rect? HostRect(Window w)
    {
        var host = w.Owner is { IsVisible: true } o ? o
            : System.Windows.Application.Current?.Windows.OfType<OverlayWindow>().FirstOrDefault(v => v.IsVisible);
        return host is { WindowState: WindowState.Normal, ActualWidth: > 0 } ? new Rect(host.Left, host.Top, host.ActualWidth, host.ActualHeight) : null;
    }
}
