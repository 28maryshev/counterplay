using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Image = System.Windows.Controls.Image;
using Counterplay;

namespace Counterplay.Tests;

// Отправка в клиент: что уступает слот, возврат при неудаче, «Освободи место»,
// «Включить» из запаса, сверка с клиентом, набор на чемпиона.
internal static partial class Program
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task Sending()
    {
        Console.WriteLine("отправка рун:");
        await GiveBack();
        await WhoLeaves();
        await Temporary();
        await Sets();

        Check("события о рунах в клиенте до программы доходят", LcuEventSocket.IsRelevant("""[8,"OnJsonApiEvent",{"uri":"/lol-perks/v1/currentpage"}]"""));
        using var draft = JsonDocument.Parse("""{"localPlayerCellId":1,"myTeam":[{"cellId":0,"spell1Id":4,"spell2Id":14},{"cellId":1,"spell1Id":7,"spell2Id":4}]}""");
        Check("заклинания — из моей строки драфта", ChampSelectParser.MySpells(draft.RootElement) == (7, 4));
    }

    private sealed class Lcu : IDisposable
    {
        public readonly FakePerks Perks;
        private readonly FakeLcu _fake;
        public readonly LcuHttpClient Http;

        public Lcu(int owned, params (string Name, RunePage Page)[] pages)
        {
            Clean();
            Perks = new FakePerks(owned);
            for (var i = 0; i < pages.Length; i++) Perks.Add(pages[i].Name, pages[i].Page, current: i == 0);
            _fake = new FakeLcu(Me, "me", []) { Live = (m, p, b) => Perks.Answer(m, p, b) };
            Http = new LcuHttpClient(_fake.Credentials, TimeSpan.FromSeconds(5));
        }

        public Task<RunesSent> Apply(int keystone) => RunesImporter.ApplyRunesAsync(Http, With(keystone), Shen, "Шен", None);
        public string On => (string?)Perks.Mine.FirstOrDefault(p => (bool)p["current"]!)?["name"] ?? "—";
        public string Sorted => string.Join(",", Perks.Mine.Select(p => (string)p["name"]!).Order());
        public void Dispose() { Http.Dispose(); _fake.Dispose(); }
    }

    private static async Task GiveBack()
    {
        using (var c = new Lcu(2, ("А", With(8437)), ("Б", With(8439))))
        {
            c.Perks.Refuse = "8021";
            var got = await c.Apply(8021);
            Check("клиент отказал — страница игрока вернулась в слот, в запасе её нет", got.Result == Sent.Refused
                  && c.Sorted == "А,Б" && c.On == "А" && Loadouts.Reserve.Count == 0, $"{got.Result}: {c.Perks.Names}; {Names(Loadouts.Reserve)}");
        }
        using (var c = new Lcu(1, ("А", With(8437))))
        {
            c.Perks.Refuse = "8021";
            await c.Apply(8021);
            Check("убирали включённую — она снова включена", c.Perks.Names == "А" && c.On == "А", c.On);
        }
        using (var c = new Lcu(2, ("А", With(8437)), ("Б", With(8439))))
        {
            await c.Apply(8021);
            c.Perks.Refuse = "8010";
            var names = c.Sorted;
            await c.Apply(8010);
            Check("такую страницу клиент не берёт совсем — и прошлая наша, и страница игрока на месте", c.Sorted == names
                  && Names(Loadouts.Reserve) == "Б", $"{names} → {c.Sorted}; {Names(Loadouts.Reserve)}");
        }
        using (var c = new Lcu(2, ("А", With(8437)), ("Б", With(8439))))
        {
            var got = await c.Apply(8021);
            Check("сказано, что ушло в запас", got is { Result: Sent.Ok, ToReserve: "Б", Dropped: null } && Names(Loadouts.Reserve) == "Б", got);
            var undone = await RunesImporter.UndoRunesAsync(c.Http, got.Back!, None);
            Check("«Вернуть» — в клиенте всё как было, лишней копии нет", undone == Sent.Ok && c.Sorted == "А,Б" && c.On == "А"
                  && Loadouts.Reserve.Count == 0, $"{c.Perks.Names}; {c.On}; {Names(Loadouts.Reserve)}");
        }
        using (var c = new Lcu(2, ("А", With(8437))))
        {
            await Task.WhenAll(c.Apply(8021), c.Apply(8010), c.Apply(8112));
            Check("нажали трижды подряд — наша страница одна, страница игрока цела", c.Perks.Mine.Count() == 2 && c.Perks.Most <= 2
                  && c.Perks.Names.Contains("А") && c.Perks.Refused == 0, c.Perks.Names);
        }
    }

    private static async Task WhoLeaves()
    {
        var half = With(8010) with { Shards = [5008, 0, 5001] };
        using (var c = new Lcu(3, ("А", With(8437)), ("Б", With(8439)), ("В", With(8112))))
        {
            Loadouts.AddRunes("Копия Б", With(8439));
            var got = await c.Apply(8021);
            Check("уступает та, чья копия уже в запасе", got.ToReserve == "Б" && c.Perks.Names.Contains("А,В") && Loadouts.Reserve.Count == 1, c.Perks.Names);
        }
        using (var c = new Lcu(3, ("А", With(8437)), ("Б", With(8439)), ("Пол", half)))
        {
            var got = await c.Apply(8021);
            Check("недособранную не трогаем, пока есть другая; включённую — последней", got.ToReserve == "Б" && c.Perks.Names.StartsWith("А,Пол"), c.Perks.Names);
        }
        using (var c = new Lcu(1, ("Пол", half)))
        {
            var got = await c.Apply(8021);
            Check("недособранная единственная — удалена, и сказано какая", got is { Result: Sent.Ok, Dropped: "Пол", ToReserve: null }
                  && Loadouts.Reserve.Count == 0, got);
        }
    }

    /// Страница, которую завело «Применить руны» (С6).
    private static async Task Temporary()
    {
        using var c = new Lcu(3, ("А", With(8437)));
        await c.Apply(8021);
        var mark = (string)c.Perks.Mine.Last()["name"]!;
        var b = new SlotBoard(Client(c.Http));
        await b.ReadAsync();
        Check("страница с меткой — временная", b.IsTemp(b.Slots[1]) && !b.IsTemp(b.Slots[0]));
        b.Swap(0, 1);
        await b.SaveAsync("TEST-a");
        Check("расположение сохранили — метка при ней", c.Perks.Names == $"{mark},А", c.Perks.Names);
        Check("другим аккаунтам она не едет", Names([.. Loadouts.Arrangement]) == "А", Names([.. Loadouts.Arrangement]));
        var temp = b.Slots[0]!;
        b.Update(Loadouts.SavedRunes.From("Моя", With(8465), temp.Id));
        await b.SaveAsync("TEST-a");
        Check("поправили — теперь она игрока", c.Perks.Names == "Моя,А" && Names([.. Loadouts.Arrangement]) == "Моя,А", c.Perks.Names);
        Check("поправили ту, что «В игре», — доска об этом говорит", b.Switched?.Name == "Моя", b.Switched?.Name);

        using var d = new Lcu(2);
        Loadouts.SaveArrangement("TEST-a", [Loadouts.SavedRunes.From("А", With(8437)), Loadouts.SavedRunes.From("Б", With(8439))]);
        await d.Apply(8021);
        b = new SlotBoard(Client(d.Http));
        await b.ReadAsync();
        Check("в слотах одна временная — аккаунт пустой, страницы берём молча", b.SyncFor("TEST-d") == Loadouts.SlotSync.Take && b.Differ().Here.Count == 0);
        b.FollowArrangement();
        await b.SaveAsync("TEST-d", bySync: true);
        Check("и временная уступает им место, а в запас не идёт", d.Perks.Names == "А,Б" && Loadouts.Reserve.Count == 0, $"{d.Perks.Names}; {Names(Loadouts.Reserve)}");
    }

    /// Р4: у каждого чемпиона свой набор; С10: чего нет в игре, не отправляем.
    private static async Task Sets()
    {
        Clean();
        using var lcu = new SandboxLcu { DelayMs = 0 };
        var http = lcu.Http();
        Task<Sent> Own(int champ, string who, string name, params int[] ids) => RunesImporter.ExportItemPageAsync(http, Items(champ, name, ids), who, None);
        Task<Sent> Ready(int champ, string who) => RunesImporter.ExportItemSetAsync(http, [3068], [3068, 3065], [], "top", champ, who, None);
        string All() => string.Join("; ", lcu.Sets);
        await Own(Shen, "Шен", "Танк", 3068);
        await Own(Braum, "Браум", "Щит", 3190);
        Check("у каждого чемпиона свой набор", All() == "Шен - Танк - Counterplay; Браум - Щит - Counterplay", All());
        await Own(Shen, "Шен", "Против магов", 3065);
        Check("новый для того же чемпиона — вместо прежнего", All() == "Браум - Щит - Counterplay; Шен - Против магов - Counterplay", All());
        await Ready(Shen, "Шен");
        Check("готовая сборка — вместо своей у этого чемпиона", All() == "Браум - Щит - Counterplay; Шен - Counterplay", All());
        await Ready(64, "Ли Син");
        Check("готовая сборка в клиенте одна", All() == "Браум - Щит - Counterplay; Ли Син - Counterplay", All());

        var page = Items(Shen, "Старая", 3068, 999999);
        page.Sections[0].Items[1].Name = "Мираж";
        Check("предмета нет в игре — назван", LoadoutUi.Skipped(page) == Loc.T("own.skipped", "«Мираж»"), LoadoutUi.Skipped(page));
        Check("остальные ушли, а он нет", await RunesImporter.ExportItemPageAsync(http, page, "Шен", None) == Sent.Ok && All().Contains("Старая"));
        Check("на странице только он — отправлять нечего", await Own(Shen, "Шен", "Пусто", 999999) == Sent.Refused);
        Check("все предметы на месте — молчим", LoadoutUi.Skipped(Items(Shen, "x", 3068)) is null);
        Loadouts.SaveItems(Items(Shen, "Имена", 3068));
        Check("название предмета помним со страницей", Loadouts.ItemsFor(Shen)[0].Sections[0].Items[0].Name == ItemIcons.NameOf(3068));
        Clean();
    }

    // ── Панель и окна ───────────────────────────────────────────────────────

    /// Первая своя страница — то же, что обычный экспорт кладёт в магазин (владелец, 01.01).
    private static void SameSet(OverlayWindow w, SandboxLcu lcu, string? shots)
    {
        Console.WriteLine("начальная страница предметов:");
        w.Dispatcher.Invoke(() => w.ExportBuild_Click(new Border { Tag = 0 }, new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent }));
        Wait(0.6);
        var usual = lcu.LastSet;
        Check("обычный экспорт: начальные, промежуточные, кор, ситуативные", usual.Count == 4, string.Join(" | ", usual));
        var p = w.OpenItemPages()!; Wait(0.6);
        Snap(p, shots, "20-starter.png");
        Press(ByText(p, Loc.T("own.export")).First()); Wait(0.6);
        Check("нетронутая страница уходит такой же: разделы, предметы, порядок", lcu.Sets[^1].Contains(p.Page.Name) && lcu.LastSet.SequenceEqual(usual),
              string.Join(" | ", lcu.LastSet) + "\n   против " + string.Join(" | ", usual));

        var core = p.Page.Sections.FindIndex(s => s.Kind == SetBlock.Core);
        var best = p.Page.Sections[core].Items.Select(i => i.Id).ToList();
        var face = ((StackPanel)w.FindName("OwnItemsMini")).Children.Cast<Border>().Select(b => (b.Child as Image)?.Source).ToList();
        Check("на панели — сборка, а не промежуточные", best.Count > 2 && face.Zip(best).All(x => x.First is not null && x.First == ItemIcons.GetOrLoad(x.Second)), face.Count);
        p.Page.Sections[core].Name = "Моё";
        p.Click(3143, -1, -1); Wait(0.3);
        Check("щелчок добавляет в сборку, и под другим названием", p.Page.Sections[core].Items.Any(i => i.Id == 3143));
        Questions(1, p.NewPage);
        Check("«+ Новая» — с тем же набором", p.Page.Sections.Select(s => $"{s.Name}: " + string.Join(",", s.Items.Select(i => $"{i.Id}x{i.Count}"))).SequenceEqual(usual)
              && p.Page.Name == Loc.T("own.itemsPageN", 2), p.Page.Print());
        Check("и ничего ещё не записано", Loadouts.ItemsFor(Shen).Count == 1 && !p.Dirty);
        p.Close();

        var none = OverlayWindow.StarterPage(Shen, "top", null);
        Check("данных нет — начальные на месте, остальные разделы пустые", none.Sections is [{ Items.Count: > 5 }, { Kind: SetBlock.Core, Items.Count: 0 }, { Kind: SetBlock.Alt, Items.Count: 0 }], none.Print());
        var old = new Loadouts.ItemPage { Sections = [new() { Name = "a" }, new() { Name = "b" }] };
        Check("у прежних страниц сборка — второй раздел", Loadouts.CoreOf(old) == 1);
        Loadouts.RemoveItems(Loadouts.SelectedFor(Shen)!.Id);
        w.RefreshOwnItems();
        ShowRunes(w, Shen); Wait(1);
    }

    private static void SendWindows(RecommendationEngine engine, string? shots)
    {
        Clean();
        AppSettings.Current.PoolFirstTipShown = true;
        LoadoutSync.Forget();
        LoadoutAsk.Choose = (_, _, _, _) => 1;
        LoadoutAsk.Sure = (_, _, _) => true;
        RunesClient.UseMock = true;
        var s = AppSettings.Current;
        s.DraftRunes = true;
        (s.DraftWidth, s.DraftHeight, s.DraftPlacement, s.DraftLeft, s.DraftTop) = (1320, 800, "remember", -32000, -32000);
        var w = new OverlayWindow { FollowClient = false, SandboxMode = true, ShowLoadoutWindow = ShowHidden };
        LoadoutAsk.InDraft = () => _draftNow;
        ShowHidden(w);
        w.SetEngine(engine);
        var lcu = new SandboxLcu();
        w.ConnectLoadouts(lcu.Http(1.5), None);
        lcu.RunesChanged += w.ClientRunesChanged;
        w.UpdateRecommendations(engine.Recommend(Draft(), 6), Draft(), engine);
        ShowRunes(w, Shen); Wait(2);
        T Get<T>(string name) => (T)w.FindName(name);
        var apply = Get<Border>("ApplyRunesBtn");
        string Note() => Get<TextBlock>("ApplyRunesNote").Text;
        string Status() => Get<TextBlock>("RunesStatus") is { Visibility: Visibility.Visible } t ? t.Text : "";
        bool Lit() => apply.BorderBrush == Green;

        SameSet(w, lcu, shots);

        Console.WriteLine("правда о клиенте:");
        for (var i = 0; i < 30 && Note().Length == 0; i++) Wait(0.2);
        Check("до отправки — что сейчас в клиенте", Note() == Loc.T("own.inClient", "Shen - Top") && !Lit(), Note());
        lcu.Fill(("Новая", SandboxLcu.Tank), ("Ahri - Mid", SandboxLcu.Mage));
        lcu.Now = SandboxLcu.Mood.Off; Wait(0.6);
        lcu.Now = SandboxLcu.Mood.Fine; Wait(1.6);
        Check("клиент не ответил с первого раза — переспросили", Note() == Loc.T("own.inClient", "Новая"), Note());
        lcu.Fill(("Shen - Top", SandboxLcu.Tank), ("Ahri - Mid", SandboxLcu.Mage)); Wait(0.6);
        lcu.DelayMs = 200;
        Press(apply); Pump();
        Check("пока клиент думает — «Применяю», второе нажатие не принято", Get<TextBlock>("ApplyRunesText").Text == Loc.T("runes.applying"));
        Press(apply); Wait(2.5);
        lcu.DelayMs = 20;
        Check("применились один раз, кнопка зелёная", Lit() && lcu.Names.Split(',').Length == 3 && lcu.Names.EndsWith("Counterplay*"), lcu.Names);
        Snap(w, shots, "12-applied.png");
        lcu.EditCurrent(8010); Wait(0.8);
        Check("поменяли руну в клиенте — зелёное погасло, подпись про клиент", !Lit() && Cards(w).All(c => c.BorderBrush != Green)
              && Note().StartsWith(Loc.T("own.inClient", "")[..8]), Note());

        Console.WriteLine("«Включить» из запаса:");
        Loadouts.AddRunes("Моя", With(8112));
        var o = Runes(w);
        var row = ByText(o, Loc.T("own.enable")).Last();
        Snap(o, shots, "12-own.png");
        Check("временная подписана", ByText(o, Loc.T("own.temp") + "  ").Any());
        Press(row); Wait(1.2);
        Check("ушла временной под своим названием, слоты на местах", lcu.Names == "Shen - Top,Ahri - Mid,Моя - Counterplay*", lcu.Names);
        Check("на кнопке панели — её название", Lit() && Note() == Loc.T("runes.inGame", "Моя") && Get<Border>("OwnRunesBtn").BorderBrush == Green, Note());
        Check("в запасе «В игре», сама страница никуда не делась", ByText(o, Loc.T("own.inGame")).Count() == 2 && Loadouts.Reserve.Count == 1, ByText(o, Loc.T("own.inGame")).Count());
        lcu.Fill(("Моя", With(8112)), ("Другая", With(8021)));
        w.Slots!.Enable(w.Slots.Read().Pump()!.Pages[1].Id).Pump(); Wait(0.8);
        Check("включили в клиенте другую — погасло", !Lit());
        Press(apply); Wait(0.8);
        Check("«Применить руны» включает свою в слоте снова, копии нет", Lit() && lcu.Names == "Моя*,Другая", lcu.Names);
        Loadouts.AddRunes("Старьё", With(999999));
        Wait(0.3);
        Check("руны больше нет в игре — сказано, и «Включить» не нажимается", All<TextBlock>(o).Any(t => t.Text.Contains(Loc.T("own.runeGone")))
              && All<Border>(o).Count(b => b.Child is TextBlock t && t.Text == Loc.T("own.enable") && !b.IsEnabled) == 1);
        Snap(o, shots, "12-gone.png");
        lcu.Now = SandboxLcu.Mood.Off;
        o.Close();

        Console.WriteLine("исходы:");
        w.RuneOption_Click(new Border { Tag = 0 }, Click());
        foreach (var (mood, key) in new[] { (SandboxLcu.Mood.Off, "own.noClient"), (SandboxLcu.Mood.Silent, "own.noAnswer"), (SandboxLcu.Mood.Refuses, "own.refusedRunes") })
        {
            lcu.Now = mood;
            Press(apply); Wait(mood == SandboxLcu.Mood.Silent ? 5 : 1);
            Check($"{mood} — свои слова", Status() == Loc.T(key) && !Lit(), Status());
        }
        lcu.Now = SandboxLcu.Mood.Fine;
        Check("слоты после всего этого прежние", lcu.Names == "Моя*,Другая", lcu.Names);

        Room(w, lcu, apply, Status, shots);

        Console.WriteLine("заклинания:");
        w.ChooseSpells(0);
        Press(Get<Border>("SpellsExportBtn"));
        Check("пока ждём — «Отправляю…»", Get<TextBlock>("SpellsExportText").Text == Loc.T("own.sending"));
        Wait(0.5);
        bool Sent0() => Get<Border>("SpellsExportBtn").BorderBrush == Green;
        var k = w.SpellsAt(0)!.Value;
        w.SetClientSpells(k.D, k.F); Pump();
        Check("клиент подтвердил — зелёное", Sent0());
        w.SetClientSpells(k.D, 7); Pump();
        Check("поменяли в клиенте — погасло", !Sent0());
        w.SetClientSpells(k.D, k.F); Pump();
        Check("вернули — снова зелёное", Sent0());

        _draftNow = false;
        w.SandboxMode = false;
        w.Close();
        RunesClient.UseMock = false;
    }

    private static void Room(OverlayWindow w, SandboxLcu lcu, Border apply, Func<string> status, string? shots)
    {
        Console.WriteLine("«Освободи место»:");
        void Full()
        {
            lcu.Fill(("А", With(8437)), ("Б", With(8439)), ("В", With(8021)));
            Loadouts.SetReserve([.. Enumerable.Range(0, 20).Select(i => Loadouts.SavedRunes.From($"Своя {i}", With(8465) with { Shards = [5008, 5001 + i, 5001] }))]);
        }
        Full();
        _draftNow = true;
        Press(apply); Wait(1.2);
        var o = Open<OwnRunesWindow>();
        var name = DataDragon.Name(Shen);
        Check("запас полон — окно со словами, чего ждём", o is not null && ByText(o, Loc.T("own.roomRunes", 20, name)).Any() && lcu.Names == "А*,Б,В", lcu.Names);
        Check("у страниц запаса — только «Удалить»", ByText(o!, Loc.T("own.delete")).Count() == 20 && !ByText(o!, Loc.T("own.toSlot")).Any());
        Snap(o!, shots, "13-room.png");
        o!.Close();
        Check("закрыли крестиком — ничего не изменилось", lcu.Names == "А*,Б,В" && Loadouts.Reserve.Count == 20 && apply.BorderBrush != Green);

        Press(apply); Wait(1.2);
        o = Open<OwnRunesWindow>()!;
        Press(ByText(o, Loc.T("own.delete")).First()); Wait(1.5);
        Check("удалили одну — руны применились, окно закрылось", !o.IsVisible && apply.BorderBrush == Green && lcu.Names.EndsWith("Counterplay*"), lcu.Names);
        Check("на панели «Удалена … Вернуть»", status() == Loc.T("own.deleted", "Своя 0") && ((UIElement)w.FindName("RunesUndo")).IsVisible, status());
        Snap(w, shots, "13-undo.png");
        Press((UIElement)w.FindName("RunesUndo")); Wait(1.5);
        Check("«Вернуть» — и страница, и прежние руны в клиенте", Loadouts.Reserve.Count == 20 && Loadouts.Reserve.Any(p => p.Name == "Своя 0")
              && lcu.Names.Split(',').Order().SequenceEqual(["А*", "Б", "В"]) && apply.BorderBrush != Green, $"{lcu.Names}; {Loadouts.Reserve.Count}");

        Press(apply); Wait(1.2);
        o = Open<OwnRunesWindow>()!;
        lcu.Now = SandboxLcu.Mood.Refuses;
        Press(ByText(o, Loc.T("own.delete")).First()); Wait(1.2);
        Check("клиент отказал — удалённая снова в запасе, окно ждёт дальше", o.IsVisible && Loadouts.Reserve.Count == 20
              && ByText(o, Loc.T("own.refusedRunes")).Any() && ByText(o, Loc.T("own.delete")).Any(), Loadouts.Reserve.Count);
        lcu.Now = SandboxLcu.Mood.Fine;
        ShowRunes(w, Braum); Wait(0.8);
        Check("чемпион сменился — отложенное забыто", !ByText(o, Loc.T("own.delete")).Any() && ByText(o, Loc.T("own.toSlot")).Any());
        o.Close();
        ShowRunes(w, Shen); Wait(0.8);

        _draftNow = false;
        o = Runes(w);
        Press(ByText(o, Loc.T("own.enable")).Last()); Wait(1.2);
        Check("«Включить» из полного запаса — тот же вопрос, про страницу", ByText(o, Loc.T("own.roomPage", 20, "Своя 0")).Any()
              || All<TextBlock>(o).Any(t => t.Text.Contains("включится сама") || t.Text.Contains("enabled automatically")));
        Press(ByText(o, Loc.T("own.delete")).First()); Wait(1.5);
        Check("вне драфта окно остаётся, «Вернуть» — в нём", o.IsVisible && ByText(o, Loc.T("own.bringBack")).Any() && lcu.Names.EndsWith("Counterplay*"), lcu.Names);
        Press(ByText(o, Loc.T("own.bringBack")).First()); Wait(1.5);
        Check("вернулось и там", Loadouts.Reserve.Count == 20 && !lcu.Names.Contains("Counterplay"), $"{lcu.Names}; {Loadouts.Reserve.Count}");
        o.Close();
        Loadouts.SetReserve([]);
    }
}
