using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Counterplay;

/// <summary>
/// Клиент Лиги для песочницы и проверок: слоты рун, наборы предметов и заклинания
/// в памяти. Отвечает на те же запросы, что настоящий, поэтому окна работают с ним
/// боевым кодом (RuneSlots, RunesImporter) — видно, какая страница куда ушла.
/// </summary>
internal sealed class SandboxLcu : HttpMessageHandler
{
    public enum Mood { Fine, Refuses, Silent, Off }

    private const string Pages = "/lol-perks/v1/pages";
    private readonly object _gate = new();
    private readonly List<JsonObject> _pages = [];
    private string _sets = """{"accountId":0,"itemSets":[],"timestamp":0}""";
    private int _next = 100;

    /// Клиент отказывает, молчит или его нет.
    public Mood Now { get; set; } = Mood.Fine;

    /// Слотов на аккаунте.
    public int Owned { get; set; } = 3;

    /// Сколько клиент думает над ответом.
    public int DelayMs { get; set; } = 40;

    /// Страницы рун в клиенте поменялись — настоящий прислал бы событие.
    public event Action? RunesChanged;

    public SandboxLcu() => Fill(("Shen - Top", Tank), ("Ahri - Mid", Mage));

    public static readonly RunePage Tank = new(8400, 8000, [8437, 8446, 8429, 8451], [9111, 9104], [5005, 5008, 5011], 0, 0);
    public static readonly RunePage Mage = new(8100, 8200, [8112, 8126, 8140, 8135], [8226, 8210], [5008, 5008, 5011], 0, 0);

    public LcuHttpClient Http(double timeoutSeconds = 3) => new(this, TimeSpan.FromSeconds(timeoutSeconds));

    /// Поставить в слоты эти страницы; первая включена. Так меняется и аккаунт.
    public void Fill(params (string Name, RunePage Page)[] pages)
    {
        lock (_gate)
        {
            _pages.Clear();
            foreach (var (name, page) in pages) Put(JsonNode.Parse(RuneSlots.Body(name, page, _pages.Count == 0))!.AsObject());
        }
        RunesChanged?.Invoke();
    }

    private readonly Dictionary<string, List<JsonObject>> _accounts = [];
    private string _account = Home;

    /// Аккаунт, с которого песочница начинает.
    public const string Home = "sandbox-home";

    /// Кто вошёл. null — ещё никто: как настоящий клиент в первые секунды.
    public string? Puuid { get => _out ? null : _account; set { lock (_gate) (_out, _account) = (value is null, value ?? _account); } }
    private bool _out;

    /// Вошли в другой аккаунт. Страницы у каждого свои: вернулись — они на месте.
    public void Enter(string account, params (string Name, RunePage Page)[] first)
    {
        bool known;
        lock (_gate)
        {
            if (account == _account) return;
            _accounts[_account] = [.. _pages];
            _account = account;
            _pages.Clear();
            known = _accounts.TryGetValue(account, out var had);
            if (known) _pages.AddRange(had!.Take(Owned));
        }
        if (known) RunesChanged?.Invoke(); else Fill(first);
    }

    /// Аккаунт даёт столько слотов; лишние страницы пропадают.
    public void Give(int owned)
    {
        lock (_gate)
        {
            Owned = owned;
            if (_pages.Count > owned) _pages.RemoveRange(owned, _pages.Count - owned);
        }
        RunesChanged?.Invoke();
    }

    /// Игрок сам поменял страницу в клиенте: включённой — другую ключевую руну.
    public void EditCurrent(int keystone)
    {
        lock (_gate)
            if (_pages.Find(p => (bool)p["current"]!) is { } on) on["selectedPerkIds"]![0] = keystone;
        RunesChanged?.Invoke();
    }

    /// Названия страниц по слотам, включённая — со звёздочкой.
    public string Names
    {
        get { lock (_gate) return string.Join(",", _pages.Select(p => (string)p["name"]! + ((bool)p["current"]! ? "*" : ""))); }
    }

    /// Последний набор, как он лёг в магазин: раздел — предметы.
    public IReadOnlyList<string> LastSet
    {
        get
        {
            lock (_gate)
                return [.. (JsonNode.Parse(_sets)!["itemSets"]!.AsArray().LastOrDefault()?["blocks"]?.AsArray() ?? [])
                    .Select(b => $"{b!["type"]}: " + string.Join(",", b["items"]!.AsArray().Select(i => $"{i!["id"]}x{i["count"]}")))];
        }
    }

    /// Названия наборов в магазине.
    public IReadOnlyList<string> Sets
    {
        get { lock (_gate) return [.. JsonNode.Parse(_sets)!["itemSets"]!.AsArray().Select(s => (string)s!["title"]!)]; }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        if (Now == Mood.Off)
            throw new HttpRequestException("песочница: клиента нет", new SocketException((int)SocketError.ConnectionRefused));
        await Task.Delay(Now == Mood.Silent ? Timeout.Infinite : DelayMs, ct);
        var body = req.Content is null ? "" : await req.Content.ReadAsStringAsync(ct);
        var path = req.RequestUri!.AbsolutePath;
        var write = req.Method != HttpMethod.Get;
        var (status, answer) = write && Now == Mood.Refuses ? (400, "{}") : Answer(req.Method.Method, path, body);
        if (write && status < 300 && path.StartsWith("/lol-perks/", StringComparison.Ordinal)) RunesChanged?.Invoke();
        return new((HttpStatusCode)status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
    }

    private (int, string) Answer(string method, string path, string body)
    {
        lock (_gate)
        {
            switch (method, path)
            {
                case ("GET", "/lol-perks/v1/inventory"):
                    return (200, $"{{\"canAddCustomPage\":{(_pages.Count < Owned ? "true" : "false")},\"customPageCount\":{_pages.Count},\"ownedPageCount\":{Owned}}}");
                case ("GET", "/lol-settings/v2/ready"): return (200, "true");
                case ("GET", Pages): return (200, new JsonArray([.. _pages.Select(p => p.DeepClone())]).ToJsonString());
                case ("PUT", "/lol-perks/v1/currentpage"): TurnOn(int.Parse(body)); return (201, "");
                case ("POST", Pages):
                    if (_pages.Count >= Owned) return (400, """{"message":"Max pages reached"}""");
                    return (200, Put(JsonNode.Parse(body)!.AsObject()).ToJsonString());
                case ("GET", "/lol-summoner/v1/current-summoner"): 
                    return _out ? (404, "{}") : (200, $"{{\"summonerId\":1,\"puuid\":\"{_account}\",\"gameName\":\"{(_account == Home ? "Main" : "Smurf " + _account[^1])}\"}}");
                case ("GET", "/lol-item-sets/v1/item-sets/1/sets"): return (200, _sets);
                case ("PUT", "/lol-item-sets/v1/item-sets/1/sets"): _sets = body; return (201, "");
                case ("PATCH", "/lol-champ-select/v1/session/my-selection"): return (204, "");
            }
            var i = _pages.FindIndex(p => path == $"{Pages}/{p["id"]}");
            if (i < 0) return (404, "{}");
            if (method == "DELETE") { _pages.RemoveAt(i); return (204, ""); }
            if (method != "PUT") return (404, "{}");
            var q = JsonNode.Parse(body)!.AsObject();
            (q["id"], q["isDeletable"]) = ((int)_pages[i]["id"]!, true);
            _pages[i] = q;
            return (201, "");
        }
    }

    private JsonObject Put(JsonObject p)
    {
        (p["id"], p["isDeletable"]) = (_next++, true);
        _pages.Add(p);
        if ((bool)p["current"]!) TurnOn((int)p["id"]!);
        return p;
    }

    private void TurnOn(int id)
    {
        foreach (var p in _pages) p["current"] = (int)p["id"]! == id;
    }
}
