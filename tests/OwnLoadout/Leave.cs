using System.IO;
using System.Windows;
using System.Windows.Controls;
using Counterplay;

namespace Counterplay.Tests;

// Закрытие окон и черновики: несохранённое не пропадает ни от крестика, ни от
// закрытых настроек, ни от начавшейся игры, ни от погасшего света.
internal static partial class Program
{
    private static readonly List<string> Asked = [];
    private static int? _answer;       // что «нажал» игрок; null — крестик
    private static bool _draftNow;

    private static void Leaving(RecommendationEngine engine, string? shots)
    {
        Clean();
        AppSettings.Current.PoolFirstTipShown = true;
        LoadoutSync.Forget();
        LoadoutAsk.Choose = (_, _, text, _) => { Asked.Add(text); return _answer; };
        LoadoutAsk.Sure = (_, _, text) => { Asked.Add(text); return true; };
        RunesClient.UseMock = true;
        var w = new OverlayWindow { FollowClient = false, SandboxMode = true, ShowLoadoutWindow = ShowHidden };
        LoadoutAsk.InDraft = () => _draftNow;
        ShowHidden(w);
        w.SetEngine(engine);
        Gate gate = new(MockSlots.Client());
        w.Slots = gate.Client;
        w.ApplyRunesHandler = (_, _, _) => Task.FromResult(Sent.Ok);
        w.ExportItemPageHandler = (_, _) => Task.FromResult(Sent.Ok);
        for (var i = 0; i < 3; i++) Loadouts.AddRunes($"Запас {i}", With(new[] { 8437, 8439, 8112 }[i]));
        ShowRunes(w, Shen); Wait(1);

        Layout(w, gate);
        Hosts(w, gate);
        EditPage(w, shots);
        ItemDrafts(w);
        QuickDraft(w);
        GameStarts(w, shots);
        Following(w).GetAwaiter().GetResult();   // внутри ждём прокачкой, не потоком
        Wait(2);
        w.SandboxMode = false;
        w.Close();
        RunesClient.UseMock = false;
    }

    /// Клиент, которому можно велеть отказать или задуматься.
    private sealed class Gate
    {
        public Sent Say = Sent.Ok;
        public TaskCompletionSource? Hold;
        public int Writes;
        public SlotsClient Client { get; }

        public Gate(SlotsClient real) => Client = new(real.Read, async (seen, want) =>
        {
            Writes++;
            if (Hold is { } h) await h.Task;
            return Say == Sent.Ok ? await real.Write(seen, want) : Say;
        }, real.Enable);
    }

    private static OwnRunesWindow Runes(OverlayWindow w, Window? over = null)
    {
        var o = w.OpenOwnRunes(over);
        Wait(0.6);
        return o;
    }

    private static int Questions(int? answer, Action act)
    {
        Asked.Clear();
        _answer = answer;
        act();
        Pump();
        return Asked.Count;
    }

    private static void Layout(OverlayWindow w, Gate gate)
    {
        Console.WriteLine("несохранённая расстановка:");
        var o = Runes(w);
        Check("закрыли без правок — вопросов нет", Questions(null, o.Close) == 0 && !o.IsVisible);
        o = Runes(w);
        o.Board.Swap(0, 1); o.Render();
        Check("крестик в вопросе — окно осталось, правки тоже", Questions(null, o.Close) == 1 && o.IsVisible && o.Board.Dirty
              && Asked[0] == Loc.T("own.unsaved"));
        Check("«Остаться» — то же", Questions(2, o.Close) == 1 && o.IsVisible && o.Board.Dirty);

        gate.Say = Sent.Refused;
        Press(ByText(o, Loc.T("own.saveLayout")).First()); Wait(0.3);
        Check("клиент отказал — кнопка по-прежнему «Сохранить расположение»", o.Board.Dirty
              && ByText(o, Loc.T("own.saveLayout")).Any() && ByText(o, Loc.T("own.saveFailed")).Any());
        Questions(0, o.Close); Wait(0.3);
        Check("«Сохранить» при закрытии, а клиент отказал — окно осталось с объяснением", o.IsVisible && ByText(o, Loc.T("own.saveFailed")).Any());

        gate.Say = Sent.Ok;
        gate.Hold = new();
        Questions(0, o.Close); Wait(0.2);
        Check("пока клиент думает — «Сохраняю…», окно открыто", o.IsVisible && ByText(o, Loc.T("own.saving")).Any());
        gate.Hold.SetResult(); gate.Hold = null; Wait(0.6);
        Check("принял — окно закрылось само", !o.IsVisible);

        o = Runes(w);
        var names = Names(o.Board.Slots);
        o.Board.Place(o.Board.Reserve[0].Id, 0); o.Render();
        var moved = Names(o.Board.Slots);
        _draftNow = true;
        Check("в драфте закрывается без вопроса", Questions(null, o.Close) == 0 && !o.IsVisible);
        o = Runes(w);
        Check("открыли снова — расстановка на месте, «Сохранить» горит", Names(o.Board.Slots) == moved && o.Board.Dirty
              && ByText(o, Loc.T("own.saveLayout")).Any(), Names(o.Board.Slots));
        o.Close();
        _draftNow = false;
        w.Slots!.Write(w.Slots.Read().Pump()!, [("Чужая", With(8021)), null, null]).Pump();
        o = Runes(w);
        Check("в клиенте уже другие страницы — черновик не ставим и говорим об этом", !o.Board.Dirty
              && Names(o.Board.Slots) == "Чужая,—,—" && ByText(o, Loc.T("own.layoutStale")).Any(), Names(o.Board.Slots));
        Check("страница, стоявшая в черновике, осталась в запасе", o.Board.Reserve.Count == 3, Names(o.Board.Reserve));
        o.Board.Place(o.Board.Reserve[0].Id, 1); o.Render();
        Check("«Не сохранять» — закрылось, черновика нет", Questions(1, o.Close) == 1 && !o.IsVisible && !LoadoutDrafts.HasRunes, names);
    }

    private static T Pump<T>(this Task<T> t)
    {
        while (!t.IsCompleted) Pump();
        return t.Result;
    }

    /// Окно поверх настроек и пулов: закрывают хозяина — настоящим Close.
    private static void Hosts(OverlayWindow w, Gate gate)
    {
        Console.WriteLine("окна поверх настроек и пулов:");
        foreach (var make in new Func<Window>[] { () => new SettingsWindow(), () => new PoolSettingsWindow(() => { }, w.Engine) })
        {
            var host = make();
            ShowHidden(host); Wait(0.3);
            var o = Runes(w, host);
            o.Board.Swap(0, 1); o.Render();
            var what = host.GetType().Name;
            Check($"{what}: закрывают — спрашиваем о рунах", Questions(2, host.Close) == 1 && host.IsVisible && o.IsVisible, Asked.Count);
            _draftNow = true;
            Check($"{what}: в драфте — без вопроса, правки в черновике", Questions(null, host.Close) == 0 && !host.IsVisible
                  && !o.IsVisible && LoadoutDrafts.HasRunes);
            _draftNow = false;
            host = make();
            ShowHidden(host); Wait(0.3);
            o = Runes(w, host);
            Check($"{what}: открыли снова — правки на месте", o.Board.Dirty);
            gate.Hold = new();
            Questions(0, host.Close); Wait(0.2);
            var waits = host.IsVisible && o.IsVisible;
            gate.Hold.SetResult(); gate.Hold = null; Wait(0.6);
            Check($"{what}: «Сохранить» — дождались клиента и закрылись оба", waits && !host.IsVisible && !o.IsVisible);
        }
    }

    private static void EditPage(OverlayWindow w, string? shots)
    {
        Console.WriteLine("правка страницы рун:");
        var o = Runes(w);
        var page = o.Board.Reserve[0];
        o.Edit(page);
        Check("ничего не меняли — «← Назад» без вопроса", Questions(null, () => Press(ByText(o, Loc.T("own.back")).First())) == 0 && o.Picker is null);
        o.Edit(page);
        Press(ByTag(o.Picker!, RuneIcons.NameOf(8465)));
        Check("поменяли — «← Назад» спрашивает с названием, крестик оставляет", Questions(null, () => Press(ByText(o, Loc.T("own.back")).First())) == 1
              && Asked[0].Contains(page.Name) && o.Picker?.Draft.Perks[0] == 8465);
        Check("закрывают окно — тот же вопрос", Questions(2, o.Close) == 1 && o.IsVisible && o.Picker is not null);
        Snap(o, shots, "11-edit.png");
        _draftNow = true;
        Questions(null, o.Close);
        o = Runes(w);
        Check("в драфте закрыли молча, открыли — правка на том же месте", Asked.Count == 0 && o.Picker?.Draft.Perks[0] == 8465);
        Press(ByText(o, Loc.T("own.back")).First());
        Check("«← Назад» в драфте не спрашивает", Asked.Count == 0 && o.Picker is null);
        o.Edit(page);
        Check("тот же карандаш — правка снова на месте", o.Picker?.Draft.Perks[0] == 8465);
        _draftNow = false;
        Check("«Отмена» выбрасывает сразу", Questions(null, () => Press(ByText(o, Loc.T("own.cancel")).First())) == 0
              && o.Picker is null && LoadoutDrafts.Edit is null && Loadouts.Reserve.First(p => p.Id == page.Id).Perks[0] == page.Perks[0]);
        o.Edit(null);
        Check("«+ Новая» пустая", o.Picker!.Draft is { Primary: 0, Sub: 0 });
        Press(All<Border>(o.Picker).First(b => b.Tag as string == RuneIcons.StyleName(8400)));
        Check("недособранную сохранить не предлагаем", Questions(1, o.Close) == 1 && Asked[0].Contains(Loc.T("own.runesUnfinished", "").Trim()[^20..]) && o.IsVisible);
        o.Edit(page);
        Press(ByTag(o.Picker!, RuneIcons.NameOf(8465)));
        Questions(0, o.Close); Wait(0.3);
        Check("«Сохранить» — страница записана, окно закрыто", !o.IsVisible && Loadouts.Reserve.First(p => p.Id == page.Id).Perks[0] == 8465);
    }

    private static void ItemDrafts(OverlayWindow w)
    {
        Console.WriteLine("черновик предметов:");
        var p = w.OpenItemPages()!; Wait(0.4);
        Check("стартовая страница сама не записывается", Loadouts.ItemsFor(Shen).Count == 0 && ByText(p, Loc.T("own.save")).Any());
        Check("и закрыть её можно без вопроса", Questions(null, p.Close) == 0 && !p.IsVisible && Loadouts.ItemsFor(Shen).Count == 0);
        p = w.OpenItemPages()!; Wait(0.4);
        Press(ByText(p, Loc.T("own.save")).First());
        Check("«Сохранить» — записана", Loadouts.ItemsFor(Shen).Count == 1);
        var was = p.Page.Print();
        p.Click(3031, -1, -1);
        Check("крестик в вопросе — страница и правки на месте", Questions(null, p.Close) == 1 && p.IsVisible && p.Dirty && Asked[0].Contains(p.Page.Name));
        Check("другая вкладка — тот же вопрос, «Остаться» не переключает", Questions(2, p.NewPage) == 1 && p.Page.Print() != was && Loadouts.ItemsFor(Shen).Count == 1);
        var edited = p.Page.Print();
        _draftNow = true;
        Check("в драфте закрывается молча", Questions(null, p.Close) == 0 && !p.IsVisible && Loadouts.SelectedFor(Shen)!.Print() == was);
        p = w.OpenItemPages()!; Wait(0.4);
        Check("открыли снова — правки на месте, «Сохранить» горит", p.Page.Print() == edited && p.Dirty && ByText(p, Loc.T("own.save")).Any());
        Press(ByText(p, Loc.T("own.export")).First()); Wait(0.3);
        Check("в драфте после экспорта окно закрывается само", !p.IsVisible && Loadouts.SelectedFor(Shen)!.Print() == edited);
        _draftNow = false;
        p = w.OpenItemPages()!; Wait(0.4);
        Press(ByText(p, Loc.T("own.export")).First()); Wait(0.3);
        Check("вне драфта — остаётся", p.IsVisible);
        p.Click(3143, -1, -1);
        Check("«Не сохранять» — на диске прежнее, черновика нет", Questions(1, p.Close) == 1 && !p.IsVisible
              && Loadouts.SelectedFor(Shen)!.Print() == edited && LoadoutDrafts.FirstItems is null);
    }

    private static void QuickDraft(OverlayWindow w)
    {
        Console.WriteLine("«Быстрый выбор» в драфте:");
        _draftNow = true;
        var q = w.OpenQuickRunes()!; Wait(0.4);
        Check("первый раз пустой, «Очистить» нет", q.Picker.Draft.Empty && !ByText(q, Loc.T("own.clear")).Any());
        Press(All<Border>(q).First(b => b.Tag as string == RuneIcons.StyleName(8400)));
        Press(ByTag(q, RuneIcons.NameOf(8439)));
        var o = Runes(w);
        Check("открыли «Свои руны» — «Быстрый выбор» закрылся", !q.IsVisible && o.IsVisible);
        q = w.OpenQuickRunes()!; Wait(0.4);
        Check("и наоборот, а недособранный выбор вернулся", !o.IsVisible && q.Picker.Draft is { Primary: 8400, Sub: 0 } d && d.Perks[0] == 8439);
        Press(ByText(q, Loc.T("own.clear")).First());
        Check("«Очистить» — снова пусто", q.Picker.Draft.Empty && LoadoutDrafts.QuickOf(Shen) is null);
        Press(All<Border>(q).First(b => b.Tag as string == RuneIcons.StyleName(8400)));
        q.Close();
        ShowRunes(w, Braum); Wait(0.4);
        q = w.OpenQuickRunes()!; Wait(0.4);
        Check("у другого чемпиона выбор пустой", q.Picker.Draft.Empty);
        q.Close();
        ShowRunes(w, Shen); Wait(0.4);
        LoadoutDrafts.DraftOver();
        q = w.OpenQuickRunes()!; Wait(0.4);
        Check("драфт кончился — выбора больше нет", q.Picker.Draft.Empty);
        q.Close();
        _draftNow = false;
    }

    private static void GameStarts(OverlayWindow w, string? shots)
    {
        Console.WriteLine("началась игра:");
        var bar = (FrameworkElement)w.FindName("LeftBar");
        w.SetGameActive(true); Wait(0.1); w.SetGameActive(false); Wait(0.1);
        Check("несохранённого нет — после игры ничего не показываем", bar.Visibility == Visibility.Collapsed);
        var settings = new SettingsWindow();
        ShowHidden(settings); Wait(0.3);
        var o = Runes(w, settings);
        o.Board.Swap(0, 1); o.Render();
        var p = w.OpenItemPages()!; Wait(0.3);
        Check("окно открыто — обновление ждёт", w.LoadoutOpen);
        var closed = 0;
        w.LoadoutsClosed += () => closed++;
        Check("игра началась — окна закрылись без вопроса, и открытые из настроек", Questions(null, () => { w.SetGameActive(true); Wait(0.3); }) == 0
              && !o.IsVisible && !p.IsVisible && !w.LoadoutOpen && closed == 1, closed);
        w.SetGameActive(false); Wait(0.2);
        Check("после игры — строка с тем, что не сохранили", bar.Visibility == Visibility.Visible
              && ((TextBlock)w.FindName("LeftText")).Text == Loc.T("own.leftover", Loc.T("own.layout")));
        Press((UIElement)w.FindName("LeftOpen")); Wait(0.6);
        o = Open<OwnRunesWindow>()!;
        Check("«Открыть» — «Свои руны» с правками, строка ушла", o?.Board.Dirty == true && bar.Visibility == Visibility.Collapsed);
        Questions(1, o!.Close);
        settings.Close();
    }

    /// Вошли в другой аккаунт.
    private static async Task Following(OverlayWindow w)
    {
        Console.WriteLine("страницы с другого аккаунта:");
        async Task<FakePerks> Enter(string puuid, params (string, int)[] pages)
        {
            var perks = new FakePerks(2);
            foreach (var (n, k) in pages) perks.Add(n, With(k));
            var fake = new FakeLcu(puuid, "me", []) { Live = perks.Answer };
            w.Slots = Client(new LcuHttpClient(fake.Credentials, TimeSpan.FromSeconds(5)));
            PoolStore.SetAccount(puuid, "TEST");
            LoadoutSync.Forget();
            await Task.Yield();
            return perks;
        }
        Clean();
        Loadouts.SaveArrangement("TEST-a", [Loadouts.SavedRunes.From("Моя 1", With(8010)), Loadouts.SavedRunes.From("Моя 2", With(8112))]);
        Asked.Clear();
        _draftNow = true;
        var perks = Enter("TEST-b").Pump();
        w.FollowAccount(); Wait(0.5);
        var o = Runes(w);
        Check("в драфте не спрашиваем и не переносим, а говорим, что решим потом", Asked.Count == 0 && perks.Names == ""
              && ByText(o, Loc.T("own.syncWait")).Any(), perks.Names);
        o.Close();
        _draftNow = false;
        w.FollowAccount(); Wait(0.7);
        Check("вошли на пустой аккаунт — страницы переехали молча", Asked.Count == 0 && perks.Names == "Моя 1,Моя 2", perks.Names);

        perks = Enter("TEST-c", ("Чужая", 8021), ("Здешняя", 8439)).Pump();
        _answer = null;
        w.FollowAccount(); Wait(0.7);
        Check("на аккаунте свои — вопрос называет и те, и другие; крестик ничего не меняет", Asked.Count == 1 && Asked[0].Contains("Чужая")
              && Asked[0].Contains("Моя 2") && perks.Names == "Чужая,Здешняя", string.Join(" | ", Asked));
        w.FollowAccount(); Wait(0.5);
        Check("«Потом» — до следующего запуска не переспрашиваем", Asked.Count == 1);
        o = Runes(w);
        Check("но кнопка «Взять страницы с другого аккаунта» есть", ByText(o, Loc.T("own.takeOthers")).Any() && Asked.Count == 1);
        _answer = 1;
        Press(ByText(o, Loc.T("own.takeOthers")).First()); Wait(0.7);
        Check("«Заменить» — переспросили, прежние в запасе", Asked.Count == 3 && perks.Names == "Моя 1,Моя 2" && Loadouts.Reserve.Count == 2, $"{Asked.Count}; {perks.Names}");
        Check("расставлено одинаково — кнопки больше нет", !ByText(o, Loc.T("own.takeOthers")).Any());
        o.Close();
    }
}
