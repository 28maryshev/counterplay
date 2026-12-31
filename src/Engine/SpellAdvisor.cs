namespace Counterplay;

/// <summary>
/// Заклинания призывателя: в каком порядке показать ходовые пары и что взять
/// против этих врагов.
///
/// Владелец (31.12.2026): заклинания берут «не по винрейтам, а в целом по всей
/// базе игр»; винрейт последних патчей «можно учитывать, но это не должно сильно
/// влиять на выбор». Поэтому счёт пары — как часто её берут, а винрейт решает
/// только между почти равными: пункт меняет счёт на десятую, не больше чем на треть.
///
/// Против врагов доля пары умножается на то, во сколько раз чаще обычного её берут
/// против каждого из пяти. Ручных правил («много контроля — Очищение») нет: Очищение
/// выйдет вперёд само, если игроки правда берут его против такого состава.
/// </summary>
public static class SpellAdvisor
{
    private const double PerPoint = 0.1, MaxPoints = 3;

    /// Вклад врага, который стоит назвать в подсказке.
    private const double Notable = 1.1;

    /// Foes — враги, из-за которых пару берут чаще; пусто — это и есть самая ходовая.
    public sealed record Advice(int A, int B, IReadOnlyList<int> Foes);

    private static double Score(double share, double winrate, double average) =>
        Math.Log(Math.Max(share, 1e-6)) + PerPoint * Math.Clamp(winrate - average, -MaxPoints, MaxPoints);

    /// Ходовые пары: чаще берут — раньше стоит.
    public static IReadOnlyList<SpellPair> Best(IReadOnlyList<SpellPair> pairs, int count = 3)
    {
        var valid = pairs.Where(p => p.A > 0 && p.B > 0 && p.Games > 0).ToList();
        double total = valid.Sum(p => p.Games);
        if (total <= 0) return [];
        var average = valid.Sum(p => p.Winrate * p.Games) / total;
        return [.. valid.OrderByDescending(p => Score(p.Games / total, p.Winrate, average)).Take(count)];
    }

    /// Пара против этих врагов. null — хотя бы по одному из пяти игр мало.
    public static Advice? Pick(SpellVs? data, IReadOnlyList<int> enemies)
    {
        if (data is null || enemies.Count < 5 || !enemies.All(data.Foes.ContainsKey)) return null;
        var usual = data.Base;
        var average = usual.Sum(p => p.Winrate * p.Share) / Math.Max(usual.Sum(p => p.Share), 1e-6);
        var plain = usual.Select(p => Score(p.Share, p.Winrate, average)).ToList();
        var here = plain.Select((s, i) => s + enemies.Sum(e => Math.Log(Math.Max(data.Foes[e][i], 0.01)))).ToList();
        int top = plain.IndexOf(plain.Max()), best = here.IndexOf(here.Max());
        if (best == top) return new(usual[best].A, usual[best].B, []);

        // Кто перевесил: против кого выбранную берут чаще, чем ходовую.
        var pull = enemies.Select(e => (Foe: e, By: data.Foes[e][best] / Math.Max(data.Foes[e][top], 0.01)))
                          .OrderByDescending(x => x.By).ToList();
        var named = pull.Where(x => x.By >= Notable).Take(3).ToList();
        return new(usual[best].A, usual[best].B, [.. (named.Count > 0 ? named : pull.Take(1)).Select(x => x.Foe)]);
    }
}
