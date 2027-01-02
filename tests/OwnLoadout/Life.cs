using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Counterplay;

namespace Counterplay.Tests;

// Окна вживую: клиент пропал или сменил аккаунт, статистики нет, «Удалить» и «Вернуть»,
// подписи о том, что куда ушло, «До игры», мониторы и мелочи.
internal static partial class Program
{
    private static void Life(RecommendationEngine engine, string? shots)
    {
        Clean();
        AppSettings.Current.PoolFirstTipShown = true;
        AppSettings.Current.DraftRunes = true;
        LoadoutSync.Forget();
        LoadoutAsk.Choose = (_, _, text, _) => { Asked.Add(text); return _answer; };
        LoadoutAsk.Sure = (_, _, text) => { Asked.Add(text); return true; };
        RunesClient.UseMock = true;
        PoolStore.SetAccount("TEST-one", "TEST");
        var w = new OverlayWindow { FollowClient = false, SandboxMode = true, ShowLoadoutWindow = ShowHidden };
        LoadoutAsk.InDraft = () => _draftNow;
        ShowHidden(w);
        w.SetEngine(engine);
        var lcu = new SandboxLcu { DelayMs = 0, Puuid = "TEST-one" };
        w.ConnectLoadouts(lcu.Http(1), None);
        w.UpdateRecommendations(engine.Recommend(Draft(), 6), Draft(), engine);
        ShowRunes(w, Shen); Wait(1);

        NewClient(w, lcu, shots);
        SlotEdit(w);
        Captions(w, lcu, shots);
        Deleting(w, shots);
        ItemsLife(w, shots);
        NoStats(w, lcu, shots);
        Clock(w, shots);
        Screens(w);

        w.SandboxMode = false;
        w.Close();
        RunesClient.UseMock = false;
    }

    private static bool Says(Window w, string text) => ByText(w, text).Any();

    private static void NewClient(OverlayWindow w, SandboxLcu lcu, string? shots)
    {
        Console.WriteLine("клиент и аккаунт при открытом окне:");
        w.ConnectLoadouts(null, None);
        var o = Runes(w);
        Check("клиента нет — слотов нет", Says(o, Loc.T("own.offline")) && o.Board.Slots.Length == 0);
        w.ConnectLoadouts(lcu.Http(1), None); Wait(0.5);
        Check("клиент запустился — слоты появились сами", o.Board.Slots.Length == 3 && !Says(o, Loc.T("own.offline")));
        Check("и об аккаунте молчим", !Says(o, Loc.T("own.accountSwitched")));
        o.Board.Swap(0, 1); o.Render();
        var mine = Names(o.Board.Slots);
        w.ConnectLoadouts(null, None); Wait(0.4);
        w.ConnectLoadouts(lcu.Http(1), None); Wait(0.5);
        Check("клиент перезапустился — перестановка на месте", o.Board.Dirty && Names(o.Board.Slots) == mine, Names(o.Board.Slots));

        var (home, away) = (w.Slots, new SandboxLcu { DelayMs = 0, Puuid = "TEST-two" });
        away.Fill(("Чужая", With(8021)));
        w.Slots = new SlotsClient(() => RuneSlots.ReadAsync(away.Http(1), None), home!.Write, home.Enable);
        PoolStore.SetAccount("TEST-two", "TEST");
        w.FollowAccount(); Wait(0.6);
        Check("сменили аккаунт — его слоты и слова об этом", Names(o.Board.Slots) == "Чужая,—,—" && !o.Board.Dirty
              && Says(o, Loc.T("own.accountSwitched")), Names(o.Board.Slots));
        Snap(o, shots, "14-account.png");
        w.Slots = home;
        PoolStore.SetAccount("TEST-one", "TEST");
        w.FollowAccount(); Wait(0.6);
        Check("вернулись — перестановка прежнего аккаунта цела", o.Board.Dirty && Names(o.Board.Slots) == mine, Names(o.Board.Slots));
        Questions(1, o.Close);
    }

    private static void SlotEdit(OverlayWindow w)
    {
        Console.WriteLine("правка страницы из слота:");
        var o = Runes(w);
        Check("«Не сохранять» выбросило перестановку", !o.Board.Dirty && o.Board.Slots[0]!.Name == "Shen - Top", $"{Names(o.Board.Slots)}, {o.Board.Dirty}");
        o.Edit(o.Board.Slots[0]);
        Press(ByTag(o.Picker!, RuneIcons.NameOf(8439)));
        _draftNow = true;
        o.Close();
        o = Runes(w);
        Check("закрыли в драфте и открыли — та же правка того же слота", o.Picker?.Draft.Perks[0] == 8439 && Says(o, Loc.T("own.slotN", 1)), o.Picker?.Draft.Perks[0]);
        w.ConnectLoadouts(new SandboxLcu { DelayMs = 0, Puuid = "TEST-one" }.Http(1), None); Wait(0.5);
        Press(ByText(o, Loc.T("own.save")).First()); Wait(0.5);
        Check("клиент за это время перезапустился — правка всё равно в слоте, а не копией в запасе", o.Board.Slots[0]!.Perks[0] == 8439 && Names(Loadouts.Reserve) == "Чужая",
              $"{Names(o.Board.Slots)}; {Names(Loadouts.Reserve)}");
        _draftNow = false;
        o.Close();
    }

    private static void Captions(OverlayWindow w, SandboxLcu lcu, string? shots)
    {
        Console.WriteLine("что куда ушло:");
        lcu.Fill(("А", With(8437)), ("Б", With(8439)));
        w.ConnectLoadouts(lcu.Http(1), None);
        Loadouts.SetReserve([Loadouts.SavedRunes.From("В", With(8021))]);
        var o = Runes(w);
        Press(ByText(o, Loc.T("own.toSlot")).First());
        Press(ByText(o, Loc.T("own.here")).First());
        Check("в занятый слот — обе названы", Says(o, Loc.T("own.nowInSlotMoved", "В", 1, "А")));
        Snap(o, shots, "14-moved.png");
        Press(ByText(o, Loc.T("own.toSlot")).First());
        Press(ByText(o, Loc.T("own.here")).Last());
        Check("в пустой — только новая", Says(o, Loc.T("own.nowInSlot", "А", 3)));
        Check("запас пуст — подсказка, чем его наполнить", Says(o, Loc.T("own.empty")));
        Questions(1, o.Close);

        var q = w.OpenQuickRunes()!; Wait(0.4);
        q.Picker.Draft.Restore(With(8465)); q.Picker.Render(); q.Picker.Dispatcher.Invoke(() => { });
        LoadoutDrafts.SetQuick(Shen, With(8465));
        q.Close();
        q = w.OpenQuickRunes()!; Wait(0.4);
        Press(ByText(q, Loc.T("own.toSlot")).First()); Wait(0.3);
        Press(ByText(q, "1 · А").First()); Wait(0.5);
        Check("«Быстрый выбор» в слот — сказано, кто ушёл", Says(q, Loc.T("own.savedToSlotMoved", 1, "А")));
        Press(ByText(q, Loc.T("own.toSlot")).First()); Wait(0.3);
        Loadouts.AddRunes("Двойник", With(8465));
        Press(ByText(q, Loc.T("own.toReserve")).First());
        var n = Loadouts.Reserve.Count;
        Check("такая в запасе уже есть — второй не заводим", Says(q, Loc.T("own.already", "Двойник")) && n == Loadouts.Reserve.Count(p => p.Name is "А" or "В" or "Двойник"), Names(Loadouts.Reserve));
        w.ConnectLoadouts(null, None);
        Press(ByText(q, Loc.T("own.toSlot")).First()); Wait(0.3);
        Check("клиента нет — «пока можно только в запас»", Says(q, Loc.T("own.onlyReserve")) && Says(q, Loc.T("own.toReserve")));
        q.Close();
        LoadoutDrafts.SetQuick(Shen, null);
        w.ConnectLoadouts(lcu.Http(1), None);
    }

    private static void Deleting(OverlayWindow w, string? shots)
    {
        Console.WriteLine("удаление страницы рун:");
        Loadouts.SetReserve([Loadouts.SavedRunes.From("Первая", With(8437)), Loadouts.SavedRunes.From("Вторая", With(8021))]);
        var o = Runes(w);
        o.Edit(o.Board.Reserve[0]);
        Press(ByText(o, Loc.T("own.delete")).First());
        Press(ByText(o, Loc.T("own.deleteSure")).First());
        Check("двойной щелчок не удаляет", Loadouts.Reserve.Count == 2 && o.Picker is not null);
        Wait(4.3);
        Check("через четыре секунды кнопка снова «Удалить»", Says(o, Loc.T("own.delete")) && !Says(o, Loc.T("own.deleteSure")));
        Press(ByText(o, Loc.T("own.delete")).First()); Wait(0.6);
        Press(ByText(o, Loc.T("own.deleteSure")).First());
        Check("второе нажатие — удалена, предлагаем вернуть", Loadouts.Reserve.Count == 1 && Says(o, Loc.T("own.pageDeleted", "Первая")) && Says(o, Loc.T("own.bringBack")));
        Snap(o, shots, "14-deleted.png");
        o.Board.Swap(0, 1); o.Render();
        Press(ByText(o, Loc.T("own.saveLayout")).First()); Wait(0.6);
        Check("сделали другое — вернуть всё ещё можно", Says(o, Loc.T("own.bringBack")));
        Press(ByText(o, Loc.T("own.bringBack")).First());
        Check("вернулась", Loadouts.Reserve.Count == 2 && Says(o, Loc.T("own.pageBack", "Первая")) && !Says(o, Loc.T("own.bringBack")));

        Console.WriteLine("двойник и поиск:");
        var search = All<System.Windows.Controls.TextBox>(o).First();
        search.Text = "Перв";
        o.Edit(null);
        o.Picker!.Draft.Restore(With(8021)); o.Picker.Render();
        Press(ByText(o, Loc.T("own.save")).First());
        Check("новая с теми же рунами — не сохраняем и называем ту", Loadouts.Reserve.Count == 2 && o.Picker is not null && Says(o, Loc.T("own.already", "Вторая")));
        o.Picker!.Draft.Restore(With(8112)); o.Picker.Render();
        Press(ByText(o, Loc.T("own.save")).First()); Wait(0.2);
        Check("другая — сохранена, поиск очищен, её видно", Loadouts.Reserve.Count == 3 && search.Text == "" && Says(o, Loc.T("own.newName")));
        o.Close();
    }

    private static void ItemsLife(OverlayWindow w, string? shots)
    {
        Console.WriteLine("страницы предметов:");
        foreach (var i in new[] { 1, 3 })
        {
            var x = Items(Shen, Loc.T("own.itemsPageN", i), 3068);
            Loadouts.SaveItems(x);
        }
        var p = w.OpenItemPages()!; Wait(0.4);
        p.NewPage();
        Check("новая — с первым свободным номером", p.Page.Name == Loc.T("own.itemsPageN", 2), p.Page.Name);
        Questions(1, () => { });
        // Список на панели.
        var first = Loadouts.ItemsFor(Shen)[0];
        p.SwitchTo(first);
        p.Click(3031, -1, -1);
        var edited = p.Page.Print();
        Press((UIElement)w.FindName("OwnItemsBtn"));
        ((UIElement)w.FindName("OwnItemsBtn")).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
        Pump();
        var list = (StackPanel)w.FindName("OwnItemsList");
        var popup = (System.Windows.Controls.Primitives.Popup)w.FindName("OwnItemsPopup");
        Check("список открыт", popup.IsOpen);
        w.RaiseEvent(new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 0, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent });
        Pump();
        Check("Esc закрыл список, а не окно драфта", !popup.IsOpen && w.IsVisible);
        Wait(0.4);
        Press((UIElement)w.FindName("OwnItemsBtn"));
        ((UIElement)w.FindName("OwnItemsBtn")).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
        Pump();
        Check("выбор в списке — окно переключилось без вопроса", Questions(null, () => Press(list.Children.OfType<Border>().Last())) == 0
              && p.Page.Name == Loc.T("own.itemsPageN", 3), p.Page.Name);
        p.SwitchTo(first);
        Check("а правки прежней — в черновике", p.Page.Print() == edited && p.Dirty);

        Press(ByText(p, Loc.T("own.delete")).First()); Wait(0.6);
        Press(ByText(p, Loc.T("own.deleteSure")).First());
        Check("удалили — «Вернуть»", Loadouts.ItemsFor(Shen).Count == 1 && Says(p, Loc.T("own.pageDeleted", first.Name)));
        Snap(p, shots, "14-item-deleted.png");
        Press(ByText(p, Loc.T("own.bringBack")).First());
        Check("вернулась, и правки с ней", Loadouts.ItemsFor(Shen).Count == 2 && p.Page.Print() == edited && p.Dirty);

        // По началу строки: в японском «Отменить» и «Вернуть» — одно слово, в китайском «убрано» короче восьми букв.
        bool Removed() { Pump(); return All<TextBlock>(p).Any(t => t.Text.StartsWith(Loc.T("own.removed", "\0").Split('\0')[0])); }
        while (p.Page.Sections.Count > 0) Press(ByText(p, "✕").First(t => ((TextBlock)t).ToolTip as string == Loc.T("own.removeSection")));
        Check("убрали раздел — названо, можно вернуть", Removed() && Says(p, Loc.T("own.bringBack")));
        p.Click(3143, -1, -1);
        Check("разделов нет — щелчок по предмету завёл новый", p.Page.Sections is [{ Items: [{ Id: 3143 }] } s] && s.Name == Loc.T("own.secNew"));
        p.Click(3143, 0, 0);
        Check("убрали предмет", p.Page.Sections[0].Items.Count == 0 && Says(p, Loc.T("own.removed", ItemIcons.NameOf(3143))));
        Press(ByText(p, Loc.T("own.bringBack")).Last());
        Check("«Вернуть» — предмет на месте", p.Page.Sections[0].Items.Count == 1 && !Removed());

        ShowRunes(w, Braum); Wait(0.5);
        Check("чемпион другой — вместо «Экспортировать» сказано, за кого играешь", p.IsVisible && Says(p, Loc.T("own.otherChamp", DataDragon.Name(Braum))) && !Says(p, Loc.T("own.export")));
        Snap(p, shots, "14-other.png");
        ShowRunes(w, Shen); Wait(0.5);
        Check("вернулись к нему — «Экспортировать» снова есть", Says(p, Loc.T("own.export")));
        Questions(1, p.Close);
    }

    private static void NoStats(OverlayWindow w, SandboxLcu lcu, string? shots)
    {
        Console.WriteLine("статистики нет:");
        var few = (TextBlock)w.FindName("RunesFew");
        var bar = (UIElement)w.FindName("RunesBar");
        var apply = (Border)w.FindName("ApplyRunesBtn");
        Check("пока она есть, слов о ней нет", few.Visibility == Visibility.Collapsed);
        w.ShowRunes(null, Braum, "Браум", "top", null, loading: true); Wait(0.4);
        Check("данные не пришли — панель на месте, и сказано почему", bar.IsVisible && few.Text == Loc.T("own.notLoaded", "Браум"), few.Text);
        w.ShowRunes(null, Braum, "Браум", "top", null); Wait(0.4);
        Check("данных мало — другие слова", few.IsVisible && few.Text == Loc.T("own.fewGames", "Браум"), few.Text);
        Check("карточек и сборок нет, «Применить руны» не нажимается", Cards(w).Count == 0 && !apply.IsEnabled && ((UIElement)w.FindName("BuildList")).Visibility == Visibility.Collapsed);
        Check("и не светится", ((UIElement)w.FindName("ApplyGlowRing")).Opacity == 0);
        Snap(w, shots, "14-few.png");
        var q = w.OpenQuickRunes();
        Check("«Быстрый выбор» открывается", q is { IsVisible: true });
        q?.Close();
        Loadouts.SetReserve([Loadouts.SavedRunes.From("Моя", With(8112))]);
        var o = Runes(w);
        Press(ByText(o, Loc.T("own.enable")).Last()); Wait(0.8);
        o.Close();
        Check("своя страница включается, кнопка зелёная", apply.BorderBrush == Green && apply.IsEnabled && lcu.Names.Contains("Моя"), lcu.Names);
        w.ShowRunes(null, Braum, "Браум", "top", null); Wait(0.3);
        Check("следующее событие драфта её не сбрасывает", apply.BorderBrush == Green);
        var p = w.OpenItemPages(); Wait(0.4);
        Check("«Настроить» открывается", p is { IsVisible: true });
        p!.Click(3190, -1, -1);
        Press(ByText(p, Loc.T("own.export")).First()); Wait(0.5);
        Check("и страница уходит в клиент", lcu.Sets.Any(s => s.StartsWith("Браум")), string.Join(";", lcu.Sets));
        ShowRunes(w, Braum); Wait(0.5);
        Check("данные доехали — карточки на месте, окно не закрылось", Cards(w).Count > 0 && !few.IsVisible && p.IsVisible, $"{Cards(w).Count}, {few.IsVisible}, {p.IsVisible}");
        p.Close();
        w.HideRunes(); Wait(0.2);
        Check("драфт кончился — панели нет", !bar.IsVisible);
        ShowRunes(w, Shen); Wait(0.5);
    }

    private static void Clock(OverlayWindow w, string? shots)
    {
        Console.WriteLine("«До игры»:");
        TextBlock? Face(Window x) => All<TextBlock>(x).FirstOrDefault(t => t.IsVisible && t.Text.StartsWith(Loc.T("own.toGame", "")));
        var o = Runes(w);
        DraftClock.Set(new DraftTimer("BAN_PICK", 20000, 30000, false)); Wait(0.4);
        Check("в пиках срока нет — ничего не показываем", Face(o) is null);
        DraftClock.Set(new DraftTimer("FINALIZATION", 24000, 30000, false)); Wait(0.4);
        Check("в финализации — отсчёт", Face(o) is { } t && t.Text.EndsWith("0:24") && t.Foreground == LoadoutUi.GoldText, Face(o)?.Text);
        Snap(o, shots, "14-clock.png");
        DraftClock.Set(new DraftTimer("FINALIZATION", 9500, 30000, false)); Wait(0.4);
        Check("последние десять секунд — красным", Face(o)?.Foreground == LoadoutUi.Bad);
        o.Close();
        var p = w.OpenItemPages()!; Wait(0.3);
        Check("и в «Настроить»", Face(p) is not null);
        p.Close();
        var q = w.OpenQuickRunes()!; Wait(0.3);
        Check("и в «Быстром выборе»", Face(q) is not null);
        DraftClock.Stop(); Wait(0.4);
        Check("драфт сорвался — отсчёта нет", Face(q) is null);
        q.Close();
    }

    /// Два монитора разного размера: окно меряем по тому, где драфт.
    private static void Screens(OverlayWindow w)
    {
        Console.WriteLine("мониторы:");
        var dpi = PresentationSource.FromVisual(w)!.CompositionTarget!.TransformToDevice.M11;
        MonitorArea At(double x, double y, double cx, double cy, bool main) => new(new Rect(x * dpi, y * dpi, cx * dpi, cy * dpi), main);
        var place = AppSettings.PlaceOf("runes");
        var was = (w.Left, w.Top);
        try
        {
            Monitors.Override = [At(0, 0, 1920, 1040, true), At(1920, 0, 700, 420, false)];
            (w.Left, w.Top) = (1950, 20); Wait(0.2);
            place.Write(0, 0, 0, 0);
            var o = Runes(w);
            Check("драфт на маленьком мониторе — окно в него помещается", o.Width <= 660.5 && o.Height <= 380.5, $"{o.Width:0}×{o.Height:0}");
            o.Close();
            // Угол под маленьким монитором: общий прямоугольник его накрывает, а экрана там нет.
            place.Write(2100, 700, 640, 380);
            o = Runes(w);
            Check("шапка была бы мимо экранов — окно у драфта", o.Left >= 1919 && o.Left + o.Width <= 2621 && o.Top >= -1 && o.Top + o.Height <= 421, $"({o.Left:0};{o.Top:0}) {o.Width:0}×{o.Height:0}");
            o.Close();
            place.Write(100, 100, 900, 600);
            o = Runes(w);
            Check("запомненное место на другом мониторе — туда же и тем же размером", Math.Abs(o.Left - 100) < 1 && Math.Abs(o.Width - 900) < 1, $"({o.Left:0};{o.Top:0}) {o.Width:0}");
            o.Close();
        }
        finally { Monitors.Override = null; (w.Left, w.Top) = was; }
    }
}
