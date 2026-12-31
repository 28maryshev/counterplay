using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;

namespace Counterplay;

// Синхронизация — свои руны и предметы: общие для всех аккаунтов игрока.
public static partial class SyncClient
{
    /// Больше стольких аккаунтов за проход не обходим: у каждого своя строка на сервере.
    private const int MaxAccounts = 6;

    /// <summary>
    /// Разнести руны и предметы по строкам остальных аккаунтов этого компьютера
    /// и забрать оттуда новое (владелец, 31.12: «должно экспортироваться между
    /// аккаунтами»).
    ///
    /// Строка на сервере — от пароля и аккаунта, поэтому второй компьютер, где
    /// играют только со второго аккаунта, строку первого не видит. Зато этот
    /// компьютер знает оба и держит руны в обеих. Трогаем в чужой строке только
    /// их: журнал, пулы и настройки остаются, как лежали.
    /// </summary>
    /// <param name="clash">В основной строке уже нашлись руны, собранные порознь.</param>
    /// <returns>Переписан ли здешний файл.</returns>
    private static async Task<bool> ShareLoadoutsAsync(string puuid, bool clash, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var (changed, whole) = (false, true);
        foreach (var account in SessionTracker.KnownAccounts().Where(a => a != puuid).Take(MaxAccounts))
        {
            try
            {
                if (SyncPassword.KeyFor(account) is not { } key) return changed;
                var (rev, row, empty) = await FetchAsync(http, IdFor(key), key, ct);
                if (row is null && !empty) continue;      // не расшифровалось — не трогаем
                row ??= [];

                var there = (string?)row[LoadoutsFile]?["body"];
                if (there is not null)
                {
                    var (wrote, other) = TakeLoadouts(there);
                    changed |= wrote;
                    clash |= other;
                    if (other) continue;                  // собирали порознь — решит игрок
                }
                var path = Path.Combine(Dir, LoadoutsFile);
                if (!File.Exists(path)) continue;
                var here = File.ReadAllText(path);
                // В строке уже всё есть — не переписываем её на каждом проходе.
                if (there is not null && Loadouts.Merge(there, here).Body == there) continue;
                row[LoadoutsFile] = new JsonObject
                { ["at"] = new FileInfo(path).LastWriteTimeUtc.ToUnixTimeSecondsSafe(), ["body"] = here };
                // Записали с другого компьютера — разнесём в следующий проход.
                if (!await PushAsync(http, IdFor(key), key, row, rev, ct)) whole = false;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e)
            {
                whole = false;
                Log.Write($"синхронизация: руны другого аккаунта не сошлись ({e.Message})");
            }
        }
        // Спорного больше нигде нет (ответили на другом компьютере) — и вопрос снят.
        if (whole && !clash) Loadouts.DropIncoming();
        return changed;
    }

    /// <summary>
    /// Слить пришедшие руны и предметы с теми, что на диске сейчас: пока шёл
    /// запрос, игрок мог поправить страницу, и правка не должна пропасть.
    /// </summary>
    private static (bool Wrote, bool Clash) TakeLoadouts(string theirs)
    {
        var path = Path.Combine(Dir, LoadoutsFile);
        var mine = File.Exists(path) ? File.ReadAllText(path) : null;
        var (body, clash) = mine is null ? (theirs, false) : Loadouts.Merge(mine, theirs);
        if (clash) { Loadouts.Hold(body); return (false, true); }
        if (body == mine) return (false, false);
        if (mine is not null) File.Copy(path, path + ".before-sync", overwrite: true);
        File.WriteAllText(path, body);
        return (true, false);
    }
}
