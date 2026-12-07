namespace Counterplay;

// Движок подбора — кто из врагов на какой линии, когда роли скрыты: шансы ролей
// по долям ролей чемпионов. Флекс-враг идёт соперником по линии со своим
// шансом, а не целиком.
public sealed partial class RecommendationEngine
{
    /// Сценарий меньше этого шанса не считается (остальные перенормируются).
    private const double LANE_ODDS_MIN = 0.02;

    /// <summary>
    /// Враг и шансы его ролей. <paramref name="Certain"/> — роль известна: её
    /// отдал клиент или поставил игрок меткой в окне.
    /// </summary>
    internal sealed record FoeRoles(int Id, IReadOnlyDictionary<string, double> Odds, bool Certain)
    {
        public double On(string role) => Odds.GetValueOrDefault(role);

        /// Самая вероятная роль, кроме данной: где он стоит, если не против меня.
        public string BestBut(string role) =>
            Odds.Where(kv => kv.Key != role && kv.Value > 0)
                .OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault() ?? "";
    }

    /// <summary>
    /// Шансы ролей врагов. Игрок из Discord (07.12.2026): в соло/дуо роли
    /// врагов скрыты, враг взял Люкс — мид или саппорт, — а движок назначал её
    /// соперником мидера целиком (враг с наибольшей долей моей роли), и окно
    /// так же раскладывало роли врагов и отдавало их как настоящие. Владелец:
    /// смешивать по вероятности роли.
    ///
    /// Известная роль (клиент или метка игрока) — целиком. Прочие враги с
    /// чемпионом раскладываются по свободным ролям всеми способами (их не
    /// больше 120); вес раскладки — произведение долей ролей чемпионов, та же
    /// модель, что у самой вероятной раскладки (SessionTracker.BestRoles):
    /// нулевая доля — не запрет, а 0,005. Шанс врага на роли — доля веса
    /// раскладок, где он на ней. Роль, на которой не оказался никто из
    /// известных, достаётся ещё не выбравшему — так считается «соперник ещё не
    /// выбран». Угаданная окном роль (<see cref="DraftPlayer.RoleGuessed"/>) —
    /// не известная: окно ставит её для показа.
    /// </summary>
    internal List<FoeRoles> EnemyRoleOdds(DraftState state)
    {
        var res = new List<FoeRoles>();
        var certainRoles = new HashSet<string>();
        var open = new List<int>();
        foreach (var p in state.TheirTeam)
        {
            var id = p.EffectiveChampionId;
            if (id == 0) continue;
            var r = LcuToDbRole(p.Position);
            if (r.Length > 0 && !p.RoleGuessed && certainRoles.Add(r))
                res.Add(new FoeRoles(id, new Dictionary<string, double> { [r] = 1.0 }, true));
            else open.Add(id);
        }
        if (open.Count == 0) return res;

        string[] all = ["top", "jungle", "mid", "adc", "support"];
        var free = all.Where(r => !certainRoles.Contains(r)).ToArray();
        if (open.Count > free.Length)
        {
            // Метки противоречат (двое на одной роли) — каждому его основную.
            foreach (var id in open)
                res.Add(new FoeRoles(id, new Dictionary<string, double> { [InferPrimaryRole(id)] = 1.0 }, false));
            return res;
        }

        var logs = open.Select(id => free.Select(r => Math.Log(Math.Max(RoleShare(id, r), 0.005))).ToArray()).ToArray();
        var mass = open.Select(_ => new double[free.Length]).ToArray();
        double total = 0;
        var pick = new int[open.Count];
        var used = new bool[free.Length];
        void Go(int k, double score)
        {
            if (k == open.Count)
            {
                var w = Math.Exp(score);
                total += w;
                for (int i = 0; i < k; i++) mass[i][pick[i]] += w;
                return;
            }
            for (int r = 0; r < free.Length; r++)
            {
                if (used[r]) continue;
                used[r] = true; pick[k] = r;
                Go(k + 1, score + logs[k][r]);
                used[r] = false;
            }
        }
        Go(0, 0);
        for (int i = 0; i < open.Count; i++)
            res.Add(new FoeRoles(open[i],
                free.Select((r, j) => (r, mass[i][j] / total)).ToDictionary(x => x.r, x => x.Item2), false));
        return res;
    }

    /// <summary>
    /// Кто мой соперник по линии — сценарии с шансами, в сумме 1: известный
    /// враг на моей роли — он один с шансом 1; иначе каждый враг со своим
    /// шансом быть на моей роли и «ещё не выбран» (Foe = 0) с остатком, если
    /// кто-то из врагов ещё выбирает после меня (<paramref name="canBeUnknown"/>).
    /// Нет — остаток делится между известными. Сценарии реже
    /// <see cref="LANE_ODDS_MIN"/> отброшены, прочие перенормированы.
    /// </summary>
    internal static List<(int Foe, double P)> LaneScenarios(
        IReadOnlyList<FoeRoles> odds, string myRole, bool canBeUnknown)
    {
        var s = odds.Where(f => f.On(myRole) >= LANE_ODDS_MIN).Select(f => (f.Id, f.On(myRole))).ToList();
        var none = 1 - s.Sum(x => x.Item2);
        if (canBeUnknown && none >= LANE_ODDS_MIN) s.Add((0, none));
        var sum = s.Sum(x => x.Item2);
        return sum > 0 ? [.. s.Select(x => (x.Item1, x.Item2 / sum))] : [];
    }
}
