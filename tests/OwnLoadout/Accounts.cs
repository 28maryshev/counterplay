using System.IO;
using Counterplay;

namespace Counterplay.Tests;

// Страница помнит свой аккаунт (владелец, 02.01.2027): в слотах — страницы того, кто
// сейчас в клиенте, в запасе — его запасные и всё с других аккаунтов; дублей нет.
// И две поломки того же дня: «Max pages reached» и запись в клиент до входа.
internal static partial class Program
{
    private const string A = "TEST-acc-a", B = "TEST-acc-b";

    /// Клиент с одним аккаунтом за раз: вошёл другой — у него свои страницы.
    private sealed class Pc : IDisposable
    {
        public FakePerks Now;
        public readonly LcuHttpClient Http;
        private readonly FakeLcu _fake;

        public Pc(FakePerks first)
        {
            Now = first;
            _fake = new FakeLcu(Me, "me", []) { Live = (m, p, b) => Now.Answer(m, p, b) };
            Http = new LcuHttpClient(_fake.Credentials, TimeSpan.FromSeconds(5));
        }

        public async Task<SlotBoard> Board(FakePerks? who = null)
        {
            Now = who ?? Now;
            var b = new SlotBoard(Client(Http));
            await b.ReadAsync();
            return b;
        }

        public void Dispose() { Http.Dispose(); _fake.Dispose(); }
    }

    private static FakePerks Holds(string puuid, int owned, params (string Name, int Key)[] pages)
    {
        var p = new FakePerks(owned) { Puuid = puuid };
        foreach (var (name, key) in pages) p.Add(name, With(key), current: p.Pages.Count == 0);
        return p;
    }

    private static string Spare(SlotBoard b) => string.Join(",", b.Reserve.Select(p => p.Name).Order());

    private static async Task ByAccount()
    {
        Console.WriteLine("страницы по аккаунтам:");
        await Unseen();
        await BeforeLogin();
        await ThereAndBack();
        await OwnersData();
        await Strangers();
        await Fifty();
        await Landed();
        Files();
        await OldData();
        await NewsData();
    }

    /// 02.01: мест 10, в списке 9, десятая не видна — POST получал «Max pages reached» вечно.
    private static async Task Unseen()
    {
        foreach (var silent in new[] { false, true })
        {
            Clean();
            var perks = Holds(B, 4, ("Раз", 8437), ("Два", 8439), ("Три", 8465));
            (perks.Hidden, perks.Silent) = (1, silent);
            using var pc = new Pc(perks);
            Loadouts.AddRunes("ASHEEE", With(8021));
            var b = await pc.Board();
            var what = silent ? "клиент о невидимой молчит" : "невидимая страница занимает место";
            if (!silent) Check($"{what}: слотов столько, сколько клиент даст", b.Slots.Length == 3, b.Slots.Length);
            b.Place(b.Reserve[0].Id, b.Slots.Length - 1);
            var sent = await b.SaveAsync();
            if (silent)
            {
                Check($"{what}: отказ не оставляет «Сохранить расположение» висеть", sent != Sent.Ok && !b.Dirty, $"{sent}, {b.Dirty}");
                Check($"{what}: пустого слота, куда ничего не встаёт, больше нет", b.Slots.Length == 3, b.Slots.Length);
                Check($"{what}: страница в запасе", Spare(b) == "ASHEEE" && Names(Loadouts.Reserve) == "ASHEEE", Spare(b));
                if (b.Reserve.Count == 1) b.Place(b.Reserve[0].Id, 2);
                sent = await b.SaveAsync();
            }
            Check($"{what}: сохраняется", sent == Sent.Ok && perks.Names == "Раз,Два,ASHEEE" && Spare(b) == "Три", $"{sent}: {perks.Names}; {Spare(b)}");
        }
    }

    /// 02.01, 12:37: клиент до входа показал пустой аккаунт с 25 местами, и мы в него писали.
    private static async Task BeforeLogin()
    {
        Clean();
        var perks = Holds(A, 3, ("Моя", 8437));
        perks.LoggedOut = true;
        using var pc = new Pc(perks);
        Loadouts.AddRunes("Запасная", With(8021));
        var b = await pc.Board();
        Check("до входа в аккаунт — как будто клиент не ответил", !b.Online && b.Slots.Length == 0, b.Slots.Length);
        if (b.Online) { b.Place(b.Reserve[0].Id, 0); await b.SaveAsync(); }
        await RunesImporter.ApplyRunesAsync(pc.Http, With(8010), Shen, "Шен", None);
        await RuneSlots.EnableAsync(pc.Http, 100, None);
        Check("и ни одной записи", perks.Writes == 0, perks.Writes);
        perks.LoggedOut = false;
        perks.NotReady = true;
        b = await pc.Board();
        Check("вошли, а настройки грузятся — тоже ждём", !b.Online);
        RuneSlots.NotReadyFor = TimeSpan.Zero;
        await Task.Delay(20);
        Check("но не вечно", (await pc.Board()).Online);
        RuneSlots.NotReadyFor = TimeSpan.FromSeconds(20);
        perks.NotReady = false;

        // Окно открыто на одном аккаунте, а в клиенте уже другой — с такими же страницами.
        b = await pc.Board();
        b.Place(b.Reserve[0].Id, 1);
        var other = Holds(B, 3, ("Моя", 8437));
        pc.Now = other;
        Check("аккаунт сменился под окном — не пишем", await b.SaveAsync() == Sent.Changed && other.Writes == 0 && b.Account == B, other.Writes);
        var sent = await RunesImporter.ApplyRunesAsync(pc.Http, With(8010), Shen, "Шен", None);
        var (had, writes) = (perks.Names, perks.Writes);
        pc.Now = perks;
        await RunesImporter.UndoRunesAsync(pc.Http, sent.Back!, None);
        Check("«Вернуть» на другом аккаунте ничего не трогает", perks.Names == had && perks.Writes == writes, perks.Names);
    }

    /// loadouts.json владельца после отказа 02.01: восемь копий основных и одна двойная.
    private static async Task OwnersData()
    {
        Clean();
        (string, int)[] main = [("SONA", 8214), ("Jinx baza", 8008), ("Jinx def", 8021), ("Taric", 8465), ("Shen/Poppy", 8437),
            ("Zilian", 8360), ("Miss Fortune", 8369), ("ASHEEE", 8010)];
        var perks = Holds(A, 9, main);
        perks.Add("Miss Fortune - First Strike - Counterplay", With(8351));
        foreach (var n in new[] { "Jinx baza", "Jinx def", "Taric", "Shen/Poppy", "Zilian", "Miss Fortune" })
            Loadouts.AddRunes(n, With(main.First(m => m.Item1 == n).Item2));
        Loadouts.AddRunes("Hwei ADC", With(8229));
        foreach (var n in new[] { "Jinx baza", "SONA", "ASHEEE" }) Loadouts.AddRunes(n, With(main.First(m => m.Item1 == n).Item2));
        using var pc = new Pc(perks);
        var b = await pc.Board();
        Check("данные владельца: в слотах девять, в запасе одна Hwei ADC", b.Slots.Count(p => p is not null) == 9 && Spare(b) == "Hwei ADC", Spare(b));
        var disk = Loadouts.Parse(File.ReadAllText(Path.Combine(AppPaths.Root, "loadouts.json")));
        Check("и на диске дублей не осталось, а основные — в снимке аккаунта", Names(disk.Runes) == "Hwei ADC" && disk.Accounts[A].Slots.Count == 8, Names(disk.Runes));
    }

    /// Слова владельца: «возвращаюсь — его основные в слотах, его запасные в запасе».
    private static async Task ThereAndBack()
    {
        Clean();
        var (a, b) = (Holds(A, 3, ("А1", 8437), ("А2", 8439)), Holds(B, 2, ("Б1", 8465), ("Б2", 8021)));
        using var pc = new Pc(a);
        var board = await pc.Board(a);
        Loadouts.AddRunes("А запас", With(8010));
        board = await pc.Board(b);
        Check("другой аккаунт: в слотах его, в запасе всё с прежнего", Names(board.Slots) == "Б1,Б2" && Spare(board) == "А запас,А1,А2", $"{Names(board.Slots)}; {Spare(board)}");
        Loadouts.AddRunes("Б запас", With(8112));
        board = await pc.Board(a);
        Check("вернулись: свои в слотах, в запасе своя запасная и всё с другого", Names(board.Slots) == "А1,А2,—" && Spare(board) == "А запас,Б запас,Б1,Б2", $"{Names(board.Slots)}; {Spare(board)}");
        Check("каждая помнит свой аккаунт", board.Reserve.All(p => p.Account == (p.Name[0] == 'А' ? A : B)) && board.Slots.OfType<Loadouts.SavedRunes>().All(p => p.Account == A));
        Check("и ни одной записи в клиент", a.Writes + b.Writes == 0, a.Writes + b.Writes);

        board.Place(board.Reserve.First(p => p.Name == "Б1").Id, 2);
        Check("основную другого — в свой слот", await board.SaveAsync() == Sent.Ok && a.Names == "А1,А2,Б1" && Spare(board) == "А запас,Б запас,Б2", $"{a.Names}; {Spare(board)}");
        board.Place(board.Reserve.First(p => p.Name == "Б запас").Id, 0);
        await board.SaveAsync();
        Check("вытесненная — в запасе, один раз", Spare(board) == "А запас,А1,Б2" && a.Names == "Б запас,А2,Б1", Spare(board));
        board = await pc.Board(b);
        Check("у другого всё по-прежнему", Names(board.Slots) == "Б1,Б2" && b.Writes == 0 && Spare(board) == "А запас,А1,А2,Б запас", Spare(board));

        // Отказ клиента 02.01 оставлял в запасе копии основных.
        var broken = await pc.Board(a);
        broken.Swap(0, 1);
        a.Broken = true;
        Check("клиент отказал", await broken.SaveAsync() == Sent.Refused && broken.Dirty);
        a.Broken = false;
        board = await pc.Board(a);
        Check("отказ не оставил копий", Spare(board) == "А запас,А1,Б2", Spare(board));
        Loadouts.Reload();
        Check("после перезапуска программы то же", Names(Loadouts.Reserve.OrderBy(p => p.Name)) == "А запас,А1,Б2", Names(Loadouts.Reserve));

        // Сразу после входа клиент отдаёт ни одной страницы: это ещё не «всё удалили».
        pc.Now = new FakePerks(3) { Puuid = A };
        await pc.Board();
        board = await pc.Board(b);
        Check("пустой ответ не стирает известных страниц", Spare(board) == "А запас,А1,А2,Б запас", Spare(board));
        board = await pc.Board(a);
        for (var i = 0; i < 3; i++) board.ToReserve(i);
        await board.SaveAsync();
        Check("а если слоты освободили сами — они пустые", a.Names == "" && Spare(board) == "А запас,А1,А2,Б запас,Б1,Б2", $"{a.Names}; {Spare(board)}");
    }

    /// Основная другого аккаунта в запасе: удалить, вернуть, поправить.
    private static async Task Strangers()
    {
        Clean();
        var (a, b) = (Holds(A, 2, ("А1", 8437)), Holds(B, 2, ("Б1", 8465), ("Б2", 8021)));
        using var pc = new Pc(b);
        await pc.Board(b);
        var board = await pc.Board(a);
        var gone = board.Reserve.First(p => p.Name == "Б1");
        board.Delete(gone.Id);
        Check("удалили чужую основную — из запаса ушла", Spare(board) == "Б2" && Names(Loadouts.Reserve) == "Б2", Spare(board));
        await pc.Board(b);
        board = await pc.Board(a);
        Check("и не возвращается, когда на том аккаунте побывали", Spare(board) == "Б2" && b.Names == "Б1,Б2", Spare(board));
        Loadouts.Keep([gone]);
        board.Refresh();
        Check("«Вернуть» возвращает", Spare(board) == "Б1,Б2", Spare(board));
        board.Update(Loadouts.SavedRunes.From("Б2 моя", With(8010), board.Reserve.First(p => p.Name == "Б2").Id));
        Check("поправили — в запасе правленая вместо прежней", Spare(board) == "Б1,Б2 моя", Spare(board));
        board = await pc.Board(b);
        Check("а в клиенте того аккаунта прежняя", Names(board.Slots) == "Б1,Б2" && b.Writes == 0 && Spare(board) == "А1,Б2 моя", $"{Names(board.Slots)}; {Spare(board)}");

        Clean();
        for (var i = 0; i < 2; i++) Loadouts.AddRunes("Двойная", With(8112));
        Loadouts.AddRunes("Другое имя", With(8112));
        board = await pc.Board(a);
        Check("две одинаковые показаны одной, под другим именем — другая", Spare(board) == "Двойная,Другое имя", Spare(board));
        board.Delete(board.Reserve.First(p => p.Name == "Двойная").Id);
        Check("удалили — вторая не всплыла", Spare(board) == "Другое имя" && Names(Loadouts.Reserve) == "Другое имя", Names(Loadouts.Reserve));
    }

    /// Запас на 50 — и в клиенте всё равно не больше, чем даёт аккаунт.
    private static async Task Fifty()
    {
        Clean();
        var perks = Holds(A, 3, ("А1", 8437));
        using var pc = new Pc(perks);
        for (var i = 0; i < 50; i++) Loadouts.AddRunes($"З{i}", With(8021));
        var b = await pc.Board();
        Check("пятьдесят в запасе, пятьдесят первая не берётся", b.Reserve.Count == 50 && b.ReserveFull && !Loadouts.AddRunes("Лишняя", With(8010)), b.Reserve.Count);
        b.Place(b.Reserve[0].Id, 1);
        b.Place(b.Reserve[0].Id, 2);
        b.Place(b.Reserve[0].Id, 3);
        Check("слотов три — в клиенте три", await b.SaveAsync() == Sent.Ok && perks.Mine.Count() == 3 && perks.Most <= 3 && perks.Refused == 0, perks.Names);
    }

    /// Клиент принял часть: принятое — его страницы, остальное в запасе.
    private static async Task Landed()
    {
        Clean();
        var perks = Holds(A, 3, ("А1", 8437));
        using var pc = new Pc(perks);
        Loadouts.AddRunes("Встанет", With(8021));
        Loadouts.AddRunes("Не встанет", With(8010));
        perks.Refuse = "8010";
        var b = await pc.Board();
        b.Place(b.Reserve[0].Id, 1);
        b.Place(b.Reserve[0].Id, 2);
        Check("одну клиент не взял", await b.SaveAsync() == Sent.Refused && perks.Names == "А1,Встанет" && b.Dirty, perks.Names);
        Check("в запасе на диске — только она", Names(Loadouts.Reserve) == "Не встанет" && Loadouts.Parse(File.ReadAllText(Path.Combine(AppPaths.Root, "loadouts.json"))).Runes is [{ Name: "Не встанет" }], Names(Loadouts.Reserve));
        perks.Refuse = null;
        Check("нажали ещё раз — встала", await b.SaveAsync() == Sent.Ok && perks.Names == "А1,Встанет,Не встанет" && b.Reserve.Count == 0, perks.Names);
    }

    /// Файл прежней программы и слияние с ней.
    private static void Files()
    {
        string Here() => File.ReadAllText(Path.Combine(AppPaths.Root, "loadouts.json"));
        Clean();
        Loadouts.AddRunes("В запасе", With(8437));
        var old = System.Text.Json.Nodes.JsonNode.Parse(Here())!.AsObject();
        System.Text.Json.Nodes.JsonObject Page(string id, string name, int key) => System.Text.Json.JsonSerializer.SerializeToNode(new
        { Id = id, Name = name, Primary = 8400, Sub = 8300, Perks = new[] { key, 8446, 8429, 8451 }, Secondary = new[] { 8306, 8345 }, Shards = new[] { 5008, 5008, 5001 }, At = 1000L })!.AsObject();
        old["Slots"] = new System.Text.Json.Nodes.JsonArray(Page("s1", "В запасе", 8437), Page("s2", "Только в слотах", 8021));
        (old["SlotsAt"], old["SlotsRev"]) = (2000L, "r");
        old["Accounts"] = new System.Text.Json.Nodes.JsonObject { [A] = new System.Text.Json.Nodes.JsonObject { ["Seen"] = "r", ["Layout"] = "x", ["At"] = 2000L } };
        var was = old.ToJsonString();
        File.WriteAllText(Path.Combine(AppPaths.Root, "loadouts.json"), was);
        Loadouts.Reload();
        Check("прежняя общая расстановка — в запасе, без повторов и без хозяина", Names(Loadouts.Reserve) == "В запасе,Только в слотах" && Loadouts.Reserve.All(p => p.Account is null), Names(Loadouts.Reserve));

        Loadouts.SeeSlots(new ClientSlots(2, [new ClientPage(1, "Основная", With(8010), true)], A));
        var mine = Here();
        var (body, clash) = Loadouts.Merge(mine, was);
        Check("файл прежней программы снимок слотов не стирает и текст не меняет", !clash && body == mine);
        var back = Loadouts.Parse(Loadouts.Merge(was, mine).Body);
        Check("и в обратную сторону снимок доезжает", back.Accounts[A].Slots is [{ Name: "Основная", Account: A }] && back.Runes.Count == 2, back.Runes.Count);
        Check("слияние сходится: второй проход ничего не меняет", Loadouts.Merge(body, Loadouts.Merge(was, mine).Body).Body == body);

        Clean();
        Loadouts.SeeSlots(new ClientSlots(2, [new ClientPage(1, "Новичок", With(8010), true)], B));
        (body, clash) = Loadouts.Merge(Here(), mine);
        back = Loadouts.Parse(body);
        Check("на новом компьютере только снимок слотов — чужое берём без вопроса, снимок цел", !clash && back.Accounts.Count == 2 && back.Accounts[B].Slots.Count == 1 && back.Runes.Count == 2);
        Clean();
    }
}
