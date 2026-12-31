using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Counterplay;

namespace Counterplay.Tests;

// Хранение, слоты клиента, другой аккаунт, другой компьютер, набор предметов, подбор заклинаний.
internal static partial class Program
{
    private const string Perks = "/lol-perks/v1/pages";

    /// Страницы рун, как их ведёт клиент: сверх положенного не заводит.
    private sealed class FakePerks(int owned)
    {
        public readonly List<JsonObject> Pages = [];
        public int Most, Refused;
        private int _next = 100;
        public bool Broken;   // клиент не принимает записи
        public string? Refuse;   // не примет новую страницу с такой руной
        public bool RefuseOnce;   // откажет одной новой странице

        public void Add(string name, RunePage p, bool current = false, bool riot = false) => Pages.Add(new JsonObject
        {
            ["id"] = _next++, ["name"] = name, ["isDeletable"] = !riot, ["current"] = current,
            ["primaryStyleId"] = p.Primary, ["subStyleId"] = p.Sub,
            ["selectedPerkIds"] = new JsonArray([.. p.Perks.Concat(p.Secondary).Concat(p.Shards).Select(x => (JsonNode)x)]),
        });

        public IEnumerable<JsonObject> Mine => Pages.Where(p => (bool)p["isDeletable"]!);
        public string Names => string.Join(",", Mine.Select(p => (string)p["name"]!));

        public (int, string)? Answer(string method, string path, string body)
        {
            lock (Pages)
            {
                if (path == "/lol-perks/v1/inventory") return (200, $"{{\"ownedPageCount\":{owned}}}");
                if (path == Perks && method == "GET") return (200, new JsonArray([.. Pages.Select(p => p.DeepClone())]).ToJsonString());
                if (!path.StartsWith("/lol-perks/v1/") || method == "GET") return null;
                if (Broken) return (500, "{}");
                if (path == "/lol-perks/v1/currentpage") { Turn(int.Parse(body)); return (201, ""); }
                if (method == "POST")
                {
                    if (RefuseOnce) { RefuseOnce = false; return (400, "{}"); }
                    if (Refuse is not null && body.Contains(Refuse)) return (400, "{}");
                    if (Mine.Count() >= owned) { Refused++; return (400, """{"message":"Max pages reached"}"""); }
                    var p = JsonNode.Parse(body)!.AsObject();
                    (p["id"], p["isDeletable"]) = (_next++, true);
                    Pages.Add(p);
                    if ((bool)p["current"]!) Turn((int)p["id"]!);
                    Most = Math.Max(Most, Mine.Count());
                    return (200, p.ToJsonString());
                }
                var i = Pages.FindIndex(p => path == $"{Perks}/{p["id"]}");
                if (i < 0) return (404, "{}");
                if (method == "DELETE") { Pages.RemoveAt(i); return (204, ""); }
                var q = JsonNode.Parse(body)!.AsObject();
                (q["id"], q["isDeletable"]) = ((int)Pages[i]["id"]!, true);
                Pages[i] = q;
                return (201, "");
            }
        }

        private void Turn(int id) { foreach (var p in Pages) p["current"] = (int)p["id"]! == id; }
    }

    private static RunePage With(int keystone) => Page with { Perks = [keystone, 8446, 8429, 8451] };

    private static void Clean()
    {
        foreach (var f in Directory.GetFiles(AppPaths.Root, "loadouts*")) File.Delete(f);
        Loadouts.Reload();
    }

    private static void Store(string root)
    {
        Console.WriteLine("сохранённое:");
        Clean();
        for (var i = 0; i < Loadouts.MaxReserve; i++) Loadouts.AddRunes($"Страница {i}", Page with { Shards = [5008, 5008, 5001 + i] });
        Check("двадцать страниц помещаются, двадцать первая — нет",
              Loadouts.Reserve.Count == 20 && !Loadouts.AddRunes("Лишняя", With(8439)) && Loadouts.Reserve.Count == 20);
        Loadouts.SaveItems(Items(Shen, "Танк", 3068));
        Loadouts.SaveItems(Items(Shen, "Против магов", 3065));
        Loadouts.SaveItems(Items(Braum, "Щит", 3190));
        Loadouts.Reload();
        Check("после перезапуска на месте, у каждого чемпиона свои предметы",
              Loadouts.Reserve.Count == 20 && Loadouts.ItemsFor(Shen).Count == 2 && Loadouts.ItemsFor(Braum).Count == 1);
        Check("выбрана та, что правили последней", Loadouts.SelectedFor(Shen)?.Name == "Против магов");
        var file = Path.Combine(root, "loadouts.json");
        File.WriteAllText(file, "{битый");
        Loadouts.Reload();
        Check("битый файл — пусто, копия осталась", Loadouts.Reserve.Count == 0 && File.Exists(file + ".broken"));
        Clean();
    }

    private static Loadouts.ItemPage Items(int champ, string name, params int[] ids) => new()
    { Champ = champ, Name = name, Sections = [new() { Name = "Кор", Items = [.. ids.Select(i => new Loadouts.ItemCount { Id = i })] }] };

    private static SlotsClient Client(LcuHttpClient http) => new(
        () => RuneSlots.ReadAsync(http, CancellationToken.None),
        (seen, want) => RuneSlots.WriteAsync(http, seen, want, CancellationToken.None),
        id => RuneSlots.EnableAsync(http, id, CancellationToken.None));

    private static async Task Slots()
    {
        Console.WriteLine("слоты аккаунта:");
        Clean();
        var perks = new FakePerks(3);
        perks.Add("Riot", With(8010), riot: true);
        perks.Add("Первая", With(8437), current: true);
        perks.Add("Вторая", With(8439));
        using var fake = new FakeLcu(Me, "me", []) { Live = perks.Answer };
        using var http = new LcuHttpClient(fake.Credentials, TimeSpan.FromSeconds(5));
        Loadouts.AddRunes("Из запаса", With(8465));

        var board = new SlotBoard(Client(http));
        await board.ReadAsync();
        Check("слотов ровно сколько даёт аккаунт, страницы Riot не в счёт",
              board.Slots.Length == 3 && board.Slots[0]?.Name == "Первая" && board.Slots[2] is null && board.Current == 0);
        board.Place(board.Reserve[0].Id, 1);
        Check("страница встала в слот, прежняя ушла в запас",
              board.Slots[1]?.Name == "Из запаса" && board.Reserve is [{ Name: "Вторая" }] && board.Dirty);
        Check("до «Сохранить» клиент не тронут", perks.Names == "Первая,Вторая", perks.Names);
        Check("сохранилось", await board.SaveAsync(Me) == Sent.Ok && perks.Names == "Первая,Из запаса", perks.Names);
        Check("вытесненная — в запасе на диске", Loadouts.Reserve is [{ Name: "Вторая" }], Loadouts.Reserve.Count);
        board.Swap(0, 1);
        await board.SaveAsync(Me);
        Check("поменяли слоты местами — включённая осталась включённой",
              perks.Names == "Из запаса,Первая" && (bool)perks.Mine.Last()["current"]!, perks.Names);
        Check("«Включить» включает её же", await board.EnableAsync(0, Me) == Sent.Ok && (bool)perks.Mine.First()["current"]!);
        board.Place(board.Reserve[0].Id, 2);
        await board.SaveAsync(Me);
        Check("свободный слот занят новой", perks.Names == "Из запаса,Первая,Вторая", perks.Names);
        board.ToReserve(0);
        await board.SaveAsync(Me);
        Check("слот освобождён, страница в запасе", perks.Mine.Count() == 2 && Loadouts.Reserve.Any(p => p.Name == "Из запаса"), perks.Names);

        perks.Broken = true;
        var had = perks.Names;
        board.Place(board.Reserve[0].Id, 0);
        Check("клиент отказал — сказали, что не вышло", await board.SaveAsync(Me) == Sent.Refused && perks.Names == had, perks.Names);
        Check("и ни одна страница не пропала", Loadouts.Reserve.Any(p => p.Name == "Из запаса"));
        perks.Broken = false;

        // «Применить руны» при полных слотах.
        while (perks.Mine.Count() < 3) perks.Add($"Доп {perks.Mine.Count()}", With(8010));
        perks.Most = 0;
        await RunesImporter.ApplyRunesAsync(http, With(8021), Shen, "Шен", CancellationToken.None);
        await RunesImporter.ApplyRunesAsync(http, With(8112), Shen, "Шен", CancellationToken.None);
        Check("страниц никогда не больше положенного", perks.Most <= 3 && perks.Mine.Count() == 3, $"{perks.Most}, {perks.Names}");
        Check("вытеснена одна, и она в запасе", perks.Mine.Count(p => ((string)p["name"]!).Contains("Counterplay")) == 1
              && Loadouts.Reserve.Count >= 2, perks.Names);
        Check("клиент ни разу не отказал из-за лимита", perks.Refused == 0, perks.Refused);

        // Запас полон, а слоты заняты страницами игрока: терять их нельзя.
        async Task Full(string what, bool ours)
        {
            foreach (var p in perks.Mine.ToList())
                await http.DeleteAsync($"/lol-perks/v1/pages/{(int)p["id"]!}", CancellationToken.None);
            for (var i = 0; i < (ours ? 2 : 3); i++) perks.Add($"Игрока {i}", Page with { Shards = [5001, ours ? 5002 : 5001, 5001 + i] });
            if (ours) await RunesImporter.ApplyRunesAsync(http, With(8021), Shen, "Шен", CancellationToken.None);
            for (var i = 0; Loadouts.Reserve.Count < Loadouts.MaxReserve; i++) Loadouts.AddRunes($"Своя {i}", Page with { Shards = [5008, 5001, 5001 + i] });
            var names = perks.Names;
            var got = (await RunesImporter.ApplyRunesAsync(http, With(8465), Shen, "Шен", CancellationToken.None)).Result;
            if (ours)
                Check(what, got == Sent.Ok && perks.Names.Contains("Игрока 0") && perks.Names.Contains("Игрока 1"), $"{got}: {perks.Names}");
            else
                Check(what, got == Sent.ReserveFull && perks.Names == names && Loadouts.Reserve.Count == 20, $"{got}: {names} → {perks.Names}");
        }
        await Full("запас полон — не применяем, все страницы игрока в слотах", ours: false);
        Loadouts.SetReserve([.. Loadouts.Reserve.Skip(1)]);
        Check("удалили одну — применяется, вытесненная в запасе",
              (await RunesImporter.ApplyRunesAsync(http, With(8465), Shen, "Шен", CancellationToken.None)).Result == Sent.Ok
              && Loadouts.Reserve.Count == 20 && Loadouts.Reserve.Any(p => p.Name.StartsWith("Игрока")), perks.Names);
        await Full("слот занят нашей прошлой — полный запас не мешает", ours: true);
        var stood = perks.Names;
        perks.RefuseOnce = true;
        var late = (await RunesImporter.ApplyRunesAsync(http, With(8010), Shen, "Шен", CancellationToken.None)).Result;
        Check("клиент отказал, когда наша прошлая уже убрана, — она возвращается, страницы игрока целы",
              late == Sent.ReserveFull && perks.Names == stood, $"{late}: {stood} → {perks.Names}");

        // Аккаунт с двумя слотами получает расстановку из трёх.
        var none = new SlotBoard((SlotsClient?)null);
        await none.ReadAsync();
        Check("клиента нет — слотов нет, запас виден", !none.Online && none.Slots.Length == 0 && none.Reserve.Count > 0);
    }

    private static async Task Accounts()
    {
        Console.WriteLine("другой аккаунт:");
        Clean();
        async Task<(SlotBoard, FakePerks, FakeLcu, LcuHttpClient)> Login(int owned, params (string, int)[] pages)
        {
            var perks = new FakePerks(owned);
            foreach (var (n, k) in pages) perks.Add(n, With(k));
            var fake = new FakeLcu(Me, "me", []) { Live = perks.Answer };
            var http = new LcuHttpClient(fake.Credentials, TimeSpan.FromSeconds(5));
            var b = new SlotBoard(Client(http));
            await b.ReadAsync();
            return (b, perks, fake, http);
        }
        var (a, _, f1, h1) = await Login(3, ("Танк", 8437), ("Маг", 8112));
        a.Swap(0, 1);
        await a.SaveAsync("TEST-a");

        var (b, pb, f2, h2) = await Login(2);
        Check("на пустом аккаунте расстановка берётся молча", b.SyncFor("TEST-b") == Loadouts.SlotSync.Take);
        b.FollowArrangement();
        await b.SaveAsync("TEST-b", bySync: true);
        Check("и встаёт в слоты", pb.Names == "Маг,Танк", pb.Names);
        Check("второй раз не спрашиваем", b.SyncFor("TEST-b") == Loadouts.SlotSync.Nothing);

        var (c, pc, f3, h3) = await Login(2, ("Чужая", 8021), ("Своя", 8439));
        Check("на аккаунте другие страницы — спросить", c.SyncFor("TEST-c") == Loadouts.SlotSync.Ask);
        c.TakeArrangement(replace: false);
        await c.SaveAsync("TEST-c", bySync: true);
        Check("«добавить»: здешние на местах, лишние в запасе, слотов два",
              pc.Names == "Чужая,Своя" && Loadouts.Reserve.Count == 2 && pc.Most <= 2, $"{pc.Names}; {Loadouts.Reserve.Count}");

        var (d, pd, f4, h4) = await Login(2, ("Чужая", 8021), ("Своя", 8439));
        d.TakeArrangement(replace: true);
        await d.SaveAsync("TEST-d", bySync: true);
        Check("«заменить»: в слотах мои, прежние — в копии",
              pd.Names == "Маг,Танк" && File.ReadAllText(Path.Combine(AppPaths.Root, "loadouts.json.before-replace")).Contains("8439"), pd.Names);
        foreach (var x in new IDisposable[] { h1, h2, h3, h4, f1, f2, f3, f4 }) x.Dispose();
    }

    private static void Computers()
    {
        Console.WriteLine("другой компьютер:");
        string File1() => File.ReadAllText(Path.Combine(AppPaths.Root, "loadouts.json"));
        Clean();
        Loadouts.AddRunes("Общая", Page);
        Loadouts.SaveItems(Items(Shen, "Танк", 3068));
        var common = File1();
        Loadouts.AddRunes("Здешняя", With(8439));
        var mine = File1();
        File.WriteAllText(Path.Combine(AppPaths.Root, "loadouts.json"), common);
        Loadouts.Reload();
        Loadouts.AddRunes("Тамошняя", With(8465));
        Loadouts.RemoveItems(Loadouts.ItemsFor(Shen)[0].Id);
        var theirs = File1();
        var (body, conflict) = Loadouts.Merge(mine, theirs);
        var got = Loadouts.Parse(body);
        Check("одно хозяйство сливается молча: новое с обеих сторон, удалённое не воскресает",
              !conflict && got.Runes.Count == 3 && got.Items.Count == 0, $"{conflict}, {got.Runes.Count}, {got.Items.Count}");
        Check("нового нет — текст тот же", Loadouts.Merge(body, theirs).Body == body);

        Clean();
        Loadouts.AddRunes("Чужое хозяйство", With(8112));
        Loadouts.SaveItems(Items(Shen, "Своё", 3065));
        var other = File1();
        Check("собирали порознь — решает игрок", Loadouts.Merge(other, mine).Conflict);
        Loadouts.Hold(mine);
        Check("«добавить» — оба набора", Loadouts.Accept(replace: false) && Loadouts.Reserve.Count == 3
              && Loadouts.ItemsFor(Shen).Count == 2 && !Loadouts.HasIncoming, Loadouts.Reserve.Count);
        Check("после ответа компьютеры сливаются молча", !Loadouts.Merge(File1(), mine).Conflict);
        Loadouts.Hold(other);
        Check("«заменить» — только пришедший, прежний в копии", Loadouts.Accept(replace: true)
              && Loadouts.Reserve is [{ Name: "Чужое хозяйство" }]
              && File.Exists(Path.Combine(AppPaths.Root, "loadouts.json.before-replace")));
        Clean();
    }

    private static async Task Items()
    {
        Console.WriteLine("страница предметов в клиент:");
        using var fake = new FakeLcu(Me, "me", []);
        using var http = new LcuHttpClient(fake.Credentials, TimeSpan.FromSeconds(5));
        fake.Fixed["/lol-summoner/v1/current-summoner"] = (200, """{"summonerId":77,"puuid":"TEST-me","accountId":5}""");
        const string sets = "/lol-item-sets/v1/item-sets/77/sets";
        fake.Fixed[sets] = (200, """{"accountId":5,"timestamp":1,"itemSets":[{"uid":"x","title":"Набор игрока","blocks":[]}]}""");
        var page = Items(Shen, "Против магов", 3065);
        page.Sections[0].Items.Add(new() { Id = 2003, Count = 2 });
        page.Sections.Add(new() { Name = "Пусто" });
        var ok = await RunesImporter.ExportItemPageAsync(http, page, "Шен", CancellationToken.None) == Sent.Ok;
        var body = fake.Bodies.GetValueOrDefault($"PUT {sets}") ?? "{}";
        using var d = JsonDocument.Parse(body);
        var all = d.RootElement.TryGetProperty("itemSets", out var s) ? s.EnumerateArray().ToList() : [];
        Check("набор игрока цел, наш добавлен", ok && all.Count == 2 && all.Any(x => x.GetProperty("title").GetString() == "Набор игрока"), body);
        var ours = all.FirstOrDefault(x => x.GetProperty("title").GetString()?.Contains("Против магов") == true);
        Check("название, раздел и количество — как у игрока; пустой раздел не едет",
              ours.ValueKind == JsonValueKind.Object && ours.GetProperty("blocks").GetArrayLength() == 1
              && ours.GetProperty("blocks")[0].GetProperty("type").GetString() == "Кор"
              && ours.GetProperty("blocks")[0].GetProperty("items")[1].GetProperty("count").GetInt32() == 2, body);
        // Наборы не прочитались — не пишем: PUT кладёт список целиком и стёр бы
        // всё, что игрок собрал сам.
        foreach (var (code, answer, what) in new[]
                 { (500, "{}", "клиент ответил 500"), (200, "{}", "в ответе нет списка"), (200, "[]", "ответ не тот") })
        {
            fake.Fixed[sets] = (code, answer);
            fake.Bodies.Remove($"PUT {sets}", out _);
            var sent = await RunesImporter.ExportItemPageAsync(http, page, "Шен", CancellationToken.None);
            Check($"{what} — наборы игрока не трогаем", sent == Sent.SetsUnread && !fake.Bodies.ContainsKey($"PUT {sets}"));
        }
        Check("пустую страницу не отправляем",
              await RunesImporter.ExportItemPageAsync(http, ItemPagesWindow.Blank(Shen, "Пусто"), "Шен", CancellationToken.None) == Sent.Refused);
    }

    private static void Advice()
    {
        Console.WriteLine("заклинания:");
        SpellPair[] pairs = [new(4, 12, 6000, 51.0), new(4, 14, 2500, 52.5), new(4, 3, 900, 50.1), new(4, 6, 400, 49), new(4, 21, 40, 63.0)];
        var best = SpellAdvisor.Best(pairs);
        Check("три пары — по частоте, а не по винрейту: редкая с 63% не показана",
              best.Select(p => p.B).SequenceEqual([12, 14, 3]), string.Join(",", best.Select(p => p.B)));
        Check("почти поровну — решает винрейт",
              SpellAdvisor.Best([new(4, 14, 4400, 49.0), new(4, 7, 3800, 51.5)])[0].B == 7);

        int[] foes = [89, 22, 111, 54, 61];   // Леона, Эш, Наутилус, Мальфит, Орианна
        var a = SpellAdvisor.Pick(Versus(3.0), foes);
        Check("против пятерых берут Очищение — его и советуем, врагов называем",
              a is { A: 1, B: 4, Foes.Count: 3 } && a.Foes.All(foes.Contains), a);
        Check("против них берут как обычно — ходовая пара, называть некого",
              SpellAdvisor.Pick(Versus(1.0), foes) is { A: 4, B: 21, Foes.Count: 0 });
        Check("по одному врагу игр мало — пары нет", SpellAdvisor.Pick(Versus(3.0), [89, 22, 111, 54, 999]) is null);
        Check("врагов не пять — пары нет", SpellAdvisor.Pick(Versus(3.0), [89, 22, 111, 54]) is null);
        Check("базы ещё нет — пары нет", SpellAdvisor.Pick(null, foes) is null);
        const string file = """{"spellVs":{"base":[{"spells":[4,21],"share":0.8,"wr":50.1},{"spells":[1,4],"share":0.1,"wr":49}],"foes":{"89":[0.8,4.1]}}}""";
        using var d = JsonDocument.Parse(file);
        using var old = JsonDocument.Parse("{}");
        Check("раздел из файла читается, в прежнем файле его нет — не падаем",
              SpellVs.Parse(d.RootElement) is { Base: [_, { A: 1, B: 4, Share: 0.1 }], Foes: var f } && f[89][1] == 4.1
              && SpellVs.Parse(old.RootElement) is null);
    }

    /// Барьер 80%, Очищение 10%; против каждого врага Очищение — в lift раз чаще.
    private static SpellVs Versus(double lift)
    {
        int[] foes = [89, 22, 111, 54, 61, 122, 254, 51];
        return new([new(4, 21, 0.8, 50), new(1, 4, 0.1, 50)], foes.ToDictionary(x => x, _ => (IReadOnlyList<double>)[1.0, lift]));
    }
}
