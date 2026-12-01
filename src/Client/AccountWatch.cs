namespace Counterplay;

/// <summary>
/// Кто вошёл в клиент за сеанс: puuid — ключ пулов, синхронизации и журнала игр.
///
/// Клиент узнаёт игрока не сразу. Первые ~10 секунд после запуска на «кто в
/// клиенте» он отвечает 404, а программа подключается как раз в это окно
/// (автозапуск с Windows, клиент открыли позже программы). Игрок становится
/// известен, пока программа собирает движок, — до подписки на события, и
/// событие о нём уходит мимо. Аккаунт спрашивался один раз: весь сеанс
/// программа сидела на пулах «без аккаунта» (<c>_local</c>), без синхронизации
/// и без наигранности. 01.12.2026 владелец увидел «сбился пул»: клиент узнал его
/// через 9,8 с после запуска, программа спросила на 9-й.
///
/// Теперь аккаунт спрашивается при подключении, ещё раз сразу после подписки и
/// на событиях клиента, пока не узнан (не чаще <see cref="RetryGap"/>). Та же
/// история и то же лечение, что у списка чемпионов (<see cref="OwnedChamps"/>).
/// </summary>
public sealed class AccountWatch(Func<CancellationToken, Task<(string? Puuid, string? Name)>> fetch)
{
    /// Не чаще этого спрашивать на событиях, пока аккаунт не узнан: события
    /// драфта и лобби идут по нескольку в секунду.
    public TimeSpan RetryGap { get; init; } = TimeSpan.FromSeconds(3);

    private readonly object _gate = new();
    private string? _puuid;
    private DateTime _lastTry = DateTime.MinValue;
    private bool _saidUnknown;

    /// puuid вошедшего; null — клиент ещё не сказал.
    public string? Puuid { get { lock (_gate) return _puuid; } }

    /// Аккаунт не узнан, и с прошлого вопроса прошло <see cref="RetryGap"/>.
    public bool Due
    {
        get { lock (_gate) return _puuid is null && DateTime.UtcNow - _lastTry >= RetryGap; }
    }

    /// <summary>
    /// Спросить клиент. Вернёт (puuid, ник), только если вошёл НОВЫЙ игрок:
    /// впервые узнан или сменился. Тот же игрок и пустой ответ — null: пустой
    /// ответ при известном аккаунте значит «клиент между аккаунтами», прежний
    /// не затирается. why — в журнал программы.
    /// </summary>
    public async Task<(string Puuid, string? Name)?> CheckAsync(string why, CancellationToken ct)
    {
        lock (_gate) _lastTry = DateTime.UtcNow;
        (string? Puuid, string? Name) got;
        try { got = await fetch(ct); }
        catch { got = (null, null); }

        lock (_gate)
        {
            if (string.IsNullOrEmpty(got.Puuid))
            {
                if (_puuid is null && !_saidUnknown)
                {
                    _saidUnknown = true;
                    Log.Write($"аккаунт ({why}): клиент ещё не знает игрока");
                }
                return null;
            }
            if (got.Puuid == _puuid) return null;
            _puuid = got.Puuid;
        }
        // Начало puuid — ключ в pools.json: по нему видно, чьи пулы на экране.
        Log.Write($"аккаунт ({why}): {got.Puuid[..Math.Min(8, got.Puuid.Length)]}");
        return (got.Puuid, got.Name);
    }
}
