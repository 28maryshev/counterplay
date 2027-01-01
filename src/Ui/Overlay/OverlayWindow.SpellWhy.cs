using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace Counterplay;

// Подсказки Counterplay AI: общая шапка с предупреждением и объяснение пары
// заклинаний (владелец, 01.01.2027: «описание более детально почему именно этот выбор»).
public partial class OverlayWindow
{
    /// Шапка подсказки подбора: чего касается совет, как он устроен, и что он может ошибаться.
    public sealed record AiTipVm(string What, string About)
    {
        public string Warn => Loc.T("aiTip.warn");
        public static AiTipVm Runes => new("Runes", Loc.T("aiTip.runes"));
        public static AiTipVm Items => new("Items", Loc.T("aiTip.items"));
        public static AiTipVm Spells => new("Summoner Spells", Loc.T("aiTip.spells"));
    }

    public sealed record SpellWhyVm(ImageSource? IconA, ImageSource? IconB, string Name, Brush NameBrush, string Text);

    public sealed record SpellTipVm(string Head, IReadOnlyList<SpellWhyVm> Pairs)
    {
        public AiTipVm AiTip => AiTipVm.Spells;
    }

    /// Отличие от обычного, которое стоит назвать: меньше — шум.
    private const double SpellNotable = 0.05;

    /// Подсказка карточки Counterplay AI. Подбора ещё нет — шапка и чего ждём.
    internal static SpellTipVm SpellAiTip(SpellAdvisor.Advice? a, Func<int, int, (int D, int F)> onKeys)
    {
        if (a is null) return new(Loc.T("spells.aiSoon"), []);
        var same = a.Foes.Count == 0;
        var pairs = new List<SpellWhyVm> { Row(a.Mine, "", AiBrush, MineWhy(a, same)) };
        if (a.Other is { } o)
            pairs.Add(Row(o, Loc.T(same ? "spells.aiNext" : "spells.aiUsual") + ": ", KeptName,
                          [Loc.T("spells.aiShare", Percent(o.Share)), Versus(o, more: same)]));
        return new(Loc.T("runes.aiTipHead"), pairs);

        SpellWhyVm Row(SpellAdvisor.Side s, string label, Brush brush, IEnumerable<string> lines)
        {
            var (d, f) = onKeys(s.A, s.B);
            return new(SpellIcons.Icon(d), SpellIcons.Icon(f), label + PairName(d, f), brush,
                       string.Join("\n", lines.Where(l => l.Length > 0)));
        }
    }

    private static List<string> MineWhy(SpellAdvisor.Advice a, bool same)
    {
        var lines = new List<string> { Loc.T("spells.aiShare", Percent(a.Mine.Share)), Versus(a.Mine, more: true) };
        if (!same) lines.Add(SpellGuess(a));
        // Винрейт называем, только когда выбор решил он.
        lines.Add(a.WonByWinrate is { } w
            ? Loc.T("spells.aiWr", (a.Mine.Winrate - w.Winrate).ToString("0.0"), PairName(w.A, w.B))
            : Loc.T(same ? "spells.aiHeld" : "spells.aiWon"));
        return lines;
    }

    /// «Чаще обычного против: Леона +24%» — до трёх врагов; отличий нет — пусто.
    private static string Versus(SpellAdvisor.Side s, bool more)
    {
        var foes = (more ? s.Lifts.Where(x => x.Lift >= 1 + SpellNotable)
                         : s.Lifts.Where(x => x.Lift <= 1 - SpellNotable).Reverse()).Take(3).ToList();
        return foes.Count == 0 ? "" : Loc.T(more ? "spells.aiMore" : "spells.aiLess",
            string.Join(", ", foes.Select(x => $"{DataDragon.Name(x.Foe)} {(x.Lift - 1) * 100:+0;−0}%")));
    }

    /// Вероятная причина — словом «вероятно»: сам подбор считает частоту. Пишем, только
    /// если она видна по тем врагам, против которых пару и берут чаще.
    private static string SpellGuess(SpellAdvisor.Advice a)
    {
        if (a.Other is not { } o) return "";
        foreach (var spell in new[] { a.A, a.B }.Where(x => x != o.A && x != o.B))
        {
            (string Key, Func<int, bool> Fits)? rule = spell switch
            {
                1       => ("spells.guessCc", ChampionTraits.CleansableCc),
                3 or 21 => ("spells.guessBurst", ChampionTraits.BurstThreat),
                14      => ("spells.guessHeal", Counterplay.EnemyComp.IsHealer),
                _       => null,
            };
            if (rule is not { } r) continue;
            var who = a.Mine.Lifts.Where(x => x.Lift >= 1 + SpellNotable && r.Fits(x.Foe)).Take(3).Select(x => DataDragon.Name(x.Foe)).ToList();
            if (who.Count > 0) return Loc.T(r.Key, string.Join(", ", who));
        }
        return "";
    }

    private static string PairName(int a, int b) => $"{SpellIcons.NameOf(a)} + {SpellIcons.NameOf(b)}";

    private static string Percent(double share) => (share * 100).ToString(share < 0.1 ? "0.#" : "0");

    /// Знак Counterplay AI на карточке; под ним, когда подбор готов, — знак вопроса, как у рун.
    private StackPanel SpellAiMark(bool ready)
    {
        var p = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        p.Children.Add(new ContentPresenter { ContentTemplate = (DataTemplate)RunesBar.FindResource("AiMarkTemplate"), Content = "" });
        if (ready) p.Children.Add(new ContentPresenter { ContentTemplate = (DataTemplate)RunesBar.FindResource("AiHintTemplate"), Content = "" });
        return p;
    }
}
