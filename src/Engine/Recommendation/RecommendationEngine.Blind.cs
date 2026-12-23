namespace Counterplay;

// Движок подбора — пик вслепую: чем грозит чемпион, пока соперник ещё не выбран.
// Математика — BlindMath; здесь — откуда берутся пары и как это ложится на драфт.
public sealed partial class RecommendationEngine
{
    // Кто вообще играет роль: тот же отбор, что у кандидатов (GetCandidates), —
    // доля в пиках роли и винрейт за окно двух патчей. По доле соперник
    // «тянет» чемпиона из пула, по винрейту считается ожидание пары.
    private readonly Dictionary<string, List<(int Id, double Share, double Wr)>> _roleField = new();

    private List<(int Id, double Share, double Wr)> RoleField(string role)
    {
        if (_roleField.TryGetValue(role, out var hit)) return hit;
        var rows = new List<(int Id, double G, double W)>();
        try
        {
            var cmd = _db.CreateCommand();
            cmd.CommandText = $@"
                SELECT champion_id, SUM(games*{PW}), SUM(wins*{PW}) FROM base_wr
                WHERE role=@r AND tier_bucket=@t AND patch IN (@p1,@p2,@p3)
                GROUP BY champion_id";
            cmd.Parameters.AddWithValue("@r",  role);
            cmd.Parameters.AddWithValue("@t",  TierBucket);
            cmd.Parameters.AddWithValue("@p1", _p1);
            cmd.Parameters.AddWithValue("@p2", _p2);
            cmd.Parameters.AddWithValue("@p3", _p3);
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) rows.Add((rd.GetInt32(0), rd.GetDouble(1), rd.GetDouble(2)));
        }
        catch { /* нет таблицы — поле пустое, вслепую молчим */ }

        var total = rows.Sum(r => r.G);
        var kept  = rows.Where(r => r.G >= MIN_GAMES && r.G >= MIN_ROLE_SHARE * total).ToList();
        var sum   = kept.Sum(r => r.G);
        return _roleField[role] = [.. kept.Select(r => (r.Id, r.G / sum, (r.W + K / 2) / (r.G + K)))];
    }

    // Пары чемпиона против соперников одной роли: «выше ожидаемого» по шансам
    // и шум. Своя линия — таблица matchup, чужая — кросс-ролевая (CrossOf).
    // Обе уже со сводкой по дивизионам (WithPool), как во всём подборе. Шум —
    // по играм шума p.n, а не по p.g: p.g — взвешенная сумма с псевдо-играми,
    // и шум по ней завышен (NoiseGames).
    private List<BlindMath.Cell> BlindCells(int champId, string myRole, string vsRole)
    {
        var mine = RoleField(myRole).FirstOrDefault(x => x.Id == champId);
        double wr;
        if (mine.Id != 0) wr = mine.Wr;
        else { var (bg, bw) = RawBase(champId, myRole); wr = (bw + K / 2) / (bg + K); }

        var pairs = vsRole == myRole
            ? MatchupsOf(champId, myRole)
            : CrossOf(champId, myRole).Where(kv => kv.Key.VsRole == vsRole)
                                      .ToDictionary(kv => kv.Key.Vs, kv => kv.Value);
        var cells = new List<BlindMath.Cell>();
        foreach (var x in RoleField(vsRole))
        {
            if (x.Id == champId || !pairs.TryGetValue(x.Id, out var p) || p.g <= 0) continue;
            var e = BlindMath.ExpectedWr(wr, x.Wr);
            cells.Add(new BlindMath.Cell(x.Id, x.Share, (p.w / p.g - e) * 100, BlindMath.Noise2(e, p.n), p.g));
        }
        return cells;
    }

    // Профили всех чемпионов роли против одной роли соперников. Считаются разом:
    // приор разброса (типичный по роли) нужен до того, как строить любой из них.
    // Данные за жизнь движка не меняются — кэш на неё же.
    private readonly Dictionary<(string My, string Vs), (double RoleTrue2, Dictionary<int, BlindMath.Profile> ById)>
        _blindProfiles = new();

    private BlindMath.Profile BlindProfile(int champId, string myRole, string vsRole)
    {
        if (!_blindProfiles.TryGetValue((myRole, vsRole), out var set))
        {
            var mine  = RoleField(myRole);
            var cells = mine.ToDictionary(c => c.Id, c => BlindCells(c.Id, myRole, vsRole));
            var w     = mine.Sum(c => c.Share);
            var true2 = w > 0 ? mine.Sum(c => c.Share * BlindMath.RawTrue2(cells[c.Id])) / w : 0;
            set = (true2, cells.ToDictionary(kv => kv.Key, kv => BlindMath.Build(kv.Value, true2)));
            _blindProfiles[(myRole, vsRole)] = set;
        }
        // Чемпион вне поля роли (пул игрока на редкой линии) — тем же приором.
        if (!set.ById.TryGetValue(champId, out var prof))
            set.ById[champId] = prof = BlindMath.Build(BlindCells(champId, myRole, vsRole), set.RoleTrue2);
        return prof;
    }

    // ── Поле соперника по уже взятым врагам ─────────────────────────────────
    // Кого враг возьмёт на роль, зависит от его уже взятых тиммейтов: саппорта
    // берут под своего АДК, АДК — под саппорта. Замер 05.11.2026 по 636 тыс.
    // драфтов (кто с кем в одной команде, без самого драфта): саппорт по их АДК
    // угадывается на 15,7% лучше, АДК по саппорту — на 14,5%, лес по
    // остальным — на 3,8%, а саппорт по их топу и миду — на 0,6% (почти ничего).
    // Наивный Байес по парам из таблицы синергии: доля × Π по взятым
    // (совместные игры + FIELD_PRIOR·доля) / (игры тиммейта + FIELD_PRIOR) / доля.
    private readonly Dictionary<(int K, string KRole, string Role), (Dictionary<int, double> Co, double Total)> _coPicks = new();

    private (Dictionary<int, double> Co, double Total) CoPicks(int k, string kRole, string role)
    {
        if (_coPicks.TryGetValue((k, kRole, role), out var hit)) return hit;
        var co = new Dictionary<int, double>();
        try
        {
            // Пара записана дважды, зеркально (см. SynergyOwn) — одна сторона.
            // До 07.12.2026 здесь брались обе, совместные игры и итог удваивались,
            // и FIELD_PRIOR работал как 250; замер дал 50…1000 одинаково (журнал
            // 2026-11-05), так что 500 остаётся.
            var cmd = _db.CreateCommand();
            cmd.CommandText = $@"
                SELECT champion_id, SUM(games*{PW}) FROM synergy
                WHERE ally_id=@k AND ally_role=@kr AND role=@r AND tier_bucket=@t AND patch IN (@p1,@p2,@p3)
                GROUP BY champion_id";
            cmd.Parameters.AddWithValue("@k",  k);
            cmd.Parameters.AddWithValue("@kr", kRole);
            cmd.Parameters.AddWithValue("@r",  role);
            cmd.Parameters.AddWithValue("@t",  TierBucket);
            cmd.Parameters.AddWithValue("@p1", _p1);
            cmd.Parameters.AddWithValue("@p2", _p2);
            cmd.Parameters.AddWithValue("@p3", _p3);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
                if (!rd.IsDBNull(1)) co[rd.GetInt32(0)] = co.GetValueOrDefault(rd.GetInt32(0)) + rd.GetDouble(1);
        }
        catch { /* нет таблицы — поле без поправки */ }
        return _coPicks[(k, kRole, role)] = (co, co.Values.Sum());
    }

    // Кто из врагов уже известен и на какой роли: позиция из драфта (окно
    // раскладывает скрытые роли само), иначе — самая частая роль чемпиона.
    private List<(int Id, string Role)> KnownEnemies(DraftState state) =>
        [.. state.TheirTeam.Where(p => p.EffectiveChampionId != 0)
            .Select(p => (p.EffectiveChampionId,
                          LcuToDbRole(p.Position) is { Length: > 0 } r ? r : InferPrimaryRole(p.EffectiveChampionId)))];

    // Ключ поправки: только тиммейты на ДРУГИХ ролях (на своей — это он сам).
    private static string KnownKey(IReadOnlyList<(int Id, string Role)> known, string role) =>
        string.Join(",", known.Where(k => k.Id != 0 && k.Role.Length > 0 && k.Role != role)
                              .Select(k => $"{k.Id}:{k.Role}").Order());

    private readonly Dictionary<string, Dictionary<int, double>> _fieldWeights = new();

    // Доли поля роли с поправкой на уже взятых врагов (без нормировки — её
    // делает BlindMath по сумме долей).
    private Dictionary<int, double> FieldWeights(string role, IReadOnlyList<(int Id, string Role)> known, string key)
    {
        var ck = role + "|" + key;
        if (_fieldWeights.TryGetValue(ck, out var hit)) return hit;
        if (_fieldWeights.Count > 256) _fieldWeights.Clear();
        var field = RoleField(role);
        var w = field.ToDictionary(x => x.Id, x => x.Share);
        foreach (var (k, kr) in known)
        {
            if (k == 0 || kr.Length == 0 || kr == role) continue;
            var (co, total) = CoPicks(k, kr, role);
            if (total <= 0) continue;
            foreach (var x in field)
                w[x.Id] *= (co.GetValueOrDefault(x.Id) + FIELD_PRIOR * x.Share) / (total + FIELD_PRIOR) / x.Share;
        }
        return _fieldWeights[ck] = w;
    }

    // Соперники, которых ещё можно взять против меня: поле роли без меня самого
    // и без тех, кто уже взят или забанен, с долями по уже взятым врагам.
    // Наведённых союзником (hovered) соперник взять ещё может: их доля — с
    // множителем 1 − HOVER_TRUST (союзник, по той же мерке, что в синергии,
    // доводит наведение до выбора в такой доле). До 07.12.2026 наведённый
    // убирался целиком: письмо игрока — мид навёл Люкс, и риск Сенны упал с
    // 34% до 21%, как от бана. Держит tests/HoverField.
    // Пара без игр — центр чемпиона со всем истинным разбросом: про неё ничего
    // не известно.
    private List<(int Id, double Share, BlindMath.Est Pair)> BlindField(
        BlindMath.Profile prof, int champId, string vsRole, IReadOnlySet<int> taken, IReadOnlySet<int> hovered,
        Dictionary<int, double> weights) =>
        [.. RoleField(vsRole)
            .Where(x => x.Id != champId && (!taken.Contains(x.Id) || hovered.Contains(x.Id)))
            .Select(x => (x.Id, weights.GetValueOrDefault(x.Id, x.Share) * (hovered.Contains(x.Id) ? 1 - HOVER_TRUST : 1),
                          prof.Of(x.Id)))];

    // Результат на драфт: подбор в одном событии зовётся несколько раз (общий
    // список, пул, наведение, вес пула в банах, напарник), а интеграл худшего
    // из пула не бесплатный. Ключ — чемпион, роли и кто уже недоступен.
    private readonly Dictionary<string, (double Raw, double Chance, double Face, List<(int Id, double Share, BlindMath.Est Pair)> Field)>
        _blindRaw = new();

    private static string TakenKey(IReadOnlySet<int> taken, IReadOnlySet<int> hovered) =>
        string.Join(",", taken.Order()) + "|" + string.Join(",", hovered.Order());

    /// <summary>
    /// Ожидаемый матчап вслепую до центровки, пп. Соперник с долей
    /// BLIND_COUNTER_RATE берёт лучшую контру из пула в BLIND_POOL чемпионов,
    /// иначе — что угодно по пикрейту. Из этого вычитается то, что чемпиону
    /// достаётся на деле (Drawn): это уже сидит в его базовом винрейте, и
    /// Ясуо, которого и так постоянно контрят, второй раз за это не платит.
    /// </summary>
    private (double Raw, double Chance, double Face, List<(int Id, double Share, BlindMath.Est Pair)> Field) BlindRaw(
        int champId, string myRole, string vsRole, IReadOnlySet<int> taken, IReadOnlySet<int> hovered, string takenKey,
        Dictionary<int, double> weights, string knownKey)
    {
        var key = $"{champId}|{myRole}|{vsRole}|{takenKey}|{knownKey}";
        if (_blindRaw.TryGetValue(key, out var hit)) return hit;
        if (_blindRaw.Count > 4000) _blindRaw.Clear();   // драфтов за жизнь движка много

        var prof  = BlindProfile(champId, myRole, vsRole);
        var field = BlindField(prof, champId, vsRole, taken, hovered, weights);
        var pairs = field.Select(f => (f.Share, f.Pair)).ToList();
        var raw   = BLIND_COUNTER_RATE * BlindMath.ExpectedMin(pairs, BLIND_POOL)
                  + (1 - BLIND_COUNTER_RATE) * BlindMath.ExpectedAny(pairs)
                  - prof.Drawn;
        // Шанс в пуле — для вывода «надёжен / рискован» (пороги мерились по
        // нему); шанс нарваться — на экран.
        var q = BlindMath.CounterShare(pairs);
        return _blindRaw[key] = (raw, BlindMath.CounterChance(q, BLIND_POOL),
                                 BlindMath.FaceChance(q, BLIND_POOL, BLIND_COUNTER_RATE), field);
    }

    // Центр — типичный чемпион роли в том же драфте (по пикрейту). Без центровки
    // вслепую минус стоял бы у всех (лучшая контра всегда хуже среднего), и
    // карточки пула («выгодные — с оценкой выше нуля») пустели бы на первом
    // пике.
    // Заодно — типичный шанс контры в пуле: строка в карточке говорит
    // «надёжен» и «рискован» относительно него; и типичный шанс нарваться —
    // для подсказки «обычно на линии».
    private readonly Dictionary<string, (double Raw, double Chance, double Face)> _blindCenter = new();

    private (double Raw, double Chance, double Face) BlindCenter(string myRole, string vsRole, IReadOnlySet<int> taken,
                                                    IReadOnlySet<int> hovered, string takenKey,
                                                    Dictionary<int, double> weights, string knownKey)
    {
        var key = $"{myRole}|{vsRole}|{takenKey}|{knownKey}";
        if (_blindCenter.TryGetValue(key, out var c)) return c;
        if (_blindCenter.Count > 64) _blindCenter.Clear();
        var mine = RoleField(myRole);
        var w    = mine.Sum(x => x.Share);
        if (w <= 0) return _blindCenter[key] = (0, 0, 0);
        double raw = 0, chance = 0, face = 0;
        foreach (var x in mine)
        {
            var r = BlindRaw(x.Id, myRole, vsRole, taken, hovered, takenKey, weights, knownKey);
            raw    += x.Share * r.Raw / w;
            chance += x.Share * r.Chance / w;
            face   += x.Share * r.Face / w;
        }
        return _blindCenter[key] = (raw, chance, face);
    }

    // Сторона расчёта вслепую — роль соперника, ключи кэшей и доли её поля
    // по уже взятым врагам.
    private readonly record struct BlindSide(string Role, string Tk, string Kk, Dictionary<int, double> Weights);

    private BlindSide SideOf(string vsRole, IReadOnlySet<int> taken, IReadOnlyList<(int Id, string Role)> known,
                             IReadOnlySet<int> hovered)
    {
        var kk = KnownKey(known, vsRole);
        return new BlindSide(vsRole, TakenKey(taken, hovered), kk, FieldWeights(vsRole, known, kk));
    }

    private (double Raw, double Chance, double Face, List<(int Id, double Share, BlindMath.Est Pair)> Field) RawOf(
        int champId, string myRole, BlindSide s, IReadOnlySet<int> taken, IReadOnlySet<int> hovered) =>
        BlindRaw(champId, myRole, s.Role, taken, hovered, s.Tk, s.Weights, s.Kk);

    /// <summary>
    /// Чем грозит взять чемпиона вслепую против ещё не выбранного соперника
    /// роли vsRole (своей линии или, у бота, вражеского дуо). taken — кого
    /// соперник уже не возьмёт: взятые, наведённые чужими, баны; hovered — из
    /// них наведённые союзниками, но не взятые: их соперник взять ещё может, в
    /// поле они остаются долей (см. BlindField). Один расчёт
    /// на общий подбор и на пул игрока: карточки пула, подсказка напарнику и
    /// вес пула в банах идут через тот же Recommend. known — уже взятые враги
    /// с ролями: по ним поле соперника сдвигается (их саппорт — под их АДК).
    /// </summary>
    public BlindRisk Blind(int champId, string myRole, string vsRole, IReadOnlySet<int> taken,
                           IReadOnlyList<(int Id, string Role)>? known = null, IReadOnlySet<int>? hovered = null)
    {
        if (champId == 0 || RoleField(vsRole).Count == 0) return BlindRisk.None;
        known ??= [];
        hovered ??= NoHover;
        var side = SideOf(vsRole, taken, known, hovered);
        var (raw, chance, face, field) = RawOf(champId, myRole, side, taken, hovered);
        var center = BlindCenter(myRole, vsRole, taken, hovered, side.Tk, side.Weights, side.Kk);
        var value  = raw - center.Raw;
        return new BlindRisk(value, chance, center.Chance, BlindProfile(champId, myRole, vsRole).True,
                             Counters(field), Verdict(value, chance, center.Chance), face, center.Face);
    }

    /// <summary>
    /// Вслепую против всей линии бота: ни их АДК, ни их саппорт ещё не выбраны.
    /// Это и видит игрок у АДК и саппорта: шанс нарваться хотя бы на одну
    /// контру — 1 − (1 − против своей роли)(1 − против дуо), так же шанс в
    /// пуле; ожидаемое — сумма половин (в счёте у обеих один вес W_BLIND), по
    /// ней знак вывода; контры — самые частые из обеих половин. Типичный —
    /// тот же шанс, усреднённый по полю роли, а не собранный из типичных
    /// половин: у рискованных чемпионов опасны обе половины разом, и
    /// произведение средних типичный завысило бы.
    /// До 22.12.2026 строка и тег у бота смотрели только на соперника своей
    /// роли: Люциан «надёжен вслепую, 0%», хотя их саппорт (Наутилус) контрит
    /// его в 18% драфтов, Смолдер «надёжен» при 24% от саппорта.
    /// </summary>
    public BlindRisk BlindBot(int champId, string myRole, string duoRole, IReadOnlySet<int> taken,
                              IReadOnlyList<(int Id, string Role)>? known = null, IReadOnlySet<int>? hovered = null)
    {
        known ??= [];
        hovered ??= NoHover;
        var lane = Blind(champId, myRole, myRole, taken, known, hovered);
        var duo  = Blind(champId, myRole, duoRole, taken, known, hovered);
        if (champId == 0 || RoleField(duoRole).Count == 0) return lane;
        if (RoleField(myRole).Count == 0) return duo;

        var a = SideOf(myRole, taken, known, hovered);
        var b = SideOf(duoRole, taken, known, hovered);
        var typical = BotCenter(myRole, a, b, taken, hovered);
        var value   = lane.Value + duo.Value;
        var chance  = Both(lane.Chance, duo.Chance);
        return new BlindRisk(value, chance, typical.Chance,
                             Math.Sqrt(lane.Spread * lane.Spread + duo.Spread * duo.Spread),
                             Counters(RawOf(champId, myRole, a, taken, hovered).Field,
                                      RawOf(champId, myRole, b, taken, hovered).Field),
                             Verdict(value, chance, typical.Chance), Both(lane.Face, duo.Face), typical.Face)
               { Parts = [lane, duo] };
    }

    /// Что показывает строка вслепую, пока никого из линии врага нет: у АДК и
    /// саппорта — вся линия бота (BlindBot), у прочих — свой соперник.
    public BlindRisk BlindWholeLane(int champId, string role, IReadOnlySet<int> taken,
                                    IReadOnlyList<(int Id, string Role)>? known = null, IReadOnlySet<int>? hovered = null) =>
        DuoRoleOf(role) is { } duo
            ? BlindBot(champId, role, duo, taken, known, hovered)
            : Blind(champId, role, role, taken, known, hovered);

    /// Второй на линии бота: у АДК — саппорт, у саппорта — АДК; у прочих нет.
    internal static string? DuoRoleOf(string role) =>
        role == "adc" ? "support" : role == "support" ? "adc" : null;

    // Хотя бы одна из двух независимых контр.
    private static double Both(double a, double b) => 1 - (1 - a) * (1 - b);

    // Назвать можно только уверенные контры: пара в среднем хуже порога. Самые
    // частые — по доле в пиках своей роли; у всей линии бота — из обеих
    // половин, каждая по доле в своём поле.
    private static List<int> Counters(params List<(int Id, double Share, BlindMath.Est Pair)>[] fields) =>
        [.. fields.SelectMany(f =>
            {
                var w = f.Sum(x => x.Share);
                return f.Where(x => x.Pair.Mean <= -BlindMath.COUNTER_PP).Select(x => (x.Id, P: w > 0 ? x.Share / w : 0));
            })
            .OrderByDescending(x => x.P).Select(x => x.Id).Distinct().Take(2)];

    // Типичный шанс по всей линии бота — среднее по полю роли (по пикрейту)
    // от шансов каждого чемпиона. Половины уже посчитаны BlindCenter обеих
    // сторон и лежат в кэше BlindRaw.
    private readonly Dictionary<string, (double Chance, double Face)> _botCenter = new();

    private (double Chance, double Face) BotCenter(string myRole, BlindSide a, BlindSide b,
                                                   IReadOnlySet<int> taken, IReadOnlySet<int> hovered)
    {
        var key = $"{myRole}|{a.Role}|{b.Role}|{a.Tk}|{a.Kk}|{b.Kk}";
        if (_botCenter.TryGetValue(key, out var c)) return c;
        if (_botCenter.Count > 64) _botCenter.Clear();
        var mine = RoleField(myRole);
        var w    = mine.Sum(x => x.Share);
        if (w <= 0) return _botCenter[key] = (0, 0);
        double chance = 0, face = 0;
        foreach (var x in mine)
        {
            var ra = RawOf(x.Id, myRole, a, taken, hovered);
            var rb = RawOf(x.Id, myRole, b, taken, hovered);
            chance += x.Share * Both(ra.Chance, rb.Chance) / w;
            face   += x.Share * Both(ra.Face, rb.Face) / w;
        }
        return _botCenter[key] = (chance, face);
    }

    /// Вслепую в этом драфте — для строк пула вне подбора (фаза объявления):
    /// кто уже недоступен, считается как в подборе. У бота — вся линия, пока
    /// их дуо не взят (как duoBlind в подборе); взят — только свой соперник.
    public BlindRisk BlindFor(DraftState state, int champId, string role)
    {
        var known   = KnownEnemies(state);
        var taken   = TakenBy(state);
        var hovered = HoveredBy(state, Party.MateChampion(state, PoolStore.ActiveDuo()));
        return DuoRoleOf(role) is { } duo && !known.Any(k => k.Role == duo)
            ? BlindBot(champId, role, duo, taken, known, hovered)
            : Blind(champId, role, role, taken, known, hovered);
    }

    private static readonly IReadOnlySet<int> NoHover = new HashSet<int>();

    /// Кто играет роль и какую долю её пиков забирает — поле, из которого
    /// соперник «тянет» пул. С known — доли с поправкой на уже взятых врагов
    /// (нормированы к единице).
    public IReadOnlyList<(int Id, double Share)> FieldShares(string role,
                                                             IReadOnlyList<(int Id, string Role)>? known = null)
    {
        if (known is null || known.Count == 0) return [.. RoleField(role).Select(x => (x.Id, x.Share))];
        var w = FieldWeights(role, known, KnownKey(known, role));
        var sum = w.Values.Sum();
        return [.. RoleField(role).Select(x => (x.Id, sum > 0 ? w[x.Id] / sum : 0.0))];
    }

    /// Профиль чемпиона против роли — для проверки и разборов: центр, разбросы,
    /// что достаётся на деле, усаженные пары.
    public BlindMath.Profile BlindProfileOf(int champId, string myRole, string vsRole) =>
        BlindProfile(champId, myRole, vsRole);

    /// <summary>
    /// Вывод для игрока: шанс нарваться на контру заметно ниже или выше
    /// типичного для роли. Очки идут по ожидаемому (Value), а вывод — по
    /// шансу: у Ясуо ожидаемое почти нулевое (его и так всё время контрят, это
    /// уже в его винрейте), но контра найдётся у двух соперников из трёх, и
    /// сказать об этом надо. Со знаком очков вывод не спорит: «надёжен» —
    /// только при плюсе, «рискован» — только при нуле и ниже. До 22.11.2026
    /// «надёжен» требовал ожидаемого не меньше +0,15 пп — порог не был нигде
    /// объяснён, и от любого бана тег пропадал у тех, кто на грани: у Сораки с
    /// банами песочницы владельца шанс контры 9% при типичном 28%, ожидаемое
    /// +0,14 — тега не было (tests/BlindPick, SafeVerdict).
    /// «Заметно» — на 10 пунктов или на половину типичного, что меньше: у АДК
    /// при типичном 12% «надёжным» иначе был только шанс до 2% (с 27.11.2026,
    /// см. BLIND_CHANCE_REL).
    /// </summary>
    private static int Verdict(double value, double chance, double typical)
    {
        var gap = Math.Min(BLIND_CHANCE_GAP, BLIND_CHANCE_REL * typical);
        if (gap <= 0) return 0;   // контр нет ни у кого — отличаться не от чего
        return value > 0 && chance <= typical - gap ? 1
             : value <= 0 && chance >= typical + gap ? -1
             : 0;
    }

    /// Строка в карточке подбора — с шансом и, если они есть, самыми частыми контрами.
    private static string? BlindReason(BlindRisk r)
    {
        var pct = $"{100 * r.Face:F0}";   // шанс нарваться, а не «есть в пуле»
        if (r.Verdict > 0)
            return Good(Loc.T("reason.blindSafe", pct));
        if (r.Verdict < 0)
            return Bad(r.Counters.Count > 0
                ? Loc.T("reason.blindRisky", pct, string.Join(", ", r.Counters.Select(DataDragon.Name)))
                : Loc.T("reason.blindRiskyAny", pct));
        return null;
    }
}
