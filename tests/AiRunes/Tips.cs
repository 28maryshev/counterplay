using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Counterplay;
using ToolTip = System.Windows.Controls.ToolTip;

namespace Counterplay.Tests;

/// <summary>
/// Подсказки Counterplay AI у рун, предметов и заклинаний (владелец, 01.01.2027):
/// заголовок, чей это совет, как он устроен и предупреждение; у заклинаний — знак
/// вопроса и почему именно эта пара. CP_SNAP — снимки.
/// </summary>
internal static class Tips
{
    private static readonly string Snaps = Environment.GetEnvironmentVariable("CP_SNAP") ?? "";

    /// Ходовая пара 55%, вторая 25%; против врагов вторую берут в lift раз чаще.
    public static SpellVs Versus(int[] foes, double lift, double wr = 50, int spell = 1) =>
        new([new(4, 7, 0.55, 50), new(4, spell, 0.25, wr)],
            foes.ToDictionary(x => x, _ => (IReadOnlyList<double>)[2 - lift, lift]));

    public static void Rules(int[] foes)
    {
        Console.WriteLine("почему эта пара заклинаний:");
        static (int, int) Keys(int a, int b) => (a, b);
        OverlayWindow.SpellTipVm Of(SpellVs v) => OverlayWindow.SpellAiTip(SpellAdvisor.Pick(v, foes), Keys);
        bool Has(string text, string key) => text.Contains(Loc.T(key).Split('{')[0].TrimEnd(' ', '«', '“', '„', '‘', '「', '%'));

        var other = Of(Versus(foes, 1.3));
        Program.Check("выбрана не ходовая — доля, против кого чаще, причина и ходовая для сравнения",
            other.Pairs is [var m, var o] && m.Text.Contains("25%") | m.Text.Contains("%25") && m.Text.Contains("+30%") && Has(m.Text, "spells.aiWon")
            && Has(m.Text, "spells.guessCc") && !Has(m.Text, "spells.aiWr") && o.Name.StartsWith(Loc.T("spells.aiUsual")) && o.Text.Contains("−30%"),
            string.Join(" || ", other.Pairs.Select(p => $"{p.Name}: {p.Text.Replace("\n", " / ")}")));
        var same = Of(Versus(foes, 1.05));
        Program.Check("выбрана ходовая — объяснено и это, причину не выдумываем",
            same.Pairs is [var s, var n] && s.Text.Contains("55") && Has(s.Text, "spells.aiHeld") && !Has(s.Text, "spells.guessCc")
            && n.Name.StartsWith(Loc.T("spells.aiNext")),
            string.Join(" || ", same.Pairs.Select(p => $"{p.Name}: {p.Text.Replace("\n", " / ")}")));
        // По частоте впереди ещё ходовая (25·1,08⁵ против 55·0,92⁵ — почти поровну), перевешивает винрейт.
        var byWr = Of(Versus(foes, 1.07, wr: 53));
        Program.Check("винрейт назван, только когда выбор решил он",
            byWr.Pairs[0].Text is var t && Has(t, "spells.aiWr") && !Has(t, "spells.aiWon"), byWr.Pairs[0].Text.Replace("\n", " / "));
    }

    public static void InWindow(Window w, OverlayWindow.RuneOptionVm rune)
    {
        var screen = SystemParameters.FullPrimaryScreenHeight;
        Program.Check("у рун — чей совет, как устроен и предупреждение",
            rune.AiTip is { What: "Runes" } r && r.About == Loc.T("aiTip.runes") && r.Warn == Loc.T("aiTip.warn"), "");
        var row = ((ItemsControl)w.FindName("BuildList")).ItemsSource.Cast<OverlayWindow.BuildRowVm>().ToList();
        Program.Check("у предметов — то же, но только у строки подбора",
            row[^1].AiTip is { What: "Items" } && row.Take(row.Count - 1).All(x => x.AiTip is null), $"строк {row.Count}");
        var size = Show(Card(w, "RuneGrid", d => d is OverlayWindow.RuneOptionVm { IsAi: true }), "tip-runes.png");
        Program.Check("подсказка рун помещается на экран", size.Height > 0 && size.Height <= screen + 20, $"{size.Width:0}×{size.Height:0} из {screen:0}");
        Show(Card(w, "BuildList", d => d is OverlayWindow.BuildRowVm { AiTip: not null }), "tip-items.png");

        var card = ((StackPanel)w.FindName("SpellPairs")).Children.Cast<Border>().Last();
        var tip = Show(card, "tip-spells.png");
        Program.Check("у пары заклинаний знак вопроса и подсказка с двумя парами",
            card.ToolTip is ToolTip { Content: OverlayWindow.SpellTipVm { Pairs.Count: 2, AiTip.What: "Summoner Spells" } }
            && Texts(card).Contains("?") && tip.Height > 0, $"{tip.Width:0}×{tip.Height:0}");
        var others = ((StackPanel)w.FindName("SpellPairs")).Children.Cast<Border>().First();
        Program.Check("карточки заклинаний одной высоты, последняя не обрезана",
            Math.Abs(card.ActualHeight - others.ActualHeight) < 1
            && card.TranslatePoint(new System.Windows.Point(card.ActualWidth, 0), (UIElement)w.FindName("SpellPairs")).X
               <= ((FrameworkElement)w.FindName("SpellPairs")).ActualWidth + 1,
            $"{card.ActualHeight:0} и {others.ActualHeight:0}");
    }

    private static Border? Card(Window w, string list, Func<object?, bool> fits)
    {
        Border? found = null;
        void Walk(DependencyObject d)
        {
            if (d is Border { ToolTip: ToolTip } b && fits(b.DataContext)) found ??= b;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i));
        }
        Walk((DependencyObject)w.FindName(list));
        return found;
    }

    private static List<string> Texts(DependencyObject d)
    {
        var all = new List<string>();
        void Walk(DependencyObject x)
        {
            if (x is TextBlock t) all.Add(t.Text);
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(x); i++) Walk(VisualTreeHelper.GetChild(x, i));
        }
        Walk(d);
        return all;
    }

    /// Разложить подсказку, не открывая её, и снять, если просили.
    private static System.Windows.Size Show(Border? card, string file)
    {
        if (card?.ToolTip is not ToolTip tip) return default;
        tip.DataContext = card.DataContext;
        if (System.Windows.Application.Current.TryFindResource(typeof(ToolTip)) is Style st) tip.Style = st;
        tip.ApplyTemplate();
        tip.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        tip.Arrange(new Rect(tip.DesiredSize));
        tip.UpdateLayout();
        // Привязки подсказки вне окна доезжают не сразу.
        tip.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        tip.InvalidateMeasure();
        tip.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        tip.Arrange(new Rect(tip.DesiredSize));
        tip.UpdateLayout();
        if (Snaps.Length == 0) return tip.DesiredSize;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(tip.ActualWidth * 2), (int)Math.Ceiling(tip.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
        bmp.Render(tip);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        Directory.CreateDirectory(Snaps);
        using var fs = File.Create(Path.Combine(Snaps, file));
        enc.Save(fs);
        return tip.DesiredSize;
    }
}
