using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Журнал игр не затирается.
///
/// Владелец 31 декабря нашёл в профиле двадцать игр вместо сотен: программа не
/// получила журнал с диска, посчитала его пустым и записала поверх новый — из
/// двадцати игр истории клиента. Копия .bak ушла вместе с ним минутой позже.
///
/// Держит: файл занят, битый, пустой или пропал — полный журнал остаётся
/// (на месте, в копии или отложенным рядом), а новый игрок по-прежнему
/// начинает с чистого листа. Синхронизация не кладёт на журнал слитое из
/// прочитанного раньше, если за время прохода записалась новая игра.
///
/// Папка своя, клиент и сервер подставные: данных игрока проверка не касается.
/// </summary>
internal static class Program
{
    private static int _fails;
    private const string Me = "TEST-journal-me-0000000000000000000000000000000000000000000000000000";
    private const int Old = 300;
    private static readonly long Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private static string Main_ => Path.Combine(AppPaths.Root, "session.json");
    private static string Bak => Main_ + ".bak";
    private static string Daily => Main_ + ".daily";

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        AppPaths.RootOverride = Path.Combine(Path.GetTempPath(), "counterplay-test-root", "JournalSafe");
        Log.FileDisabled = true;
        Clean();
        using var lcu = new FakeLcu(Me, "игрок",
            [(420, 14, true, DateTimeOffset.UtcNow.AddHours(-2)), (420, 63, false, DateTimeOffset.UtcNow.AddHours(-4))]);
        using var http = new LcuHttpClient(lcu.Credentials);
        Task Refresh() => SessionTracker.RefreshAsync(http, CancellationToken.None);
        try
        {
            Clean();
            await Refresh();
            Check("новый игрок: журнал заводится", Count(Main_) == 2, $"{Count(Main_)}");

            Clean(); Seed(Main_); Seed(Bak);
            using (Hold(Main_)) using (Hold(Bak)) await Refresh();
            Check("оба файла заняты: журнал цел", Count(Main_) >= Old, $"{Count(Main_)}");
            await Refresh();
            Check("освободились: новые игры дописаны к старым", Count(Main_) == Old + 2, $"{Count(Main_)}");

            // Занят только на чтение: к записи файл уже свободен — тут и терялось.
            Clean(); Seed(Main_); Seed(Bak);
            FileStream? a = Hold(Main_), b = Hold(Bak);
            lcu.Live = (_, _, _) => { a?.Dispose(); b?.Dispose(); a = b = null; return null; };
            await Refresh();
            lcu.Live = null;
            Check("заняты на миг чтения: журнал цел", Count(Main_) >= Old, $"{Count(Main_)}");

            Clean(); Seed(Main_); Seed(Bak);
            using (Hold(Main_)) await Refresh();
            await Refresh();
            Check("занят только основной: журнал цел", Count(Main_) == Old + 2, $"{Count(Main_)}");

            Clean(); File.WriteAllText(Main_, "{\"Accounts\":{\"обор"); Seed(Bak);
            await Refresh();
            Check("основной битый: взята копия", Count(Main_) == Old + 2, $"{Count(Main_)}");
            Check("битый не лёг на хорошую копию", Count(Bak) >= Old, $"{Count(Bak)}");

            foreach (var (what, body) in new[] { ("пустой", ""), ("нулевой", new string('\0', 500)), ("без аккаунтов", "{}") })
            {
                Clean(); File.WriteAllText(Main_, body); Seed(Bak);
                await Refresh();
                Check($"основной {what}: взята копия", Count(Main_) == Old + 2, $"{Count(Main_)}");
            }

            Clean(); Seed(Main_);
            await Refresh(); await Refresh();
            Check("после обычной записи есть копия за день", Count(Daily) >= Old, $"{Count(Daily)}");
            File.Delete(Main_); File.Delete(Bak);
            await Refresh();
            Check("оба файла пропали: взята копия за день", Count(Main_) >= Old, $"{Count(Main_)}");

            // Короткий журнал, откуда бы он ни взялся, копию за день не сменит.
            Clean(); Seed(Daily); File.SetLastWriteTimeUtc(Daily, DateTime.UtcNow.AddDays(-3)); Seed(Main_, 5);
            await Refresh();
            Check("короткий журнал не ложится на полную копию за день", Count(Daily) == Old, $"{Count(Daily)}");
            Clean(); Seed(Daily); File.SetLastWriteTimeUtc(Daily, DateTime.UtcNow.AddDays(-3)); Seed(Main_, Old + 40);
            await Refresh();
            Check("полный — обновляет вчерашнюю", Count(Daily) > Old, $"{Count(Daily)}");

            const string Torn = "{\"Accounts\":{\"порванный журнал";
            Clean(); File.WriteAllText(Main_, Torn); File.WriteAllText(Bak, Torn);
            await Refresh();
            Check("всё битое: журнал начат заново", Count(Main_) == 2, $"{Count(Main_)}");
            Check("а битый отложен рядом", Directory.GetFiles(AppPaths.Root, "session.json.broken-*")
                      .Any(f => File.ReadAllText(f) == Torn));

            await Sync();
        }
        finally { Clean(); }
        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: журнал игр не затирается" : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    private static async Task Sync()
    {
        Console.WriteLine("\nсинхронизация:");
        using var server = new FakeSyncServer();
        SyncClient.EndpointOverride = server.Url;
        try
        {
            Clean();
            SyncPassword.Set("журнал-" + Guid.NewGuid().ToString("N"), Me);
            Seed(Main_, 40);
            Check("копия выложена", (await SyncClient.SyncAsync(Me)).Ok);
            Seed(Main_);
            using (Hold(Main_))
            {
                var res = await SyncClient.SyncAsync(Me);
                Check("журнал занят: проход не выдаёт себя за удачный", !res.Ok, res.Message);
            }
            Check("и журнал цел", Count(Main_) == Old, $"{Count(Main_)}");

            // Пока ходили на сервер, на диск легла новая игра.
            var data = new JsonObject { ["session.json"] = new JsonObject { ["at"] = Now, ["body"] = Body(Old) } };
            var read = Body(Old);
            Seed(Main_, Old + 1);
            var apply = typeof(SyncClient).GetMethod("Apply",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            if (apply.GetParameters().Length == 3) apply.Invoke(null, [data, null, read]);
            else apply.Invoke(null, [data, null]);
            Check("игра, записанная за время прохода, не потеряна", Count(Main_) == Old + 1, $"{Count(Main_)}");
        }
        finally { SyncPassword.Set("", Me); SyncClient.EndpointOverride = null; }
    }

    private static FileStream Hold(string path) => new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    private static void Clean()
    {
        try { Directory.Delete(AppPaths.Root, true); } catch { }
        Directory.CreateDirectory(AppPaths.Root);
        SessionTracker.DropCache();
    }

    private static void Seed(string path, int games = Old) => File.WriteAllText(path, Body(games));

    private static string Body(int games) => new JsonObject
    {
        ["LastAccount"] = Me,
        ["Accounts"] = new JsonObject
        {
            [Me] = new JsonObject
            {
                ["Nick"] = "игрок", ["SelectedQueue"] = "solo", ["QueueChosen"] = true,
                ["Queues"] = new JsonObject
                {
                    ["solo"] = new JsonObject
                    {
                        ["Games"] = new JsonArray([.. Enumerable.Range(0, games).Select(i => (JsonNode)new JsonObject
                        {
                            ["Ts"] = Now - (games - i + 1) * 40000L, ["ChampionId"] = 37, ["Win"] = i % 2 == 0, ["Wr"] = 50,
                            ["Id"] = 5_000_000_000 + i, ["Start"] = Now - (games - i + 1) * 40000L - 1800,
                        })])
                    }
                }
            }
        }
    }.ToJsonString();

    /// Игр соло в файле; −1 — файла нет или он не читается.
    private static int Count(string path)
    {
        try { return JsonNode.Parse(File.ReadAllText(path))!["Accounts"]![Me]!["Queues"]!["solo"]!["Games"]!.AsArray().Count; }
        catch { return -1; }
    }

    private static void Check(string what, bool ok, string got = "")
    {
        Console.WriteLine($"  {(ok ? "✓" : "✗")} {what}{(got.Length > 0 ? $" — {got}" : "")}");
        if (!ok) _fails++;
    }
}
