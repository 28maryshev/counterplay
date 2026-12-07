using Microsoft.Data.Sqlite;

namespace Counterplay;

// Движок подбора — подбор пиков: Recommend и всё, из чего складывается оценка кандидата
// (матчапы, стиль, синергия пары, баланс урона, структура состава). Доли урона
// из базы (DamageShare) — в Data.cs.
public sealed partial class RecommendationEngine
{
    public IReadOnlyList<Recommendation> Recommend(DraftState state, int topN = 6,
                                                   IReadOnlyCollection<int>? only = null)
    {
        var myRole = LcuToDbRole(state.MyPosition);
        if (string.IsNullOrEmpty(myRole)) return [];
        // Союзник быстро перебирает чемпионов (AllyWaver) — его слот такой, под
        // какой подбор уже посчитан, а не нынешнее наведение (Waver.cs).
        state = Held(state);
        EnsureTempo();   // ранняя сила по данным, если в базе есть duration_wr (Tempo.cs)

        // Чемпионы моего активного пула на эту роль — им «комфорт» пула (см.
        // ComfortDelta). Normal/пул не активен → пусто, флора нет.
        _comfortPool = [.. PoolStore.ActiveForRole(myRole).Mine];

        // only — переопределение кандидатов (пул игрока): считаем ЛУЧШЕГО из пула
        // той же логикой, даже если он не проходит порог общего списка.
        var candidates = only?.ToList() ?? GetCandidates(myRole);
        Console.WriteLine($"  [диаг] role={myRole}  tier={TierBucket}  патчи={PatchDisplay}  кандидатов={candidates.Count}");

        // Мой уже выбранный (или наведённый) чемпион — чтобы пометить и гарантированно показать.
        var myPickId = state.MyTeam.FirstOrDefault(p => p.IsLocalPlayer)?.EffectiveChampionId ?? 0;

        var ordered = ScoreAll(state, myRole, candidates);

        // Кого игрок попросил не советовать (👎 на карточке): скрытых нет,
        // возвращающиеся — ниже своего места. Только в общем подборе: с only
        // считают названных поимённо (пул, мой пик, наведённого), и пул
        // отсеивает их сам (TopFromPool). Мой пик не трогаем.
        if (only is null)
            ordered = Dislikes.Apply(ordered, r => r.ChampionId, Dislikes.Kind.Pick, myRole, keep: myPickId);

        // Топ-6: мой уже выбранный чемпион остаётся в подборе наравне со всеми и
        // помечается, но НЕ пиннится — если из-за новых пиков он вышел из топа,
        // он выпадает из списка так же, как любой другой кандидат.
        // Теги и иконки — только показанным: им нужен винрейт по патчам (запрос в базу).
        return ordered.Take(topN)
            .Select((r, i) => r with
            {
                Rank = i + 1, IsMyPick = r.ChampionId == myPickId,
                Badges = r.Facts is { } f ? BuildBadges(f) : null,
            })
            .ToList();
    }

    /// <summary>
    /// Оценка всех кандидатов на этом драфте, лучшие сверху — без «не
    /// советовать» и без тегов (их ставит <see cref="Recommend"/> показанным).
    /// </summary>
    private List<Recommendation> ScoreAll(DraftState state, string myRole, IReadOnlyList<int> candidates)
    {
        var wDirect = DirectWeight(myRole); // вес контры на линии — по доле правды роли (Weights)
        var taken = TakenBy(state);

        // Учитываем ховеры (EffectiveChampionId): рекомендации обновляются ещё
        // на этапе наведения чемпиона союзником/врагом, не дожидаясь лока.
        var directOppId = state.DirectOpponent?.EffectiveChampionId ?? 0;
        // Роли врагов скрыты (Blind/Solo-Duo) → прямого оппонента по позиции нет.
        // Определяем его эвристикой: враг, у которого частая роль = моей.
        if (directOppId == 0)
            directOppId = InferDirectOpponent(state, myRole);

        // Напарник по активному дуо-пулу — ЧЕЛОВЕК из моей пати (см. Party).
        // По чемпиону его больше не ищем: у друга с широким пулом случайный
        // союзник, взявший оттуда чемпиона, сходил за напарника.
        var mateId = Party.MateChampion(state, PoolStore.ActiveDuo());

        // Сколько мы играем вдвоём СЕЙЧАС: от этого зависит, насколько громко
        // звучит дуо-вес (MATE_CONF). Считается ОДИН раз на драфт, а не на
        // чемпиона: журнал один и тот же, а кандидатов четыре сотни.
        var mateConf = mateId == 0 ? 0.0 : MateConfidence();

        // Наведённые союзниками, но не взятые: из поля соперника вслепую они
        // уходят долей, а не целиком (BlindField). Из моего подбора — целиком
        // (taken): чемпиона, которого показал союзник, мне не советуем.
        var hovered = HoveredBy(state, mateId);

        // Бот — это 2v2: при адк/саппорте контрим и вражеского дуо-партнёра.
        // Пример: вражеский Эзреаль (адк) контрит Блицкранга (саппорт) — он сблинкуется
        // с хука, поэтому Блиц получит штраф против такого бота.
        var duoRole = myRole == "adc" ? "support" : myRole == "support" ? "adc" : null;
        var enemyDuoId = duoRole == null ? 0 : state.TheirTeam
            .Where(p => p.EffectiveChampionId != 0 && LcuToDbRole(p.Position) == duoRole)
            .Select(p => p.EffectiveChampionId).FirstOrDefault();

        // ПРОЧИЕ враги (не лейн-оппонент и не дуо-партнёр — те покрыты своими
        // факторами): каждому определяем роль (позиция, иначе частая роль по
        // базе). В скоре на каждого сперва пробуем кросс-ролевой матчап (реальная
        // пара «моя роль против его роли», сигнал ~1.8 пп), а если такой пары в
        // базе ещё нет — фолбэк на same-role таблицу с меньшим весом.
        var otherEnemies = new List<(int Id, string Role)>();
        foreach (var p in state.TheirTeam)
        {
            var id = p.EffectiveChampionId;
            if (id == 0 || id == directOppId) continue;
            if (duoRole != null && id == enemyDuoId) continue;   // покрыт botlane-фактором
            var r = LcuToDbRole(p.Position);
            if (string.IsNullOrEmpty(r)) r = InferPrimaryRole(id);
            otherEnemies.Add((id, r));
        }

        // Динамический вес синергии: без информации о врагах синергия с союзниками
        // важнее, но потолок умеренный (1.5): по замерам сигнал синергии (~1.5 пп)
        // слабее вражеских матчапов, и раздутый вес делал подбор «глухим» к пикам
        // врагов в начале драфта (плюс чемпион на десятке совместных игр всплывал
        // в топ при пустой вражеской команде).
        const double W_SYN_MAX = 1.5;
        var knownEnemies = state.TheirTeam.Count(p => p.EffectiveChampionId != 0);
        var wSynergy = W_SYNERGY + (W_SYN_MAX - W_SYNERGY) * Math.Max(0.0, 1.0 - knownEnemies / 5.0);

        // ── Вслепую: соперник ещё не выбран ─────────────────────────────────
        // Нулём «против оппонента» это больше не считается: вместо него —
        // ожидаемый матчап против того, кого возьмут в ответ (BlindRisk), из
        // тех, кого ещё можно взять (без взятых и забаненных). У бота так же
        // считается ещё не выбранный дуо врага. Прочие линии сюда не входят:
        // разброс мида против их леса втрое меньше, чем против их мида, и на
        // оценке это сотые доли очка (замер 04.11 — в журнале).
        //
        // И только если соперник сможет ответить: кто-то из врагов пикает
        // после меня (ExposedToCounter). Последний пик дождётся оппонента сам —
        // на его ходу тот уже известен, и пугать его контрами незачем; без
        // этого в фазе банов у последнего пика вслепую сдвигало и вес пула в
        // банах (PoolOdds).
        var anyUnknown = knownEnemies < 5 && state.ExposedToCounter;
        var laneBlind  = anyUnknown && directOppId == 0;
        var duoBlind   = anyUnknown && duoRole != null && enemyDuoId == 0
                         && !otherEnemies.Any(e => e.Role == duoRole);
        // Поле соперника вслепую — с поправкой на уже взятых врагов (их саппорт
        // под их АДК и т. п., см. FieldWeights).
        var known = KnownEnemies(state);
        // Вслепую ожидаемое уже в настоящих пунктах (пары усажены) — свой вес.
        var wLane = laneBlind ? W_BLIND : wDirect;
        var wDuo  = duoBlind  ? W_BLIND : W_BOTLANE;

        // Мои игры против соперника на линии по моим чемпионам — строка карточки.
        // Личное мастерство выключено (PersonalOn) — строки нет.
        var vsOpp = directOppId != 0 && PersonalOn ? PersonalByChamp(directOppId, myRole) : null;

        // ── Драфт-фичи (архетип) ────────────────────────────────────────────
        var allEnemyIds = state.TheirTeam
            .Where(p => p.EffectiveChampionId != 0).Select(p => p.EffectiveChampionId).ToList();
        // Доминирующий архетип врага определяем при 2+ известных пиках.
        ChampionTraits.Arch? enemyDom = allEnemyIds.Count >= 2
            ? ChampionTraits.Dominant(allEnemyIds) : null;
        var enemyStyle = ShownEnemyStyle(allEnemyIds);   // строже — только для иконок

        // Союзники (без меня): все показанные и смесь наборов с наведёнными и
        // без них — наведённый ещё не выбор (Shown.cs). Дыры состава в каждом
        // наборе — один раз на драфт.
        var allies = AllySets(state, myRole, allEnemyIds, mateId);
        var vulnAllyIds = allies.Shown.Ids;
        var gaps = allies.Shown.Gaps;

        return candidates
            .Where(id => !taken.Contains(id))
            .Select(champId =>
            {
                // Сила в патче — та же, что в тир-листе (TierPower): текущий
                // патч, усадка к 50% на 2000 игр. До 20.10 здесь был свой
                // винрейт за два патча (×1,0 и ×0,6) с темпером g/(g+250), и
                // карточка пика расходилась с тир-листом. rawBase остаётся — от
                // него считаются ЧИСТЫЕ контры: матчапы тоже за два патча, и
                // сравнивать их надо с базой того же окна.
                var (bg, bw)  = RawBase(champId, myRole);
                var rawBase   = Delta(bg, bw, K);
                var baseDelta = TierPower(champId, myRole) - 50.0;

                // ЧИСТАЯ контра: матчап-WR минус собственный базовый WR — иначе сила
                // чемпиона считалась бы дважды (в базе ×1.0 и внутри контры ×W_DIRECT),
                // и мета-чемпионы возглавляли бы список «как контрпики». Плюс темпер
                // по объёму пары: 4 игры 4 победы больше не дают фантомных +8пп.
                double PureVs(double g, double w) =>
                    g > 0 ? (Delta(g, w, K_PAIR) - rawBase) * (g / (g + PAIR_CONF)) : 0.0;

                // Прямой оппонент — отдельный матчап
                var (dg, dw)    = directOppId != 0 ? RawMatchup(champId, myRole, directOppId) : (0, 0);
                var directDelta = PureVs(dg, dw);

                // Прочие враги: по каждому сперва кросс-ролевой матчап (реальный
                // контекст пары, сигнал ~1.8 пп), если его в базе нет — same-role
                // фолбэк. Каждый пул складывает игры/победы и сглаживается один
                // раз — редкие пары не обнуляются делением на количество врагов.
                // Кросс-ролевые пары идут в счёт каждая своим слагаемым с весом
                // своей пары ролей (CrossWeight) и складываются; пул — только
                // для показа «против их команды».
                double oxg = 0, oxw = 0;                      // пул кросс-матчапов
                double omg = 0, omw = 0;                      // пул same-role фолбэка
                double crossScore = 0;
                var otherByEnemy = new List<(int Id, double Delta)>();
                foreach (var (eid, erole) in otherEnemies)
                {
                    var (cg, cw) = erole.Length > 0
                        ? RawBotlane(champId, myRole, eid, erole) : (0.0, 0.0);
                    if (cg > 0)
                    {
                        oxg += cg; oxw += cw;
                        var d = PureVs(cg, cw);
                        crossScore += CrossWeight(myRole, erole) * d;
                        otherByEnemy.Add((eid, d));
                    }
                    else
                    {
                        var (mg, mw) = RawMatchup(champId, myRole, eid);
                        omg += mg; omw += mw;
                        otherByEnemy.Add((eid, PureVs(mg, mw)));
                    }
                }
                var otherDelta = PureVs(omg, omw);
                // «Против их команды» на карточке — все прочие враги одним пулом
                // (кросс-ролевые пары, где их нет — пары той же роли). В счёт идут
                // оба канала по отдельности со своими весами, а показать надо
                // одно число в п.п.: раньше на карточку не попадало ни то, ни другое.
                var teamDelta  = PureVs(oxg + omg, oxw + omw);

                // Всё от союзников: синергия, уязвимости, баланс урона, связки,
                // дыры. Наведённые — с весом HOVER_TRUST (Shown.cs). Советы банов
                // взвешивают мой пул этим же подбором.
                var ally = AllyTermsFor(champId, myRole, rawBase, allies, allEnemyIds, mateId, mateConf);
                var (synDelta, synByAlly) = (ally.Synergy, ally.ByAlly);

                var comfortDelta = ComfortDelta(champId); // наигранность игрока

                // Драфт-фичи: трифекта, анти-стиль.
                var (draftBonus, styleScore, draftReasons) =
                    DraftFit(champId, enemyDom);

                // Item value (п.1) + баланс типа урона (AD/AP): влияют на СКОР (штраф за
                // стак уязвимости/типа урона, бонус за наказание врага), но в тексте
                // причин НЕ выводятся — уязвимости показываем строкой итем-иконок внизу.
                var (vuln, dmg)       = (ally.Vuln, ally.Dmg);
                var exploitBy         = ItemValue.ExploitBonus(champId, allEnemyIds);
                var (vulnPen, exploit, dmgDelta) = (ally.VulnPen, exploitBy.Bonus, ally.DmgDelta);

                // Структурная синергия джангл↔саппорт (п.4).
                var (structBonus, structReasons) = (ally.Struct, ally.StructReasons);
                draftReasons.AddRange(structReasons.Select(s => s.Text));

                // Бот 2v2: матчап против вражеского дуо-партнёра (кросс-роль).
                var (btg, btw)   = _botlaneReady && enemyDuoId != 0 && duoRole != null
                    ? RawBotlane(champId, myRole, enemyDuoId, duoRole) : (0.0, 0.0);
                var botlaneDelta = PureVs(btg, btw);

                // Вслепую — ожидаемое вместо настоящего (вес — W_BLIND, см. wLane).
                var laneRisk = laneBlind ? Blind(champId, myRole, myRole, taken, known, hovered) : BlindRisk.None;
                var duoRisk  = duoBlind  ? Blind(champId, myRole, duoRole!, taken, known, hovered) : BlindRisk.None;
                if (laneBlind) directDelta  = laneRisk.Value;
                if (duoBlind)  botlaneDelta = duoRisk.Value;
                if (laneBlind && BlindReason(laneRisk) is { } blindLine) draftReasons.Add(blindLine);

                // Строки про их бот — только про настоящего, выбранного дуо.
                if (!duoBlind && botlaneDelta >= 0.8)
                    draftReasons.Add(Good(Loc.T("reason.botlaneGood", DataDragon.Name(enemyDuoId))));
                else if (!duoBlind && botlaneDelta <= -1.2)
                    draftReasons.Add(Bad(Loc.T("reason.botlaneBad", DataDragon.Name(enemyDuoId))));

                var personalDelta = PersonalDelta(champId, myRole);   // «у меня на нём идёт» — на этой роли

                // Против того, кто тебя контрит, личная прибавка ужимается.
                // Берём ту же величину, что показана в карточке строкой «против
                // оппонента» (матчап + бот 2v2): объяснение и счёт должны
                // говорить об одном и том же. Обе величины правим ЗДЕСЬ, до
                // причин и до записи в карточку, — иначе бар комфорта обещал бы
                // то, чего в оценке уже нет.
                var guard = CounterGuard(directDelta + botlaneDelta);
                comfortDelta  *= guard;
                // Ужимается только ПРИБАВКА: «у меня на нём идёт» против контры
                // переносится хуже. Минус — нет: до 07.12.2026 0 побед из 30
                // против контры весили 0,3 от себя (письмо игрока «почему плохой
                // счёт значит меньше на тяжёлых линиях»). Держит tests/Comfort 4d.
                if (personalDelta > 0) personalDelta *= guard;

                var needBonus = ally.Need;   // закрывает дыры состава

                // Оценка — сумма слагаемых, каждое уже со своим весом. Раскладка
                // уходит в PickFacts.Parts: по ней видно, что и сколько дало
                // месту в списке, и со счётом она не расходится — это он и есть.
                (string Key, double Points)[] parts =
                [
                    ("base",     W_BASE * baseDelta),         // сила в патче
                    ("lane",     wLane * directDelta),        // соперник на линии (вслепую — ожидание)
                    ("duo",      wDuo * botlaneDelta),        // их второй на боте (вслепую — ожидание)
                    ("cross",    crossScore),                 // прочие враги, пары разных ролей
                    ("other",    W_OTHER * otherDelta),       // прочие враги, запасная таблица
                    ("synergy",  wSynergy * synDelta),        // союзники (наведённые — с весом)
                    ("comfort",  W_POOL * comfortDelta),      // наигранность и пул
                    ("personal", W_PERSONAL * personalDelta), // мой винрейт на нём
                    ("style",    draftBonus),                 // стиль против стиля врага
                    ("struct",   W_STRUCT * structBonus),     // связки с лесником и стрелком
                    ("need",     W_NEED * needBonus),         // закрывает дыры состава
                    ("dmg",      W_DMGBAL * dmgDelta),        // баланс урона
                    ("vuln",     -W_VULN * vulnPen),          // общая слабость команды
                    ("exploit",  W_EXPLOIT * exploit),        // наказывает вынужденный предмет врага
                ];
                var score = parts.Sum(p => p.Points);
                var reasonList = BuildReasons(champId, directDelta, directOppId, synDelta, synByAlly,
                                              otherDelta, otherByEnemy, baseDelta,
                                              PickGrade(champId, myRole), comfortDelta)
                                   .Concat(draftReasons).ToList();
                // Личный винрейт показываем только когда он заметен — иначе строка
                // «твой винрейт» висела бы у каждого второго кандидата.
                if (personalDelta >= 1.5)
                {
                    var (pg, pw) = RecentOnRole(champId, myRole);   // те же игры, что в счёте
                    if (pg > 0)
                        reasonList.Add(Good(Loc.T("reason.personalWr", $"{100.0 * pw / pg:F0}", pg)));
                }
                // Мои игры на нём против соперника на линии (журнал): факт, а не
                // очки — своих игр в одной паре горстка. От PERSONAL_CARD_GAMES.
                if (vsOpp?.GetValueOrDefault(champId) is { Games: >= PERSONAL_CARD_GAMES } vs)
                {
                    var line = Loc.T("reason.personalMatchup", DataDragon.Name(directOppId), vs.Wins, vs.Games - vs.Wins);
                    reasonList.Add(vs.Wins * 2 >= vs.Games ? Good(line) : Bad(line));
                }
                var reasons = reasonList.ToArray();

                // «Против оппонента» на нижней линии — это вся вражеская пара, а не
                // один визави. Саппорту важнее всего, как он играется против ЧУЖОГО
                // АДК (и наоборот), но раньше полоска показывала только матчап со
                // своей же ролью: пока вражеский саппорт не выбран, там стоял ноль,
                // хотя счёт уже учитывал контру против их адк.
                // Вслепую здесь ожидаемое (BlindRisk) — полоска подписана «вслепую».
                var shownDirect = directDelta + botlaneDelta;
                var grade = PickGrade(champId, myRole);
                var facts = new PickFacts(champId, myRole,
                    shownDirect, directDelta, directOppId, botlaneDelta, enemyDuoId, duoBlind, laneBlind, laneRisk,
                    teamDelta, otherByEnemy, synDelta, synByAlly, vulnAllyIds, allEnemyIds, gaps, needBonus,
                    grade, baseDelta, comfortDelta, personalDelta,
                    enemyStyle, dmg, vuln, exploitBy, structReasons, allies.ShownPartners, parts);
                return new Recommendation(champId, score, baseDelta, shownDirect, teamDelta, synDelta, comfortDelta, styleScore, reasons,
                                          Blind: laneBlind, Facts: facts);
            })
            .OrderByDescending(r => r.Score)
            .ToList();
    }

    /// <summary>
    /// Кого уже не взять: залоченные пики обеих команд, баны и чемпионы,
    /// наведённые (ховер) ЧУЖИМИ слотами. СВОЙ пик/ховер не в счёт: подбор
    /// хочет видеть его в списке (насколько «угадал»), а вслепую мой ховер —
    /// не мой лок, соперник его взять может. Одно правило на подбор и на
    /// расчёт вслепую (кого соперник ещё может взять против меня).
    /// </summary>
    private static HashSet<int> TakenBy(DraftState state)
    {
        var taken = new HashSet<int>();
        foreach (var p in state.MyTeam.Concat(state.TheirTeam))
        {
            if (p.IsLocalPlayer) continue;            // мой слот — оставляем в подборе
            if (p.ChampionId != 0) taken.Add(p.ChampionId);
            else if (p.PickIntentId != 0) taken.Add(p.PickIntentId);
        }
        foreach (var b in state.MyTeamBans.Concat(state.TheirTeamBans))
            if (b != 0) taken.Add(b);
        return taken;
    }

    /// До max ВЫГОДНЫХ пиков из пула (Score > 0), отсортированы по силе. Если ни
    /// один не выгоден против врагов — возвращаем ОДИН лучший (пул всегда что-то
    /// предлагает). Общий подбор идёт ниже этих карточек.
    public IReadOnlyList<Recommendation> TopFromPool(DraftState state, IReadOnlyCollection<int> poolChamps, int max = 3)
    {
        if (poolChamps.Count == 0) return [];
        // Не советовать — и из пула: игрок сам убрал чемпиона с карточки пула.
        var myPick = state.MyTeam.FirstOrDefault(p => p.IsLocalPlayer)?.EffectiveChampionId ?? 0;
        var scored = Dislikes.Apply(Recommend(state, poolChamps.Count, poolChamps), r => r.ChampionId,
                                    Dislikes.Kind.Pick, LcuToDbRole(state.MyPosition), keep: myPick);
        if (scored.Count == 0) return [];
        var good = scored.Where(r => r.Score > 0).Take(max).ToList();
        return good.Count > 0 ? good : [scored[0]];
    }

    /// Чистая контра кандидата ПРОТИВ КОНКРЕТНОГО врага (%пп) — та же формула, что
    /// внутри скоринга: матчап минус собственная база, темпер по объёму пары.
    /// Для подсветки врагов при наведении на карточку.
    public double VersusDelta(int champId, string myRole, int enemyId, string enemyRole)
    {
        if (champId == 0 || enemyId == 0) return 0.0;
        var (bg, bw) = RawBase(champId, myRole);
        var rawBase  = Delta(bg, bw, K);

        var (g, w) = enemyRole.Length > 0 ? RawBotlane(champId, myRole, enemyId, enemyRole) : (0.0, 0.0);
        if (g <= 0) (g, w) = RawMatchup(champId, myRole, enemyId);
        return g > 0 ? (Delta(g, w, K_PAIR) - rawBase) * (g / (g + PAIR_CONF)) : 0.0;
    }

    /// Вклад «против стиля» в расчёте на ОДНОГО врага: та же трифекта и тот же
    /// анти-стиль, что в DraftFit, но по архетипу конкретного чемпиона.
    public static double StyleVsArch(int champId, ChampionTraits.Arch enemyArch)
    {
        var (f2b, dive, pick) = ChampionTraits.Archetype(champId);
        var want = enemyArch switch
        {
            ChampionTraits.Arch.Dive     => f2b,
            ChampionTraits.Arch.PickPoke => dive,
            _                            => pick,
        };
        double style = enemyArch switch
        {
            ChampionTraits.Arch.PickPoke =>
                ChampionTraits.Gapclose(champId) + ChampionTraits.Engage(champId),
            ChampionTraits.Arch.Dive =>
                ChampionTraits.Peel(champId) + ChampionTraits.Disengage(champId),
            _ =>
                (ChampionTraits.LongRange(champId) ? 2 : 0) + ChampionTraits.Burst(champId),
        };
        return W_TRIFECTA * want + W_STYLE * style;
    }

    /// <summary>
    /// Синергия чемпиона моей роли с показанными союзниками — полоска «синергия»
    /// в карточке пика. Совместные игры со всеми союзниками складываются, и от их
    /// винрейта отнимается собственная база чемпиона (rawBase): «пара играет
    /// лучше, чем этот чемпион в среднем», а не «сильный чемпион хорош с кем
    /// угодно». Доверие — по объёму (CONF_GAMES): мало совместных игр — меньше
    /// доверия, чтобы «чемпионы на 8 играх» не доминировали при высоком весе без
    /// врагов. По каждому союзнику — его чистая дельта (для доводов).
    ///
    /// Надбавка за напарника: его связка со мной весит больше, чем связка со
    /// случайным союзником, и ложится в ТУ ЖЕ полосу, а не в скор отдельным
    /// слагаемым — иначе оценка росла бы, а объяснение в карточке осталось
    /// прежним. Дельта напарника уже сглажена по объёму, второй раз не
    /// темперим; умножаем на доверие к связке (mateConf): пока вы вдвоём не
    /// наиграли, надбавка почти не слышна — ответ на «случайный сопартиец гнёт
    /// совет не хуже настоящего напарника».
    ///
    /// Зовёт подбор пика; советы банов берут вес моего пула из самого подбора
    /// (PoolOdds), так что синергия там та же.
    /// </summary>
    private (double Delta, List<(int Id, string Role, double Delta)> ByAlly) AllySynergy(
        int champId, string myRole, double rawBase,
        IReadOnlyList<(int Id, string Role)> allies, int mateId, double mateConf)
    {
        var raw = SynergyRaw(champId, myRole, allies);
        return (SynergyPool(raw, rawBase, mateId, mateConf),
                [.. raw.Select(x => (x.Id, x.Role, Delta: PairSynergyDelta(x.G, x.W, rawBase)))]);
    }

    /// Совместные игры и победы кандидата с каждым союзником — запросом в базу
    /// на каждую пару. Отдельно от сложения: подбор складывает одни и те же
    /// строки и по всем показанным союзникам, и по одним взявшим (Shown.cs).
    private List<(int Id, string Role, double G, double W)> SynergyRaw(
        int champId, string myRole, IReadOnlyList<(int Id, string Role)> allies) =>
        [.. allies.Select(a => { var (g, w) = RawSynergy(champId, myRole, a.Id, a.Role); return (a.Id, a.Role, G: g, W: w); })];

    /// Синергия с набором союзников: их игры складываются и сглаживаются
    /// вместе, плюс надбавка за напарника, если он в наборе (см. AllySynergy).
    private static double SynergyPool(IReadOnlyList<(int Id, string Role, double G, double W)> raw,
                                      double rawBase, int mateId, double mateConf)
    {
        var games = raw.Sum(x => x.G);
        var delta = raw.Count > 0 && games > 0
            ? (Delta(games, raw.Sum(x => x.W), K_PAIR) - rawBase) * (games / (games + CONF_GAMES)) : 0.0;
        if (mateId != 0)
        {
            var mate = raw.FirstOrDefault(x => x.Id == mateId);
            if (mate.Id != 0) delta += (DUO_MATE_MULT - 1.0) * PairSynergyDelta(mate.G, mate.W, rawBase) * mateConf;
        }
        return delta;
    }

    /// Чистая дельта одной пары, сглаженная по её объёму.
    private static double PairSynergyDelta(double g, double w, double rawBase) =>
        g > 0 ? (Delta(g, w, K_PAIR) - rawBase) * (g / (g + MATCHUP_CONF)) : 0.0;

    /// <summary>
    /// Синергия моего чемпиона с показанными союзниками, когда линий не выдают
    /// (вслепую, своя игра): тот же расчёт, что у подбора (<see cref="AllySynergy"/>),
    /// — одна сглаженная дельта на всех союзников и вклад каждого. Мою роль
    /// передаёт вызывающий (та, на которой я играю чемпиона); роль союзника —
    /// позиция, если клиент её дал, иначе его главная роль в базе.
    /// </summary>
    public (double Delta, List<(int Id, double Delta)> ByAlly) BlindSynergy(
        int champId, string myRole, IReadOnlyList<(int Id, string Role)> allies)
    {
        var (bg, bw) = RawBase(champId, myRole);
        var roled = allies.Select(a => (a.Id, Role: a.Role.Length > 0 ? a.Role : InferPrimaryRole(a.Id))).ToList();
        var (delta, byAlly) = AllySynergy(champId, myRole, Delta(bg, bw, K), roled, 0, 0);
        return (delta, [.. byAlly.Select(x => (x.Id, x.Delta))]);
    }

    /// Чистая синергия ПАРЫ (m ↔ f), как дельта: WR пары минус база m, темпер по
    /// объёму. Роли маржинализуем (пара может быть любых линий).
    public double PairSynergy(int m, string mRole, int f, string? fRole = null)
    {
        // ПО РОЛИ, а не по всем сразу. Связка живёт на конкретной линии:
        // Мальфит с Ясуо на топе — 8034 игры и чистые +1,26, а если досыпать
        // его же лес и саппорт, где пара проигрывает, выходит −0,22. Кружок у
        // союзника зажигается от +0,3 — и настоящая связка до него не
        // доезжала, хотя в карточке та же пара стояла с плюсом.
        // Линия союзника учитывается там же (RawSynergy): «Ясуо на миде» и
        // «Ясуо в боте» — разные пары.
        var (g, w) = RawSynergy(m, mRole, f, fRole);
        // Нет данных по роли (редкий чемпион, свежий патч) — берём что есть:
        // приблизительно, но лучше, чем промолчать.
        if (g <= 0) (g, w) = RawSynergyAny(m, f);
        if (g <= 0) return 0.0;

        var (bg, bw) = RawBase(m, mRole);
        if (bg <= 0) return 0.0;
        var rawBase = Delta(bg, bw, K);
        // Темпер тот же, что у строки в карточке (PureVs): кружок и подпись
        // обязаны показывать одно и то же число, иначе они спорят друг с другом.
        return (Delta(g, w, K_PAIR) - rawBase) * (g / (g + MATCHUP_CONF));
    }

    /// Статистика фиксированной связки для показа в настройках:
    ///   Games — сколько совместных игр в данных (сила выборки),
    ///   Wr    — сырой винрейт связки (wins/games),
    ///   Delta — насколько связка сильнее, чем эти двое по отдельности
    ///           (темпер. WR пары минус средний базовый WR обоих чемпионов).
    /// Роли заданы → берём роль-специфичные данные; при нуле игр откат на маржинал.
    public (int Games, double Wr, double Delta) PairStats(int m, string? mRole, int f, string? fRole)
    {
        (double g, double w) syn = (0, 0);
        if (!string.IsNullOrEmpty(mRole) && !string.IsNullOrEmpty(fRole))
            syn = RawSynergyRoles(m, mRole!, f, fRole!);
        if (syn.g <= 0) syn = RawSynergyAny(m, f);   // откат: пары по ролям редки
        if (syn.g <= 0) return (0, 0, 0);

        var (mg, mw) = !string.IsNullOrEmpty(mRole) ? RawBase(m, mRole!) : RawBaseAny(m);
        var (fg, fw) = !string.IsNullOrEmpty(fRole) ? RawBase(f, fRole!) : RawBaseAny(f);
        var baseM = mg > 0 ? Delta(mg, mw, K) : 0.0;
        var baseF = fg > 0 ? Delta(fg, fw, K) : 0.0;
        var synDelta = Delta(syn.g, syn.w, K_PAIR) - (baseM + baseF) / 2.0;
        return ((int)Math.Round(syn.g), 100.0 * syn.w / syn.g, synDelta);
    }

    // Структурные правила синергии джангл↔саппорт (п.4): не из статистики, а из
    // логики команды («агро-джанглеру нужен сетап», «оллин-АДК нужен инициатор»).
    // Доводы — с видом: из него карточка берёт иконку связки (wombo, jgSetup…).
    private static (double Bonus, List<(string Kind, string Text)> Reasons) StructuralBonus(
        int champId, string myRole, int jungleAllyId, int adcAllyId, IReadOnlyList<int> allyIds)
    {
        double b = 0;
        var reasons = new List<(string Kind, string Text)>();

        // Тимфайт-вомбо: у кандидата свой мощный AoE/канал-ульт, а у команды уже есть
        // ядро таких же ультов И кто-то умеет собрать/зафиксировать пачку → его ульт
        // добивает всю сгруппированную команду. Классика «стакай ульты на пачку».
        if (TeamSynergies.HasAoeUlt(champId))
        {
            var aoe = allyIds.Where(TeamSynergies.HasAoeUlt).ToList();
            var groupers = allyIds.Where(TeamSynergies.IsGrouper).ToList();
            if (aoe.Count >= 2 && groupers.Count > 0)
            {
                b += Math.Min(aoe.Count, 3) * 0.7; // +1.4 … +2.1 (×W_STRUCT)
                // Кого имеем в виду — по именам: «в команде есть массовые ульты»
                // без имён не проверить глазами (письмо игрока 07.12.2026: Сона,
                // Картус, Сивир, Пантеон). Собирающий — лучше не из названных.
                var grouper = groupers.FirstOrDefault(g => !aoe.Take(2).Contains(g), groupers[0]);
                reasons.Add(("wombo", Good(Loc.T("reason.womboAoeWho",
                    Loc.T("runes.both", DataDragon.Name(aoe[0]), DataDragon.Name(aoe[1])),
                    DataDragon.Name(grouper)))));
            }
        }

        // Союзный джанглер агрессивен, но без своего жёсткого контроля → ему нужен
        // лейнер с CC-сетапом и приоритетом; слабый ранний рушит его план.
        // Жёсткий контроль — по тому же списку, что тег «Жёсткий контроль»
        // (HasHardCc), а не по меткам ChampionTags: метки есть не у всех, и до
        // 07.12.2026 Тарик и Браум получали тег контроля, но не «сетап для
        // ганка» (письмо игрока из Discord). Метки не дописаны нарочно: они же
        // двигают стиль команды и штраф за стак контроля, а стиль мерен 05.11.
        if (jungleAllyId != 0 &&
            ChampionTraits.EarlyPower(jungleAllyId) >= 2 && !ChampionTraits.HasHardCc(jungleAllyId))
        {
            if (ChampionTraits.HasHardCc(champId))
            {
                b += 1;
                reasons.Add(("jgSetup", Good(Loc.T("reason.jgSetup", DataDragon.Name(jungleAllyId)))));
            }
            if (ChampionTraits.EarlyPower(champId) >= 2) b += 0.5;
            if (ChampionTraits.EarlyPower(champId) == 0) b -= 1;
        }

        // Саппорт под стиль АДК.
        if (myRole == "support" && adcAllyId != 0)
        {
            if (ChampionTraits.EngageDependentAdc(adcAllyId) && ChampionTraits.Engage(champId) >= 2)
            {
                b += 1;
                reasons.Add(("adcEngage", Good(Loc.T("reason.adcEngage", DataDragon.Name(adcAllyId)))));
            }
            if (ChampionTraits.ScaleAdcCarry(adcAllyId) && ChampionTraits.Peel(champId) >= 2)
            {
                b += 1;
                reasons.Add(("adcScale", Good(Loc.T("reason.adcScale", DataDragon.Name(adcAllyId)))));
            }
        }

        return (b, reasons);
    }

    // Прямой оппонент, когда роли врагов скрыты: враг с НАИБОЛЬШЕЙ долей игр на
    // моей роли (порог 15% — роль явно играбельна для него). Раньше требовалось
    // строгое совпадение с самой частой ролью — у флекс-пиков (Вел'Коз мид/сапп,
    // Пантеон топ/сапп) она другая, и «Vs opponent» молчал нулём.
    private int InferDirectOpponent(DraftState state, string myRole)
    {
        int best = 0;
        double bestShare = 0.15;
        foreach (var p in state.TheirTeam)
        {
            var id = p.EffectiveChampionId;
            if (id == 0) continue;
            // Роль слота известна (позиция из LCU или ручная метка игрока) и это
            // не моя роль — такой враг точно не мой оппонент по линии.
            var known = LcuToDbRole(p.Position);
            if (!string.IsNullOrEmpty(known) && known != myRole) continue;
            var share = RoleShare(id, myRole);
            if (share > bestShare) { bestShare = share; best = id; }
        }
        return best;
    }
}
