using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Counterplay;

namespace Counterplay.Tests;

// Данные тех, кто переходил между аккаунтами на 1.4.8–1.5.0. Файлы в Old/ записал
// сам код 1.5.0 (хранение во всех трёх версиях одно и то же): что лежало в
// loadouts.json и что стояло у каждого аккаунта в клиенте.
internal static partial class Program
{
    private const string C = "TEST-acc-c";

    private static string Disk { get => File.ReadAllText(Path.Combine(AppPaths.Root, "loadouts.json")); set => File.WriteAllText(Path.Combine(AppPaths.Root, "loadouts.json"), value); }

    private static async Task OldData()
    {
        Console.WriteLine("данные 1.4.8–1.5.0:");
        foreach (var (file, what) in new[] { ("replaced", "взял страницы другого аккаунта вместо своих"), ("added", "добавил их к своим"),
            ("refused", "отказы «Max pages reached», копии в запасе"), ("full", "запас 20 из 20"), ("four", "четыре аккаунта"),
            ("ghost", "запись в пустой аккаунт на 25 мест"), ("edited", "страницу поправили") }) await AnyOrder(file, what);
        await RoomForAll();
        Broken();
        SameNumber();
        OldComputer();
        Clean();
    }

    private static IEnumerable<List<T>> Orders<T>(List<T> of) => of.Count == 0 ? [[]]
        : of.SelectMany(x => Orders(of.Where(y => !Equals(x, y)).ToList()).Select(rest => (List<T>)[x, .. rest]));

    /// В каком бы порядке и на скольких бы аккаунтах игрок ни побывал: всё сохранённое
    /// видно, ничто не двоится, в клиент не записано ни разу.
    private static async Task AnyOrder(string file, string what)
    {
        var old = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Old", file + ".json")))!;
        var clients = old["Clients"]!.AsArray().Select(c => ((string)c!["Id"]!, (int)c["Owned"]!,
            c["Pages"]!.AsArray().Select(p => ((string)p!["Name"]!, (int)p["Key"]!)).ToArray())).ToList();
        var was = JsonSerializer.Deserialize<Loadouts.Store>(old["File"]!.ToJsonString())!;
        var all = was.Runes.Concat(was.Slots).Select(Loadouts.Key).ToHashSet();
        string? bad = null;
        foreach (var order in Orders(Enumerable.Range(0, clients.Count).ToList()))
        {
            Clean();
            Disk = old["File"]!.ToJsonString();
            Loadouts.Reload();
            var perks = clients.Select(c => Holds(c.Item1, c.Item2, c.Item3)).ToList();
            using var pc = new Pc(perks[0]);
            var must = all.ToHashSet();
            foreach (var at in order.Append(order[0]))
            {
                var b = await pc.Board(perks[at]);
                var slots = b.Slots.OfType<Loadouts.SavedRunes>().Select(Loadouts.Key).ToList();
                must.UnionWith(slots);
                void See(string when)
                {
                    var reserve = Loadouts.Reserve.Select(Loadouts.Key).ToList();
                    var lost = must.Except(slots).Except(reserve).ToList();
                    if (lost.Count > 0) bad ??= $"{when} {clients[at].Item1}: пропало {string.Join(" ", lost.Select(l => l.Split('|')[1]))}";
                    if (reserve.Count != reserve.Distinct().Count() || reserve.Intersect(slots).Any()) bad ??= $"{when} {clients[at].Item1}: дубли, {Names(Loadouts.Reserve)}";
                }
                See("вошли в");
                if (b.ReserveFull) bad ??= $"{clients[at].Item1}: запас полон, {b.Reserve.Count}";
                Loadouts.Reload();
                See("перезапуск на");
            }
            if (perks.Sum(p => p.Writes) is var w and > 0) bad ??= $"записей в клиент {w}";
        }
        Check($"{what}: всё цело, дублей нет, в клиент не писали", bad is null, bad);
    }

    /// Чужие основные не съедают место в запасе: «Применить руны» просило бы освободить
    /// его из-за страниц, которых игрок туда не клал.
    private static async Task RoomForAll()
    {
        Clean();
        var main = Holds(A, 2, ("А1", 8437), ("А2", 8439));
        using var pc = new Pc(main);
        for (var i = 0; i < 20; i++) Loadouts.AddRunes($"З{i}", With(8229));
        foreach (var (id, l) in new[] { (B, "Б"), (C, "В") })
            await pc.Board(Holds(id, 25, [.. Enumerable.Range(0, 20).Select(i => ($"{l}{i}", 8360))]));
        var b = await pc.Board(main);
        Check("три аккаунта и двадцать запасных: видно всё, место ещё есть", b.Reserve.Count == 60 && !b.ReserveFull, $"{b.Reserve.Count}, полон {b.ReserveFull}");
        var sent = await RunesImporter.ApplyRunesAsync(pc.Http, With(8010), Shen, "Шен", None);
        Check("«Применить руны» места не просит, вытесненная — в запасе", sent.Result == Sent.Ok && Loadouts.Reserve.Any(p => p.Name == "А2"), sent.Result);
        if (sent.Result != Sent.Ok) return;
        b = await pc.Board(main);
        b.Place(b.Reserve.First(p => p.Name == "А2").Id, 0);
        Check("и «Сохранить расположение» работает", await b.SaveAsync() == Sent.Ok && Loadouts.Reserve.Any(p => p.Name == "А1") && Loadouts.Reserve.Count(p => p.Name[0] != 'А') == 60, Names(Loadouts.Reserve));
    }

    /// Окно: основные другого аккаунта видны и посчитаны отдельно, а освобождать место
    /// ими не предлагают.
    private static void OthersInWindow(OverlayWindow w, string? shots)
    {
        Loadouts.AddRunes("Моя запасная", With(8112));
        Loadouts.SeeSlots(new ClientSlots(3, [new ClientPage(1, "Чужая основная", With(8021), true), new ClientPage(2, "Чужая вторая", With(8010), false)], B));
        Loadouts.ForgetClient();
        var o = Runes(w);
        Check("счёт запаса: своё отдельно, с других аккаунтов отдельно", Says(o, Loc.T("own.reserveOthers", 1, 50, 2)) && Says(o, "Чужая основная"));
        Snap(o, shots, "20-others.png");
        o.AskForRoom("?", () => Task.FromResult<RunesSent>(Sent.ReserveFull));
        Pump();
        Check("освободить место — только своими", Says(o, "Моя запасная") && !Says(o, "Чужая основная"));
        o.ForgetRoom();
        o.Close();
        Clean();
        w.RefreshOwnItems();
        Wait(0.6);
    }

    private static JsonObject Old(params (string Id, string Name, int Key)[] runes) => new()
    {
        ["Lineage"] = "one", ["Runes"] = new JsonArray([.. runes.Select(r => OldPage(r.Id, r.Name, r.Key))]),
        ["Slots"] = new JsonArray(), ["SlotsRev"] = "", ["SlotsAt"] = 0L, ["Accounts"] = new JsonObject(), ["Deleted"] = new JsonObject(),
    };

    private static JsonNode OldPage(string id, string name, int key, long at = 1000) => JsonSerializer.SerializeToNode(new
    { Id = id, Name = name, Primary = 8400, Sub = 8300, Perks = new[] { key, 8446, 8429, 8451 }, Secondary = new[] { 8306, 8345 }, Shards = new[] { 5008, 5008, 5001 }, At = at })!;

    private static JsonObject Arranged(JsonObject o, string rev, long at, params (string Id, string Name, int Key)[] slots)
    {
        (o["Slots"], o["SlotsRev"], o["SlotsAt"]) = (new JsonArray([.. slots.Select(r => OldPage(r.Id, r.Name, r.Key))]), rev, at);
        return o;
    }

    private static string Read(string json) => string.Join(",", Loadouts.Parse(json).Runes.Select(r => r.Name).Order());

    /// Неполный файл и файл с мусором: что можно прочесть — прочитано.
    private static void Broken()
    {
        Check("файл без новых и без половины старых полей", Read($$"""{"Runes":[{{OldPage("a", "Одна", 8437).ToJsonString()}}]}""") == "Одна");
        var ghost = Old(("a", "Одна", 8437));
        ghost["Accounts"] = new JsonObject { [A] = new JsonObject { ["Seen"] = "r", ["Layout"] = string.Join(";", Enumerable.Repeat("-", 25)), ["At"] = 5L }, [B] = null };
        ghost["Slots"] = null;
        ghost["Runes"]!.AsArray().Add(null);
        Check("запись на 25 пустых мест, пустая страница и пустой аккаунт не мешают", Read(ghost.ToJsonString()) == "Одна");
        Clean();
        var torn = Old(("a", "Одна", 8437)).ToJsonString()[..^9];
        Disk = torn;
        Loadouts.Reload();
        Loadouts.AddRunes("Новая", With(8010));
        Check("оборванный файл — копия рядом, программа работает", File.ReadAllText(Path.Combine(AppPaths.Root, "loadouts.json.broken")) == torn && Names(Loadouts.Reserve) == "Новая");
    }

    /// Отказ клиента оставлял в запасе страницу под тем же номером, что и в расстановке,
    /// или отметку «убрано» на странице, которая в слоте осталась.
    private static void SameNumber()
    {
        var o = Arranged(Old(("x", "Поправленная", 8010)), "r", 2000, ("x", "Прежняя", 8437), ("y", "Осталась в слоте", 8439));
        o["Deleted"] = new JsonObject { ["y"] = 3000L };
        Clean();
        Disk = o.ToJsonString();
        Loadouts.Reload();
        Check("один номер на две страницы — видны обе, и снятая с запаса тоже", Names(Loadouts.Reserve.OrderBy(p => p.Name)) == "Осталась в слоте,Поправленная,Прежняя"
              && Loadouts.Reserve.DistinctBy(p => p.Id).Count() == 3, Names(Loadouts.Reserve));
        var b = new SlotBoard((SlotsClient?)null);
        b.Delete(b.Reserve.First(p => p.Name == "Поправленная").Id);
        Check("удалили одну — другие на месте", Names(Loadouts.Reserve.OrderBy(p => p.Name)) == "Осталась в слоте,Прежняя", Names(Loadouts.Reserve));
        Loadouts.Reload();
        Check("и после перезапуска", Names(Loadouts.Reserve.OrderBy(p => p.Name)) == "Осталась в слоте,Прежняя", Names(Loadouts.Reserve));
    }

    /// На другом компьютере ещё 1.5.0.
    private static void OldComputer()
    {
        // Новый файл побывал у настоящей 1.5.0 (met.json): она слила его со своим прежним.
        foreach (var met in JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Old", "met.json")))!.AsArray())
        {
            Clean();
            Disk = met!["New"]!.ToJsonString();
            Loadouts.Reload();
            Loadouts.Select(1, "-");
            var (here, back150) = (Disk, met["Back"]!.ToJsonString());
            static string All(string json) => Loadouts.Parse(json) is var s ? string.Join(",", s.Runes.Concat(s.Accounts.Values.SelectMany(a => a.Slots)).Select(Loadouts.Key).Distinct().Order()) : "";
            var (one, two) = (Loadouts.Merge(here, back150).Body, Loadouts.Merge(back150, here).Body);
            Check($"файл вернулся от 1.5.0 ({(string)met["Case"]!}): всё на месте с обеих сторон", All(one) == All(here) && All(two) == All(here) && Loadouts.Merge(one, two).Body == one);
        }

        const long later = 4_000_000_000_000;   // позже любой отметки этой проверки
        string Opened(JsonObject file) { Clean(); Disk = file.ToJsonString(); Loadouts.Reload(); Loadouts.Select(1, "-"); return Disk; }

        // Две копии одной страницы; там удалили одну — любую из двух.
        foreach (var gone in new[] { "a", "b" })
        {
            var there = Old([.. new[] { ("a", "Двойная", 8437), ("b", "Двойная", 8437) }.Where(r => r.Item1 != gone)]);
            there["Deleted"] = new JsonObject { [gone] = later };
            var both = Old(("a", "Двойная", 8437), ("b", "Двойная", 8437));
            var mine = Opened(both);
            Check($"там удалили копию «{gone}», здесь уже сложили две в одну — страница цела", Read(Loadouts.Merge(mine, there.ToJsonString()).Body) == "Двойная"
                  && Read(Loadouts.Merge(there.ToJsonString(), mine).Body) == "Двойная");
            Check("файл, где их ещё две, нашего не меняет", Loadouts.Merge(mine, both.ToJsonString()).Body == mine);
            Check("и если здесь файл ещё прежний", Read(Loadouts.Merge(both.ToJsonString(), there.ToJsonString()).Body) == "Двойная");
        }

        // Страница и в запасе, и в прежней расстановке: удалённую здесь старый файл не возвращает.
        var was = Arranged(Old(("a", "Лишняя", 8437), ("b", "Нужная", 8010)), "r", 2000, ("s1", "Лишняя", 8437), ("s2", "Из слота", 8439));
        Opened(was);
        Loadouts.Remove(Loadouts.Reserve.First(p => p.Name == "Лишняя"));
        var sent = Disk;
        var (back, _) = Loadouts.Merge(sent, was.ToJsonString());
        Check("удалённая страница с прежнего компьютера не возвращается", Read(back) == "Из слота,Нужная", Read(back));
        Check("и лишний раз файл не переписан", back == sent);

        // Туда уже доехало, что она убрана, а расстановка там прежняя.
        var knows = Arranged(Old(("b", "Нужная", 8010)), "r", 2000, ("s1", "Лишняя", 8437), ("s2", "Из слота", 8439));
        knows["Deleted"] = new JsonObject { ["a"] = later };
        Check("и со второго раза тоже", Read(Loadouts.Merge(sent, knows.ToJsonString()).Body) == "Из слота,Нужная", Read(Loadouts.Merge(sent, knows.ToJsonString()).Body));
        Check("прежнему файлу здесь — то же", Read(Loadouts.Merge(knows.ToJsonString(), sent).Body) == "Из слота,Нужная", Read(Loadouts.Merge(knows.ToJsonString(), sent).Body));

        // В строке третьего аккаунта — давняя расстановка: с тех пор её заменили.
        var ancient = Arranged(Old(("b", "Нужная", 8010)), "r0", 1500, ("s0", "Давно заменённая", 8008)).ToJsonString();
        Check("давняя расстановка из строки другого аккаунта в запас не лезет", Read(Loadouts.Merge(sent, ancient).Body) == "Из слота,Нужная", Read(Loadouts.Merge(sent, ancient).Body));

        // Там сохранили расположение заново — новая расстановка приезжает.
        var fresh = Arranged(Old(("b", "Нужная", 8010)), "r2", later, ("n1", "Новая в слоте", 8021)).ToJsonString();
        var (got, _) = Loadouts.Merge(sent, fresh);
        Check("новая расстановка оттуда — в запасе, своё цело", Read(got) == "Из слота,Новая в слоте,Нужная", Read(got));
        var (other, _) = Loadouts.Merge(fresh, sent);
        Check("с обеих сторон страницы одни и те же", Read(other) == Read(got), Read(other));
        Check("второй проход ничего не меняет", Loadouts.Merge(got, other).Body == got && Loadouts.Merge(got, fresh).Body == got);
    }
}
