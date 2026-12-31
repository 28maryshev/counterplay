using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Counterplay;

/// <summary>Разобранное событие OnJsonApiEvent.</summary>
public sealed record LcuEvent(string Uri, string EventType, JsonElement Data);

/// <summary>
/// WebSocket к LCU (протокол WAMP). Подписывается на все JSON-события
/// и отдаёт их потоком; фильтрация по uri — на стороне потребителя.
/// </summary>
public sealed class LcuEventSocket : IAsyncDisposable
{
    private readonly LcuCredentials _creds;
    private ClientWebSocket? _ws;

    public LcuEventSocket(LcuCredentials creds) => _creds = creds;

    public async Task ConnectAsync(CancellationToken ct)
    {
        _ws = new ClientWebSocket();
        _ws.Options.SetRequestHeader("Authorization", _creds.AuthHeader);
        // Тот же самоподписанный серт LCU на localhost.
        _ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;

        // Keepalive-пинги: помогают ОС быстрее заметить мёртвый TCP. Основную
        // защиту от «полуоткрытого» сокета даёт таймаут приёма в ReadEventsAsync.
        _ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);

        // Новое соединение — новое чтение: задел от прошлого сокета уже мёртв.
        _pendingRead = null;

        await _ws.ConnectAsync(_creds.WsUri, ct);

        // WAMP: [5, topic] = SUBSCRIBE. Подписываемся на все события, фильтруем по uri ниже.
        await SendAsync("[5,\"OnJsonApiEvent\"]", ct);
    }

    private Task SendAsync(string json, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        return _ws!.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
    }

    // Тишина в сокете — ещё НЕ обрыв: сидя в лобби, клиент может не слать
    // событий сколько угодно. По истечении этого срока пробуем ПИСАТЬ в сокет:
    // живое соединение примет отправку, мёртвое бросит исключение — вот это и
    // есть обрыв.
    private const int RecvTimeoutSec = 60;

    /// <summary>
    /// Служебное событие «будильника» (<see cref="WakeAt"/>): от клиента его не
    /// бывает, данных в нём нет.
    /// </summary>
    public const string WakeUri = "counterplay:wake";

    // Когда отдать будильник (UTC); MaxValue — не нужен.
    private DateTime _wakeAt = DateTime.MaxValue;

    /// <summary>
    /// Отдать в поток событие <see cref="WakeUri"/> в этот момент. События
    /// клиента его не сбивают; новый вызов заменяет прежний, MaxValue — снять.
    /// Сработав, будильник снимается сам.
    ///
    /// Зачем: подбор держится на союзнике, который быстро перебирает
    /// чемпионов, пока тот не успокоится на 5 секунд (<see cref="AllyWaver"/>).
    /// Покой — это как раз отсутствие событий, и без будильника отпустить
    /// подбор было бы не на чем. Звать между событиями, из того же цикла, что
    /// читает поток: пока цикл разбирает событие, чтение стоит на yield.
    /// </summary>
    public void WakeAt(DateTime utc) => _wakeAt = utc;

    // Начатое, но ещё не завершённое чтение. Живёт МЕЖДУ проходами цикла — и это
    // здесь главное.
    //
    // Раньше таймаут тишины делался отменой самого чтения. Но отмена операции
    // WebSocket в .NET не «прекращает ожидание», а РВЁТ соединение: сокет уходит
    // в Aborted, и следующая отправка гарантированно падает. То есть программа
    // сама убивала связь каждую минуту тишины, объявляла «соединение потеряно» и
    // переподключалась — в лобби это повторялось раз в пару минут.
    //
    // Поэтому чтение больше не отменяем. Ждём его вместе с таймером: сработал
    // таймер — проверяем сокет отправкой, а чтение остаётся висеть и дождётся
    // своего события.
    private Task<WebSocketReceiveResult>? _pendingRead;

    public async IAsyncEnumerable<LcuEvent> ReadEventsAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        var sb = new StringBuilder();

        while (_ws!.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            sb.Clear();
            bool endOfMessage = false;
            bool silent = false;      // истёк таймаут приёма — сокет проверим отправкой
            bool woke = false;        // настал будильник (WakeAt) — отдать WakeUri
            while (!endOfMessage)
            {
                // Буфер отдаём одному чтению за раз: пока оно не завершилось,
                // трогать буфер нельзя.
                _pendingRead ??= _ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);

                // Будильник раньше таймаута тишины — ждём до него. Только между
                // сообщениями: разорвать начатое сообщение нечем.
                var wait = TimeSpan.FromSeconds(RecvTimeoutSec);
                var wakeIn = _wakeAt - DateTime.UtcNow;
                var alarm = sb.Length == 0 && wakeIn < wait;
                if (alarm) wait = wakeIn > TimeSpan.Zero ? wakeIn : TimeSpan.Zero;

                // Таймер снимаем сразу, как только чтение вернулось: события
                // идут часто, и брошенные таймеры копились бы сотнями.
                using var tickCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var tick = Task.Delay(wait, tickCts.Token);
                // Пришедшее событие важнее будильника: при обоих готовых WhenAny
                // отдаёт первое по списку.
                var done = await Task.WhenAny(_pendingRead, tick);
                tickCts.Cancel();
                if (done != _pendingRead)
                {
                    if (alarm) { woke = true; break; }
                    // Событий давно не было. Само по себе это нормально (тихое
                    // лобби) — проверяем сокет отправкой ниже, а чтение пусть
                    // ждёт дальше.
                    silent = true;
                    break;
                }

                var result = await _pendingRead;   // исключения отсюда — настоящий обрыв
                _pendingRead = null;

                if (result.MessageType == WebSocketMessageType.Close)
                    yield break;
                sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                endOfMessage = result.EndOfMessage;
            }

            if (woke)
            {
                // Чтение остаётся висеть и дождётся своего события.
                _wakeAt = DateTime.MaxValue;
                yield return new LcuEvent(WakeUri, "Wake", default);
                continue;
            }

            if (silent)
            {
                // Пере-подписка как пинг: для LCU повторный SUBSCRIBE безвреден,
                // а нам важен сам факт успешной записи в сокет.
                try { await SendAsync("[5,\"OnJsonApiEvent\"]", ct); }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    throw new IOException("LCU socket is dead — reconnecting", e);
                }
                continue;
            }

            if (sb.Length == 0) continue;

            var text = sb.ToString();
            // Дешёвый префильтр: подписка идёт на ВСЕ события, но нам нужны
            // только две темы. При переходе в игру клиент шлёт лавину событий —
            // полный JSON-парсинг каждого зря грузит CPU и тормозит вычитку
            // сокета. Пропускаем нерелевантные ещё до парсинга по подстроке uri.
            if (!IsRelevant(text)) continue;

            if (TryParse(text) is { } ev) yield return ev;
        }
    }

    // URI, на которые реагирует потребитель (см. Program.RunSessionAsync).
    // current-summoner нужен, чтобы смену аккаунта в клиенте заметить сразу, а
    // не на следующем тике фонового обновления (до минуты ожидания).
    //
    // ВАЖНО: добавил ветку в Program — добавь тему и сюда. Забытое лобби стоило
    // целой поломки: состав пати читался только при запуске, и программа считала
    // напарником случайного союзника с чемпионом из пула друга. Список чемпионов
    // аккаунта (15.11) — та же история: клиент присылает его событием, а без
    // темы здесь отметок «нет на аккаунте» не было весь сеанс. Темы проверяет
    // tests/OwnedChamps.
    public const string RunesUri = "/lol-perks/v1/";   // страницу рун сменили в самом клиенте

    public static bool IsRelevant(string text) =>
        text.Contains("/lol-champ-select/v1/session",     StringComparison.Ordinal) ||
        text.Contains("/lol-gameflow/v1/session",         StringComparison.Ordinal) ||
        text.Contains("/lol-lobby/v2/lobby",              StringComparison.Ordinal) ||
        text.Contains("/lol-summoner/v1/current-summoner", StringComparison.Ordinal) ||
        text.Contains(RunesUri,                           StringComparison.Ordinal) ||
        text.Contains(OwnedChamps.EventUri,               StringComparison.Ordinal);

    // Формат события: [8, "OnJsonApiEvent", { data, eventType, uri }]
    private static LcuEvent? TryParse(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 3) return null;
            if (root[0].GetInt32() != 8) return null; // 8 = EVENT

            var payload = root[2];
            var uri  = payload.GetProperty("uri").GetString() ?? "";
            var type = payload.GetProperty("eventType").GetString() ?? "";
            var data = payload.GetProperty("data").Clone(); // переживёт Dispose() документа
            return new LcuEvent(uri, type, data);
        }
        catch
        {
            return null; // не та форма сообщения — игнорируем
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_ws is { State: WebSocketState.Open })
        {
            try { await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); }
            catch { /* ignore */ }
        }
        _ws?.Dispose();
    }
}
