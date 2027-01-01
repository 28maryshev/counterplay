namespace Counterplay;

// Движок подбора — кто сильнее на линии (таблица lane_lead, её собирает
// публикация базы, publish_data._lane_lead). По ней картина драфта решает,
// драться на линии или играть в лейт (DraftPicture.Plan.cs).
//
// Таблицы нет (база старее) — перевес из вшитых профилей (ChampProfiles.LaneLead):
// он посчитан так же, но стареет вместе с программой.
public sealed partial class RecommendationEngine
{
    /// Сколько игр весит «пара играет, как ожидалось по двум средним».
    private const double LANE_CONF = 300;

    // (чемпион, роль, соперник) → выиграно минус проиграно линий, % игр, и игры;
    // соперник 0 — чемпион против всех.
    private Dictionary<(int Champ, string Role, int Foe), (double Net, double Games)>? _lane;
    private bool _laneTried;

    /// На сколько чаще линию выигрывает champ, чем foe, % игр; foe = null — против
    /// среднего героя роли. null — данных нет.
    public double? LaneLead(int champ, int? foe, string role)
    {
        EnsureLane();
        return LaneLead(_lane, champ, foe, role) ?? ChampProfiles.LaneLead(champ, foe, role);
    }

    /// Ожидаемое — разница двух средних; игры самой пары сдвигают его к тому, что
    /// в ней было, с весом games / (games + LANE_CONF).
    private static double? LaneLead(
        Dictionary<(int Champ, string Role, int Foe), (double Net, double Games)>? lane, int champ, int? foe, string role)
    {
        if (lane is null || !lane.TryGetValue((champ, role, 0), out var mine)) return null;
        if (foe is not { } f) return mine.Net;
        if (!lane.TryGetValue((f, role, 0), out var his)) return null;
        var expected = mine.Net - his.Net;
        return lane.TryGetValue((champ, role, f), out var pair)
            ? expected + (pair.Net - expected) * pair.Games / (pair.Games + LANE_CONF) : expected;
    }

    private void EnsureLane()
    {
        if (_laneTried) return;
        _laneTried = true;
        try
        {
            using var chk = _db.CreateCommand();
            chk.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='lane_lead'";
            if (chk.ExecuteScalar() is null) return;
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT champion_id, role, vs_champion_id, games, net FROM lane_lead WHERE games > 0";
            var lane = new Dictionary<(int, string, int), (double, double)>();
            using (var rd = cmd.ExecuteReader())
                while (rd.Read())
                    lane[(rd.GetInt32(0), rd.GetString(1), rd.GetInt32(2))] = (100.0 * rd.GetInt64(4) / rd.GetInt64(3), rd.GetInt64(3));
            _lane = lane;
            Log.Write($"сила на линии: {lane.Count} строк из lane_lead");
        }
        catch (Exception ex) { Log.Write($"сила на линии не прочиталась: {ex.Message}"); }
    }
}
