using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Counterplay;

namespace Counterplay.Tests;

// Перетаскивание настоящей мышью (очередь ввода WPF, Mouse.cs): нажали, повели,
// отпустили. Вызов Swap или DropOn поломки не видел: нажатие до них не доходило.
internal static partial class Program
{
    private static void DragTo(FrameworkElement from, FrameworkElement to, Action? held = null)
    {
        Aim(from);
        if (Covered() is { Length: > 0 } who) Check("точка под мышью свободна", false, who);
        var a = _mouse;
        var b = to.PointToScreen(new System.Windows.Point(to.ActualWidth / 2, to.ActualHeight / 2));
        Down();
        for (var i = 1; i <= 8; i++)
        {
            _mouse = a + (b - a) * (i / 8.0);
            Tell("None");
        }
        held?.Invoke();
        // Живая мышь отпускает кнопку на месте, без движения: движение с уже
        // отпущенной кнопкой окно справедливо считает брошенным переносом.
        Hold(false);
        Tell("Button1Release", move: false);
        Wait(0.15);
    }

    private static void Dragging(RecommendationEngine engine, string? shots)
    {
        Console.WriteLine("перетаскивание настоящей мышью:");
        Clean();
        // Подсказка от живого курсора игрока легла бы поверх карточки.
        EventManager.RegisterClassHandler(typeof(FrameworkElement), ToolTipService.ToolTipOpeningEvent,
            new ToolTipEventHandler((_, e) => e.Handled = true));
        AppSettings.Current.PoolFirstTipShown = true;
        AppSettings.Current.DraftRunes = true;
        LoadoutSync.Forget();
        LoadoutAsk.Choose = (_, _, _, _) => 1;
        LoadoutAsk.Sure = (_, _, _) => true;
        RunesClient.UseMock = true;
        PoolStore.SetAccount("TEST-one", "TEST");
        var w = new OverlayWindow { FollowClient = false, SandboxMode = true, ShowLoadoutWindow = ShowHidden };
        LoadoutAsk.InDraft = () => false;
        ShowHidden(w);
        w.SetEngine(engine);
        var lcu = new SandboxLcu { DelayMs = 0 };
        lcu.Fill(("А", With(8021)), ("Б", With(8437)), ("В", With(8112)));
        w.ConnectLoadouts(lcu.Http(1), None);
        w.UpdateRecommendations(engine.Recommend(Draft(), 6), Draft(), engine);
        ShowRunes(w, Shen); Wait(0.6);

        // Как у владельца 01.01: три слота заняты, запас пустой.
        var o = Runes(w);
        _home = o;
        o.Opacity = 0.02;   // совсем прозрачное окно система под курсором не находит
        FrameworkElement T(string text) => (FrameworkElement)ByText(o, text).First();
        string Spare() => string.Join(",", o.Board.Reserve.Select(p => p.Name));
        Check("слоты заняты, запас пуст", Names(o.Board.Slots) == "А,Б,В" && Spare() == "", Names(o.Board.Slots) + " | " + Spare());

        DragTo(T("А"), T("В"));
        Check("слот в слот — поменялись", Names(o.Board.Slots) == "В,Б,А", Names(o.Board.Slots));
        Check("подпись о переносе", Says(o, Loc.T("own.nowInSlot", "А", 3)));
        DragTo(T("Б"), T(Loc.T("own.empty")));
        Check("слот в пустой запас", Names(o.Board.Slots) == "В,—,А" && Spare() == "Б", Names(o.Board.Slots) + " | " + Spare());
        if (Spare() == "Б")
        {
            DragTo(T("Б"), T(Loc.T("own.slotEmpty")));
            Check("запас в пустой слот", Names(o.Board.Slots) == "В,Б,А" && Spare() == "", Names(o.Board.Slots) + " | " + Spare());
            DragTo(T("Б"), T(Loc.T("own.empty")));
            DragTo(T("Б"), T("А"));
            Check("запас в занятый — тамошняя ушла в запас", Names(o.Board.Slots) == "В,—,Б" && Spare() == "А", Names(o.Board.Slots) + " | " + Spare());
            DragTo(T("В"), T("А"));
            Check("слот на страницу запаса — обмен", Names(o.Board.Slots) == "А,—,Б" && Spare() == "В", Names(o.Board.Slots) + " | " + Spare());
        }
        var was = Names(o.Board.Slots) + Spare();
        RealClick(T("А"));
        Check("простое нажатие ничего не двигает", Names(o.Board.Slots) + Spare() == was);
        DragTo(T("А"), T(Loc.T("own.reserve") + " "));
        Check("отпустили мимо — всё на месте", Names(o.Board.Slots) + Spare() == was, Names(o.Board.Slots));

        // Кнопки и прокрутка — как раньше.
        RealClick(T("✎"));
        Check("карандаш открывает правку", o.Picker is { IsVisible: true });
        RealClick(T(Loc.T("own.cancel")));
        Check("«Отмена» возвращает список", o.Picker is not { IsVisible: true });
        for (var i = Loadouts.Reserve.Count; i < 20; i++) Loadouts.AddRunes($"З{i}", With(8439));
        Wait(0.4);
        var bar = All<ScrollViewer>(o).First(s => s.IsVisible && s.ScrollableHeight > 0);
        var row = (UIElement)((StackPanel)bar.Content).Children[1];
        row.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.MouseWheelEvent });
        Wait(0.1);
        Check("колёсико листает запас", bar.VerticalOffset > 0, bar.VerticalOffset);
        o.Close();

        // Предметы: каталог — раздел, раздел — раздел, со страницы прочь.
        var x = Items(Shen, "Тяну", 3068);
        x.Sections = [new() { Name = "Р1", Items = [new() { Id = 3068, Count = 1 }] }, new() { Name = "Р2" }];
        Loadouts.SaveItems(x);
        var p = w.OpenItemPages()!; Wait(0.6);
        p.SwitchTo(x); Wait(0.3);
        _home = p;
        p.Opacity = 0.02;
        string Sec() => string.Join(" / ", p.Page.Sections.Select(s => string.Join(",", s.Items.Select(i => i.Id))));
        FrameworkElement[] Tiles() => [.. All<StackPanel>(p).Where(t => t is { Tag: int, IsVisible: true })];
        FrameworkElement Hole() => (FrameworkElement)ByText(p, Loc.T("own.dropHere")).First();
        // Плитки каталога стоят левее страницы.
        var left = Tiles().OrderBy(t => t.PointToScreen(new()).Y).ThenBy(t => t.PointToScreen(new()).X).First(t => t.Tag is not 3068);
        var id = (int)left.Tag;
        // Каталог перерисовывается, когда доезжают картинки: плитку каждый раз ищем заново.
        FrameworkElement Left() => Tiles().Where(t => t.Tag is int i && i == id).MinBy(t => t.PointToScreen(new()).X)!;
        DragTo(Left(), Hole());
        Check("предмет из каталога — в раздел", Sec() == $"3068 / {id}", Sec());
        FrameworkElement Right(int item) => Tiles().Where(t => t.Tag is int i && i == item).MaxBy(t => t.PointToScreen(new()).X)!;
        // Окно держит одну картинку, а не две (захват мыши присылал лишнее движение).
        var layer = (Canvas)typeof(ItemPagesWindow).GetField("_ghostLayer", Hidden)!.GetValue(p)!;
        bool Gap() => typeof(ItemPagesWindow).GetField("_gap", Hidden)!.GetValue(p) is not null;
        double X(FrameworkElement el) => ((WrapPanel)el.Parent).Children.IndexOf(el) is var n && n < 0 ? -1 : VisualTreeHelper.GetOffset(el).X;
        var wide = X(Right(3068));
        Wait(0.2);   // прошлая картинка долетает
        DragTo(Right(id), Right(3068), () =>
        {
            Check("за курсором одна картинка", layer.Children.Count == 1, layer.Children.Count);
            Check("место показано, предмет подвинулся", Gap() && (X(Right(3068)) > wide || ((WrapPanel)Right(3068).Parent).Children.Count == 3), $"{Gap()}, {wide} → {X(Right(3068))}");
            if (shots is not null) { Wait(0.05); Snap(p, shots, "drag-1-move.png"); Wait(0.3); Snap(p, shots, "drag-2-place.png"); }
        });
        Snap(p, shots, "drag-3-land.png");
        Check("из раздела в раздел", Sec().EndsWith(" / ") && Sec().Contains($"{id}"), Sec());
        DragTo(Right(id), Left());
        Check("вынесли со страницы — убран", Sec() == "3068 / ", Sec());
        Wait(0.3);
        Check("ничего не осталось на экране, плитки не бледные", layer.Children.Count == 0 && !Gap()
              && Tiles().All(t => t.Opacity > 0.99), $"{layer.Children.Count}, {Tiles().Count(t => t.Opacity <= 0.99)}");
        // Несколько предметов: в середину, сразу следующий, мимо страницы, в тот же раздел.
        foreach (var i in new[] { 3047, 3143, 3075, 3110 }) p.Add(i, 0);
        Wait(0.3);
        var line = Sec();
        DragTo(Left(), Right(3143), () => { if (shots is not null) { Wait(0.3); Snap(p, shots, "drag-4-middle.png"); } });
        Check("в середину раздела — там, где отпустили", Sec() != line && !Sec().Split(" / ")[0].EndsWith($",{id}"), Sec());
        line = Sec();
        DragTo(Left(), Right(3075));
        Check("такой уже есть — прибавилось количество", Sec() == line && p.Page.Sections[0].Items.First(i => i.Id == id).Count == 2, Sec());
        DragTo(Left(), Left());
        Check("вернули в каталог — ничего не добавилось", Sec() == line, Sec());
        DragTo(Right(3047), Right(3110));
        Check("внутри раздела — порядок поменялся", Sec() != line && Sec().Length == line.Length, Sec());
        line = Sec();
        DragTo(Right(3110), Right(3110));   // нажали и отпустили, не сдвинув
        Check("нажатие по-прежнему убирает один", !Sec().Contains("3110"), Sec());
        Wait(0.4);
        Check("и снова чисто", layer.Children.Count == 0 && Tiles().All(t => t.Opacity > 0.99));
        // Длинная страница: раздел за краем. Держим у нижнего края — она едет сама.
        foreach (var i in ItemCatalog.All.Select(i => i.Id).Where(i => i != id).Take(40)) p.Add(i, 0);
        Wait(0.3);
        var view = All<ScrollViewer>(p).First(v => v.Content is StackPanel s && All<TextBlock>(s).Any(t => t.Text == Loc.T("own.addSection")));
        view.ScrollToTop(); Wait(0.1);
        DragTo(Left(), Left(), () =>
        {
            _mouse = view.PointToScreen(new System.Windows.Point(view.ActualWidth / 2, view.ActualHeight - 8));
            Tell("None");
            for (var i = 0; i < 40 && view.VerticalOffset < view.ScrollableHeight - 1; i++) Wait(0.1);
            var hole = Hole();
            _mouse = hole.PointToScreen(new System.Windows.Point(hole.ActualWidth / 2, hole.ActualHeight / 2));
            Tell("None");
        });
        Check("у края страница прокрутилась, предмет лёг в раздел за краем", view.VerticalOffset > 100 && Sec().EndsWith($" / {id}"), $"{view.VerticalOffset}, {Sec()}");
        Wait(0.3);
        view.ScrollToTop(); Wait(0.1);
        p.Highlight(1); p.Click(3143, -1, -1); Wait(0.2);
        Check("щелчок по каталогу показывает раздел, куда лёг предмет", view.VerticalOffset > 100, view.VerticalOffset);
        p.Close();

        w.SandboxMode = false;
        w.Close();
        RunesClient.UseMock = false;
    }
}
