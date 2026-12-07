using Microsoft.Data.Sqlite;

namespace Counterplay;

// Движок подбора — чтение таблиц базы: кандидаты, базовые винрейты, матчапы, синергия,
// пулы, доли урона чемпиона; сглаживание (Уилсон).
public sealed partial class RecommendationEngine
{
    // ── Урон чемпиона по замерам (физ/маг/чистый и объём) ──────────────────
    // Таблица champion_damage. Читается целиком один раз при сборке движка: и
    // полоса урона окна, и баланс урона команды (ChampionDamage) спрашивают о
    // каждом чемпионе много раз, а соединение с базой не для двух потоков сразу.
    // Таблицы нет (старая база) — словарь пуст, и всё падает на метки Data Dragon.
    private const int DMG_MIN_GAMES = 200;   // меньше игр — замер не в счёт, метка

    private readonly IReadOnlyDictionary<int, ChampionDamage.Measured> _damage;

    /// Доли урона чемпиона (физ/маг/чистый, в сумме 1) или null, если замеров нет.
    public (double Phys, double Magic, double True)? DamageShare(int champId) =>
        _damage.TryGetValue(champId, out var m) ? (m.Phys, m.Magic, m.True) : null;

    /// Урон за игру по чемпионам за патчи окна; объём — к среднему по всем играм.
    private static Dictionary<int, ChampionDamage.Measured> LoadDamage(
        SqliteConnection db, string bucket, string p1, string p2, string p3)
    {
        var res = new Dictionary<int, ChampionDamage.Measured>();
        try
        {
            var chk = db.CreateCommand();
            chk.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='champion_damage'";
            if (chk.ExecuteScalar() is null) return res;

            var cmd = db.CreateCommand();
            cmd.CommandText = @"
                SELECT champion_id, SUM(games), SUM(phys), SUM(magic), SUM(trued)
                FROM champion_damage
                WHERE tier_bucket=@t AND patch IN (@p1,@p2,@p3)
                GROUP BY champion_id";
            cmd.Parameters.AddWithValue("@t",  bucket);
            cmd.Parameters.AddWithValue("@p1", p1);
            cmd.Parameters.AddWithValue("@p2", p2);
            cmd.Parameters.AddWithValue("@p3", p3);
            var rows = new List<(int Id, double G, double P, double M, double T)>();
            using (var rd = cmd.ExecuteReader())
                while (rd.Read())
                    rows.Add((rd.GetInt32(0), rd.GetDouble(1), rd.GetDouble(2), rd.GetDouble(3), rd.GetDouble(4)));

            double games = rows.Sum(r => r.G), dmg = rows.Sum(r => r.P + r.M + r.T);
            if (games <= 0 || dmg <= 0) return res;
            var perGame = dmg / games;
            foreach (var (id, g, p, m, t) in rows)
            {
                var sum = p + m + t;
                if (g < DMG_MIN_GAMES || sum <= 0) continue;
                res[id] = new ChampionDamage.Measured(p / sum, m / sum, t / sum, sum / g / perGame);
            }
        }
        catch (Exception ex) { Log.Write($"замеры урона не прочитались: {ex.Message}"); res.Clear(); }
        return res;
    }

    // ---------- Запросы к БД — агрегируют по 3 патчам ----------

    private List<int> GetCandidates(string role)
    {
        var cmd = _db.CreateCommand();
        // Взвешенная сумма игр по 3 патчам: кандидат проходит по абсолютному порогу
        // И по доле игр роли (отсекает редкие офф-мета пики вроде Амуму-саппорта).
        cmd.CommandText = $@"
            SELECT champion_id FROM base_wr
            WHERE role=@r AND tier_bucket=@t AND patch IN (@p1,@p2,@p3)
            GROUP BY champion_id
            HAVING SUM(games*{PW}) >= @min
               AND SUM(games*{PW}) >= @share * (
                   SELECT SUM(games*{PW}) FROM base_wr
                   WHERE role=@r AND tier_bucket=@t AND patch IN (@p1,@p2,@p3))";
        cmd.Parameters.AddWithValue("@r",   role);
        cmd.Parameters.AddWithValue("@t",   TierBucket);
        cmd.Parameters.AddWithValue("@p1",  _p1);
        cmd.Parameters.AddWithValue("@p2",  _p2);
        cmd.Parameters.AddWithValue("@p3",  _p3);
        cmd.Parameters.AddWithValue("@min", MIN_GAMES);
        cmd.Parameters.AddWithValue("@share", MIN_ROLE_SHARE);
        var list = new List<int>();
        using var rd = cmd.ExecuteReader();
        while (rd.Read()) list.Add(rd.GetInt32(0));
        return list;
    }

    /// База чемпиона на роли, пп к 50%, сглаженная K, — кэш на жизнь движка
    /// (патч и бакет у движка одни). Для соперников (ExpectedVs) и союзников
    /// (SynergyPoints): их пятеро, кандидатов сотни. Нет игр — 0.
    private double BaseOf(int champId, string role)
    {
        if (_baseOf.TryGetValue((champId, role), out var b)) return b;
        var (g, w) = RawBase(champId, role);
        return _baseOf[(champId, role)] = g > 0 ? Delta(g, w, K) : 0.0;
    }

    private readonly Dictionary<(int, string), double> _baseOf = new();

    private (double g, double w) RawBase(int champId, string role)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = $@"
            SELECT COALESCE(SUM(games*{PW}),0), COALESCE(SUM(wins*{PW}),0) FROM base_wr
            WHERE champion_id=@c AND role=@r AND tier_bucket=@t AND patch IN (@p1,@p2,@p3)";
        cmd.Parameters.AddWithValue("@c",  champId);
        cmd.Parameters.AddWithValue("@r",  role);
        cmd.Parameters.AddWithValue("@t",  TierBucket);
        cmd.Parameters.AddWithValue("@p1", _p1);
        cmd.Parameters.AddWithValue("@p2", _p2);
        cmd.Parameters.AddWithValue("@p3", _p3);
        return RawAgg(cmd);
    }

    // Сырые (games, wins) матчапа — направленно: мой чемпион против vsId.
    // Есть ли в базе сводка по дивизионам (старые базы её не знают).
    private bool? _hasPool;

    private bool HasPool
    {
        get
        {
            if (_hasPool is { } v) return v;
            try
            {
                var c = _db.CreateCommand();
                c.CommandText = "SELECT 1 FROM matchup WHERE tier_bucket='all' LIMIT 1";
                _hasPool = c.ExecuteScalar() is not null;
            }
            catch { _hasPool = false; }
            return _hasPool.Value;
        }
    }

    // Сводка спрашивается по разу на пару за драфт, поэтому держим её в памяти:
    // кандидатов до десяти, врагов до пяти, и каждый пересчёт лез бы в базу заново.
    private readonly Dictionary<string, (double g, double w)> _poolCache = new();

    private (double g, double w) PoolRow(string table, string where, params (string, object)[] args)
    {
        var key = table + "|" + string.Join(",", args.Select(a => a.Item2));
        if (_poolCache.TryGetValue(key, out var hit)) return hit;
        var res = (0.0, 0.0);
        try
        {
            var cmd = _db.CreateCommand();
            cmd.CommandText = $@"SELECT COALESCE(SUM(games),0), COALESCE(SUM(wins),0) FROM {table}
                                 WHERE {where} AND tier_bucket='all' AND patch='all'";
            foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
            res = RawAgg(cmd);
        }
        catch { /* нет сводки — работаем как раньше */ }
        _poolCache[key] = res;
        return res;
    }

    /// Подмешивает сводку по дивизионам к паре из своего бакета.
    private (double g, double w) WithPool((double g, double w) own, (double g, double w) pool)
    {
        if (pool.g < POOL_MIN) return own;         // сводки нет или она сама мала
        var rate = pool.w / pool.g;
        return (own.g + POOL_PRIOR, own.w + POOL_PRIOR * rate);
    }

    private (double g, double w) RawMatchup(int champId, string role, int vsId)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = $@"
            SELECT COALESCE(SUM(games*{PW}),0), COALESCE(SUM(wins*{PW}),0) FROM matchup
            WHERE champion_id=@c AND role=@r AND vs_champion_id=@v
              AND tier_bucket=@t AND patch IN (@p1,@p2,@p3)";
        cmd.Parameters.AddWithValue("@c",  champId);
        cmd.Parameters.AddWithValue("@r",  role);
        cmd.Parameters.AddWithValue("@v",  vsId);
        cmd.Parameters.AddWithValue("@t",  TierBucket);
        cmd.Parameters.AddWithValue("@p1", _p1);
        cmd.Parameters.AddWithValue("@p2", _p2);
        cmd.Parameters.AddWithValue("@p3", _p3);
        var own = RawAgg(cmd);
        if (!HasPool) return own;
        return WithPool(own, PoolRow("matchup",
            "champion_id=@c AND role=@r AND vs_champion_id=@v",
            ("@c", champId), ("@r", role), ("@v", vsId)));
    }

    private readonly Dictionary<(int, string), Dictionary<int, (double g, double w, double n)>> _matchupsOf = new();

    /// <summary>
    /// Все матчапы чемпиона на роли разом: соперник → (games, wins) нашего
    /// чемпиона против него — то же, что RawMatchup по каждой паре, со сводкой
    /// по дивизионам, и n — игры шума (NoiseGames). Советам банов нужны все
    /// соперники каждого защищаемого, и по запросу на пару выходили сотни
    /// запросов на каждое событие драфта.
    /// Кэш на жизнь движка.
    /// </summary>
    private Dictionary<int, (double g, double w, double n)> MatchupsOf(int champId, string role)
    {
        if (_matchupsOf.TryGetValue((champId, role), out var cached)) return cached;
        return _matchupsOf[(champId, role)] =
            VsRows("matchup", champId, role, cross: false).ToDictionary(kv => kv.Key.Vs, kv => kv.Value);
    }

    private readonly Dictionary<(int, string), Dictionary<(int Vs, string VsRole), (double g, double w, double n)>> _crossOf = new();

    /// <summary>
    /// Чемпион на роли против врагов на ДРУГИХ ролях в той же игре: (соперник,
    /// его роль) → (games, wins) нашего. Таблица botlane_matchup, несмотря на
    /// имя, держит все пары ролей (саппорт против леса, мид против топа…):
    /// по ней видно, что Сона-саппорт проигрывает игры с Вуконгом в лесу.
    /// Советы банов по ней считают, мешает ли моему пулу кандидат с любой
    /// линии. Нет таблицы (старая база) — пусто. Кэш на жизнь движка.
    /// </summary>
    private Dictionary<(int Vs, string VsRole), (double g, double w, double n)> CrossOf(int champId, string role)
    {
        if (_crossOf.TryGetValue((champId, role), out var cached)) return cached;
        return _crossOf[(champId, role)] = VsRows("botlane_matchup", champId, role, cross: true);
    }

    // Соперники чемпиона на роли из таблицы пар: свой бакет с весами патчей и
    // сводка по дивизионам поверх (WithPool, как у RawMatchup). У матчапа на
    // линии роль соперника та же, у кросс-ролевой таблицы — своя (vs_role).
    // n — сколько настоящих игр стоит шум пары (NoiseGames): g для этого не
    // годится, это взвешенная сумма с псевдо-играми.
    private Dictionary<(int Vs, string VsRole), (double g, double w, double n)> VsRows(string table, int champId, string role, bool cross)
    {
        var own  = new Dictionary<(int, string), (double g, double w, double g2)>();
        var pool = new Dictionary<(int, string), (double g, double w, double g2)>();
        var vsRole = cross ? "vs_role" : "role";
        // Свой бакет — с весами патчей, сводка — как есть (у неё патч 'all').
        // Третья колонка — Σ игр·вес²: по ней считается шум взвешенной доли.
        void Read(Dictionary<(int, string), (double g, double w, double g2)> into, string where, string weight)
        {
            var cmd = _db.CreateCommand();
            cmd.CommandText = $@"
                SELECT vs_champion_id, {vsRole}, COALESCE(SUM(games*{weight}),0), COALESCE(SUM(wins*{weight}),0),
                       COALESCE(SUM(games*({weight})*({weight})),0)
                FROM {table} WHERE champion_id=@c AND role=@r AND {where}
                GROUP BY vs_champion_id, {vsRole}";
            cmd.Parameters.AddWithValue("@c",  champId);
            cmd.Parameters.AddWithValue("@r",  role);
            cmd.Parameters.AddWithValue("@t",  TierBucket);
            cmd.Parameters.AddWithValue("@p1", _p1);
            cmd.Parameters.AddWithValue("@p2", _p2);
            cmd.Parameters.AddWithValue("@p3", _p3);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
                into[(rd.GetInt32(0), rd.GetString(1))] = (Convert.ToDouble(rd.GetValue(2)), Convert.ToDouble(rd.GetValue(3)),
                                                            Convert.ToDouble(rd.GetValue(4)));
        }
        try
        {
            Read(own, "tier_bucket=@t AND patch IN (@p1,@p2,@p3)", PW);
            if (HasPool) Read(pool, "tier_bucket='all' AND patch='all'", "1.0");
        }
        catch { /* нет таблицы или данных — пусто */ }

        var res = new Dictionary<(int Vs, string VsRole), (double g, double w, double n)>();
        foreach (var key in own.Keys.Union(pool.Keys))
        {
            var o = own.GetValueOrDefault(key);
            var p = pool.GetValueOrDefault(key);
            var (g, w) = WithPool((o.g, o.w), (p.g, p.w));
            res[key] = (g, w, NoiseGames(o.g, o.g2, p.g));
        }
        return res;
    }

    /// <summary>
    /// Сколько настоящих игр стоит шум пары из VsRows — для «выше ожидаемого»
    /// вслепую (BlindCells), где истинный разброс = наблюдаемый² − шум², и шум
    /// должен быть ровно тем, что сидит в данных.
    ///
    /// Доля пары — (W + c·Wсв/P) / (G + c), c = POOL_PRIOR: G и W — свои игры и
    /// победы с весами патчей, P и Wсв — сводка по всем дивизионам тех же
    /// патчей (publish_data.py), и свои игры в ней есть. Её дисперсия —
    /// p(1−p)·(Σw²n + 2c·G/P + c²/P) / (G + c)², откуда эффективное число игр —
    /// (G + c)² / (Σw²n + 2c·G/P + c²/P). Без сводки — G²/Σw²n.
    ///
    /// До 27.11.2026 шум считали по g как по настоящим играм. Взвешенная доля
    /// шумит меньше (с весом 0,6 у прошлого патча — в G/Σw²n раз, до ×1,4 на
    /// маленьком свежем), и шум выходил завышен: разброс проседал, и у
    /// саппорта на окне 16.23 + 16.22 типичный шанс контры упал с 28% до 8%, у
    /// леса — до 3,5%. Псевдо-игры сводки бесшумными считать тоже нельзя:
    /// свой шум возвращается через свои игры в сводке (член 2c·G/P).
    /// Своих игр нет — сводка лишь приор, а не замер в этом бакете: шум
    /// как у c игр, как и раньше (tests/BlindNoise).
    /// </summary>
    private static double NoiseGames(double g, double g2, double poolG)
    {
        if (poolG < POOL_MIN) return g2 > 0 ? g * g / g2 : 0;
        if (g <= 0 || g2 <= 0) return POOL_PRIOR;
        const double c = POOL_PRIOR;
        return (g + c) * (g + c) / (g2 + 2 * c * g / poolG + c * c / poolG);
    }

    // Кросс-ролевой матчап на боте: мой чемпион (role) против вражеского дуо-партнёра
    // (vsRole). Защищено try/catch — в старых базах таблицы может не быть.
    private (double g, double w) RawBotlane(int champId, string role, int vsId, string vsRole)
    {
        try
        {
            var cmd = _db.CreateCommand();
            cmd.CommandText = $@"
                SELECT COALESCE(SUM(games*{PW}),0), COALESCE(SUM(wins*{PW}),0) FROM botlane_matchup
                WHERE champion_id=@c AND role=@r AND vs_champion_id=@v AND vs_role=@vr
                  AND tier_bucket=@t AND patch IN (@p1,@p2,@p3)";
            cmd.Parameters.AddWithValue("@c",  champId);
            cmd.Parameters.AddWithValue("@r",  role);
            cmd.Parameters.AddWithValue("@v",  vsId);
            cmd.Parameters.AddWithValue("@vr", vsRole);
            cmd.Parameters.AddWithValue("@t",  TierBucket);
            cmd.Parameters.AddWithValue("@p1", _p1);
            cmd.Parameters.AddWithValue("@p2", _p2);
            cmd.Parameters.AddWithValue("@p3", _p3);
            var own = RawAgg(cmd);
            if (!HasPool) return own;
            return WithPool(own, PoolRow("botlane_matchup",
                "champion_id=@c AND role=@r AND vs_champion_id=@v AND vs_role=@vr",
                ("@c", champId), ("@r", role), ("@v", vsId), ("@vr", vsRole)));
        }
        catch { return (0, 0); }
    }

    /// <summary>
    /// Сырые (games, wins) синергии. Обе стороны пары суммируются (champ+ally и
    /// ally+champ) — синергия симметрична, а записана она одной строкой.
    ///
    /// Роль союзника важна не меньше своей: «Ясуо на миде» и «Ясуо в боте» —
    /// разные пары, и складывать их значит усреднять то, что вместе не
    /// встречается. Замер по базе: у 11% пар число переезжает через порог
    /// кружка (+0,3), в крайних случаях разница доходит до 11 пп. Объём при
    /// этом почти не страдает — в медиане маржинал шире всего в 1,13 раза.
    ///
    /// Роль союзника неизвестна (ARAM, блайнд) или по ней пусто — откат на
    /// сумму по всем его ролям: приблизительно, но лучше, чем промолчать.
    /// </summary>
    private (double g, double w) RawSynergy(int champId, string role, int allyId,
                                            string? allyRole = null)
    {
        // Откат решаем по СВОИМ играм, а не по итогу с приором: приор добавляет
        // 25 псевдо-игр и сам по себе делает выборку «непустой». Пара, у
        // которой на этой паре линий не сыграно ничего, должна уходить на сумму
        // по ролям, а не жить на одной ставке.
        if (!string.IsNullOrEmpty(allyRole) && allyRole != role
            && SynergyOwn(champId, role, allyId, allyRole).g > 0)
            return SynergyRows(champId, role, allyId, allyRole);
        return SynergyRows(champId, role, allyId, null);
    }

    private (double g, double w) SynergyRows(int champId, string role, int allyId, string? allyRole)
    {
        var own = SynergyOwn(champId, role, allyId, allyRole);
        if (!HasPool) return own;

        // Сводка по дивизионам — это ПРИОР, то есть ставка на исход пары.
        // Берём её по той же паре ролей; если такой сводки мало (роль редкая),
        // ставку делает более широкая — лучше грубый приор, чем никакого.
        var pool = PoolPair(champId, role, allyId, allyRole);
        if (allyRole is not null && pool.g < POOL_MIN) pool = PoolPair(champId, role, allyId, null);
        return WithPool(own, pool);
    }

    // Пара в таблице записана ДВАЖДЫ — каждый участник пишет своих союзников,
    // и строки зеркальные: (A, роль A, B, роль B) и (B, роль B, A, роль A) с
    // одними играми и победами. Берём одну сторону. До 07.12.2026 запросы
    // складывали обе (UNION ALL), и пара выглядела вдвое надёжнее — сглаживание
    // и доверие по объёму считались по удвоенным играм (письмо игрока: Браум
    // с Люцианом 2776 игр показывались как 5552). Держит tests/SynergyCount.
    // Игры пары в СВОЁМ бакете, без сводки по дивизионам.
    private (double g, double w) SynergyOwn(int champId, string role, int allyId, string? allyRole)
    {
        var byAlly = allyRole is not null;
        var cmd = _db.CreateCommand();
        cmd.CommandText = $@"
            SELECT COALESCE(SUM(games*{PW}),0), COALESCE(SUM(wins*{PW}),0) FROM synergy
              WHERE champion_id=@c AND role=@r AND ally_id=@a
                {(byAlly ? "AND ally_role=@ar" : "")}
                AND tier_bucket=@t AND patch IN (@p1,@p2,@p3)";
        cmd.Parameters.AddWithValue("@c",  champId);
        cmd.Parameters.AddWithValue("@r",  role);
        cmd.Parameters.AddWithValue("@a",  allyId);
        cmd.Parameters.AddWithValue("@t",  TierBucket);
        cmd.Parameters.AddWithValue("@p1", _p1);
        cmd.Parameters.AddWithValue("@p2", _p2);
        cmd.Parameters.AddWithValue("@p3", _p3);
        if (byAlly) cmd.Parameters.AddWithValue("@ar", allyRole);
        return RawAgg(cmd);
    }

    // Сводка по дивизионам для пары — одна сторона записи, как и сам запрос выше.
    private (double g, double w) PoolPair(int champId, string role, int allyId, string? allyRole) =>
        allyRole is not null
            ? PoolRow("synergy", "champion_id=@c AND role=@r AND ally_id=@a AND ally_role=@ar",
                      ("@c", champId), ("@r", role), ("@a", allyId), ("@ar", allyRole))
            : PoolRow("synergy", "champion_id=@c AND role=@r AND ally_id=@a",
                      ("@c", champId), ("@r", role), ("@a", allyId));

    // Синергия пары с ОБЕИМИ известными ролями (одна сторона записи). Точнее, чем
    // RawSynergyAny, но выборка меньше — вызывающий делает откат при нуле игр.
    private (double g, double w) RawSynergyRoles(int m, string mRole, int f, string fRole)
    {
        var cmd = _db.CreateCommand();
        // Одна сторона записи — см. SynergyOwn.
        cmd.CommandText = $@"
            SELECT COALESCE(SUM(games*{PW}),0), COALESCE(SUM(wins*{PW}),0) FROM synergy
              WHERE champion_id=@m AND role=@mr AND ally_id=@f AND ally_role=@fr
                AND tier_bucket=@t AND patch IN (@p1,@p2,@p3)";
        cmd.Parameters.AddWithValue("@m",  m);
        cmd.Parameters.AddWithValue("@mr", mRole);
        cmd.Parameters.AddWithValue("@f",  f);
        cmd.Parameters.AddWithValue("@fr", fRole);
        cmd.Parameters.AddWithValue("@t",  TierBucket);
        cmd.Parameters.AddWithValue("@p1", _p1);
        cmd.Parameters.AddWithValue("@p2", _p2);
        cmd.Parameters.AddWithValue("@p3", _p3);
        return RawAgg(cmd);
    }

    private static (double g, double w) RawAgg(SqliteCommand cmd)
    {
        using var rd = cmd.ExecuteReader();
        if (!rd.Read()) return (0, 0);
        return (rd.GetDouble(0), rd.GetDouble(1));
    }

    // Лаплас-дельта в процентных пунктах относительно 50%.
    /// Роли в том виде, в каком они лежат в базе. Нужны, чтобы подставлять роль
    /// в запрос можно было без опаски: список закрытый, чужого сюда не попадёт.
    private static readonly HashSet<string> DbRoles =
        new(StringComparer.Ordinal) { "top", "jungle", "mid", "adc", "support" };

    private static double Delta(double g, double w, double k) => ((w + k / 2.0) / (g + k) - PRIOR) * 100;

    /// Очки перевеса со знаком — в том же виде, что на карточках драфта.
    private static string Points(double v) => (v >= 0 ? "+" : "") + v.ToString("F1");

    // Нижняя граница доверительного интервала Уилсона для доли побед: штрафует
    // малые выборки, поэтому редкие пары не всплывают как «контра»/«синергия».
    private static double WilsonLower(double wins, double games)
    {
        if (games <= 0) return 0;
        double p = wins / games, z = WILSON_Z, z2 = z * z;
        double centre = p + z2 / (2 * games);
        double margin = z * Math.Sqrt(p * (1 - p) / games + z2 / (4 * games * games));
        return (centre - margin) / (1 + z2 / games);
    }

    /// <summary>
    /// Подзапрос «кто эту роль реально играет»: тот же отбор, что у кандидатов
    /// подбора (абсолютный порог игр И доля роли). Парные таблицы его не знают
    /// и хранят что угодно, включая Сивир на миде на пятнадцати играх, — а
    /// такой «контрпик» ни выбрать нельзя, ни проверить.
    /// </summary>
    private string RolePlayersSql => $@"
        SELECT champion_id FROM base_wr
        WHERE  role=@r AND tier_bucket=@t AND patch IN (@p1,@p2,@p3)
        GROUP  BY champion_id
        HAVING SUM(games*{PW}) >= @roleMin
           AND SUM(games*{PW}) >= @roleShare * (
               SELECT SUM(games*{PW}) FROM base_wr
               WHERE role=@r AND tier_bucket=@t AND patch IN (@p1,@p2,@p3))";

    private void AddRolePlayerParams(SqliteCommand cmd)
    {
        cmd.Parameters.AddWithValue("@t",         TierBucket);
        cmd.Parameters.AddWithValue("@roleMin",   MIN_GAMES);
        cmd.Parameters.AddWithValue("@roleShare", MIN_ROLE_SHARE);
    }
}
