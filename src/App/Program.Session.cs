using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Counterplay;
using Velopack;
using Velopack.Sources;

// Program — сессия клиента: события чемп-селекта и игры, драфт в окно.
partial class Program
{
    /// Обновить профиль игрока (ранг, LP, график) текущей сессии клиента;
    /// null — клиента нет. Нужно синхронизации: приехали игры с другого
    /// компьютера — профиль перерисовывается сразу, а не через минуту.
    private static Func<Task>? _refreshSession;

    // Бакеты, за которыми уже ходили в этом запуске: одна попытка на бакет.
    private static readonly HashSet<string> _bucketFetched = [];

    // ── Одна сессия клиента ────────────────────────────────────────────────────

    static async Task RunSessionAsync(OverlayWindow overlay, LcuCredentials creds, CancellationToken ct)
    {
        using var http = new LcuHttpClient(creds);

        // Язык клиента LoL — лучшая подсказка, чем язык Windows: человек с
        // английской системой, играющий в русский клиент, ждёт русский интерфейс
        // (у него и имена чемпионов русские). Ручной выбор это не трогает.
        _ = Task.Run(async () =>
        {
            try
            {
                var (code, body) = await http.GetAsync("/riotclient/region-locale", ct);
                if (code is < 200 or >= 300) return;
                using var doc = JsonDocument.Parse(body);
                var locale = doc.RootElement.TryGetProperty("locale", out var l) ? l.GetString() : null;
                if (Loc.FromClientLocale(locale) is { } lang)
                    overlay.Dispatcher.Invoke(() => Loc.SetLanguageAuto(lang));
            }
            catch { /* старый клиент или нет такого эндпоинта — остаёмся на языке Windows */ }
        }, ct);

        // Ждём пока LCU реально поднимется (lockfile появляется раньше первых ответов).
        // Ждём НЕ вечно: если клиент закрылся или lockfile протух (порт/пароль от
        // прошлой сессии), выходим — внешний цикл перечитает свежие креды.
        overlay.ShowStatus(Loc.T("status.lcuStarting"));
        var waitStart = DateTime.UtcNow;
        while (true)
        {
            try
            {
                var (s, _) = await http.GetAsync("/lol-gameflow/v1/availability", ct);
                if (s != 0) break;
            }
            catch (HttpRequestException)
            {
                if (!LcuFinder.IsClientRunning() || DateTime.UtcNow - waitStart > TimeSpan.FromSeconds(30))
                    return; // клиента нет или креды мертвы — начинаем заново
                await Task.Delay(2000, ct);
            }
        }

        // LCU ответил — соединение живо. Теперь слежению за окном разрешён
        // авто-возврат оверлея из трея (до этого он подавлен, чтобы на старте не
        // показывать «ожидание клиента»).
        overlay.SetLcuReady(true);

        // Ранг мог ещё не прочитаться — тогда берём запомненный с прошлого раза и
        // базу не трогаем. Раньше на его месте молча оказывался «изумруд», и
        // программа качала чужую базу, а следом свою.
        var tierBucket = await PlayerInfo.GetTierBucketAsync(http, ct)
                         ?? Settings.GetString("dataBucket");
        // Дуо считается по ВЫСШЕМУ бакету из двух: иначе у двоих в одном драфте
        // разные базовые винрейты, и подсказки расходятся при полностью совпавших
        // остальных данных. Поднимаем ЗДЕСЬ, до всего остального, — этим же
        // значением дальше качается база и собирается движок, а смена бакета сама
        // триггерит подкачку нужной базы.
        tierBucket = DuoShare.RaiseBucket(tierBucket) ?? tierBucket;
        // Запоминаем ранг для скачивания нужной базы на следующем запуске. Если
        // ранг сменился (поднялся), а на диске база ДРУГОГО одиночного бакета —
        // она не содержит его данных, поэтому подкачаем нужную сразу. Общая
        // база ("all") содержит все бакеты — до-качка не нужна.
        if (tierBucket is not null) Settings.Set("dataBucket", tierBucket);
        var loaded = DataDb.CurrentBucket;
        if (tierBucket is not null && loaded is not null && loaded != "all" && loaded != tierBucket
            && _bucketFetched.Add(tierBucket))
            // Add() — не только проверка ранга, но и защита от петли: если
            // закачка не довела до конца (оборвалась сеть, не записался тег),
            // переподключение к клиенту не должно тянуть базу снова и снова.
            //
            // ФОНОМ, как и на запуске. Раньше тут стоял EnsureAsync с экраном
            // загрузки — и это был последний путь, по которому программа могла
            // пропасть посреди сеанса: ранг читается уже после подключения к
            // клиенту, то есть человек к тому моменту сидит в лобби.
            //
            // Заодно снимается двойная закачка. Видно в журнале живого запуска:
            // запуск начал тянуть базу золота, следом ранг прочитался — и та же
            // база поехала ВТОРОЙ раз, 64 МБ вместо 32. Замок внутри
            // UpdateInBackgroundAsync пропустит только одну; до эло игрока
            // движок поработает на соседнем бакете, что несравнимо лучше
            // экрана загрузки.
            StartDbUpdate(overlay, tierBucket, ct);

        var mastery = await PlayerInfo.GetMasteryAsync(http, ct); // пул игрока (комфорт)
        // Чемпионы аккаунта: которых нет — помечаем в рекомендациях «нет чемпиона».
        // Только что запущенный клиент отвечает 404 и шлёт список событием позже.
        var owned = new OwnedChamps(c => PlayerInfo.GetOwnedChampionsAsync(http, c),
                                    overlay.SetOwnedChampions);
        await owned.LoadAsync("подключение", ct);
        // Аккаунт (puuid) — ключ пулов чемпионов: подгружаем набор этого игрока.
        // Только что запущенный клиент отвечает 404 — тогда аккаунт спросим
        // ещё раз после подписки и на событиях (AccountWatch).
        var account = new AccountWatch(c => PlayerInfo.GetAccountAsync(http, c));
        var firstAccount = await account.CheckAsync("подключение", ct);
        PoolStore.SetAccount(firstAccount?.Puuid, firstAccount?.Name);
        FlashSide.SetAccount(firstAccount?.Puuid);

        // Обмен наигранностью с напарником по дуо-пулу: своё выкладываем, его
        // забираем в кэш. С пути запуска это снято намеренно — нынешний драфт
        // считается на ПРОШЛОМ снимке (его берёт оверлей из кэша), а забранное
        // пригодится следующему. Сеть на старте мы однажды уже убирали целиком,
        // возвращать её сюда незачем.
        StartDuoShareWatcher(() => mastery, ct);

        // Клиент назвал аккаунт — раньше этого синхронизироваться не с чем:
        // адрес строки на сервере считается из пароля И профиля.
        _ = SyncClient.AutoAsync(account.Puuid, "запуск", ct);

        // Импорт рун и билда прямо в клиент — по кнопкам в панели.
        overlay.ApplyRunesHandler  = (page, id, name) => RunesImporter.ApplyRunesAsync(http, page, id, name, ct);
        overlay.Slots = new SlotsClient(() => RuneSlots.ReadAsync(http, ct),
                                        (seen, want) => RuneSlots.WriteAsync(http, seen, want, ct),
                                        id => RuneSlots.EnableAsync(http, id, ct));
        overlay.FollowAccount();
        overlay.ExportItemPageHandler = (page, name) => RunesImporter.ExportItemPageAsync(http, page, name, ct);
        overlay.ApplySpellsHandler = spells => RunesImporter.ApplySpellsAsync(http, spells, ct);
        overlay.ExportBuildHandler = (core, full, alt, role, id, name) =>
            RunesImporter.ExportItemSetAsync(http, core, full, alt, role, id, name, ct);

        // Id моих текущих действий пика/бана — обновляются на каждом снимке сессии.
        // Кнопки в оверлее (навести/залочить/забанить) используют именно их.
        // -1 = действия нет (id 0 — валидный: в кастомках нумерация с нуля).
        int myPickActionId = -1;
        int myBanActionId  = -1;
        // Очередь текущей игры — из геймфлоу: по ней драфт Swiftplay не
        // показывается, а ARAM: Mayhem идёт как ARAM (см. ForQueue).
        int queueId = 0;
        // Исход каждого действия — в отчёт о действиях за драфт (Program.ClientActions).
        overlay.HoverHandler    = Tracked(ClientActionStats.Hover, () => myPickActionId,
                                          (a, c) => RunesImporter.HoverChampionAsync(http, a, c, ct));
        overlay.LockHandler     = Tracked(ClientActionStats.Pick, () => myPickActionId,
                                          (a, c) => RunesImporter.LockChampionAsync(http, a, c, ct));
        overlay.BanHoverHandler = Tracked(ClientActionStats.BanHover, () => myBanActionId,
                                          (a, c) => RunesImporter.HoverChampionAsync(http, a, c, ct));
        overlay.BanLockHandler  = Tracked(ClientActionStats.Ban, () => myBanActionId,
                                          (a, c) => RunesImporter.LockChampionAsync(http, a, c, ct));
        // Кнопки фраз — в чат драфта; беседу DraftChat находит сам при каждой отправке.
        overlay.ChatHandler     = text => DraftChat.SendAsync(http, text, ct);

        RecommendationEngine? engine = null;
        // Закрыть движок при ЛЮБОМ выходе: обрыв связи выходит отсюда
        // исключением, и брошенный движок держал базу до перезапуска.
        using var closeEngine = EngineSwap.CloseOnExit(() => engine);
        var engineSwap = new EngineSwap();
        // Скачанное фоном могло дождаться этого момента — сейчас движка ещё нет,
        // базу никто не держит.
        DataDb.ApplySwap();
        var dbPath = RecommendationEngine.FindDb();
        if (dbPath is not null)
        {
            // Ранг ещё неизвестен — собираем движок на середине шкалы: без него
            // не будет ни тир-листа, ни подбора, а прочитается ранг событием
            // ниже, и движок пересоберётся уже под него.
            engine = RecommendationEngine.Create(dbPath, tierBucket ?? "emerald");
            engine.Mastery = mastery;
            overlay.SetEngine(engine);   // окну настроек пула — считать WR/дельту связок
            overlay.ShowReady();
        }
        else
        {
            overlay.ShowStatus(Loc.T("status.noDb"));
        }

        /// <summary>
        /// Применить скачанную фоном базу и пересобрать движок.
        ///
        /// Зовётся только между драфтами. Подмена требует закрыть соединение с
        /// базой, а посреди драфта это отняло бы рекомендации на те полсекунды,
        /// ради которых программу и открывают. Подмена не вышла — движок всё
        /// равно собирается, на прежней базе (см. <see cref="EngineSwap"/>).
        /// </summary>
        void ApplyNewDbIfReady()
        {
            if (!engineSwap.Due) return;
            try
            {
                var old = engine;
                engine = null;          // закрытый движок наружу не отдаём
                engine = engineSwap.Apply(old, () =>
                {
                    dbPath = RecommendationEngine.FindDb();
                    if (dbPath is null) return null;
                    var fresh = RecommendationEngine.Create(dbPath, tierBucket ?? "emerald");
                    fresh.Mastery = mastery;
                    return fresh;
                }, out var swapped);
                if (engine is not null) overlay.SetEngine(engine);
                Log.Write(swapped ? "движок пересобран на свежей базе"
                                  : $"движок пересобран на прежней базе, подмена — через {EngineSwap.RetryPause.TotalMinutes:0} мин");
            }
            catch (Exception ex)
            {
                Log.Write($"пересборка движка на свежей базе не удалась: {ex.Message}");
            }
        }

        // Синк фазы геймфлоу при (ПЕРЕ)подключении. Подписка на события отдаёт
        // только БУДУЩИЕ события, а не текущее состояние: если сокет умер во время
        // игры и ожил после (клиент перезапустил UX / сеть моргнула), событие
        // «конец игры» прошло мимо — без этого синка _gameActive застрял бы в true
        // и оверлей навсегда остался бы в трее (ровно симптом «висит в процессах,
        // но окно не возвращается»). Читаем фазу явно и приводим видимость в норму.
        try
        {
            var (gfCode, gfBody) = await http.GetAsync("/lol-gameflow/v1/session", ct);
            if (gfCode == 200)
            {
                using var gdoc = JsonDocument.Parse(gfBody);
                var phase = PhaseOf(gdoc.RootElement);
                queueId = QueueIdOf(gdoc.RootElement);
                _restartSafe = phase != "ChampSelect";
                if (phase is "GameStart" or "InProgress" or "Reconnect")
                {
                    _restartSafe = false;
                    overlay.SetGameActive(true);
                    // По умолчанию прячемся: прозрачное topmost-окно мешает входу
                    // в игру. Настройкой это можно отключить.
                    if (!AppSettings.Current.KeepDuringGame) overlay.HideToTray();
                }
                else if (phase != "ChampSelect")
                {
                    // Только снимаем игровой флаг + задаём текст. Сам возврат из
                    // трея делает слежение за окном (уважая ручное скрытие и
                    // видимость клиента) — не форсим, иначе окно всплывало бы не к
                    // месту (в т.ч. на старте с автозапуском).
                    overlay.SetGameActive(false);
                    overlay.ShowReadyPhase(phase);
                }
            }
        }
        catch { /* геймфлоу временно недоступен — не критично */ }

        // Уже в чемп-выборе? — сразу покажем рекомендации
        var (initCode, initBody) = await http.GetAsync("/lol-champ-select/v1/session", ct);
        if (initCode == 200)
        {
            using var doc = JsonDocument.Parse(initBody);
            FlashSide.SeeDraft(doc.RootElement);
            if (ForQueue(ChampSelectParser.Parse(doc.RootElement), queueId) is { } draft)
            {
                myPickActionId = draft.MyPickActionId;
                myBanActionId  = draft.MyBanActionId;
                overlay.UpdateRecommendations(
                    draft.IsAram ? engine?.RecommendAram(draft, AppSettings.Current.DraftCount)
                                 : engine?.Recommend(draft, AppSettings.Current.DraftCount),
                    draft, engine);
            }
        }

        // Сменили аккаунт в клиенте (или клиент только теперь узнал игрока) —
        // перечитываем ВСЁ, что к нему привязано. Без этого панель ждала бы
        // следующего тика фонового обновления (до минуты) и показывала бы ранг
        // с пулом прошлого игрока.
        async Task ReloadAccountAsync(string why)
        {
            try
            {
                // null — тот же игрок или клиент между аккаунтами (вышли, ещё не
                // вошли): ничего не трогаем, дождёмся события о новом игроке.
                if (await account.CheckAsync(why, ct) is not { } got) return;
                var (puuid, name) = got;
                PoolStore.SetAccount(puuid, name);
                FlashSide.SetAccount(puuid);
                // Кнопки пула — сразу: ниже ранг может не прочитаться, и выход
                // до перерисовки оставил бы на экране пулы прежнего аккаунта.
                overlay.RefreshPoolMode();
                overlay.FollowAccount();

                // Синхронизация — и здесь, а не только при старте. Программа
                // часто стартует раньше, чем игрок вошёл в клиент (автозапуск с
                // Windows): тогда аккаунта при старте нет, синхронизация при
                // старте пропускается, а пулы и игры с другого компьютера не
                // приезжали до конца первой игры. Владелец так и увидел «пропали
                // дуо-пул, новый пул и свежая история» — на диске всё было.
                _ = SyncClient.AutoAsync(puuid, "вход в аккаунт", ct);

                // Чемпионы у нового аккаунта свои: прежний список забываем.
                owned.Forget();
                await owned.LoadAsync("вход в аккаунт", ct);

                // Эло у нового аккаунта своё: и пул чемпионов, и рекомендации
                // считаются по нему.
                // Ранг ещё не прочитался — оставляем прежний бакет. Иначе на
                // каждом старте качали бы базу «по умолчанию», а следом свою.
                var bucket = await PlayerInfo.GetTierBucketAsync(http, ct)
                             ?? Settings.GetString("dataBucket");
                if (bucket is null)
                {
                    Log.Write("ранг ещё не читается, база подождёт до следующего события");
                    return;
                }
                Settings.Set("dataBucket", bucket);
                mastery = await PlayerInfo.GetMasteryAsync(http, ct);

                if (engine is not null)
                {
                    // Бакет базы зашит в движок при создании — под новое эло его
                    // пересобираем (данные уже на диске, это дёшево).
                    // И тут по высшему: иначе пересборка под новое эло вернула
                    // бы движок на свой бакет, а напарников остался бы в прошлом.
                    bucket = DuoShare.RaiseBucket(bucket) ?? bucket;
                    if (bucket != tierBucket && dbPath is not null)
                    {
                        tierBucket = bucket;
                        // Прежний закрываем: он держал базу открытой, а SQLite в
                        // режиме WAL не отпускает файл даже на чтении. Брошенное
                        // соединение означало бы, что скачанную фоном базу уже
                        // никогда не подменить.
                        var old = engine;
                        engine = RecommendationEngine.Create(dbPath, bucket);
                        overlay.SetEngine(engine);
                        old.Dispose();
                    }
                    engine.Mastery = mastery;
                }

                overlay.RefreshPoolMode();        // пул нового игрока
                await RefreshSessionAsync();      // ник, ранг, LP, последние игры
            }
            catch { /* клиент в переходном состоянии — попробуем на следующем событии */ }
        }

        // Трекер сессии для экрана ожидания (ранг/LP/последние игры/винрейт).
        async Task RefreshSessionAsync()
        {
            // Доля роли — из движка: ею достраиваются роли в прошлых играх.
            // Клиент их отдаёт, но верны они только на бот-линии, остальное он
            // путает (замер: полная раскладка сходится в 16% команд).
            Func<int, string, double>? shares = engine is null ? null : engine.RoleShare;
            try { overlay.ShowSession(await SessionTracker.RefreshAsync(http, ct, shares)); }
            catch { /* LCU временно недоступен — пропускаем обновление */ }
        }
        await RefreshSessionAsync();
        _refreshSession = RefreshSessionAsync;

        // Периодическое обновление трекера: история матчей LCU появляется с
        // задержкой после конца игры — событие EndOfGame может прийти раньше её.
        // Раз в минуту тихо догоняем (2 лёгких GET к локальному LCU).
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(60), ct); }
                catch (OperationCanceledException) { return; }
                await RefreshSessionAsync();
            }
        }, ct);

        // Состав пати на момент запуска: событие о лобби придёт только когда оно
        // изменится, а программу вполне могли включить с уже собранным лобби.
        async Task RefreshPartyAsync()
        {
            try
            {
                var (code, body) = await http.GetAsync("/lol-lobby/v2/lobby", ct);
                if (code == 200)
                    Party.Update(System.Text.Json.JsonDocument.Parse(body).RootElement);
            }
            catch { /* лобби нет или клиент занят — узнаем из события */ }
        }
        await RefreshPartyAsync();

        await using var socket = new LcuEventSocket(creds);
        await socket.ConnectAsync(ct);
        // WebSocket открылся — клиент принял пароль: это и есть «подключились».
        ReportClientConnected(creds, ct);
        // Клиент мог узнать игрока, пока собирался движок, — до подписки, и
        // событие о входе ушло мимо (01.12: программа спросила на 9-й секунде
        // после запуска клиента, клиент узнал игрока на 9,8-й). Подписка уже
        // есть — спросить ещё раз: всё, что позже, придёт событием.
        if (account.Puuid is null) await ReloadAccountAsync("после подписки");

        var lastHash = "";
        var draftTray = new DraftTray(overlay, ct); // окно и трей по таймеру драфта
        // История ховеров своей команды за текущий драфт (cellId → чемпионы):
        // союзники в фазе банов перебирают несколько чемпионов — баны считаются
        // по всему показанному пулу, а не только по текущему наведению.
        var hoverHistory = new Dictionary<int, HashSet<int>>();
        // Кто из союзников быстро перебирает чемпионов: подбор держится, пока он
        // не успокоится, и центр не скачет за каждым наведением.
        var waver = new AllyWaver();
        // Последнее событие драфта: по будильнику сокета (союзник успокоился,
        // а событий нет) оно разбирается заново.
        LcuEvent? lastDraftEvent = null;
        // Вражеские баны уже показывались в этом драфте. Нужно одной строке
        // журнала: когда клиент их раскрывает — ещё в фазе банов или уже с
        // первым пиком (от этого зависит, увидит ли их панель банов).
        bool theirBansSeen = false;

        await foreach (var got in socket.ReadEventsAsync(ct))
        {
            // Будильник (AllyWaver.NextCalm): клиент молчит, а союзник успокоился —
            // разбираем последний снимок драфта заново, со свежим временем.
            var replay = got.Uri == LcuEventSocket.WakeUri;
            var ev = replay ? lastDraftEvent : got;
            if (ev is null) continue;
            if (!replay && ev.Uri == "/lol-champ-select/v1/session")
                lastDraftEvent = ev.EventType == "Delete" ? null : ev;
            // Аккаунт всё ещё не узнан — спросить на любом событии клиента
            // (не чаще AccountWatch.RetryGap).
            if (account.Due) await ReloadAccountAsync("повтор");
            if (owned.TryHandle(ev)) continue;   // список чемпионов аккаунта

            switch (ev.Uri)
            {
                case "/lol-summoner/v1/current-summoner":
                    await ReloadAccountAsync("смена в клиенте");
                    break;

                // Состав пати: кто со мной в лобби. Нужен, чтобы в драфте узнать
                // напарника по человеку. Delete (лобби закрылось) пропускаем —
                // оно исчезает при переходе в чемп-селект, то есть ровно тогда,
                // когда напарник и нужен.
                case "/lol-lobby/v2/lobby":
                    if (ev.EventType != "Delete") Party.Update(ev.Data);
                    break;

                case "/lol-gameflow/v1/session":
                    var phase = PhaseOf(ev.Data);
                    var gameQueue = QueueIdOf(ev.Data);
                    if (gameQueue > 0) queueId = gameQueue;
                    // Программу могли запустить, когда лобби уже собрано: события
                    // о нём тогда не будет, а начальный опрос пришёлся на момент
                    // без лобби. Пока состав неизвестен — переспрашиваем на каждой
                    // смене фазы, это один лёгкий запрос к локальному клиенту.
                    if (!Party.Known && phase is "Lobby" or "Matchmaking" or "ReadyCheck" or "ChampSelect")
                        await RefreshPartyAsync();
                    // Очередь лобби сменилась → подставляем режим пула, запомненный
                    // для НЕЁ (соло-дуо не переезжает во флекс, и наоборот).
                    if (QueueKeyOf(ev.Data) is { } qk && PoolStore.SetQueue(qk))
                        overlay.RefreshPoolMode();
                    // Драфт кончился — отчёт о действиях в нём (один: счётчики обнуляются).
                    if (phase != "ChampSelect") FlushClientActions();
                    // Фаза геймфлоу — единственный источник правды для трея.
                    if (phase is "GameStart" or "InProgress" or "Reconnect")
                    {
                        _restartSafe = false;      // не перезапускаемся посреди игры
                        // Игра идёт — оверлей скрыт в трее (не разворачиваем ни при каких
                        // событиях, иначе прозрачное topmost-окно блокирует вход в игру).
                        overlay.SetGameActive(true);
                        if (!AppSettings.Current.KeepDuringGame) overlay.HideToTray();
                        lastHash = "";
                    }
                    else if (phase != "ChampSelect")
                    {
                        // Драфта нет — самое время подменить скачанную фоном базу
                        // и поставить скачанное обновление.
                        _restartSafe = true;
                        ApplyNewDbIfReady();
                        ApplyUpdateIfIdle(overlay);
                        // Меню/лобби/конец игры — возвращаем оверлей из трея.
                        overlay.SetGameActive(false);
                        overlay.RestoreFromTray();
                        overlay.UpdateRecommendations(null, null);
                        // Меню/лобби/конец игры — программа простаивает: показываем
                        // сноску о программе и карусель советов вместо «Готов».
                        overlay.ShowReadyPhase(phase);
                        // После игры (EndOfGame) ранг/LP обновились — перечитываем трекер.
                        await RefreshSessionAsync();
                        // И отдаём свежую историю на сервер. Главный момент из
                        // всех: именно здесь появляются новые игры и связки.
                        _ = SyncClient.AutoAsync(PoolStore.AccountPuuid, "после игры", ct);
                        lastHash = "";
                        draftTray.Ended(); // новый драфт снова снимет ручное скрытие
                        hoverHistory.Clear();
                        waver.Reset();
                        lastDraftEvent = null;
                        socket.WakeAt(DateTime.MaxValue);
                        theirBansSeen = false;
                    }
                    // ChampSelect: НЕ восстанавливаем здесь — показ управляется
                    // обработчиком champ-select и флагом _inTray. Иначе разворачивали бы
                    // окно обратно во время FINALIZATION (за 5с до игры).
                    break;

                case "/lol-champ-select/v1/session":
                    if (ev.EventType == "Delete")
                    {
                        // Конец драфта: в игру или дродж. НЕ восстанавливаем из трея —
                        // видимостью управляет фаза геймфлоу (Lobby/EndOfGame вернёт окно,
                        // GameStart оставит скрытым). Иначе при входе в игру окно всплывёт.
                        draftTray.Ended();
                        RunesDraftEnded();
                        overlay.UpdateRecommendations(null, null);
                        // Не просто статус: окно должно вернуться на экран готовности
                        // той фазы, в которой клиент уже находится (см. DraftEnded).
                        overlay.DraftEnded(); // подавится, если в трее
                        _restartSafe = true;  // драфт кончился — можно и то, и другое
                        ApplyNewDbIfReady();
                        ApplyUpdateIfIdle(overlay);
                        lastHash = "";
                        hoverHistory.Clear();
                        waver.Reset();
                        lastDraftEvent = null;
                        socket.WakeAt(DateTime.MaxValue);
                        theirBansSeen = false;
                    }
                    else
                    {
                        _restartSafe = false;   // идёт драфт — не до перезапуска
                        _ = owned.EnsureAsync(ct);   // списка чемпионов всё нет — спросить ещё
                        FlashSide.SeeDraft(ev.Data);
                        if (ForQueue(ChampSelectParser.Parse(ev.Data), queueId) is not { } draft) break;
                        // До отпечатка: «успокоился» меняет подбор без всякой
                        // перемены в самом драфте. В ARAM наведений нет. Покой
                        // наступает без событий — на него будильник сокета.
                        if (!draft.IsAram)
                        {
                            draft = draft with { HeldPicks = waver.Observe(draft, DateTime.UtcNow) };
                            socket.WakeAt(waver.NextCalm);
                        }
                        myPickActionId = draft.MyPickActionId;
                        myBanActionId  = draft.MyBanActionId;
                        // Выданная роль — в журнал игр: по ней следующая игра
                        // ляжет на свою линию (фаза планирования их и показывает).
                        if (!draft.IsAram && draft.Me is { ChampionId: > 0 } meNow)
                            SessionTracker.NoteDraftRole(meNow.ChampionId,
                                RecommendationEngine.LcuToDbRole(draft.MyPosition));

                        // За секунду до конца финализации — в трей; идёт драфт —
                        // окну можно на экран (DraftTray). Идёт ход пика —
                        // отсчёт в слотах тех, чей ход; мой — ещё и рамка центра
                        // за 8 секунд до конца. До отпечатка: остаток таймера в
                        // нём не участвует. Повтор по будильнику — старый снимок
                        // с устаревшим остатком: ни трей, ни отсчёт по нему не трогаем.
                        if (!replay)
                        {
                            var timer = DraftTimer.Parse(ev.Data);
                            DraftTimer.LogTurn(timer);   // настоящие сроки ходов — в журнал
                            draftTray.OnTimer(timer.Phase, timer.LeftMs);
                            overlay.SetPickTimer(timer.PickTurnDeadline(draft, DateTime.UtcNow), timer.TotalMs,
                                                 mine: draft.MyPickInProgress);
                        }

                        var hash = DraftHash(draft);
                        if (hash == lastHash) break;
                        lastHash = hash;

                        if (!theirBansSeen && draft.TheirTeamBans.Count > 0)
                        {
                            theirBansSeen = true;
                            Log.Write($"баны врагов открылись: {draft.TheirTeamBans.Count}, " +
                                      $"фаза банов {(draft.InBanPhase ? "ещё идёт" : "уже кончилась")}");
                        }

                        // Копим показанных командой чемпионов (пул на этот драфт).
                        foreach (var p in draft.MyTeam)
                        {
                            var idc = p.EffectiveChampionId;
                            if (idc == 0) continue;
                            if (!hoverHistory.TryGetValue(p.CellId, out var setc))
                                hoverHistory[p.CellId] = setc = [];
                            setc.Add(idc);
                        }

                        if (draft.IsAram)
                        {
                            overlay.UpdateRecommendations(
                                engine?.RecommendAram(draft, AppSettings.Current.DraftCount), draft, engine);
                            overlay.HideRunes();               // руны не в этом режиме
                        }
                        else if (draft.InBanPhase)
                        {
                            // Свой бан сделан — советовать нечего: окно показывает баны
                            // обеих команд, а подбор банов не считаем зря. В
                            // планировании окно показывает моих чемпионов на роли —
                            // советы банов посчитаются со стартом таймера банов.
                            // Наведения — копией: окно пересчитывает по ним советы после
                            // «не советовать» в своём потоке, а этот их дописывает.
                            overlay.UpdateBans(draft.MyBanDone || draft.InPlanning
                                                   ? [] : engine?.RecommendBans(draft, hoverHistory),
                                               draft, engine,
                                               hoverHistory.ToDictionary(kv => kv.Key, kv => new HashSet<int>(kv.Value)));
                            overlay.HideRunes();               // руны — на этапе пика, не банов
                            _runesShownFor = "";               // сбросить, чтобы после банов показать заново
                        }
                        else
                        {
                            var recs = engine?.Recommend(draft, AppSettings.Current.DraftCount);
                            overlay.UpdateRecommendations(recs, draft, engine);

                            // Руны: панель для МОЕГО чемпиона (залоченного или наведённого).
                            // Плюс предзагрузка топ-кандидатов — чтобы к моменту пика
                            // данные уже лежали в памяти и панель появилась мгновенно.
                            if (recs is { Count: > 0 })
                                RunesClient.Prefetch(recs.Select(r => r.ChampionId),
                                                     RecommendationEngine.LcuToDbRole(draft.MyPosition), ct);

                            // И сборки ВРАГОВ: по ним видно, кто из них правда
                            // купит предмет, которым нас «накажут». Без этого
                            // строка контр-предметов судит по одному классу и
                            // предлагает Посох серафима тем, кто его не берёт.
                            RunesClient.PrefetchRoles(
                                draft.TheirTeam.Where(p => p.EffectiveChampionId != 0)
                                     .Select(p => (p.EffectiveChampionId,
                                                   RecommendationEngine.LcuToDbRole(p.Position))), ct);
                            _ = UpdateRunesAsync(overlay, draft, ct);
                        }
                    }
                    break;
            }
        }

        draftTray.Ended();
        RunesDraftEnded();
        _refreshSession = null;     // движок закроет closeEngine — и при обрыве тоже
    }

    // Очередь текущего лобби из события геймфлоу: gameData.queue.id → наш ключ
    // (solo/flex/normal/aram). Нужна, чтобы режим пула помнился отдельно по очередям.
    // Очередь без подбора (Swiftplay) — свой ключ: пул там ни к чему, и
    // подсказка режима пула в её лобби молчит (PoolHint.Decide).
    static string? QueueKeyOf(JsonElement data)
    {
        var id = QueueIdOf(data);
        return SessionTracker.DraftHelp(id) ? SessionTracker.QueueOf(id) : PoolHint.NoDraftQueue;
    }

    // Номер очереди из события геймфлоу (gameData.queue.id); 0 — нет.
    static int QueueIdOf(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) return 0;
        if (!data.TryGetProperty("gameData", out var gd) || gd.ValueKind != JsonValueKind.Object) return 0;
        if (!gd.TryGetProperty("queue", out var q) || q.ValueKind != JsonValueKind.Object) return 0;
        return q.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number ? id.GetInt32() : 0;
    }

    // Драфт с поправкой на очередь: в Swiftplay подбора нет (null — драфт не
    // показываем), ARAM: Mayhem — ARAM во всём, даже если клиент не включил
    // скамейку (решение владельца, 24.10). Нормал помечается: в нём работает
    // режим «Тролл-пики» (TrollPicks), в ранкеде — нет.
    static DraftState? ForQueue(DraftState draft, int queueId) =>
        !SessionTracker.DraftHelp(queueId) ? null
        : SessionTracker.QueueOf(queueId) switch
        {
            "aram"   => draft with { IsAram = true },
            "normal" => draft with { IsNormal = true },
            _        => draft,
        };

    static string PhaseOf(JsonElement data) =>
        data.ValueKind == JsonValueKind.Object &&
        data.TryGetProperty("phase", out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString() ?? "" : "";

    // В хэш входит EffectiveChampionId (залок ИЛИ ховер) — иначе наведение
    // чемпиона не меняло бы хэш и рекомендации не пересчитывались бы до лока.
    // MyPickActionId/MyPickInProgress тоже обязаны быть в хэше: свап позицией/
    // очередью и наступление моего хода не меняют составы, но без перерисовки
    // оверлей держит устаревший драфт — кнопка лока не появляется или лочит
    // по старому action id.
    static string DraftHash(DraftState s) =>
        string.Join(",", s.MyTeam.Select(p  => $"{p.EffectiveChampionId}:{p.Position}")) + "|" +
        string.Join(",", s.TheirTeam.Select(p => $"{p.EffectiveChampionId}:{p.Position}")) + "|" +
        string.Join(",", s.MyTeamBans) + "|" +
        string.Join(",", s.TheirTeamBans) + "|" +
        string.Join(",", s.Bench) + "|" +
        // Планирование → баны: окно меняет моих чемпионов на советы банов.
        (s.InPlanning ? "plan" : s.InBanPhase ? "ban" : "pick") + "|" +
        $"{s.MyPickActionId}:{s.MyPickInProgress}|" +
        // Пустой бан (время вышло) не меняет списков банов, а окно обязано
        // перейти от советов к банам команд.
        $"{s.MyBanActionId}:{s.MyBanInProgress}:{s.MyBanDone}|" +
        string.Join(",", s.ActiveCells) + $":{s.FirstPickCell}|" +
        // Подбор начали или перестали держать на союзнике — он другой, хотя
        // составы те же.
        string.Join(";", (s.HeldPicks ?? new Dictionary<int, int>())
            .OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}:{kv.Value}"));
}
