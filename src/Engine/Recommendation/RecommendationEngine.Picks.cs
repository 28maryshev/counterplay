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
        // Тролл-режим (нормалы, настройка) — кандидаты роли только тролл-пики
        // (Troll.cs): их в обычном списке и нет, роль их почти не видит.
        var candidates = only?.ToList()
                         ?? TrollPool(state, myRole)?.Select(t => t.ChampionId).ToList()
                         ?? GetCandidates(myRole);
        Console.WriteLine($"  [диаг] role={myRole}  tier={TierBucket}  патчи={PatchDisplay}  кандидатов={candidates.Count}");

        // Мой уже выбранный (или наведённый) чемпион — чтобы пометить и гарантированно показать.
        var myPickId = state.MyTeam.FirstOrDefault(p => p.IsLocalPlayer)?.EffectiveChampionId ?? 0;

        // Тролл-пикам — надбавка за редкость (вне тролл-режима ничего не меняет).
        var ordered = TrollScore(ScoreAll(state, myRole, candidates), state, myRole);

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
                Badges = WithTrollTag(r.Facts is { } f ? BuildBadges(f) : null, state, r.ChampionId, myRole),
            })
            .ToList();
    }

    /// <summary>
    /// Оценка всех кандидатов на этом составе, лучшие сверху — без «не
    /// советовать» и без тегов (их ставит <see cref="Recommend"/> показанным).
    /// Враги — все, кто в слоте, показанные тоже; смесь с показанными
    /// врагами — <see cref="ScoreAll"/> (Shown.cs).
    /// </summary>
    private List<Recommendation> ScoreCore(DraftState state, string myRole, IReadOnlyList<int> candidates)
    {
        var wDirect = DirectWeight(myRole); // вес контры на линии — по доле правды роли (Weights)
        var taken = TakenBy(state);

        // Соперник по линии — ниже, сценариями по шансам ролей врагов (lane).
        // Враги — с ховерами (EffectiveChampionId): подбор обновляется ещё на
        // наведении, не дожидаясь лока.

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
        var duoRole = DuoRoleOf(myRole);
        var enemyDuoId = duoRole == null ? 0 : state.TheirTeam
            .Where(p => p.EffectiveChampionId != 0 && LcuToDbRole(p.Position) == duoRole)
            .Select(p => p.EffectiveChampionId).FirstOrDefault();

        // ПРОЧИЕ враги (не лейн-оппонент и не дуо-партнёр — те покрыты своими
        // факторами): каждому определяем роль (позиция, иначе частая роль по
        // базе). В скоре на каждого сперва пробуем кросс-ролевой матчап (реальная
        // пара «моя роль против его роли», сигнал ~1.8 пп), а если такой пары в
        // базе ещё нет — фолбэк на same-role таблицу с меньшим весом.
        //
        // Роли — по шансам (LaneOdds.cs): известная (клиент или метка игрока) —
        // она; скрытая или угаданная окном — самая вероятная, кроме моей: если
        // враг не против меня, то там. Соперник по линии в этом списке тоже
        // есть: в своём сценарии (lane) он из прочих выпадает.
        var odds = EnemyRoleOdds(state);
        string RoleOf(FoeRoles f) => f.Certain ? f.Odds.Keys.First() : f.BestBut(myRole);
        var otherEnemies = odds
            .Where(f => duoRole == null || f.Id != enemyDuoId)   // дуо покрыт botlane-фактором
            .Select(f => (f.Id, Role: RoleOf(f)))
            .ToList();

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

        // Кто мой соперник по линии — сценарии с шансами в сумме 1 (LaneOdds.cs):
        // известный враг на моей роли — он один; скрытая роль — каждый враг со
        // своим шансом быть на моей роли и «ещё не выбран», если кто-то из
        // врагов выбирает после меня. До 07.12.2026 соперником целиком
        // назначался враг с наибольшей долей моей роли (InferDirectOpponent), а
        // окно отдавало свою раскладку ролей как настоящую: флекс-Люкс шла
        // соперником мидера, хотя в половине игр она на саппорте (письмо
        // игрока; владелец — «смешивать по вероятности роли, без двух веток в
        // окне»). Дуо врага на боте — свой фактор, в соперники не идёт.
        var lane = LaneScenarios([.. odds.Where(f => duoRole == null || f.Id != enemyDuoId)], myRole, anyUnknown);
        var top  = lane.Count > 0 ? lane.MaxBy(x => x.P) : (Foe: 0, P: 0.0);
        // На карточке — самый вероятный соперник; «вслепую» — если вероятнее
        // всего, что он ещё не выбран. Доводы «против Люкс» и мои игры против
        // неё — только когда она скорее на моей линии, чем нет.
        var directOppId = lane.Where(x => x.Foe != 0).OrderByDescending(x => x.P).Select(x => x.Foe).FirstOrDefault();
        var laneBlind   = top.Foe == 0 && top.P >= 0.5;
        var sureOppId   = top.Foe != 0 && top.P >= 0.5 ? top.Foe : 0;
        var duoBlind    = anyUnknown && duoRole != null && enemyDuoId == 0
                          && !otherEnemies.Any(e => e.Role == duoRole);
        // Поле соперника вслепую — с поправкой на уже взятых врагов (их саппорт
        // под их АДК и т. п., см. FieldWeights). Роли — как у прочих: в сценарии
        // «соперник ещё не выбран» никто из взятых не на моей роли.
        List<(int Id, string Role)> known = [.. odds.Select(f => (f.Id, RoleOf(f)))];
        // Вслепую ожидаемое уже в настоящих пунктах (пары усажены) — свой вес.
        var wDuo  = duoBlind  ? W_BLIND : W_BOTLANE;

        // Мои игры против соперника на линии по моим чемпионам — строка карточки.
        // Личное мастерство выключено (PersonalOn) — строки нет.
        var vsOpp = sureOppId != 0 && PersonalOn ? PersonalByChamp(sureOppId, myRole) : null;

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

                // ЧИСТАЯ контра: матчап-WR минус ОЖИДАНИЕ пары по шансам из
                // базы кандидата и базы соперника (ExpectedVs, как вслепую).
                // Своя сила иначе считалась бы дважды (в базе ×1.0 и внутри
                // контры), и мета-чемпионы возглавляли бы список «как
                // контрпики». Сила соперника до 07.12.2026 сидела внутри
                // разности и усаживалась к нулю вместе с контрой: против
                // сильного Блица редкая пара выглядела безопаснее частой
                // (письмо игрока), а калибровка мерила веса уже без неё. Плюс
                // темпер по объёму пары: 4 игры 4 победы больше не дают
                // фантомных +8пп. expect — ожидание пары, пп к 50%.
                double PureVs(double g, double w, double expect) =>
                    g > 0 ? (Delta(g, w, K_PAIR) - expect) * (g / (g + PAIR_CONF)) : 0.0;
                double Expect(int opp, string oppRole) => ExpectedVs(rawBase, opp, oppRole);

                // Прочие враги: по каждому сперва кросс-ролевой матчап (реальный
                // контекст пары, сигнал ~1.8 пп), если его в базе нет — same-role
                // фолбэк. Каждый пул складывает игры/победы и сглаживается один
                // раз — редкие пары не обнуляются делением на количество врагов.
                // Кросс-ролевые пары идут в счёт каждая своим слагаемым с весом
                // своей пары ролей (CrossWeight) и складываются; пул — только
                // для показа «против их команды». У пула ожидание — среднее
                // ожиданий его пар по играм.
                //
                // Пары считаются один раз на кандидата; сценарии соперника по
                // линии (lane) их только раскладывают: кто против меня, кто среди
                // прочих.
                var pairs = new List<(int Id, bool Cross, double G, double W, double E, double D, double Cw)>(otherEnemies.Count);
                foreach (var (eid, erole) in otherEnemies)
                {
                    var (cg, cw) = erole.Length > 0
                        ? RawBotlane(champId, myRole, eid, erole) : (0.0, 0.0);
                    if (cg > 0)
                    {
                        var e = Expect(eid, erole);
                        pairs.Add((eid, true, cg, cw, e, PureVs(cg, cw, e), CrossWeight(myRole, erole)));
                    }
                    else
                    {
                        // Таблица своей роли: пара «на моей роли против него на моей».
                        var (mg, mw) = RawMatchup(champId, myRole, eid);
                        var e = Expect(eid, myRole);
                        pairs.Add((eid, false, mg, mw, e, PureVs(mg, mw, e), 0.0));
                    }
                }
                // Прочие враги, кроме соперника по линии skip.
                // «Против их команды» на карточке (Team) — все прочие враги одним
                // пулом (кросс-ролевые пары, где их нет — пары той же роли). В
                // счёт идут оба канала по отдельности со своими весами, а показать
                // надо одно число в п.п.: раньше на карточку не попадало ни то, ни другое.
                (double Cross, double Other, double Team, List<(int Id, double Delta)> By) Others(int skip)
                {
                    double oxg = 0, oxw = 0, oxe = 0;             // пул кросс-матчапов
                    double omg = 0, omw = 0, ome = 0;             // пул same-role фолбэка
                    double cross = 0;
                    var by = new List<(int Id, double Delta)>();
                    foreach (var x in pairs)
                    {
                        if (x.Id == skip) continue;
                        if (x.Cross) { oxg += x.G; oxw += x.W; oxe += x.G * x.E; cross += x.Cw * x.D; }
                        else         { omg += x.G; omw += x.W; ome += x.G * x.E; }
                        by.Add((x.Id, x.D));
                    }
                    return (cross, PureVs(omg, omw, omg > 0 ? ome / omg : 0.0),
                            PureVs(oxg + omg, oxw + omw, oxg + omg > 0 ? (oxe + ome) / (oxg + omg) : 0.0), by);
                }

                // Соперник по линии — по сценариям, всё взвешено шансом сценария:
                // известный — целиком; скрытая роль — каждый со своим шансом;
                // «ещё не выбран» — ожидание вслепую (BlindRisk) со своим весом
                // W_BLIND: пары там уже усажены. Никого и отвечать некому — ноль.
                double directDelta = 0, lanePts = 0, crossScore = 0, otherDelta = 0, teamDelta = 0, sureDirect = 0;
                var otherByEnemy = new List<(int Id, double Delta)>();
                var laneRisk = BlindRisk.None;
                List<(int Foe, double P)> scen = lane.Count > 0 ? lane : [(0, 1.0)];
                foreach (var (foe, pr) in scen)
                {
                    double d = 0;
                    if (foe != 0)
                    {
                        var (dg, dw) = RawMatchup(champId, myRole, foe);
                        d = PureVs(dg, dw, Expect(foe, myRole));
                        lanePts += pr * wDirect * d;
                        if (foe == sureOppId) sureDirect = d;
                    }
                    else if (lane.Count > 0)
                    {
                        laneRisk = Blind(champId, myRole, myRole, taken, known, hovered);
                        d = laneRisk.Value;
                        lanePts += pr * W_BLIND * d;
                    }
                    var o = Others(foe);
                    directDelta += pr * d;
                    crossScore  += pr * o.Cross;
                    otherDelta  += pr * o.Other;
                    teamDelta   += pr * o.Team;
                    if (foe == top.Foe) otherByEnemy = o.By;   // доводы — по самому вероятному
                }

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
                var botlaneDelta = btg > 0 ? PureVs(btg, btw, Expect(enemyDuoId, duoRole!)) : 0.0;

                // Вслепую — ожидаемое вместо настоящего (вес — W_BLIND, см. wDuo).
                // У линии ожидание — сценарий «соперник ещё не выбран» выше.
                var duoRisk  = duoBlind  ? Blind(champId, myRole, duoRole!, taken, known, hovered) : BlindRisk.None;
                if (duoBlind)  botlaneDelta = duoRisk.Value;
                // Строка и тег вслепую — про всю линию: у бота, пока их дуо тоже
                // не выбран, и про него (BlindBot). Счёт обе половины брал и
                // раньше, а строка до 22.12.2026 смотрела только на соперника
                // моей роли: Люциан «надёжен, 0%» при 18% от их саппорта.
                var shownRisk = laneBlind && duoBlind ? BlindBot(champId, myRole, duoRole!, taken, known, hovered) : laneRisk;
                if (laneBlind && BlindReason(shownRisk) is { } blindLine) draftReasons.Add(blindLine);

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
                    ("lane",     lanePts),                    // соперник на линии по сценариям (вслепую — ожидание)
                    ("duo",      wDuo * botlaneDelta),        // их второй на боте (вслепую — ожидание)
                    ("cross",    crossScore),                 // прочие враги, пары разных ролей
                    ("other",    W_OTHER * otherDelta),       // прочие враги, запасная таблица
                    ("synergy",  wSynergy / W_SYNERGY * ally.SynPts), // союзники по парам ролей (наведённые — с весом)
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
                var reasonList = BuildReasons(champId, sureDirect, sureOppId, synDelta, synByAlly,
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
                    var line = Loc.T("reason.personalMatchup", DataDragon.Name(sureOppId), vs.Wins, vs.Games - vs.Wins);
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
                    shownDirect, directDelta, directOppId, botlaneDelta, enemyDuoId, duoBlind, laneBlind, shownRisk,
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
    /// внутри скоринга: матчап минус ожидание пары по шансам (ExpectedVs), темпер
    /// по объёму пары. Для подсветки врагов при наведении на карточку.
    public double VersusDelta(int champId, string myRole, int enemyId, string enemyRole) =>
        Versus(champId, myRole, enemyId, enemyRole, keepStrength: false);

    /// <summary>
    /// Пара «наш против врага», пп, с доверием по объёму: матчап по паре ролей,
    /// нет её — таблица своей роли. <paramref name="keepStrength"/> — сила врага
    /// остаётся внутри числа (матчап минус своя база): так считают баны
    /// (<see cref="BanThreat"/>), где «мешает нашему» — наш против кандидата хуже
    /// своего среднего, по какой бы причине, как у доводов бана (BanHit), и сила
    /// кандидата в патче — часть угрозы. Подсказка бана и кольцо обязаны
    /// говорить одно (tests/DraftHover). Живая линия — без силы врага (ExpectedVs).
    /// </summary>
    private double Versus(int champId, string myRole, int enemyId, string enemyRole, bool keepStrength)
    {
        if (champId == 0 || enemyId == 0) return 0.0;
        var (bg, bw) = RawBase(champId, myRole);
        var rawBase  = Delta(bg, bw, K);

        var (g, w) = enemyRole.Length > 0 ? RawBotlane(champId, myRole, enemyId, enemyRole) : (0.0, 0.0);
        var vsRole = enemyRole;
        if (g <= 0) { (g, w) = RawMatchup(champId, myRole, enemyId); vsRole = myRole; }
        if (g <= 0) return 0.0;
        var expect = keepStrength ? rawBase : ExpectedVs(rawBase, enemyId, vsRole);
        return (Delta(g, w, K_PAIR) - expect) * (g / (g + PAIR_CONF));
    }

    /// <summary>
    /// Ожидаемый винрейт пары, пп к 50%: кандидат с базой <paramref name="myBase"/>
    /// (пп к 50%) против соперника на роли <paramref name="oppRole"/> — по шансам
    /// (<see cref="BlindMath.ExpectedWr"/>), как вслепую и как в калибровке
    /// (pipeline/calibrate.py, expected_pp). Соперник средний — ровно своя база.
    /// База соперника — то же окно и то же сглаживание K, что у кандидата.
    /// </summary>
    private double ExpectedVs(double myBase, int oppId, string oppRole)
    {
        if (oppId == 0 || oppRole.Length == 0) return myBase;
        var ob = BaseOf(oppId, oppRole);
        return (BlindMath.ExpectedWr(0.5 + myBase / 100, 0.5 + ob / 100) - 0.5) * 100;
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
}
