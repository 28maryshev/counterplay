using System.Text.Json.Nodes;
using Counterplay;

namespace Counterplay.Tests;

// Ни одна страница рун не пропадает: доска не затирает чужих правок, чужие
// страницы в клиенте не переписываются, замена складывает прежнее в запас.
internal static partial class Program
{
    private static string Names(IEnumerable<Loadouts.SavedRunes?> pages) => string.Join(",", pages.Select(p => p?.Name ?? "—"));

    private static async Task Safety()
    {
        Console.WriteLine("страницы не теряются:");
        await Outside();
        await ClientEdited();
        await Replace();
    }

    /// Пока окно открыто, в запас пришла страница мимо него.
    private static async Task Outside()
    {
        async Task Try(string what, Func<SlotBoard, Task> act, Action<string> bring)
        {
            Clean();
            var perks = new FakePerks(2);
            perks.Add("Первая", With(8437), current: true);
            using var fake = new FakeLcu(Me, "me", []) { Live = perks.Answer };
            using var http = new LcuHttpClient(fake.Credentials, TimeSpan.FromSeconds(5));
            Loadouts.AddRunes("Старая", With(8465));
            Loadouts.AddRunes("Вторая", With(8439));
            var board = new SlotBoard(Client(http));
            await board.ReadAsync();
            bring("Новая");
            await act(board);
            Check(what, Loadouts.Reserve.Any(p => p.Name == "Новая"), Names(Loadouts.Reserve));
        }
        static void Added(string name) => Loadouts.AddRunes(name, With(8112));
        static void Synced(string name)
        {
            Added(name);
            Loadouts.Reload();   // файл переписала синхронизация
        }
        await Try("удалили другую страницу — новая цела", b => { b.Delete(b.Reserve[0].Id); return Task.CompletedTask; }, Added);
        await Try("поправили другую — новая цела", b => { b.Update(Loadouts.SavedRunes.From("Правка", With(8010), b.Reserve[0].Id)); return Task.CompletedTask; }, Added);
        await Try("сохранили расположение — новая цела", async b => { b.Place(b.Reserve[0].Id, 1); await b.SaveAsync(Me); }, Added);
        await Try("страница в слот из «Быстрого выбора» — новая цела", async b => { b.Put(1, Loadouts.SavedRunes.From("Быстрая", With(8021))); await b.SaveAsync(Me); }, Added);
        await Try("пришла с синхронизацией — цела", async b => { b.Swap(0, 1); await b.SaveAsync(Me); }, Synced);

        // «Применить руны» увело страницу игрока в запас, пока окно открыто.
        Clean();
        var full = new FakePerks(2);
        full.Add("Первая", With(8437), current: true);
        full.Add("Игрока", With(8439));
        using var lcu = new FakeLcu(Me, "me", []) { Live = full.Answer };
        using var h = new LcuHttpClient(lcu.Credentials, TimeSpan.FromSeconds(5));
        Loadouts.AddRunes("Старая", With(8465));
        var open = new SlotBoard(Client(h));
        await open.ReadAsync();
        await RunesImporter.ApplyRunesAsync(h, With(8021), Shen, "Шен", CancellationToken.None);
        var gone = Loadouts.Reserve.Last().Name;
        open.Delete(open.Reserve[0].Id);
        Check("страница, ушедшая из слота в запас, цела", Loadouts.Reserve.Count == 1 && Loadouts.Reserve[0].Name == gone, Names(Loadouts.Reserve));

        // Удалили на другом компьютере — доска её не воскрешает.
        Clean();
        Loadouts.AddRunes("Старая", With(8465));
        Loadouts.AddRunes("Удалят", With(8439));
        var stale = new SlotBoard((SlotsClient?)null);
        Loadouts.SetReserve([.. Loadouts.Reserve.Take(1)]);
        stale.Update(Loadouts.SavedRunes.From("Правка", With(8010), stale.Reserve[0].Id));
        Check("удалённое снаружи не возвращается", Names(Loadouts.Reserve) == "Правка", Names(Loadouts.Reserve));
    }

    /// Страницу поправили в самом клиенте, пока наше окно было открыто.
    private static async Task ClientEdited()
    {
        Clean();
        var perks = new FakePerks(3);
        perks.Add("Первая", With(8437), current: true);
        perks.Add("Вторая", With(8439));
        using var fake = new FakeLcu(Me, "me", []) { Live = perks.Answer };
        using var http = new LcuHttpClient(fake.Credentials, TimeSpan.FromSeconds(5));
        Loadouts.AddRunes("Из запаса", With(8465));
        var board = new SlotBoard(Client(http));
        await board.ReadAsync();
        board.Place(board.Reserve[0].Id, 0);
        perks.Pages[0]["selectedPerkIds"]![0] = 8010;   // номер тот же, руны другие
        while (fake.Requests.TryDequeue(out _)) { }
        await board.SaveAsync(Me);
        Check("руны в клиенте другие — ничего не пишем", !fake.Requests.Any(r => r.StartsWith("PUT") || r.StartsWith("POST") || r.StartsWith("DELETE")),
              string.Join("; ", fake.Requests));
        Check("доска показывает то, что в клиенте", board.Slots[0]?.Perks[0] == 8010 && !board.Dirty, Names(board.Slots));
        Check("страница из запаса на месте, лишних копий нет", Names(Loadouts.Reserve) == "Из запаса", Names(Loadouts.Reserve));
        board.Swap(0, 1);
        perks.Pages[1]["name"] = "Другое имя";
        while (fake.Requests.TryDequeue(out _)) { }
        await board.SaveAsync(Me);
        Check("сменилось только название — тоже не пишем", !fake.Requests.Any(r => r.StartsWith("PUT")), string.Join("; ", fake.Requests));
    }

    /// «Заменить» на другом аккаунте.
    private static async Task Replace()
    {
        async Task<(SlotBoard, FakePerks, FakeLcu, LcuHttpClient)> Start(int reserve)
        {
            Clean();
            Loadouts.SaveArrangement("TEST-a", [Loadouts.SavedRunes.From("Моя 1", With(8010)), Loadouts.SavedRunes.From("Моя 2", With(8112))]);
            for (var i = 0; i < reserve; i++) Loadouts.AddRunes($"Своя {i}", Page with { Shards = [5008, 5001, 5001 + i] });
            var perks = new FakePerks(2);
            perks.Add("Чужая", With(8021));
            perks.Add("Здешняя", With(8439), current: true);
            var fake = new FakeLcu(Me, "me", []) { Live = perks.Answer };
            var http = new LcuHttpClient(fake.Credentials, TimeSpan.FromSeconds(5));
            var b = new SlotBoard(Client(http));
            await b.ReadAsync();
            return (b, perks, fake, http);
        }
        var (b, perks, f1, h1) = await Start(0);
        b.TakeArrangement(replace: true);
        await b.SaveAsync(Me, bySync: true);
        Check("«заменить» — прежние страницы в запасе", perks.Names == "Моя 1,Моя 2"
              && Loadouts.Reserve.Select(p => p.Name).Order().SequenceEqual(["Здешняя", "Чужая"]), $"{perks.Names}; {Names(Loadouts.Reserve)}");
        (b, perks, var f2, var h2) = await Start(19);
        Check("в запасе одно место на две страницы — замена не начинается", !b.TakeArrangement(replace: true) && !b.Dirty
              && Names(b.Slots) == "Чужая,Здешняя" && Loadouts.Reserve.Count == 19, Names(b.Slots));
        foreach (var x in new IDisposable[] { h1, h2, f1, f2 }) x.Dispose();
    }
}
