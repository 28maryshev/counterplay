namespace Counterplay;

// Движок подбора — синергия с союзниками: пары из базы (по ролям и без),
// сглаживание и доверие по объёму, надбавка напарника по дуо, полоска и
// кружки в карточке, статистика связки для настроек.
public sealed partial class RecommendationEngine
{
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

    /// <summary>
    /// Синергия в очки счёта: каждая пара своим весом пары ролей
    /// (<see cref="SynWeight"/>, замер по исходам 07.12.2026: напарник по
    /// линии весит вчетверо больше прочих), напарник по дуо — с надбавкой
    /// (DUO_MATE_MULT по доверию к связке, как в пуле). Пул
    /// (<see cref="SynergyPool"/>) — для показа на карточке.
    ///
    /// Дельта пары здесь чистая — минус базы ОБОИХ, как в замере
    /// (calibrate.py, synergy_features): веса пар мерились на ней. Показанная
    /// синергия отнимает только базу кандидата, и сила союзника в ней —
    /// прибавка всем кандидатам, но разная: ужатая по совместным играм,
    /// у редких меньше. В счёт она не идёт.
    /// </summary>
    private double SynergyPoints(IReadOnlyList<(int Id, string Role, double G, double W)> raw,
                                 string myRole, double rawBase, int mateId, double mateConf)
    {
        double pts = 0;
        foreach (var x in raw)
        {
            var d = PairSynergyDelta(x.G, x.W, rawBase + BaseOf(x.Id, x.Role));
            if (mateId != 0 && x.Id == mateId) d *= 1.0 + (DUO_MATE_MULT - 1.0) * mateConf;
            pts += SynWeight(myRole, x.Role) * d;
        }
        return pts;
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
}
