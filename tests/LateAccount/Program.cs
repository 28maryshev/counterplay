using System.IO;
using System.Net.Http;
using System.Text;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Аккаунт, который клиент узнал позже, чем к нему подключилась программа.
///
/// 01.12 владелец: «сбился пул» — в окне пулов один MAIN(supp) вместо его MAIN и
/// Super Main. Лог клиента: запущен в 23:21:47, игрока узнал на 9,8-й секунде;
/// программа спросила «кто в клиенте» на 9-й, получила 404 и до конца сеанса
/// сидела на пулах «без аккаунта» (_local). Событие о входе пришло, пока
/// программа собирала движок, — до подписки, мимо.
///
/// Здесь та же последовательность на подставном клиенте (ответы на запрос —
/// очередь, пусто — 404), плюс повторы на событиях, смена аккаунта, и то, что
/// сеанс в бою правда спрашивает ещё раз после подписки.
/// </summary>
internal static class Program
{
    private const string Me = "6a763f69-test-me", Other = "3963dc8b-test-other";

    private static int _fails;

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Log.FileDisabled = true;
        var ct = CancellationToken.None;

        // ── Сегодняшний запуск клиента ────────────────────────────────────
        {
            var c = new FakeClient(TimeSpan.FromMinutes(1));
            c.Answers.Enqueue((null, null));                 // 9-я секунда: 404
            var first = await c.Watch.CheckAsync("подключение", ct);
            Check("подключение до входа: аккаунта нет, и это не «вошёл никто»",
                  first is null && c.Watch.Puuid is null, Describe(c));

            // 9,8-я секунда: клиент узнал игрока; событие ушло мимо подписки.
            c.Answers.Enqueue((Me, "marraaa"));
            var after = await c.Watch.CheckAsync("после подписки", ct);
            Check("после подписки спросили ещё раз — игрок узнан, пулы его",
                  after is { Puuid: Me, Name: "marraaa" } && c.Watch.Puuid == Me, Describe(c));
        }

        // ── Событие о входе потерялось: выручают события клиента ─────────
        {
            var c = new FakeClient(TimeSpan.Zero);
            c.Answers.Enqueue((null, null));
            await c.Watch.CheckAsync("подключение", ct);
            Check("аккаунт не узнан — на ближайшем событии спросить снова", c.Watch.Due, Describe(c));
            c.Answers.Enqueue((Me, "marraaa"));
            var got = c.Watch.Due ? await c.Watch.CheckAsync("повтор", ct) : null;
            Check("на событии лобби игрок узнан", got?.Puuid == Me, Describe(c));
            Check("узнан — повторы кончились", !c.Watch.Due, Describe(c));
        }

        // ── События идут пачкой: запрос не на каждое ─────────────────────
        {
            var c = new FakeClient(TimeSpan.FromMinutes(1));
            c.Answers.Enqueue((null, null));
            await c.Watch.CheckAsync("подключение", ct);
            for (var i = 0; i < 5; i++)
                if (c.Watch.Due) await c.Watch.CheckAsync("повтор", ct);
            Check("пять событий подряд без аккаунта — ни одного лишнего запроса",
                  c.Asked == 1, $"запросов {c.Asked}");
        }

        // ── Тот же игрок, пустой ответ, смена аккаунта ───────────────────
        {
            var c = new FakeClient(TimeSpan.Zero);
            c.Answers.Enqueue((Me, "marraaa"));
            await c.Watch.CheckAsync("подключение", ct);

            c.Answers.Enqueue((Me, "marraaa"));
            Check("тот же игрок — не «новый вход»: движок и пулы не перестраиваются",
                  await c.Watch.CheckAsync("смена в клиенте", ct) is null, Describe(c));

            c.Answers.Enqueue((null, null));
            Check("клиент между аккаунтами (пусто) — прежний не затирается",
                  await c.Watch.CheckAsync("смена в клиенте", ct) is null && c.Watch.Puuid == Me, Describe(c));

            c.Answers.Enqueue((Other, "Squirtina"));
            var sw = await c.Watch.CheckAsync("смена в клиенте", ct);
            Check("вошёл другой — новый аккаунт", sw?.Puuid == Other && c.Watch.Puuid == Other, Describe(c));
        }

        // ── Клиент упал посреди ответа ────────────────────────────────────
        {
            var w = new AccountWatch(_ => throw new HttpRequestException("обрыв")) { RetryGap = TimeSpan.Zero };
            var got = await w.CheckAsync("подключение", ct);
            Check("обрыв на запросе — «пока не знаем», без исключения, повтор будет",
                  got is null && w.Puuid is null && w.Due, "");
        }

        // ── Сеанс в бою собран из этих деталей ────────────────────────────
        // Без вызова любая из них — снова «пул без аккаунта весь сеанс». Читаем
        // всю папку Program, а не один файл; порядок — внутри файла сеанса.
        {
            var files = Directory.GetFiles(Path.Combine(Root(), "src", "App"), "Program*.cs")
                                 .Select(File.ReadAllText).ToList();
            var all = string.Concat(files);
            Check("сеанс заводит AccountWatch", all.Contains("new AccountWatch("), "нет в src/App/Program*.cs");

            var session = files.FirstOrDefault(s => s.Contains("socket.ConnectAsync(")) ?? "";
            var connect = session.IndexOf("socket.ConnectAsync(", StringComparison.Ordinal);
            var loop = session.IndexOf("socket.ReadEventsAsync(", StringComparison.Ordinal);
            var recheck = session.IndexOf("ReloadAccountAsync(\"после подписки\")", StringComparison.Ordinal);
            Check("после подписки аккаунт спрашивается ещё раз (до цикла событий)",
                  connect >= 0 && recheck > connect && recheck < loop,
                  recheck < 0 ? "нет ReloadAccountAsync(\"после подписки\")"
                              : $"подписка @{connect}, повтор @{recheck}, цикл @{loop}");

            var due = session.IndexOf("account.Due", loop < 0 ? 0 : loop, StringComparison.Ordinal);
            Check("в цикле событий — повтор, пока аккаунт не узнан", loop >= 0 && due > loop,
                  "нет account.Due после socket.ReadEventsAsync(");

            var raw = "[8,\"OnJsonApiEvent\",{\"data\":{},\"eventType\":\"Update\",\"uri\":\"/lol-summoner/v1/current-summoner\"}]";
            Check("событие о входе проходит фильтр сокета", LcuEventSocket.IsRelevant(raw),
                  "IsRelevant отбросил /lol-summoner/v1/current-summoner");
        }

        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: пулы и синхронизация доезжают, даже если клиент узнал игрока позже программы"
                                      : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    /// Подставной клиент: ответы на «кто в клиенте» по очереди (пусто — 404).
    private sealed class FakeClient
    {
        public readonly Queue<(string? Puuid, string? Name)> Answers = new();
        public int Asked;
        public readonly AccountWatch Watch;

        public FakeClient(TimeSpan gap)
        {
            Watch = new AccountWatch(_ =>
            {
                Asked++;
                return Task.FromResult(Answers.Count > 0 ? Answers.Dequeue() : ((string?)null, (string?)null));
            }) { RetryGap = gap };
        }
    }

    private static string Describe(FakeClient c) =>
        $"запросов {c.Asked}, аккаунт {(c.Watch.Puuid ?? "не узнан")}, повтор {(c.Watch.Due ? "нужен" : "нет")}";

    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Counterplay.csproj"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("не нашёл корень репозитория");
    }

    private static void Check(string what, bool ok, string detail)
    {
        Console.WriteLine($"  [{(ok ? "ок" : "ПЛОХО")}] {what}{(ok || detail == "" ? "" : "  — " + detail)}");
        if (!ok) _fails++;
    }
}
