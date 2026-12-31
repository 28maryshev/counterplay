using System.Text.Json;

namespace Counterplay;

/// <summary>
/// Кто со мной в пати — по ЧЕЛОВЕКУ, а не по чемпиону.
///
/// Дуо-пул раньше опознавал напарника так: союзник взял чемпиона из половины
/// друга — значит, это друг. У друга с широким пулом это ломалось: случайный
/// союзник брал оттуда чемпиона, и программа строила пару вокруг чужого
/// человека.
///
/// Состав пати клиент показывает в лобби. Запоминаем его и в драфте сверяем
/// союзников по summonerId (а если его нет — по puuid).
///
/// Сознательно НЕ забываем состав, когда лобби закрывается: оно исчезает как раз
/// при переходе в чемп-селект, то есть ровно тогда, когда напарник и нужен.
/// Состав заменяется следующим увиденным лобби.
/// </summary>
public static class Party
{
    private static readonly HashSet<long>   Ids    = [];
    private static readonly HashSet<string> Puuids = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Лобби мы хотя бы раз видели. Отличает «в пати никого» (играю один — и
    /// напарника быть не должно) от «мы ничего не знаем» (программу запустили
    /// посреди драфта — тогда работает старое правило по чемпиону).
    /// </summary>
    public static bool Known { get; private set; }

    /// <summary>
    /// Песочница: пати нет и быть не может. Включает запасное правило поиска
    /// напарника — по чемпиону из половины друга (см. MateChampion).
    /// </summary>
    public static bool Sandbox { get; set; }

    /// Ники сопартийцев — для журнала и показа в настройках.
    public static IReadOnlyList<string> Names { get; private set; } = [];

    /// Сопартийцы по puuid → ник (может быть пустым). Для подсказки режима
    /// пула: по нему видно, тот ли это человек, под которого собран дуо-пул.
    public static IReadOnlyDictionary<string, string> Members { get; private set; } =
        new Dictionary<string, string>();

    /// Сколько людей со мной в пати, меня не считая. 0 — играю один.
    public static int Size { get; private set; }

    /// <summary>
    /// Состав пати сменился или впервые стал известен. Зовётся из потока
    /// клиента: подписчик сам переносит работу в свой поток.
    /// </summary>
    public static event Action? Changed;

    /// <summary>
    /// Песочница: друг выбран в панели — он «в пати», ровно как в бою после
    /// лобби. Дальше напарник опознаётся тем же путём, что и в настоящем
    /// драфте, по puuid, а не запасным правилом «кто взял чемпиона из половины
    /// друга». null — пати нет, и запасное правило снова работает.
    /// </summary>
    public static void SandboxMate(string? puuid, string name = "")
    {
        Ids.Clear();
        Puuids.Clear();
        if (string.IsNullOrEmpty(puuid))
        {
            Names = [];
            Members = new Dictionary<string, string>();
            Size = 0;
            Known = false;
            Changed?.Invoke();
            return;
        }
        Puuids.Add(puuid);
        Names = name.Length > 0 ? [name] : [];
        Members = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [puuid] = name };
        Size = 1;
        Known = true;
        Changed?.Invoke();
    }

    /// <summary>Разобрать ответ <c>/lol-lobby/v2/lobby</c>. Себя исключаем.</summary>
    public static void Update(JsonElement lobby)
    {
        if (lobby.ValueKind != JsonValueKind.Object) return;
        if (!lobby.TryGetProperty("members", out var members) || members.ValueKind != JsonValueKind.Array) return;

        // Себя узнаём по localMember: сравнивать с текущим призывателем не нужно,
        // клиент уже сказал, кто здесь мы.
        long   myId    = 0;
        string myPuuid = "";
        if (lobby.TryGetProperty("localMember", out var me) && me.ValueKind == JsonValueKind.Object)
        {
            myId    = Long(me, "summonerId");
            myPuuid = Str(me, "puuid");
        }

        var ids = new HashSet<long>();
        var puuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        var queued = new List<(string Puuid, string Name)>();
        var others = 0;
        foreach (var m in members.EnumerateArray())
        {
            var id    = Long(m, "summonerId");
            var puuid = Str(m, "puuid");
            if ((myId != 0 && id == myId) || (myPuuid.Length > 0 && puuid == myPuuid)) continue;
            others++;
            if (id != 0) ids.Add(id);
            if (puuid.Length > 0) puuids.Add(puuid);
            var name = Str(m, "gameName");
            if (name.Length == 0) name = Str(m, "summonerName");
            var tag = Str(m, "tagLine");
            var full = name.Length > 0 && tag.Length > 0 ? $"{name}#{tag}" : name;
            if (full.Length > 0) names.Add(full);
            if (puuid.Length > 0) queued.Add((puuid, name));
        }

        // Список напарников для дуо-пула берём ОТСЮДА, а не из связок: связки
        // копятся на всех союзников подряд, и в флексе с нормалами туда попадают
        // все, с кем вообще доводилось играть. Напарник — тот, с кем встаёшь в
        // очередь, и знает это только лобби.
        //
        // Берём лишь соло/дуо: там в пати может быть ровно один человек, и это
        // он и есть. В флексе их до четырёх, и «напарник» снова размывается.
        if (queued.Count > 0)
        {
            var queueId = 0;
            if (lobby.TryGetProperty("gameConfig", out var gc) && gc.ValueKind == JsonValueKind.Object)
                queueId = (int)Long(gc, "queueId");
            if (SessionTracker.QueueOf(queueId) == "solo")
                SessionTracker.NoteQueued(queued);
        }

        var changed = !ids.SetEquals(Ids) || !puuids.SetEquals(Puuids) || !Known;
        Ids.Clear();    foreach (var x in ids) Ids.Add(x);
        Puuids.Clear(); foreach (var x in puuids) Puuids.Add(x);
        Names = names;
        // Словарь подменяется целиком, а не правится: читают его из потока окна.
        var byPuuid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (puuid, name) in queued) byPuuid[puuid] = name;
        Members = byPuuid;
        Size = others;
        Known = true;
        if (changed) Changed?.Invoke();
        // Считаем по ИДЕНТИФИКАТОРАМ, а не по никам: клиент отдаёт ник не всегда,
        // и запись «играю один» появлялась при непустой пати — в разборе жалобы
        // это уводило в сторону.
        if (changed)
            Log.Write(Ids.Count == 0 && Puuids.Count == 0
                ? "пати: играю один"
                : $"пати: {(names.Count > 0 ? string.Join(", ", names) : "без имён")} "
                  + $"({Ids.Count} id, {Puuids.Count} puuid)");
    }

    /// Этот союзник — мой сопартиец?
    public static bool IsMate(DraftPlayer p) =>
        (p.SummonerId != 0 && Ids.Contains(p.SummonerId))
        || (p.Puuid.Length > 0 && Puuids.Contains(p.Puuid));

    /// <summary>
    /// Чемпион напарника по дуо-пулу — 0, если напарника в драфте нет.
    ///
    /// Ищем только ЧЕЛОВЕКА из пати: неважно, из пула он взял чемпиона или нет —
    /// играем-то мы всё равно с ним.
    ///
    /// Отката «а вдруг вон тот союзник с чемпионом из половины друга» больше нет.
    /// Он существовал на случай «программу запустили посреди драфта», но именно
    /// он и выдавал чужого человека за напарника: у друга широкий пул, кто-то
    /// взял оттуда чемпиона — и пара строилась вокруг постороннего. Промолчать
    /// честнее, чем угадать неверно; в драфт без сведений о пати мы теперь просто
    /// не предлагаем пару.
    /// </summary>
    public static int MateChampion(DraftState state, DuoPool? duo)
    {
        if (duo is null) return Logged(0, "");

        var allies = state.MyTeam.Where(p => !p.IsLocalPlayer && p.EffectiveChampionId != 0).ToList();

        // 1) У пула есть ХОЗЯИН второй половины — ищем в команде именно его.
        //
        // Это главный путь, и он сильнее пати. Играем впятером в нормале или
        // флексе: сопартийцев четверо, и по одной лишь принадлежности к пати
        // напарником стал бы первый попавшийся. По puuid же находится тот
        // самый человек, под которого пул и настроен, — и вся статистика
        // связки пишется на него.
        if (duo.FriendPuuid.Length > 0)
        {
            var owner = allies.FirstOrDefault(p =>
                p.Puuid.Length > 0 &&
                p.Puuid.Equals(duo.FriendPuuid, StringComparison.OrdinalIgnoreCase));
            if (owner is not null)
                return Logged(owner.EffectiveChampionId, $"хозяин половины пула, роль {Role(owner)}");

            // Хозяин известен, но его в команде нет — значит это просто другая
            // игра. Молчим: подставлять вместо него случайного союзника хуже,
            // чем не предлагать пару вовсе.
            if (Known) return Logged(0, "хозяина половины пула в команде нет");
        }

        // 2) Хозяин ещё не известен (пул собран руками, без обмена файлом) —
        //    ищем его среди сопартийцев: по нику, единственного, по чемпиону
        //    из половины друга (см. PartySeat).
        var mate = PartySeat(state, duo, out var sure);
        if (mate is not null)
        {
            // Заодно запоминаем, КТО этот напарник, — дальше пойдём по пункту 1.
            // Узнанного только по чемпиону не запоминаем: во флексе это мог быть
            // любой из сопартийцев, и пул привязался бы к нему навсегда.
            if (sure && mate.Puuid.Length > 0 && duo.FriendPuuid != mate.Puuid)
            {
                duo.FriendPuuid = mate.Puuid;
                PoolStore.Persist();
                Log.Write($"дуо «{duo.FriendName}»: напарник опознан, связки считаем по нему");
            }

            // Имя подхватываем из связок: оно там лежит рядом с играми. Пул,
            // собранный руками, иначе молчал бы на плитке до тех пор, пока ник
            // не впишут — хотя вписывать уже нечего, человек известен.
            if (duo.FriendNick.Length == 0 && duo.FriendPuuid.Length > 0)
            {
                var known = SessionTracker.TopPairs(duo.FriendPuuid, 1, SessionTracker.WholeJournal)
                                          .FirstOrDefault(p => p.AllyName.Length > 0)?.AllyName;
                if (!string.IsNullOrEmpty(known))
                {
                    duo.FriendNick = known;
                    PoolStore.Persist();
                    Log.Write($"дуо «{duo.FriendName}»: напарник — {known}");
                }
            }
            return Logged(mate.EffectiveChampionId,
                          $"напарник по пати{(sure ? "" : " (по чемпиону из половины друга)")}, роль {Role(mate)}");
        }

        if (allies.Count == 0) return Logged(0, "");

        // 3) Песочница: пати взяться неоткуда, поэтому напарником считаем того,
        //    кто взял чемпиона из половины друга. В бою это правило убрано —
        //    там оно цепляло посторонних, — но здесь путать не с кем.
        if (Sandbox)
        {
            var theirs = FriendChampions(duo);
            var byPool = allies.FirstOrDefault(p => theirs.Contains(p.EffectiveChampionId));
            if (byPool is not null)
                return Logged(byPool.EffectiveChampionId, $"песочница: чемпион из половины друга, роль {Role(byPool)}");
            return Logged(0, "песочница: никто не взял чемпиона из половины друга");
        }

        return Logged(0, Known ? "в команде никого из пати" : "состав пати неизвестен — пару не предлагаю");
    }

    /// <summary>
    /// Место напарника в драфте — ЧЕЛОВЕК, а не его чемпион.
    ///
    /// Нужно, чтобы знать его РОЛЬ до того, как он кого-то навёл: пару мы
    /// подсказываем сразу после банов, а чемпиона у него тогда ещё нет.
    /// <see cref="MateChampion"/> для этого не годится — он ищет среди тех, у
    /// кого чемпион УЖЕ есть, и до ховера возвращает ноль. Из-за этого роль
    /// брали не из драфта, а из того, под какую линию чемпион положен в
    /// половину, и человеку на миде предлагали чемпиона из его джангл-набора.
    ///
    /// Путь опознания тот же, что у <see cref="MateChampion"/>: сперва хозяин
    /// половины по puuid, затем сопартиец (<see cref="PartySeat"/>). Правило
    /// песочницы «кто взял чемпиона из половины друга» сюда не входит.
    /// </summary>
    public static DraftPlayer? MateSeat(DraftState state, DuoPool? duo)
    {
        if (duo is null) return null;
        var allies = state.MyTeam.Where(p => !p.IsLocalPlayer).ToList();

        if (duo.FriendPuuid.Length > 0)
        {
            var owner = allies.FirstOrDefault(p =>
                p.Puuid.Length > 0 &&
                p.Puuid.Equals(duo.FriendPuuid, StringComparison.OrdinalIgnoreCase));
            if (owner is not null) return owner;
            // Хозяин известен, но его в команде нет — это другая игра.
            if (Known) return null;
        }

        return PartySeat(state, duo, out _);
    }

    /// <summary>
    /// Напарник среди сопартийцев, когда хозяин половины пула не закреплён.
    ///
    /// Один человек в пати — это он. Во флексе их до четырёх, и первый
    /// попавшийся мог оказаться кем угодно — а пул привязывался к нему
    /// навсегда. Поэтому по порядку:
    /// 1. сопартиец, чей ник из лобби — ник пула (<see cref="DuoNaming.Matches"/>):
    ///    пулы часто подписаны ником друга;
    /// 2. единственный сопартиец в команде;
    /// 3. сопартиец, взявший чемпиона из половины друга, — только на этот
    ///    драфт (<paramref name="sure"/> = false), в пул не записывается.
    /// Иначе никого: промолчать честнее, чем угадать.
    /// </summary>
    private static DraftPlayer? PartySeat(DraftState state, DuoPool duo, out bool sure)
    {
        var mates = state.MyTeam.Where(p => !p.IsLocalPlayer && IsMate(p)).ToList();
        sure = true;
        var byNick = mates.FirstOrDefault(p =>
            p.Puuid.Length > 0 && DuoNaming.Matches(duo, Members.GetValueOrDefault(p.Puuid, "")));
        if (byNick is not null) return byNick;
        if (mates.Count == 1) return mates[0];
        sure = false;
        var theirs = FriendChampions(duo);
        return mates.FirstOrDefault(p => theirs.Contains(p.EffectiveChampionId));
    }

    /// <summary>
    /// Роль напарника в терминах базы (top/jungle/mid/adc/support).
    /// Пусто — роль не раскрыта (клиент её не отдал) или напарника в драфте нет;
    /// тогда подсказка работает как раньше, по всей половине.
    /// </summary>
    public static string MateRole(DraftState state, DuoPool? duo) =>
        RecommendationEngine.LcuToDbRole(MateSeat(state, duo)?.Position ?? "");

    /// Чемпионы половины друга: в ручном режиме — из связок, в авто — наборы по ролям.
    private static HashSet<int> FriendChampions(DuoPool d) =>
        d.Manual
            ? [.. d.ManualPairs.Select(p => p.Friend).Where(x => x != 0)]
            : [.. d.Friend.Values.SelectMany(l => l).Where(x => x != 0)];

    private static string Role(DraftPlayer p) => p.Position.Length > 0 ? p.Position : "не раскрыта";

    // Пишем в журнал только при СМЕНЕ напарника: метод зовётся на каждый пересчёт
    // рекомендаций, а это десятки раз за драфт.
    private static int _lastLogged = -1;

    private static int Logged(int champId, string why)
    {
        if (champId == _lastLogged) return champId;
        _lastLogged = champId;
        if (why.Length > 0)
            Log.Write($"дуо: {(champId != 0 ? $"чемпион напарника {champId} — {why}" : why)}");
        return champId;
    }

    private static long Long(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l) ? l : 0;

    private static string Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
