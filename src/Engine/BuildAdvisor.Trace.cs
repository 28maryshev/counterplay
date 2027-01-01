namespace Counterplay;

// Разбор подбора предметов для песочницы — как Trace у рун: что увидел в составе,
// чего от сборки хочет, что и на что сменил и сколько побед это стоит.
public static partial class BuildAdvisor
{
    public sealed partial record Advice
    {
        /// Разбор для песочницы, построчно.
        public IReadOnlyList<string> Trace { get; init; } = [];

        /// Замены первого варианта: вид задачи, что было и что стало. «swap» — слот
        /// бесполезной защиты или лишней обуви.
        public IReadOnlyList<(string Kind, int From, int To)> Swaps { get; init; } = [];
    }

    /// Насколько предмет на этом чемпионе выигрывает чаще своих обычных сборок той
    /// же длины, п.п., ужато объёмом; null — на нём его не собирают.
    public static double? ItemEdge(ChampStats stats, int id) =>
        stats.Items.FirstOrDefault(i => i.Id == id) is { } s ? (s.Winrate - 50) * s.Games / (s.Games + 100.0) : null;

    private static Advice Explain(Advice a, ChampStats stats, EnemyComp comp, List<Need> needs,
                                  DraftPicture? draft, bool damageFirst)
    {
        static string Num(double v) => v.ToString("+0.0;-0.0;0.0");
        var t = new List<string>
        {
            $"враги: физ. {comp.Phys:P0}, маг. {comp.Magic:P0}, танков {comp.Tanks}, убийц {comp.Burst}, лечатся {comp.Heal}, контроль {comp.Cc}",
            needs.Count == 0 ? "от предметов ничего не нужно"
                : "нужно: " + string.Join(", ", needs.OrderByDescending(n => n.Weight).Select(n => $"{n.Reason} {n.Weight:0.0}")),
        };
        if (draft is not null)
            t.Add("порядок: " + (damageFirst ? "план — драться, сначала урон" : "сначала выжить, потом урон"));
        var swaps = new List<(string, int, int)>();
        if (a.Builds.Count > 0)
            foreach (var id in a.Builds[0].Items)
            {
                if (!a.Builds[0].Why.TryGetValue(id, out var w) || !w.Added) continue;
                // Вид задачи — по первой причине: ради неё предмет и встал.
                var kind = w.BestOfAll || w.ReplacedWhy.Length > 0 ? "swap"
                    : needs.FirstOrDefault(n => w.Answers.Count > 0 && n.Reason == w.Answers[0] && Answers(id, n.Kind))?.Kind ?? "swap";
                swaps.Add((kind, w.Replaced, id));
                t.Add($"{ItemIcons.NameOf(w.Replaced)} → {ItemIcons.NameOf(id)}: {(w.Answers.Count > 0 ? string.Join(", ", w.Answers) : w.ReplacedWhy)}"
                      + (ItemEdge(stats, id) is { } n1 && ItemEdge(stats, w.Replaced) is { } n0
                          ? $"; победы на этом чемпионе {Num(n0)} → {Num(n1)}%" : ""));
            }
        if (swaps.Count == 0) t.Add("замен нет");
        if (a.Covered.Count > 0) t.Add("уже есть в сборке: " + string.Join(", ", a.Covered));
        return a with { Trace = t, Swaps = swaps };
    }
}
