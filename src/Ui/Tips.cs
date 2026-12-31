using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;

namespace Counterplay;

/// <summary>
/// Описание предмета и руны при наведении — тот же вид, что в строках сборок
/// (BuildRowTemplates.xaml): картинка, название, цена, характеристики со
/// значками. Рамку и фон даёт общий стиль подсказок (Theme.xaml).
///
/// Содержимое строится при первом показе: в окне предметов плиток сотни.
/// </summary>
internal static class Tips
{
    public static void Item(FrameworkElement el, int id) => Attach(el, () => ItemBody(id));

    public static void Rune(FrameworkElement el, int id) =>
        Attach(el, () => Body(RuneIcons.Cached(id), RuneIcons.NameOf(id), 0, Plain(RuneIcons.DescOf(id))));

    private static void Attach(FrameworkElement el, Func<UIElement> body)
    {
        var tip = new System.Windows.Controls.ToolTip { Tag = body };
        el.ToolTip = tip;
        el.ToolTipOpening += (_, _) => Fill(tip);
        ToolTipService.SetInitialShowDelay(el, 300);
        ToolTipService.SetShowDuration(el, 30000);
    }

    /// Построить содержимое подсказки, если его ещё нет.
    internal static object? Fill(System.Windows.Controls.ToolTip tip) => tip.Content ??= (tip.Tag as Func<UIElement>)?.Invoke();

    private static UIElement ItemBody(int id)
    {
        TextBlock? desc = null;
        if (ItemIcons.DescPartsOf(id) is { Count: > 0 } parts)
        {
            desc = Text("", 10, LoadoutUi.Muted);
            InlineText.SetParts(desc, parts);
        }
        return Body(ItemIcons.Cached(id), ItemIcons.NameOf(id), ItemIcons.CostOf(id), desc);
    }

    private static TextBlock? Plain(string desc) => desc.Length == 0 ? null : Text(desc, 10, LoadoutUi.Muted);

    private static TextBlock Text(string s, double size, System.Windows.Media.Brush brush, bool bold = false) => new()
    {
        Text = s, FontSize = size, Foreground = brush, TextWrapping = TextWrapping.Wrap, LineHeight = bold ? double.NaN : 15,
        FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
    };

    private static StackPanel Body(ImageSource? icon, string name, int cost, TextBlock? desc)
    {
        var head = new DockPanel();
        var pic = new Image { Source = icon, Width = 30, Height = 30, VerticalAlignment = VerticalAlignment.Top };
        RenderOptions.SetBitmapScalingMode(pic, BitmapScalingMode.HighQuality);
        head.Children.Add(pic);
        if (cost > 0)
        {
            var price = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            price.Children.Add(new Ellipse
            { Width = 10, Height = 10, Fill = LoadoutUi.GoldText, Stroke = LoadoutUi.Bronze, VerticalAlignment = VerticalAlignment.Center });
            var sum = Text(cost.ToString(), 10, LoadoutUi.GoldText, bold: true);
            sum.Margin = new Thickness(4, 0, 0, 0);
            price.Children.Add(sum);
            DockPanel.SetDock(price, Dock.Right);
            head.Children.Add(price);
        }
        var title = Text(name, 11, LoadoutUi.GoldText, bold: true);
        title.Margin = new Thickness(8, 1, 8, 0);
        title.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(title);

        var p = new StackPanel { MaxWidth = 300, HorizontalAlignment = HorizontalAlignment.Left };
        p.Children.Add(head);
        if (desc is null) return p;
        p.Children.Add(new Border { Height = 1, Background = LoadoutUi.Edge, Opacity = 0.5, Margin = new Thickness(0, 7, 0, 0) });
        desc.Margin = new Thickness(0, 6, 0, 0);
        p.Children.Add(desc);
        return p;
    }
}
