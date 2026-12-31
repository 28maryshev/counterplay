using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Counterplay;
using Point = System.Windows.Point;

namespace Counterplay.Tests;

// Выбор рун при смене дерева: масштаб и места блоков не меняются, четыре
// ключевые не выше шапок деревьев (владелец, 01.01.2027).
internal static partial class Program
{
    private static void Steady(RecommendationEngine engine, string? shots)
    {
        Console.WriteLine("выбор рун при смене дерева:");
        Clean();
        LoadoutSync.Forget();
        LoadoutAsk.InDraft = () => false;
        RunesClient.UseMock = true;
        var w = new OverlayWindow { FollowClient = false, SandboxMode = true, ShowLoadoutWindow = ShowHidden };
        ShowHidden(w);
        w.SetEngine(engine);
        w.ConnectLoadouts(new SandboxLcu().Http(), None);
        ShowRunes(w, Shen); Wait(1);

        Console.WriteLine("    рун в рядах: " + string.Join("; ", RuneIcons.Trees.Select(t =>
            $"{RuneIcons.StyleName(t.Style)} {string.Join("-", t.Rows.Select(r => r.Count))}")));
        Check("есть деревья и с тремя, и с четырьмя ключевыми",
              RuneIcons.Trees.Select(t => t.Rows[0].Count).Distinct().Order().SequenceEqual([3, 4]));

        var o = w.OpenOwnRunes(); Wait(1);
        o.Edit(Loadouts.SavedRunes.From("Ahri - Mid", With(8437))); Wait(0.3);
        Trees(o, o.Picker!, "Свои руны", "own", shots);
        Press(ByText(o, Loc.T("own.cancel")).First()); Wait(0.2);   // с правкой окно спросило бы и осталось
        o.Close();
        var q = w.OpenQuickRunes()!; Wait(1);
        Trees(q, q.Picker, "Быстрый выбор", "quick", shots);
        q.Close();
        w.SandboxMode = false;
        w.Close();
        RunesClient.UseMock = false;
    }

    private static void Trees(Window win, RunePicker picker, string name, string file, string? shots)
    {
        var (w0, h0) = (win.Width, win.Height);
        foreach (var (kw, kh) in new[] { (1.0, 1.0), (1.0, 1.4), (1.5, 1.0), (1.6, 1.6), (0.0, 0.0) })
        {
            (win.Width, win.Height) = (Math.Max(w0 * kw, win.MinWidth), Math.Max(h0 * kh, win.MinHeight));
            Wait(0.1);
            var size = $"{name} {win.Width:0}×{win.Height:0}";
            // Каждое дерево основным и каждое вторичным при нём.
            var seen = new List<(string Tree, string Places)>();
            var tall = new List<string>();
            var styles = RuneIcons.Trees.Select(t => t.Style).ToList();
            foreach (var main in styles)
            foreach (var sub in styles.Where(x => x != main))
            {
                picker.Draft.SetPrimary(main); picker.Draft.SetSub(sub); picker.Render(); Wait(0.02);
                var tree = $"{RuneIcons.StyleName(main)}+{RuneIcons.StyleName(sub)}";
                Rect At(UIElement e) => new(e.TranslatePoint(default, win), e.TranslatePoint(new Point(((FrameworkElement)e).ActualWidth, ((FrameworkElement)e).ActualHeight), win));
                var blocks = picker.Children.Cast<UIElement>().Select(At).ToList();
                var icon = At(All<Border>(picker).First(b => b.Tag as string == RuneIcons.NameOf(RuneIcons.Trees.First(t => t.Style == main).Rows[0][0])));
                seen.Add((tree, string.Join(" ", blocks.Append(new Rect(icon.Size)).Select(r => $"{r.X:0},{r.Y:0},{r.Width:0},{r.Height:0}"))));
                if (blocks[0].Top < blocks[1].Top - 0.5) tall.Add($"{tree} на {blocks[1].Top - blocks[0].Top:0.0}");
                // Руна вылезла из своего блока — её срезало бы или она легла бы на соседа.
                foreach (var b in All<Border>(picker.Children[0]).Where(b => b.Tag is string).Select(At))
                    if (!Rect.Inflate(blocks[0], 0.5, 0.5).Contains(b)) tall.Add($"{tree}: руна вне столбца");
                if (kw == 1 && kh == 1 && sub == styles.First(x => x != main)) Snap(win, shots, $"10-{file}-{main}.png");
            }
            var kinds = seen.GroupBy(x => x.Places).ToList();
            Check($"{size}: места и размер одни у всех деревьев", kinds.Count == 1,
                  "\n      " + string.Join("\n      ", kinds.Select(g => $"{g.First().Tree} (и ещё {g.Count() - 1}): {g.Key}")));
            Check($"{size}: ключевые не выше шапок деревьев и внутри столбца", tall.Count == 0, string.Join("; ", tall.Take(3)));
        }
        (win.Width, win.Height) = (w0, h0);
    }
}
