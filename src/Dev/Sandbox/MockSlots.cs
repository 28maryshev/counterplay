namespace Counterplay;

/// <summary>Слоты рун без клиента — для песочницы и проверок: три места, всё в памяти.</summary>
internal static class MockSlots
{
    public static SlotsClient Client()
    {
        const int owned = 3;
        var pages = new List<ClientPage>
        {
            new(1, "Shen - Top", new RunePage(8400, 8000, [8437, 8446, 8429, 8451], [9111, 9104], [5005, 5008, 5011], 0, 0), true),
            new(2, "Ahri - Mid", new RunePage(8100, 8200, [8112, 8126, 8140, 8135], [8226, 8210], [5008, 5008, 5011], 0, 0), false),
        };
        return new SlotsClient(
            async () => { await Task.Delay(50); return new ClientSlots(owned, [.. pages]); },
            async (_, want) =>
            {
                await Task.Delay(200);
                var now = pages.FirstOrDefault(p => p.Current)?.Page;
                pages.Clear();
                for (var i = 0; i < want.Count && i < owned; i++)
                    if (want[i] is { } w)
                        pages.Add(new ClientPage(i + 1, w.Name, w.Page, now is not null && Loadouts.Same(now, w.Page)));
                return Sent.Ok;
            },
            async id =>
            {
                await Task.Delay(100);
                for (var i = 0; i < pages.Count; i++) pages[i] = pages[i] with { Current = pages[i].Id == id };
                return Sent.Ok;
            });
    }
}
