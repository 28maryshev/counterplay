namespace Counterplay;

/// <summary>
/// Заклинания призывателя: какие пары показать и что взять против этих врагов.
///
/// Ходовые пары — до трёх с лучшим винрейтом. Очень редкие в счёт не идут: на
/// сотне игр процент скачет, и случайная пара вставала бы первой.
///
/// Подбор меняет одно заклинание рядом с Флешем (или вторым ходовым) и только
/// по явной причине: много жёсткого контроля — Очищение, убийцы — Изнурение или
/// Барьер, много лечения — Воспламенение. Причины нет — лучшая ходовая пара.
/// </summary>
public static class SpellAdvisor
{
    public const int Cleanse = 1, Exhaust = 3, Heal = 7, Smite = 11, Teleport = 12, Ignite = 14, Barrier = 21;

    /// Меньше стольких игр винрейт пары — шум.
    public const int MinGames = 200;

    /// И реже стольких игр из сотни пару не берут.
    public const double MinShare = 0.02;

    public sealed record Advice(int A, int B, string Why);

    /// Пары с лучшим винрейтом. Все редкие — оставляем самую частую.
    public static IReadOnlyList<SpellPair> Best(IReadOnlyList<SpellPair> pairs, int count = 3)
    {
        var valid = pairs.Where(p => p.A > 0 && p.B > 0).ToList();
        var total = valid.Sum(p => p.Games);
        var common = valid.Where(p => p.Games >= MinGames && p.Games >= total * MinShare)
                          .OrderByDescending(p => p.Winrate).ThenByDescending(p => p.Games).Take(count).ToList();
        return common.Count > 0 ? common : [.. valid.OrderByDescending(p => p.Games).Take(1)];
    }

    /// <param name="role">top, jungle, mid, adc, support — как в статистике рун.</param>
    public static Advice? Adapt(IReadOnlyList<SpellPair> best, string role, IReadOnlyList<int> enemies)
    {
        if (best.Count == 0 || enemies.Count == 0) return null;
        var top = best[0];
        // Лесу Кара обязательна, второе место занимает Флеш: менять нечего.
        if (top.A == Smite || top.B == Smite || role == "jungle") return new(top.A, top.B, "");

        var cc = enemies.Count(e => ChampionTraits.HardCc(e) >= 2 && !ChampionTraits.DisplacementCc(e));
        var killers = enemies.Count(ChampionTraits.BurstThreat);
        var healers = enemies.Count(EnemyComp.IsHealer);

        // Очищение снимает контроль, но не подброс; нужно тому, кого ловят и
        // убивают, — стрелку и миду.
        if (role is "adc" or "mid" && cc >= 3) return With(Cleanse, Loc.T("spells.whyCc", cc));
        if (role == "support" && killers >= 2) return With(Exhaust, Loc.T("spells.whyBurst", killers));
        if (role == "adc" && killers >= 3) return With(Barrier, Loc.T("spells.whyBurst", killers));
        if (role is "support" or "mid" && healers >= 2) return With(Ignite, Loc.T("spells.whyHeal", healers));
        return new(top.A, top.B, "");

        Advice With(int spell, string why)
        {
            if (top.A == spell || top.B == spell) return new(top.A, top.B, why);
            var keep = top.A == FlashSide.Flash || top.B != FlashSide.Flash ? top.A : top.B;
            return new(keep, spell, why);
        }
    }
}
