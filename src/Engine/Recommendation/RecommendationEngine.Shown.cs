namespace Counterplay;

// Движок подбора — показал чемпиона, но ещё не взял. Союзник: всё, что оценка
// кандидата берёт от союзников (синергия, связки, дыры состава, уязвимости,
// баланс урона), считается с его наведённым и без него и смешивается:
// напарник по паре линий весит HOVER_TRUST_PAIR, прочие — HOVER_TRUST. Враг:
// вся оценка — с показанными врагами и без них, HOVER_TRUST и остальное.
public sealed partial class RecommendationEngine
{
    /// Союзники для слагаемых оценки: чемпионы с ролями, лесник и стрелок
    /// (связки), дыры состава.
    private sealed record AllySet(
        IReadOnlyList<(int Id, string Role)> Data, IReadOnlyList<int> Ids,
        int JungleId, int AdcId, IReadOnlyList<TeamGap> Gaps);

    /// <summary>
    /// Союзники на этом драфте: все показанные (<c>Shown</c>) и смесь наборов,
    /// из которой считаются числа оценки (<c>Parts</c>, веса в сумме 1).
    /// <c>ShownPartners</c> — наведённые, но не взятые напарники по паре линий:
    /// по ним тег «Хорош с показанным».
    /// </summary>
    private sealed record AllyMix(
        AllySet Shown, IReadOnlyList<(AllySet Set, double Weight)> Parts, IReadOnlyList<int> ShownPartners);

    /// <summary>
    /// Что оценка кандидата берёт от союзников. Числа (<c>Synergy</c>,
    /// <c>VulnPen</c>, <c>DmgDelta</c>, <c>Struct</c>, <c>Need</c>) — уже
    /// смешанные: они идут в счёт и в полоски карточки, чтобы объяснение и счёт
    /// говорили одно. Пары по союзникам, уязвимость, баланс урона и строки
    /// связок — по всем показанным: строки и иконки говорят о тех, кто стоит в
    /// слотах.
    /// </summary>
    private sealed record AllyTerms(
        double Synergy, List<(int Id, string Role, double Delta)> ByAlly,
        (double Penalty, ItemValue.Cat? Cat, int Count) Vuln, double VulnPen,
        (double Delta, bool Stack, bool Ad) Dmg, double DmgDelta,
        double Struct, List<(string Kind, string Text)> StructReasons, double Need,
        double SynPts);   // синергия в очки счёта, по парам ролей (SynergyPoints); Synergy — пул для показа

    /// Чей слот считать выбором, даже если он не залочен: мой слот в подсказке
    /// напарнику (<see cref="PartnerScores"/>) — свой пик я знаю. -1 — ничей.
    /// Поле, как и <see cref="_forMate"/>: ставится на время вызова и
    /// снимается в finally.
    private int _sureCell = -1;

    /// <summary>
    /// Пары линий, где союзник решает больше прочих (владелец, 22.11.2026):
    /// стрелок и саппорт, лес и мид, лес и топ — в любую сторону.
    /// </summary>
    internal static bool IsLanePair(string myRole, string allyRole) =>
        (myRole, allyRole) is ("adc", "support") or ("support", "adc")
                           or ("jungle", "mid") or ("mid", "jungle")
                           or ("jungle", "top") or ("top", "jungle");

    /// <summary>
    /// Наборы союзников для оценки. Надёжный — тот, кто взял
    /// (<see cref="AllyWaver.Locked"/>), напарник по пати (договариваетесь
    /// голосом) и мой слот в подсказке напарнику. Наведённых нет — один набор
    /// с весом 1, оценка та же, что до 22.11.
    ///
    /// Иначе — вложенная смесь: все показанные с весом <c>HOVER_TRUST</c>,
    /// надёжные плюс наведённые напарники по паре — <c>HOVER_TRUST_PAIR −
    /// HOVER_TRUST</c>, одни надёжные — остальное. Так каждый наведённый
    /// присутствует в оценке ровно со своим весом: напарник по паре —
    /// <c>HOVER_TRUST_PAIR</c>, прочие — <c>HOVER_TRUST</c>, и это при любом
    /// числе наведённых. Совпадающие наборы сливаются, лишнего расчёта нет.
    /// </summary>
    private AllyMix AllySets(DraftState state, string myRole, IReadOnlyList<int> enemyIds, int mateId)
    {
        var shown = state.MyTeam.Where(p => !p.IsLocalPlayer && p.EffectiveChampionId != 0).ToList();
        var sure = shown.Where(p => IsSureAlly(state, p, mateId)).ToList();
        var partners = shown.Except(sure).Where(p => IsLanePair(myRole, LcuToDbRole(p.Position))).ToList();
        AllySet Of(List<DraftPlayer> ps)
        {
            var data = ps.Select(p => (Id: p.EffectiveChampionId, Role: LcuToDbRole(p.Position))).ToList();
            var ids = data.Select(a => a.Id).ToList();
            return new AllySet(data, ids,
                               data.FirstOrDefault(a => a.Role == "jungle").Id,
                               data.FirstOrDefault(a => a.Role == "adc").Id,
                               TeamGaps(ids, enemyIds, myRole));
        }
        var all = Of(shown);
        if (sure.Count == shown.Count) return new AllyMix(all, [(all, 1.0)], []);

        var withPartners = sure.Concat(partners).ToList();
        var parts = new List<(AllySet, double)>();
        // Наведённые только напарники — «надёжные + напарники» и есть все.
        if (withPartners.Count == shown.Count) parts.Add((all, HOVER_TRUST_PAIR));
        else
        {
            parts.Add((all, HOVER_TRUST));
            if (partners.Count > 0) parts.Add((Of(withPartners), HOVER_TRUST_PAIR - HOVER_TRUST));
        }
        var rest = 1.0 - parts.Sum(p => p.Item2);
        parts.Add((Of(sure), rest));
        parts.RemoveAll(p => p.Item2 <= 0);   // пустой вес (пара = прочие) — лишний расчёт
        return new AllyMix(all, parts, [.. partners.Select(p => p.EffectiveChampionId)]);
    }

    /// Надёжный союзник — его чемпион уже выбор: взял (<see cref="AllyWaver.Locked"/>),
    /// напарник по пати (договариваетесь голосом) или мой слот в подсказке
    /// напарнику. Одно правило на смесь союзников и на поле соперника вслепую.
    private bool IsSureAlly(DraftState state, DraftPlayer p, int mateId) =>
        AllyWaver.Locked(state, p) || p.CellId == _sureCell
        || (mateId != 0 && p.EffectiveChampionId == mateId);

    /// <summary>
    /// Чемпионы, которых союзники навели, но не взяли (не надёжные,
    /// <see cref="IsSureAlly"/>). Соперник их взять ещё может: в поле соперника
    /// вслепую они остаются с долей <c>1 − HOVER_TRUST</c> (BlindField).
    /// </summary>
    private HashSet<int> HoveredBy(DraftState state, int mateId) =>
        [.. state.MyTeam.Where(p => !p.IsLocalPlayer && p.EffectiveChampionId != 0 && !IsSureAlly(state, p, mateId))
                        .Select(p => p.EffectiveChampionId)];

    /// <summary>
    /// Слагаемые от союзников для кандидата: каждое число — по каждому набору
    /// смеси (<see cref="AllySets"/>) с его весом. Без наведённого его слот
    /// пуст, то есть подбор знает о нём столько же, сколько о враге, которого
    /// ещё не видно, — поэтому на раннем пике заметную часть работы делает
    /// расчёт вслепую. Синергия по каждому набору складывается из одних и тех
    /// же строк базы, второй раз в базу не ходит.
    /// </summary>
    private AllyTerms AllyTermsFor(int champId, string myRole, double rawBase, AllyMix mix,
                                   IReadOnlyList<int> enemyIds, int mateId, double mateConf)
    {
        var shown = mix.Shown;
        var raw = SynergyRaw(champId, myRole, shown.Data);
        var byAlly = raw.Select(x => (x.Id, x.Role, Delta: PairSynergyDelta(x.G, x.W, rawBase))).ToList();
        var vuln = ItemValue.VulnPenalty(champId, shown.Ids);
        var dmg = ItemValue.DamageBalance(champId, shown.Ids, enemyIds);
        var (_, stReasons) = StructuralBonus(champId, myRole, shown.JungleId, shown.AdcId, shown.Ids);

        double syn = 0, synPts = 0, vulnPen = 0, dmgDelta = 0, st = 0, need = 0;
        foreach (var (set, w) in mix.Parts)
        {
            var ids = set.Ids.ToHashSet();
            List<(int Id, string Role, double G, double W)> sub = [.. raw.Where(x => ids.Contains(x.Id))];
            syn      += w * SynergyPool(sub, rawBase, mateId, mateConf);
            synPts   += w * SynergyPoints(sub, myRole, rawBase, mateId, mateConf);
            vulnPen  += w * ItemValue.VulnPenalty(champId, set.Ids).Penalty;
            dmgDelta += w * ItemValue.DamageBalance(champId, set.Ids, enemyIds).Delta;
            st       += w * StructuralBonus(champId, myRole, set.JungleId, set.AdcId, set.Ids).Bonus;
            need     += w * NeedBonus(champId, set.Gaps, set.Ids.Count);
        }
        return new AllyTerms(syn, byAlly, vuln, vulnPen, dmg, dmgDelta, st, stReasons, need, synPts);
    }

    /// <summary>
    /// Оценка всех кандидатов, лучшие сверху. Враг показал чемпиона, но не
    /// взял (<see cref="AllyWaver.Locked"/> — то же правило, что у союзников),
    /// — оценка считается дважды: со всеми показанными врагами
    /// (<see cref="ScoreCore"/> как есть) и только со взятыми, и смешивается:
    /// <c>HOVER_TRUST</c> от первой, остальное от второй. Так показанный враг
    /// весит в оценке столько же, сколько показанный союзник.
    ///
    /// Владелец, 08.12.2026: враги показывают чемпионов и передумывают, «как
    /// будто живые люди пикают», и «алгоритм срабатывает на 0,4, как это в
    /// проде сейчас» (у союзников). Клиент показывает наведение врага только в
    /// его ход: чемпион в <c>championId</c>, ход не завершён. До 08.12 такой
    /// враг считался взятым, с полным весом; до своего хода враг пуст, и
    /// показанных врагов нет — тогда расчёт один.
    ///
    /// Числа карточки (счёт и полоски) — смешанные, строки, теги и «вслепую» —
    /// из расчёта с показанными: говорят о тех, кто стоит в слотах, как и у
    /// союзников. Чемпиона, которого показал враг, мне не советуем (в расчёте
    /// с ним он занят).
    /// </summary>
    private List<Recommendation> ScoreAll(DraftState state, string myRole, IReadOnlyList<int> candidates)
    {
        var shown = state.TheirTeam
            .Where(p => p.EffectiveChampionId != 0 && !AllyWaver.Locked(state, p))
            .Select(p => p.CellId).ToHashSet();
        var all = ScoreCore(state, myRole, candidates);
        if (shown.Count == 0) return all;

        var bare = state with
        {
            TheirTeam = [.. state.TheirTeam.Select(p => shown.Contains(p.CellId)
                ? p with { ChampionId = 0, PickIntentId = 0 } : p)],
        };
        var locked = ScoreCore(bare, myRole, candidates).ToDictionary(r => r.ChampionId);
        const double w = HOVER_TRUST;
        double Mix(double a, double b) => w * a + (1 - w) * b;
        return all
            .Select(r => locked.TryGetValue(r.ChampionId, out var o)
                ? r with
                {
                    Score        = Mix(r.Score, o.Score),
                    BaseDelta    = Mix(r.BaseDelta, o.BaseDelta),
                    DirectDelta  = Mix(r.DirectDelta, o.DirectDelta),
                    OtherDelta   = Mix(r.OtherDelta, o.OtherDelta),
                    SynergyDelta = Mix(r.SynergyDelta, o.SynergyDelta),
                    ComfortDelta = Mix(r.ComfortDelta, o.ComfortDelta),
                    StyleDelta   = Mix(r.StyleDelta, o.StyleDelta),
                    Facts        = r.Facts is { } f ? f with { Parts = MixParts(f.Parts, o.Facts?.Parts, w) } : null,
                }
                : r)
            .OrderByDescending(r => r.Score)
            .ToList();
    }

    /// Раскладка счёта по слагаемым — смесью, как и счёт: сумма та же.
    private static IReadOnlyList<(string Key, double Points)>? MixParts(
        IReadOnlyList<(string Key, double Points)>? a, IReadOnlyList<(string Key, double Points)>? b, double w)
    {
        if (a is null || b is null) return a;
        var keys = a.Select(x => x.Key).Concat(b.Select(x => x.Key)).Distinct();
        double Of(IReadOnlyList<(string Key, double Points)> l, string k) => l.Where(x => x.Key == k).Sum(x => x.Points);
        return [.. keys.Select(k => (k, w * Of(a, k) + (1 - w) * Of(b, k)))];
    }
}
