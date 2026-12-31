using Microsoft.Data.Sqlite;

namespace Counterplay;

// Движок подбора — советы банов и пикрейты ролей.
public sealed partial class RecommendationEngine
{
    // ---------- Рекомендация банов ----------
    //
    // Один рейтинг на всех кандидатов, без закреплённых мест. Было: моей линии
    // три первых места, защите союзников — не больше двух. Владелец: «убери
    // фиксированное расположение — если персонаж контрит пару из моего пула и
    // пару моих союзников, он должен подниматься на первое место». Теперь
    // кандидат набирает очки за каждого нашего, кого бьёт на его линии, и
    // порядок на экране — просто по очкам.
    //
    // И каждый бан учитывает мой пул: кандидат с любой линии получает очки за
    // то, как мой пул играет против него в той же игре (CrossOf). Владелец:
    // «все баны должны учитывать мой пул — из трёх контр союзникам выбрать ту,
    // что законтрит и мой пул». То же — для союзников: «чем больше показали,
    // тем вероятнее пик против нас всех».

    // Кого защищает бан. Мой пик, мои прошлые наведения и мой пул — «моя
    // сторона»: жёсткие контры им получают надбавку и держатся в пятёрке.
    private enum BanVictimKind { MyPick, MyHover, Pool, Ally, AllyHover }

    private sealed record BanVictim(int Id, string Role, double Weight, BanVictimKind Kind)
    {
        public bool Mine => Kind is BanVictimKind.MyPick or BanVictimKind.MyHover or BanVictimKind.Pool;
    }

    // Чем кандидат бьёт одного нашего: сила контры, очки за неё, жёсткая ли.
    // Cross — не на линии, а в той же игре с другой линии: сила со знаком —
    // кого наши сами бьют, тот теряет очки.
    private readonly record struct BanHit(int Victim, string Role, double Strength, double Value, bool Hard,
                                          bool Cross = false);

    // Кандидат в бан: сила в патче на моей линии и контры нашим по линиям.
    private sealed class BanCandidate(int id)
    {
        public int Id { get; } = id;
        public double Meta;          // очки, когда защищать некого: множитель моей линии
        public bool PickHigh;        // на моей линии берут в полтора раза чаще среднего
        public readonly List<BanHit> Hits = [];
        public PersonalVs? Mine;     // мои игры против него на моей линии (журнал)
        public bool Last;            // враги показали его в прошлом, сорванном драфте
        public double Personal;      // очки за них: плюс — проигрываю, минус — обыгрываю
        public readonly Dictionary<string, double> PickOn = new();   // линия → пикрейт там, %
        public readonly Dictionary<string, double> MeetOn = new();   // линия → встречаемость (1 — как средний пик)
        public readonly Dictionary<string, double> LaneMult = new(); // линия → встречаемость × тир
    }

    /// <summary>
    /// Кого банить. Рейтинг кандидата — сумма по нашим чемпионам (мой пик, мой
    /// пул, пики союзников и то, что они наводили): насколько он бьёт каждого на
    /// его линии × вес этого чемпиона × встречаемость кандидата на линии (как
    /// часто его берут) × его место в тир-листе роли (это и есть сила в патче —
    /// одна на все линии). Жёсткая контра моему чемпиону весит больше и всегда в
    /// пятёрке; бьёт наших на двух линиях и больше — надбавка; второй бан против
    /// того же нашего ценится меньше первого.
    /// hoverHistory: cellId → чемпионы, показанные игроком за драфт.
    /// </summary>
    public IReadOnlyList<BanRec> RecommendBans(
        DraftState state, IReadOnlyDictionary<int, HashSet<int>>? hoverHistory = null, int top = 5)
    {
        var myRole = LcuToDbRole(state.MyPosition);
        if (string.IsNullOrEmpty(myRole)) return [];

        var stats = RoleStats(myRole);            // champId → (games, wins)
        if (stats.Count == 0) return [];

        var taken   = BanTaken(state, hoverHistory, stats);
        // Кого игрок попросил не советовать на этой роли (👎 на карточке):
        // скрытый — не кандидат вовсе, и пятёрку набирают без него; кто уже
        // возвращается, выбирается как обычно и опускается на свои места —
        // для этого берём с запасом на самый большой сдвиг.
        var disliked = Dislikes.Active(Dislikes.Kind.Ban, myRole);
        taken.UnionWith(disliked.Where(d => d.Hidden).Select(d => d.Champ));
        var spare   = disliked.Where(d => !d.Hidden).Select(d => d.Demote).DefaultIfEmpty(0).Max();
        var victims = BanVictims(state, hoverHistory, myRole, stats);
        var cands   = BanCandidates(myRole, stats, victims, taken, state.LastFoes);
        var chosen  = PickBans(cands, victims, top + spare);
        if (spare > 0)
            chosen = [.. Dislikes.Apply(chosen, x => x.C.Id, Dislikes.Kind.Ban, myRole).Take(top)];
        return [.. chosen.Select(x =>
        {
            var reasons = BanReasons(x.C, victims, myRole);
            return new BanRec(x.C.Id, x.Score, [.. reasons.Select(r => r.Text)])
                { ReasonPoints = [.. reasons.Select(r => r.Points)] };
        })];
    }

    /// Кого банить нельзя или незачем: взятых и наведённых, уже забаненных,
    /// всё, что свои наводили за драфт, и тех, на ком я играю (от BAN_OWN_GAMES
    /// игр за месяц на этой роли).
    private HashSet<int> BanTaken(DraftState state, IReadOnlyDictionary<int, HashSet<int>>? hoverHistory,
                                  Dictionary<int, (double Games, double Wins)> stats)
    {
        var taken = new HashSet<int>();
        foreach (var p in state.MyTeam.Concat(state.TheirTeam))
            if (p.EffectiveChampionId != 0) taken.Add(p.EffectiveChampionId);
        foreach (var b in state.MyTeamBans.Concat(state.TheirTeamBans))
            if (b != 0) taken.Add(b);
        // Кого свои уже наводили за драфт — это их запасные пики, и банить их
        // нельзя: отнимешь вариант у союзника. Раньше исключались только
        // текущие наведения, и Вуконг, которого союзник навёл и сменил на Каина,
        // стоял четвёртым баном и тут же — в «контрит ваших: Каин, Вуконг».
        if (hoverHistory != null)
            foreach (var p in state.MyTeam)
                if (hoverHistory.TryGetValue(p.CellId, out var shownBy))
                    taken.UnionWith(shownBy.Where(id => id != 0));
        // Своих не баним: на ком я играю — того бан отнимает у меня. С пулом в
        // счёте Браум с 19 играми за месяц стоял третьим баном у самого
        // владельца — «контрит твой пул (Эш, Сона)». Но «играю» — от трёх игр:
        // с одной игрой за месяц под запретом были Блицкранк, Пайк, Нами (у
        // владельца 35 чемпионов за месяц), и против его пула оставались одни
        // Наутилус, Релл и Рэйкан. Пул целиком не исключаем (решение
        // владельца): в нём бывает двадцать саппортов. Чемпион пула без игр
        // остаётся мейном — против него ищем контры, — но забанить его можно.
        taken.UnionWith(MyHistory().Played.Where(p => p.Games >= BAN_OWN_GAMES && stats.ContainsKey(p.Id)).Select(p => p.Id));
        return taken;
    }

    /// <summary>
    /// Наши чемпионы, которых защищает бан, — с линией и весом.
    ///
    /// Мой пул: журнал за месяц (вес — игры) и активный пул на роль из профиля
    /// (без игр — как POOL_MAIN_GAMES), восемь самых весомых; мастерство — только
    /// если нет ни того, ни другого (оно копится годами: «контрит Зилеана» на
    /// чемпионе, которого не трогали полгода). Весь пул весит W_BAN_POOL и
    /// делится по корню из игр: чемпион с 32 играми важнее того, что лежит в
    /// пуле, но не в десять раз. С вечера 14.10 делится не по играм, а по тому,
    /// как вероятно, что подбор пика предложит этого чемпиона (PoolOdds).
    ///
    /// Кого взял или навёл союзник, взял враг или забанили — того я уже не
    /// возьму, и в пуле его нет: Хвэй союзника на миде считался моим пулом, и
    /// контры ему получали очки.
    ///
    /// Пики союзников и мой — по наведению сейчас; то, что наводили раньше, —
    /// меньшим весом. Союзников больше BAN_ALLY_SHARE — вес каждого ×
    /// √(BAN_ALLY_SHARE / n): вместе они весят больше, чем двое, но растут
    /// медленнее числа. Без поправки четыре пика по 2,6 перевешивали весь мой
    /// пул (4,5) почти втрое, и три первых бана не получали за пул ни очка
    /// (скриншот владельца 14.10); с делением поровну («вместе как двое»)
    /// команда не росла с числом показанных, и пик против всех нас не
    /// поднимался (следующий скриншот). Линия союзника — его позиция, нет
    /// позиции (блайнд, соло без ролей) или чемпиона на ней почти не берут —
    /// основная роль чемпиона.
    /// </summary>
    private List<BanVictim> BanVictims(DraftState state, IReadOnlyDictionary<int, HashSet<int>>? hoverHistory,
                                       string myRole, Dictionary<int, (double Games, double Wins)> stats)
    {
        var list = new List<BanVictim>();

        var mainW = new Dictionary<int, double>();
        foreach (var p in MyHistory().Played.Where(p => p.Games > 0 && stats.ContainsKey(p.Id)))
            mainW[p.Id] = p.Games;
        foreach (var id in PoolStore.ActiveForRole(myRole).Mine.Where(stats.ContainsKey))
            mainW[id] = Math.Max(mainW.GetValueOrDefault(id), POOL_MAIN_GAMES);
        if (mainW.Count == 0)
            foreach (var id in Mastery.Where(kv => stats.ContainsKey(kv.Key))
                                      .OrderByDescending(kv => kv.Value).Take(MainsTake).Select(kv => kv.Key))
                mainW[id] = POOL_MAIN_GAMES;
        var gone = state.MyTeam.Where(p => !p.IsLocalPlayer).Select(p => p.EffectiveChampionId)
            .Concat(state.TheirTeam.Select(p => p.EffectiveChampionId))
            .Concat(state.MyTeamBans).Concat(state.TheirTeamBans)
            .Where(id => id != 0).ToHashSet();
        var mains = mainW.Where(kv => !gone.Contains(kv.Key))
                         .OrderByDescending(kv => kv.Value).Take(MAINS_FOR_BANS).ToList();
        // Вес мейна — насколько вероятно, что подбор пика предложит его на ЭТОМ
        // драфте: очки Recommend (база в патче, наигранность со свежестью,
        // синергия с показанными союзниками, напарник по дуо, стиль) → доли
        // exp(очки / BAN_PICK_TEMP). Владелец 14.10: «баны дают столько контры
        // против Эш, которую я скорее всего и не пикнул бы — посмотри, как
        // считает подбор в драфте». Было: по корню из игр за месяц (Эш с 19
        // играми — третья) и надбавка за синергию; а подбор ставит Эш-саппорта
        // последней (−2,5 против 9,4 у Соны: винрейт в патче −5,7).
        foreach (var (id, weight) in PoolOdds(state, myRole, mains))
            list.Add(new BanVictim(id, myRole, W_BAN_POOL * weight, BanVictimKind.Pool));

        // Чемпион, которого на позиции союзника почти не берут (реже
        // MIN_ROLE_SHARE пиков линии — тот же порог, что у кандидатов в бан),
        // — на его обычной роли: мид, наведший Браума, показывает саппорта или
        // думает о размене. До 07.12.2026 баны защищали «Браума-мидера», а
        // такого соперники не контрят (письмо игрока). Держит tests/HoverRole.
        string RoleOf(DraftPlayer p, int champ)
        {
            var r = LcuToDbRole(p.Position);
            return DbRoles.Contains(r) && LanePick(r).GetValueOrDefault(champ) >= MIN_ROLE_SHARE * 100
                ? r : InferPrimaryRole(champ);
        }
        var shown = new HashSet<int>();
        foreach (var p in state.MyTeam.Where(p => p.EffectiveChampionId != 0))
        {
            var id = p.EffectiveChampionId;
            shown.Add(id);
            list.Add(p.IsLocalPlayer
                ? new BanVictim(id, myRole, W_BAN_MYPICK, BanVictimKind.MyPick)
                : new BanVictim(id, RoleOf(p, id), W_BAN_ALLY, BanVictimKind.Ally));
        }
        // История наведений: игроки в фазе банов перебирают чемпионов — защищаем
        // весь показанный пул (меньшим весом: наведение сейчас важнее прошлого).
        if (hoverHistory != null)
            foreach (var p in state.MyTeam)
                if (hoverHistory.TryGetValue(p.CellId, out var hovered))
                    foreach (var id in hovered.Where(id => id != 0 && shown.Add(id)))
                        list.Add(p.IsLocalPlayer
                            ? new BanVictim(id, myRole, W_BAN_MYPICK * 0.75, BanVictimKind.MyHover)
                            : new BanVictim(id, RoleOf(p, id), W_BAN_HOVER, BanVictimKind.AllyHover));
        var allies = list.Count(v => v.Kind == BanVictimKind.Ally);
        var share = allies > BAN_ALLY_SHARE ? Math.Sqrt(BAN_ALLY_SHARE / allies) : 1.0;
        return [.. list.Where(v => DbRoles.Contains(v.Role))
                       .Select(v => v.Mine ? v : v with { Weight = v.Weight * share })];
    }

    /// <summary>
    /// Доли моего пула: как вероятно, что подбор пика (Recommend) предложит
    /// каждого на этом драфте, — exp(очки / BAN_PICK_TEMP), в сумме 1. Разница
    /// в BAN_PICK_TEMP очков — в e раз. Подбор ничего не вернул (нет данных) —
    /// по корню из игр, как раньше.
    /// </summary>
    private List<(int Id, double Share)> PoolOdds(DraftState state, string myRole, List<KeyValuePair<int, double>> mains)
    {
        if (mains.Count == 0) return [];
        var scores = new Dictionary<int, double>();
        try
        {
            foreach (var r in Recommend(state with { InBanPhase = false }, mains.Count, [.. mains.Select(m => m.Key)]))
                scores[r.ChampionId] = r.Score;
        }
        catch { /* подбор не посчитался — ниже запасной путь */ }

        List<(int Id, double W)> raw;
        if (scores.Count > 0)
        {
            var top = scores.Values.Max();
            raw = [.. mains.Where(m => scores.ContainsKey(m.Key))
                           .Select(m => (m.Key, Math.Exp((scores[m.Key] - top) / BAN_PICK_TEMP)))];
        }
        else
            raw = [.. mains.Select(m => (m.Key, Math.Sqrt(m.Value)))];
        var sum = raw.Sum(x => x.W);
        return sum > 0 ? [.. raw.Select(x => (x.Id, x.W / sum))] : [];
    }

    /// <summary>
    /// Кандидаты и всё, чем каждый опасен. Кандидат на линии — тот, кого там
    /// берут не реже MIN_ROLE_SHARE: Зилеан на топе (0,09% игр) стоял первым
    /// баном за то, что «бьёт Дариуса», хотя встретить его там почти нельзя.
    /// Множитель линии — встречаемость (Meet) × место в тир-листе роли
    /// (TierMult): контра, которую берут в 7% игр и которая стоит в S-тире,
    /// весит больше той же силы у взятого в 0,6% с конца тир-листа.
    /// </summary>
    private List<BanCandidate> BanCandidates(string myRole, Dictionary<int, (double Games, double Wins)> stats,
                                             List<BanVictim> victims, HashSet<int> taken,
                                             IReadOnlyList<int>? lastFoes)
    {
        var picks = new Dictionary<string, (Dictionary<int, double> Pick, double Ref)>();
        var cands = new Dictionary<int, BanCandidate>();
        BanCandidate? On(int x, string role)
        {
            if (taken.Contains(x)) return null;
            if (!picks.TryGetValue(role, out var rp)) picks[role] = rp = RolePicks(role);
            var pick = rp.Pick.GetValueOrDefault(x);
            var last = lastFoes?.Contains(x) == true;
            // Показанный врагом в сорванном драфте — кандидат и редким: он уже в поиске.
            if (pick < MIN_ROLE_SHARE * 100 && !(last && role == InferPrimaryRole(x))) return null;
            if (!cands.TryGetValue(x, out var c)) cands[x] = c = new BanCandidate(x) { Last = last };
            if (!c.LaneMult.ContainsKey(role))
            {
                c.PickOn[role] = pick;
                c.MeetOn[role] = Meet(pick, rp.Ref, BanRate(x)) + (last ? BAN_LAST_MEET * LaneShare(x, role) : 0);
                c.LaneMult[role] = c.MeetOn[role] * TierMult(x, role);
            }
            return c;
        }

        // Сила в патче отдельным слагаемым не считается: она уже в множителе
        // линии каждого попадания (место в тир-листе), одинаково на всех линиях.
        // Раньше на моей линии её считали дважды — слагаемым (винрейт) и
        // множителем, а на чужих — один раз (владелец 14.10: «пусть считается
        // для всех, но один раз»). Отдельно она нужна, только когда защищать
        // некого (ни пула, ни мастерства, ни показанных пиков): тогда бан —
        // сильный и частый на моей линии, очки = множитель линии.
        foreach (var x in stats.Keys)
        {
            if (On(x, myRole) is not { } c) continue;
            if (victims.Count == 0) c.Meta = W_BAN_META * c.LaneMult[myRole];
            c.PickHigh = c.PickOn[myRole] >= picks[myRole].Ref * 1.5;
        }

        // Контры нашим: на линии каждого — все, кого там берут. Сила — чистая
        // дельта нашего чемпиона против кандидата к его же среднему винрейту, с
        // темпером по объёму пары (редкие пары — не доказательство).
        for (int i = 0; i < victims.Count; i++)
        {
            var v = victims[i];
            var (bg, bw) = RawBase(v.Id, v.Role);
            if (bg <= 0) continue;
            var baseD = Delta(bg, bw, K);
            foreach (var (x, (mg, mw, _)) in MatchupsOf(v.Id, v.Role))
            {
                if (x == v.Id || mg <= 0) continue;   // сам себе не контра
                var s = (baseD - Delta(mg, mw, K_PAIR)) * (mg / (mg + MATCHUP_CONF));
                if (s <= 0 || On(x, v.Role) is not { } c) continue;
                // Жёсткая контра моему чемпиону — надбавка (владелец: «у жёстких
                // контр на линии против моих персонажей должен быть буст, и они
                // по-любому должны быть в топах»).
                // Жёсткая — только против того, кого мне правда предложат: Эш с
                // долей 0,6% «жёсткой контрой» Блицкранка не делает. И только та,
                // кого правда берут — не реже среднего пика роли (BAN_HARD_MEET):
                // Маокай-саппорт с 0,9% при среднем 2,5% бил Сону на 4,5 очка,
                // получал надбавку и место в пятёрке (владелец 14.11).
                var hard = v.Mine && s >= BAN_HARD && c.MeetOn[v.Role] >= BAN_HARD_MEET
                           && (v.Kind != BanVictimKind.Pool || v.Weight >= W_BAN_POOL * BAN_HARD_SHARE);
                c.Hits.Add(new BanHit(i, v.Role, s,
                    v.Weight * s * c.LaneMult[v.Role] * (hard ? W_BAN_HARD : 1.0), hard));
            }
            AddCross(i, v, baseD);
        }

        // Мои игры против кандидата на моей линии — сверх того, что статистика
        // ждёт для моих чемпионов (см. PersonalVsFoes). Кому я проигрываю, тот
        // поднимается; кого обыгрываю — опускается, и бан на него не тратится.
        // Только если защищаем свой пул или пик: без них «моей линии» нет. И
        // только с личным мастерством (PersonalOn): выключено — баны голые.
        if (PersonalOn && victims.Any(v => v.Mine))
            foreach (var (x, p) in PersonalVsFoes(myRole))
                if (p.Games >= PERSONAL_MIN_GAMES && On(x, myRole) is { } c)
                {
                    c.Mine = p;
                    c.Personal = W_BAN_PERSONAL * -p.Edge * c.LaneMult[myRole];
                }
        return [.. cands.Values];

        // Наш чемпион против кандидата на другой линии в той же игре: Вуконг в
        // лесу не встречает Сону на линии, но игры с ним Сона проигрывает. Так
        // мой пул учитывает каждый бан, а не только кандидатов моей линии, а
        // кандидат, который понемногу мешает всем союзникам, складывает очки по
        // каждому — чем больше их показали, тем выше пик против всех нас. Сила
        // — со знаком: кого наши сами бьют (у саппортов-энчантеров — Ренгар,
        // Зед), тот теряет очки. Шум пар тут сильнее, чем на линии, поэтому
        // доверие к паре набирается медленнее (CROSS_CONF).
        void AddCross(int i, BanVictim v, double baseD)
        {
            foreach (var ((x, vr), (g, w, _)) in CrossOf(v.Id, v.Role))
            {
                if (x == v.Id || g <= 0 || vr == v.Role || !DbRoles.Contains(vr)) continue;
                if (On(x, vr) is not { } c) continue;
                var s = (baseD - Delta(g, w, K_PAIR)) * (g / (g + CROSS_CONF));
                c.Hits.Add(new BanHit(i, vr, s, v.Weight * s * c.LaneMult[vr] * W_BAN_CROSS, false, Cross: true));
            }
        }
    }

    /// Поправка за место в тир-листе роли: от BAN_TIER_LOW у последнего (и у тех,
    /// кого в тир-листе нет) до BAN_TIER_HIGH у первого.
    private double TierMult(int champId, string role) =>
        BAN_TIER_LOW + (BAN_TIER_HIGH - BAN_TIER_LOW) * (1 - TierRank(champId, role));

    /// <summary>
    /// Очки кандидата при том, что выбранные уже баны прикрыли часть наших
    /// пиков: каждый бан, который уже бьёт этот пик, удешевляет следующий
    /// против него в BAN_REPEAT раз (слабое попадание — частично), иначе
    /// пятёрка против одной Ирелии оставила бы без защиты остальных. Мой пул не
    /// дешевеет: в нём несколько чемпионов, и бан против одного не снимает
    /// угрозу другому. Бьёт наших на нескольких линиях — надбавка BAN_FLEX за
    /// каждую сверх первой: один бан снимает угрозу двоим, а враг такого
    /// возьмёт рано и поставит, куда выгоднее.
    /// </summary>
    private static double BanScore(BanCandidate c, double[] covered)
    {
        var sum = c.Meta + c.Personal;
        foreach (var h in c.Hits) sum += h.Value * Math.Pow(BAN_REPEAT, covered[h.Victim]);
        var lanes = c.Hits.Where(h => !h.Cross && h.Strength >= BAN_HIT).Select(h => h.Role).Distinct().Count();
        return lanes > 1 ? sum * (1 + BAN_FLEX * (lanes - 1)) : sum;
    }

    /// <summary>
    /// Выбор пяти: по одному, каждый раз лучший по очкам с учётом уже
    /// выбранных. Порядок на экране — по очкам.
    ///
    /// Два нижних порога, оба без закреплённых мест — встают по своим очкам:
    /// жёсткая контра моему чемпиону, если такая есть, в пятёрке всегда; и
    /// прямых контр моему пулу на линии в ней не меньше BAN_POOL_MIN (владелец:
    /// «часть банов должна быть чётко против моего пула, а остальные — учитывать
    /// и его»). Не набрали очков на место — заменяют самых слабых из прочих.
    /// </summary>
    private static List<(BanCandidate C, double Score)> PickBans(List<BanCandidate> cands, List<BanVictim> victims, int top)
    {
        var covered = new double[victims.Count];
        var rest = new List<BanCandidate>(cands);
        var chosen = new List<(BanCandidate C, double Score)>();
        while (chosen.Count < top && rest.Count > 0)
        {
            var best = rest.MaxBy(c => BanScore(c, covered))!;
            var score = BanScore(best, covered);
            if (score <= 0) break;
            chosen.Add((best, score));
            rest.Remove(best);
            foreach (var h in best.Hits.Where(h => !h.Cross && h.Strength >= BAN_HIT && victims[h.Victim].Kind != BanVictimKind.Pool))
                covered[h.Victim] += Math.Min(1.0, h.Strength / BAN_HARD);
        }
        // Прямая контра моему пулу или пику на линии — «чётко против меня».
        bool AgainstMe(BanCandidate c) =>
            c.Hits.Any(h => !h.Cross && h.Strength >= BAN_HIT && victims[h.Victim].Mine);
        void Ensure(Func<BanCandidate, bool> wanted, int min)
        {
            while (chosen.Count(x => wanted(x.C)) < Math.Min(min, top)
                   && rest.Where(wanted).MaxBy(c => BanScore(c, covered)) is { } add)
            {
                // Уступает самый слабый из тех, кто сам не держит ни один порог.
                var weakest = chosen.Select((x, i) => (x, i))
                                    .Where(t => !wanted(t.x.C) && !(t.x.C.Hits.Any(h => h.Hard)))
                                    .Select(t => t.i).DefaultIfEmpty(-1).Last();
                if (chosen.Count >= top)
                {
                    if (weakest < 0) break;
                    chosen.RemoveAt(weakest);
                }
                chosen.Add((add, BanScore(add, covered)));
                rest.Remove(add);
            }
        }
        if (chosen.Count > 0)
        {
            Ensure(c => c.Hits.Any(h => h.Hard), 1);
            Ensure(AgainstMe, BAN_POOL_MIN);
        }
        return [.. chosen.OrderByDescending(x => x.Score)];
    }

    /// <summary>
    /// Доводы карточки (окно показывает два первых). Каждый довод — подпись
    /// одной части очков: мой пик на линии, мой пул на линии, союзники на
    /// линии, мой пул в игре, команда в игре. Жёсткая контра — подпись той
    /// части, к которой относится (пик или пул), а не отдельная строка.
    ///
    /// Порядок (владелец 15.10, вариант «по вкладу, но пул не теряется»):
    /// первая строка — часть, за которую бан набрал больше всего очков; вторая —
    /// про меня (мой пик или пул), если первая не про меня и за меня набрано
    /// хотя бы BAN_REASON_MINE очков, иначе следующая по очкам; дальше — по
    /// очкам. Место в тир-листе и пикрейт — в конце: это множители, а не части
    /// очков. Было: фиксированный порядок важности, и у Вуконга первой строкой
    /// стояло «Контрит союзника Гарен» за 2,4 очка из 25,5, а «Мешает команде»
    /// за 14,6 не было видно.
    ///
    /// Контры называют поимённо, кого бьют, и пикрейт кандидата на той линии,
    /// где он их встречает.
    ///
    /// Вместе с текстом — очки подписанной части (у тира и пикрейта — 0): по ним
    /// проверка видит, почему строка про меня не поднялась (ниже порога).
    /// </summary>
    private (string Text, double Points)[] BanReasons(BanCandidate c, List<BanVictim> victims, string myRole)
    {
        string WithPick(IEnumerable<BanHit> hits, string text)
        {
            var pk = hits.Select(h => c.PickOn.GetValueOrDefault(h.Role)).DefaultIfEmpty(0).Max();
            return pk > 0 ? Loc.T("reason.withPick", text, $"{pk:F1}") : text;
        }
        // Одного нашего называем раз — по самому весомому попаданию (Сона в пуле
        // и Сона наведённая — одна Сона).
        List<BanHit> Named(IEnumerable<BanHit> hits) => [.. hits
            .Where(h => h.Strength >= BAN_HIT)
            .OrderByDescending(h => h.Value)
            .DistinctBy(h => victims[h.Victim].Id)];
        string Name(BanHit h) => DataDragon.Name(victims[h.Victim].Id);
        string Hard(List<BanHit> hard) =>
            WithPick(hard, Loc.T("reason.hardCounter", Name(hard[0]), $"{hard[0].Strength:F1}"));

        // Части очков: текст, сколько за ним очков, про меня ли он.
        var parts = new List<(string Text, double Points, bool Mine)>();
        void Part(Func<BanHit, bool> f, bool mine, Func<List<BanHit>, List<BanHit>, string?> text)
        {
            var hits = c.Hits.Where(f).ToList();
            var points = hits.Sum(h => h.Value);
            var named = Named(hits);
            var hard = hits.Where(h => h.Hard).OrderByDescending(h => h.Value).Take(1).ToList();
            if (points > 0 && named.Count > 0 && text(named, hard) is { } t) parts.Add((t, points, mine));
        }
        bool MyPick(BanHit h) => victims[h.Victim].Kind is BanVictimKind.MyPick or BanVictimKind.MyHover;
        bool Pool(BanHit h) => victims[h.Victim].Kind == BanVictimKind.Pool;
        bool Ours(BanHit h) => !victims[h.Victim].Mine;

        Part(h => !h.Cross && MyPick(h), true, (n, hard) =>
            hard.Count > 0 ? Hard(hard) : WithPick(n.Take(1), Loc.T("reason.countersMyPick", Name(n[0]))));
        // До двух самых задетых чемпионов пула.
        Part(h => !h.Cross && Pool(h), true, (n, hard) =>
            hard.Count > 0 ? Hard(hard)
                           : Loc.T("reason.countersPoolPick", string.Join(", ", n.Take(2).Select(Name)),
                                   $"{c.PickOn.GetValueOrDefault(myRole):F1}"));
        Part(h => !h.Cross && Ours(h), false, (n, _) => WithPick(n, n.Count == 1
            ? Loc.T("reason.countersAlly", Name(n[0]))
            : Loc.T("reason.countersMany", string.Join(", ", n.Select(Name)))));
        // В игре, с другой линии: мой пул — до двух, команда — до трёх. Только
        // если в сумме мешает: кого наши сами бьют, про того не пишем.
        Part(h => h.Cross && !Ours(h), true, (n, _) =>
            Loc.T("reason.alsoPool", string.Join(", ", n.Take(2).Select(Name))));
        Part(h => h.Cross && Ours(h), false, (n, _) =>
            Loc.T("reason.alsoTeam", string.Join(", ", n.Take(3).Select(Name))));
        // Мои игры против него: только если я ему проигрываю — тогда это часть
        // очков про меня. Обыгрываю — он и так опустился, писать не о чем.
        if (c.Personal > 0 && c.Mine is { } my)
            parts.Add((Loc.T("reason.personalVs", my.Wins, my.Games - my.Wins), c.Personal, true));

        var order = parts.OrderByDescending(p => p.Points).ToList();
        var texts = new List<(string Text, double Points)>();
        // Первой строкой: окно показывает две, а чем он плох — скажет вторая.
        if (c.Last) texts.Add((Loc.T("reason.lastDraft"), 0));
        if (order.Count > 0)
        {
            texts.Add((order[0].Text, order[0].Points));
            var rest = order.Skip(1).ToList();
            // Строка про меня — на второе место, остальные — по очкам.
            var mine = order[0].Mine ? -1 : rest.FindIndex(p => p.Mine && p.Points >= BAN_REASON_MINE);
            if (mine > 0) { var m = rest[mine]; rest.RemoveAt(mine); rest.Insert(0, m); }
            texts.AddRange(rest.Select(p => (p.Text, p.Points)));
        }

        // Место в тир-листе — на линии, где он опаснее всего (нет контр — на моей).
        // Только OP: с 20.10 грейд — по силе, и S набирает половина роли, а довод
        // должен выделять, как прежде «S или A по месту» (верхние 14%).
        var lane = c.Hits.OrderByDescending(h => h.Value).Select(h => h.Role).FirstOrDefault() ?? myRole;
        if (c.PickOn.ContainsKey(lane) && TierGrade(c.Id, lane) == "OP")
            texts.Add((Loc.T("reason.tierGrade", "OP"), 0));
        if (c.PickHigh) texts.Add((Loc.T("reason.pickRate", $"{c.PickOn[myRole]:F1}"), 0));
        if (texts.Count == (c.Last ? 1 : 0)) texts.Add((Loc.T("reason.notablePick"), 0));
        return [.. texts.DistinctBy(t => t.Text)];
    }

    /// <summary>
    /// Встречаемость кандидата в бан: как часто его возьмёт враг на этой линии
    /// относительно среднего пика роли (1 — как типичный регулярный пик).
    /// Средний пикрейт свой у каждой роли (у стрелков пиков меньше и каждый
    /// берут чаще: 3,5% против 1,8% на топе).
    ///
    /// Прямая пропорция: бан спасает ровно столько, как часто врага встречаешь,
    /// × сколько он отнимает. До 14.11 был корень в пределах 0,3…2 («чтобы
    /// список банов не стал списком популярных»), и кого берут в восемь раз
    /// реже, весил меньше лишь втрое: владельцу-саппорту советовали Маокая с
    /// пиком 0,9%, а Зайра (1,4%) стояла в пятёрке у половины драфтов.
    ///
    /// Пикрейт поправлен на баны: забаненного не берут, и пикрейт чемпиона,
    /// которого банят в трети игр, занижает, как часто его взяли бы. Поправка
    /// не больше чем вдвое.
    /// </summary>
    private static double Meet(double pickPct, double refPct, double banPct) =>
        refPct > 0 ? pickPct / Math.Max(1 - banPct / 100, 0.5) / refPct : 1.0;

    /// Доля линии среди тех, где чемпиона берут не реже MIN_ROLE_SHARE: врагов
    /// клиент показывает без ролей, и прибавка сорванного драфта делится по ним.
    private double LaneShare(int champ, string role)
    {
        double On(string r) => LanePick(r).GetValueOrDefault(champ) is var p && p >= MIN_ROLE_SHARE * 100 ? p : 0;
        var sum = DbRoles.Sum(On);
        return sum > 0 ? On(role) / sum : 1.0;   // нигде не берут — основная линия
    }

    /// <summary>
    /// Насколько кандидат в бан мешает нашему чемпиону — кольцо и число у
    /// портрета союзника при наведении на бан. Число — как наш играет против
    /// него: матчап минус своя база, с тем же доверием, что у колец на пиках,
    /// но сила кандидата остаётся внутри (Versus с keepStrength, как у доводов
    /// бана): минус — мешает, плюс — наш его сам бьёт. С 07.12.2026 на пиках
    /// сила врага вычитается (ExpectedVs), а здесь — нет, иначе подпись «контрит
    /// Джинкс» и кольцо у Джинкс расходились бы у сильных кандидатов.
    ///
    /// С какой линии враг его возьмёт, заранее не знать, поэтому число — худшее
    /// для нашего по всем линиям, где кандидата берут не реже MIN_ROLE_SHARE
    /// (тот же порог и те же линии, что у кандидатов банов: на линии нашего —
    /// матчап, с других — пара в той же игре). Так кольцо сходится с подписью
    /// карточки: «мешает команде (Ари)» набирается с любой из этих линий. Замер
    /// 13.11 на 12 драфтах (229 названных в подписях): «линия союзника, иначе
    /// основная» оставляла без красного кольца 12, «среднее по долям линий» — 7,
    /// худшая — 0, а красных колец всего почти столько же (269 против 257). У
    /// чемпиона одной линии все три — одно число. Нигде не берут — основная
    /// линия. Позиции у нашего нет — основная роль его чемпиона.
    /// </summary>
    public double BanThreat(int threatId, int allyId, string allyRole)
    {
        if (threatId == 0 || allyId == 0 || threatId == allyId) return 0.0;
        if (!DbRoles.Contains(allyRole)) allyRole = InferPrimaryRole(allyId);
        if (allyRole.Length == 0) return 0.0;
        var key = (threatId, allyId, allyRole);
        if (_banThreat.TryGetValue(key, out var cached)) return cached;

        var lanes = DbRoles.Where(r => LanePick(r).GetValueOrDefault(threatId) >= MIN_ROLE_SHARE * 100).ToList();
        if (lanes.Count == 0 && InferPrimaryRole(threatId) is { Length: > 0 } main) lanes.Add(main);
        return _banThreat[key] = lanes.Select(r => Versus(allyId, allyRole, threatId, r, keepStrength: true))
                                      .DefaultIfEmpty(0.0).Min();
    }

    // Наведение перерисовывается на каждом сдвиге списка и каждом заходе на
    // карточку, а одно число — до десятка запросов. Кэш на жизнь движка
    // (патч и бакет у движка одни).
    private readonly Dictionary<(int, int, string), double> _banThreat = new();

    // Пикрейт роли для BanThreat — запрос по всей роли. Кэш на жизнь движка.
    private readonly Dictionary<string, Dictionary<int, double>> _lanePick = new();

    private Dictionary<int, double> LanePick(string role) =>
        _lanePick.TryGetValue(role, out var p) ? p : _lanePick[role] = RolePicks(role).Pick;

    /// Пикрейт чемпионов роли за последние патчи (% игр роли, с весами патчей)
    /// и средний пикрейт регулярного пика — тех, кого берут хотя бы в
    /// MIN_ROLE_SHARE игр.
    private (Dictionary<int, double> Pick, double Ref) RolePicks(string role)
    {
        var stats = RoleStats(role);
        var total = stats.Values.Sum(v => v.Games);
        var pick  = stats.ToDictionary(kv => kv.Key, kv => total > 0 ? 100.0 * kv.Value.Games / total : 0.0);
        var regular = pick.Values.Where(p => p >= MIN_ROLE_SHARE * 100).ToList();
        return (pick, regular.Count > 0 ? regular.Average() : 0.0);
    }

    /// Пикрейт чемпионов роли за последние патчи, % игр роли. Песочнице — кого
    /// союзнику «навести» в фазе банов: популярных чаще, как в жизни.
    public IReadOnlyDictionary<int, double> PickRates(string role) => RolePicks(role).Pick;

    // Суммарные (games, wins) по всем кандидатам роли за окно патчей.
    private Dictionary<int, (double Games, double Wins)> RoleStats(string role)
    {
        var result = new Dictionary<int, (double, double)>();
        var cmd = _db.CreateCommand();
        cmd.CommandText = $@"
            SELECT champion_id, SUM(games*{PW}), SUM(wins*{PW}) FROM base_wr
            WHERE role=@r AND tier_bucket=@t AND patch IN (@p1,@p2,@p3)
            GROUP BY champion_id HAVING SUM(games*{PW}) >= @min";
        cmd.Parameters.AddWithValue("@r",   role);
        cmd.Parameters.AddWithValue("@t",   TierBucket);
        cmd.Parameters.AddWithValue("@p1",  _p1);
        cmd.Parameters.AddWithValue("@p2",  _p2);
        cmd.Parameters.AddWithValue("@p3",  _p3);
        cmd.Parameters.AddWithValue("@min", MIN_GAMES);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
            result[rd.GetInt32(0)] = (rd.GetDouble(1), rd.GetDouble(2));
        return result;
    }
}
