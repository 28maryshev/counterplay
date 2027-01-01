namespace Counterplay;

// Песочница — профиль в первые дни нового сезона.
static partial class TestMode
{
    /// Шаг 1 — ни одной игры; 2 — отборочная сыграна, Iron IV; 3 — шесть игр.
    internal static SessionTracker.SessionData SeasonSession(string nick, int step)
    {
        var none = new SessionTracker.QueueView(false, "", "", 0, 0, 0, 0, 0, [], [], []);
        var queues = SessionTracker.QueueKeys.ToDictionary(k => k, _ => none);
        // Прибавки больше сотни — такими их обещают в начале сезона.
        (int Champ, bool Win, int? Lp)[] games =
            [(86, true, null), (103, true, 120), (86, false, -15), (99, true, 105), (86, true, 90), (103, true, 85)];
        if (step >= 2)
        {
            var played = games.Take(step == 2 ? 1 : games.Length).ToList();
            int lp = 0, wins = 0;
            var wr = new List<SessionTracker.WrPoint>();
            var rating = new List<SessionTracker.LpPoint>();
            for (var i = 0; i < played.Count; i++)
            {
                lp += played[i].Lp ?? 0;
                if (played[i].Win) wins++;
                var at = DateTime.Now.AddHours(i - played.Count);
                wr.Add(new(at, 100.0 * wins / (i + 1)));
                rating.Add(new(at, lp));
            }
            string[] tiers = ["Iron", "Bronze", "Silver"], divs = ["IV", "III", "II", "I"];
            queues["solo"] = new(true, tiers[lp / 400], divs[lp % 400 / 100], lp % 100, lp % 100,
                wins, played.Count - wins, 100.0 * wins / played.Count,
                played.AsEnumerable().Reverse().Take(5)
                    .Select(g => new SessionTracker.RecentGame(g.Champ, g.Win, g.Lp)).ToList(), wr, rating);
        }
        return new(nick, "solo", queues, NewSeason: true);
    }
}
