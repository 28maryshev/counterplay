using System.IO;
using System.Text.Json;

namespace Counterplay;

// Журнал игр — файл session.json: чтение, запись и копии рядом.
//
// Три копии: сам файл, .bak (прошлая запись) и .daily (не старше суток на
// момент записи). Правило одно: журнал, который НЕ ПРОЧИТАЛСЯ, — это не пустой
// журнал. 31 декабря их спутали, и сезон владельца сменился двадцатью играми
// из истории клиента; .bak ушёл следом при второй записи.
public static partial class SessionTracker
{
    private static string StorePath => Path.Combine(AppPaths.Root, "session.json");
    private static string BakPath => StorePath + ".bak";
    private static string DailyPath => StorePath + ".daily";

    private enum ReadState { Ok, Missing, Busy, Broken }

    private static (Store? Store, ReadState State, string Why) TryRead(string path)
    {
        try
        {
            if (!File.Exists(path)) return (null, ReadState.Missing, "нет файла");
            var store = JsonSerializer.Deserialize<Store>(File.ReadAllText(path));
            // Живой файл без единого аккаунта программа не пишет.
            if (store is null || store.Accounts.Count == 0 && store.Queues is null && store.Games is null)
                return (null, ReadState.Broken, "пустой");
            FixImpossibleLp(store);
            return (store, ReadState.Ok, "");
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        { return (null, ReadState.Missing, "нет файла"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { return (null, ReadState.Busy, $"занят (0x{e.HResult:X8})"); }
        catch (Exception e) { return (null, ReadState.Broken, $"битый ({e.GetType().Name})"); }
    }

    private static Store Load()
    {
        var main = TryRead(StorePath);
        // Занят — обычно на миг: рядом его дописывают или проверяет антивирус.
        for (var i = 0; i < 3 && main.State == ReadState.Busy; i++)
        {
            Thread.Sleep(20);
            main = TryRead(StorePath);
        }
        if (main.Store is { } ok) return ok;

        var why = $"session.json: {main.Why}";
        var states = new List<ReadState> { main.State };
        foreach (var path in new[] { BakPath, DailyPath })
        {
            var copy = TryRead(path);
            if (copy.Store is { } s)
            {
                LoadTrouble($"{why}; взята копия {Path.GetFileName(path)}");
                s.FromCopy = true;
                // Основной занят, а не испорчен: в нём может быть игра новее копии.
                s.Unread = main.State == ReadState.Busy;
                return s;
            }
            states.Add(copy.State);
            why += $"; {Path.GetFileName(path)}: {copy.Why}";
        }

        // Файлов нет вовсе — новый игрок, начинаем с чистого листа.
        if (states.All(x => x == ReadState.Missing)) return new Store();
        LoadTrouble($"{why}; прочитать нечего");
        return new Store { FromCopy = true, Unread = states.Contains(ReadState.Busy) };
    }

    private static string _trouble = "";

    /// В лог — раз на причину: журнал читают часто.
    private static void LoadTrouble(string what)
    {
        if (_trouble == what) return;
        _trouble = what;
        Log.Write($"журнал игр не прочитан как обычно — {what}");
    }

    private static void Save(Store s)
    {
        // Песочница журнал не пишет: рядом работает боевая программа, и две
        // записи одного файла теряли бы игры. Выбор очереди в песочнице так и
        // остаётся в её окне, а не переключает график в боевом сайдбаре.
        if (Sandbox.Active) return;
        if (s.Unread)
        {
            Log.Write("журнал игр не записан: файл был занят и не прочитался, прежний остаётся");
            return;
        }
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            // Прежний не прочитался: откладываем его, а не кладём на хорошую копию.
            if (s.FromCopy) SetAside();
            WriteWhole(JsonSerializer.Serialize(s), keepBak: !s.FromCopy);
            KeepDaily(s);
            // Журнал переписан — статистика из кэша устарела. Без этого игры,
            // добитые из истории при первом запуске, 20 секунд не видела лента
            // «мои чемпионы»: экран успевал закэшировать пустой журнал.
            DropCache();
        }
        catch (Exception e) { Log.Write($"журнал игр не записался: {e.Message}"); }
    }

    /// Запись целиком: tmp + подмена; прошлая версия остаётся как .bak.
    private static void WriteWhole(string body, bool keepBak)
    {
        var tmp = StorePath + ".tmp";
        File.WriteAllText(tmp, body);
        if (keepBak && File.Exists(StorePath)) File.Copy(StorePath, BakPath, overwrite: true);
        File.Move(tmp, StorePath, overwrite: true);
    }

    /// Нечитаемый журнал — рядом, под своим именем: вдруг его ещё можно спасти.
    private static void SetAside()
    {
        if (!File.Exists(StorePath) || new FileInfo(StorePath).Length == 0) return;
        var aside = $"{StorePath}.broken-{DateTime.Now:yyyyMMdd-HHmmss}";
        File.Copy(StorePath, aside, overwrite: true);
        Log.Write($"журнал игр: нечитаемый файл отложен как {Path.GetFileName(aside)}");
    }

    /// <summary>
    /// Копия за день. В отличие от .bak, её не сменить двумя записями подряд, а
    /// журнал, который вдруг стал вдвое короче, её не сменит никогда: откуда бы
    /// такой ни взялся, полный останется рядом.
    /// </summary>
    private static void KeepDaily(Store s)
    {
        if (File.Exists(DailyPath))
        {
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(DailyPath) < TimeSpan.FromDays(1)) return;
            var kept = TryRead(DailyPath);
            if (kept.State == ReadState.Busy) return;
            if (kept.Store is { } old && GamesIn(s) * 2 < GamesIn(old))
            {
                LoadTrouble($"игр стало {GamesIn(s)} вместо {GamesIn(old)}; полная копия — session.json.daily");
                return;
            }
        }
        var tmp = DailyPath + ".tmp";
        File.Copy(StorePath, tmp, overwrite: true);
        File.SetLastWriteTimeUtc(tmp, DateTime.UtcNow);
        File.Move(tmp, DailyPath, overwrite: true);
    }

    private static int GamesIn(Store s) => s.Accounts.Values.Sum(a => a.Queues.Values.Sum(q => q.Games.Count));

    /// <summary>
    /// Положить на диск журнал, слитый синхронизацией. false — пока ходили на
    /// сервер, сюда записалась новая игра: слитое собрано без неё, и класть его
    /// нельзя. Следующий проход сольёт заново.
    /// </summary>
    /// <param name="read">Что прочитали перед проходом; null — файла не было.</param>
    internal static bool TakeMerged(string body, string? read)
    {
        Gate.Wait();
        try
        {
            var here = File.Exists(StorePath) ? File.ReadAllText(StorePath) : null;
            if (here != read) return false;
            if (here is not null) File.Copy(StorePath, StorePath + ".before-sync", overwrite: true);
            WriteWhole(body, keepBak: true);
            return true;
        }
        finally { Gate.Release(); }
    }
}
