using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Orientation = System.Windows.Controls.Orientation;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace Counterplay;

/// <summary>
/// Полоса быстрого выбора рун: столбик ключевых, блок основных, блок вторичных,
/// статы. Выбор дерева — шапкой ровно над своим блоком. Один проход слева
/// направо, без анимаций. Правила страницы — <see cref="RuneDraft"/>.
/// Живёт в окне «Быстрый выбор» и в правке страницы окна «Свои руны».
/// </summary>
internal sealed class RunePicker : StackPanel
{
    private const double Icon = 46, Tree = 28, Gap = 6, Inner = 5;

    /// Высота шапки с деревьями и всего блока дерева: шапка и три ряда рун.
    /// Столбец ключевых — ровно такой же, сколько бы их ни было. Рос бы он с
    /// числом ключевых — окно, где всё масштабируется целиком, меняло бы масштаб
    /// при смене дерева (владелец, 01.01.2027).
    private const double Head = Tree + 14, Full = Head + 2 * Inner + 3 * (Icon + Gap);

    public RuneDraft Draft { get; }

    /// Выбор сменился.
    public event Action? Changed;

    public RunePicker(RuneDraft draft)
    {
        Draft = draft;
        Orientation = Orientation.Horizontal;
        Render();
    }

    /// Перерисовать: выбор сменился или докачались картинки.
    public void Render()
    {
        Children.Clear();
        // Дерево ещё не выбрано — на его месте тёмные руны первых попавшихся: видно,
        // что тут будет, а нажать пока можно только деревья (владелец, 31.12).
        var (mainLive, subLive) = (Draft.Primary != 0, Draft.Sub != 0);
        var main = RuneIcons.Trees.FirstOrDefault(t => t.Style == (mainLive ? Draft.Primary : Ghost(Draft.Sub)));
        var sub = RuneIcons.Trees.FirstOrDefault(t => t.Style == (subLive ? Draft.Sub : Ghost(main.Style)));

        // Три или четыре ключевые делят одну и ту же высоту поровну.
        var keys = new UniformGrid { Columns = 1, Height = Full - 2 * Inner };
        foreach (var id in main.Rows?.FirstOrDefault() ?? [])
        {
            var key = Rune(id, Draft.Perks[0] == id, LoadoutUi.Gold, mainLive);
            key.Margin = new Thickness(Gap / 2, 0, Gap / 2, 0);
            keys.Children.Add(key);
        }
        Children.Add(Block(keys, null));
        Children.Add(Block(Rows(main.Rows?.Skip(1), id => Draft.Perks.Contains(id), mainLive),
                           Trees(Draft.Primary, 0, Draft.SetPrimary)));
        Children.Add(Block(Rows(sub.Rows?.Skip(1), id => Draft.Secondary.Contains(id), subLive),
                           Trees(Draft.Sub, Draft.Primary, Draft.SetSub)));

        var shards = new StackPanel();
        for (var r = 0; r < RuneDraft.ShardRows.Length; r++)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var id in RuneDraft.ShardRows[r])
            {
                var (at, shard) = (r, id);
                row.Children.Add(Pad(LoadoutUi.Round(RuneIcons.Cached(id), Icon, Draft.Shards[r] == id, LoadoutUi.Gold,
                    0.26, Loc.T($"runes.shard.{id}"), true, () => { if (Draft.PickShard(at, shard)) Done(); },
                    live: mainLive)));
            }
            shards.Children.Add(row);
        }
        Children.Add(Block(shards, null));
        ((FrameworkElement)Children[^1]).Margin = new Thickness(0);
    }

    private static int Ghost(int taken) => RuneIcons.Trees.FirstOrDefault(t => t.Style != taken).Style;

    private void Done()
    {
        Render();
        Changed?.Invoke();
    }

    // Подсказки у рун нет: когда руны собирают самому, описание закрывает соседние
    // (владелец, 31.12). В готовых страницах оно остаётся.
    private Border Rune(int id, bool on, Brush ring, bool live) => Pad(LoadoutUi.Round(RuneIcons.Cached(id), Icon, on, ring, 0.02,
        RuneIcons.NameOf(id), false, () => { if (Draft.Pick(id)) Done(); }, live: live));

    private static Border Pad(Border b)
    {
        b.Margin = new Thickness(Gap / 2);
        return b;
    }

    private StackPanel Rows(IEnumerable<IReadOnlyList<int>>? rows, Func<int, bool> on, bool live)
    {
        var p = new StackPanel();
        foreach (var ids in rows ?? [])
        {
            // Рядом с тремя рунами бывает ряд из четырёх — делим ширину поровну.
            var row = new UniformGrid { Rows = 1 };
            foreach (var id in ids) row.Children.Add(Rune(id, on(id), LoadoutUi.Cyan, live));
            p.Children.Add(row);
        }
        return p;
    }

    /// Шапка блока: деревья, кроме занятого соседним блоком.
    private Border Trees(int chosen, int taken, Action<int> set)
    {
        var row = new UniformGrid { Rows = 1 };
        foreach (var (style, _) in RuneIcons.Trees.Where(t => t.Style != taken))
            row.Children.Add(LoadoutUi.Round(RuneIcons.Cached(style), Tree, style == chosen, LoadoutUi.Cyan, 0.2,
                RuneIcons.StyleName(style), true, () => { if (style != chosen) { set(style); Done(); } },
                off: chosen == 0 ? 1 : 0.5));
        return new Border
        {
            Child = row, Height = Head, Background = LoadoutUi.BlockHead, BorderBrush = LoadoutUi.GoldText,
            BorderThickness = new Thickness(0, 0, 0, 2), CornerRadius = new CornerRadius(12, 12, 0, 0),
            Padding = new Thickness(5, 6, 5, 6),
        };
    }

    /// Блок на своём сером фоне; низ у всех блоков на одной линии.
    private static StackPanel Block(UIElement body, Border? head)
    {
        var p = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 8, 0) };
        if (head is not null) p.Children.Add(head);
        p.Children.Add(new Border
        {
            Child = body, Background = LoadoutUi.Block, Padding = new Thickness(Inner),
            CornerRadius = head is null ? new CornerRadius(12) : new CornerRadius(0, 0, 12, 12),
        });
        return p;
    }

    /// Страница, с которой начинать, если готовой нет: первое дерево и пустые места.
    public static RuneDraft NewDraft(RunePage? page, IReadOnlyList<RunePage> popular)
    {
        var d = new RuneDraft(RuneIcons.SlotOf, popular);
        d.Load(page ?? new RunePage(RuneIcons.Trees.FirstOrDefault().Style,
            RuneIcons.Trees.Skip(1).FirstOrDefault().Style, [], [], [], 0, 0));
        return d;
    }
}
