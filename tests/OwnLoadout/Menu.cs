using System.Windows;
using System.Windows.Controls;
using Counterplay;
using Button = System.Windows.Controls.Button;

namespace Counterplay.Tests;

// Те же окна вне драфта: кнопки в пулах и в настройках, предметы любого чемпиона.
internal static partial class Program
{
    private const int Ahri = 103;

    private static void Menu(OverlayWindow w, string? shots, Func<Loadouts.ItemPage?> sent)
    {
        Console.WriteLine("из пулов и настроек:");
        AppSettings.Current.PoolFirstTipShown = true;   // подсказка первого раза закрыла бы кнопки
        var pools = new PoolSettingsWindow(() => { }, w.Engine);
        ShowHidden(pools); Wait(0.5);
        Snap(pools, shots, "7-pools.png");
        Check("в пулах по одной кнопке", Btn(pools, "own.runes").Count == 1 && Btn(pools, "own.items").Count == 1);
        var items = Btn(pools, "own.items")[0];
        var right = items.TranslatePoint(new System.Windows.Point(items.ActualWidth, items.ActualHeight), pools);
        Check("и обе в левой, личной половине", right.X < pools.ActualWidth / 2 && right.Y < pools.ActualHeight / 2 + 60, right);

        Click(Btn(pools, "own.runes")[0]); Wait(0.5);
        var runes = Open<OwnRunesWindow>();
        Check("«Свои руны» открылись поверх пулов", runes?.Owner == pools);
        Click(Btn(pools, "own.runes")[0]);
        Check("повторное нажатие закрывает", runes?.IsVisible == false);
        Click(Btn(pools, "own.runes")[0]); Wait(0.5);
        runes = Open<OwnRunesWindow>();
        w.HideRunes(); Wait(0.2);
        Check("конец драфта их не закрывает", runes?.IsVisible == true);
        ShowRunes(w, Shen); Wait(0.5);

        Click(items); Wait(0.5);
        var pick = Open<ChampionPickerWindow>()!;
        Check("«Свои предметы» спрашивают чемпиона, у кого страницы есть — первые",
              pick.Owner == pools && ByText(pick, Loc.T("own.withPages")).Any()
              && ByText(pick, DataDragon.Name(Shen)).Count() == 2 && ByText(pick, DataDragon.Name(Ahri)).Count() == 1);
        Snap(pick, shots, "7-pick.png");
        pick.Result = Ahri; pick.Close(); Wait(1.2);
        var page = Open<ItemPagesWindow>()!;
        Check("открылась страница чемпиона не из драфта, уже заполненная", page.Champ == Ahri && page.Owner == pools
              && page.Page.Sections.Take(2).All(x => x.Items.Count > 0), page.Page.Print());
        var names = page.Page.Print().Split('|').Skip(1).ToList();
        Questions(1, page.NewPage);
        Check("«+ Новая» у чемпиона не из драфта — тоже с его набором", page.Page.Print().Split('|').Skip(1).SequenceEqual(names), page.Page.Print());
        var draft = w.OpenItemPages()!;
        Check("страница из драфта — другим окном", draft != page && draft.Champ == Shen);
        Press(ByText(draft, Loc.T("own.export")).First()); Wait(0.3);
        var export = (Border)w.FindName("OwnItemsExport");
        Check("она в клиенте — кнопка зелёная", export.BorderBrush == Green);
        Press(ByText(page, Loc.T("own.export")).First()); Wait(0.3);
        Check("выгрузили страницу другого чемпиона — у Шена набор свой, на панели по-прежнему зелёная",
              sent()?.Champ == Ahri && export.BorderBrush == Green);
        Check("того же чемпиона второй раз не открывает",
              w.OpenItemPagesAsync(Shen, pools).GetAwaiter().GetResult() == draft && w.OpenItemPages() == draft);
        draft.Close();
        ShowRunes(w, Braum); Wait(0.4);
        Check("другой чемпион в драфте чужую страницу не закрывает", page.IsVisible);
        pools.Close(); Wait(0.3);
        Check("закрыли пулы — закрылись и их окна", Open<ItemPagesWindow>() is null && Open<OwnRunesWindow>() is null);
        ShowRunes(w, Shen); Wait(0.4);

        var settings = new SettingsWindow();
        ShowHidden(settings); Wait(0.5);
        var set = Btn(settings, "own.items");
        Check("в настройках тоже по одной кнопке", set.Count == 1 && Btn(settings, "own.runes").Count == 1);
        double Y(string key) => ((FrameworkElement)ByText(settings, Loc.T(key)).First()).TranslatePoint(default, settings).Y;
        Check("под языком, над панелью профиля", Y("settings.language") < Y("own.section") && Y("own.section") < Y("settings.ready"));
        Click(Btn(settings, "own.runes")[0]); Wait(0.5);
        Check("окно поверх настроек", Open<OwnRunesWindow>()?.Owner == settings);
        set[0].BringIntoView(); Wait(0.3);
        Snap(settings, shots, "7-settings.png");
        settings.Close(); Wait(0.2);
    }

    private static List<Button> Btn(DependencyObject o, string key) =>
        [.. All<Button>(o).Where(b => b.Content as string == Loc.T(key)
            || All<TextBlock>(b).Any(t => t.Text == Loc.T(key)))];

    private static void Click(Button b)
    {
        b.Dispatcher.Invoke(() => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        Pump();
    }

    private static T? Open<T>() where T : Window =>
        System.Windows.Application.Current.Windows.OfType<T>().FirstOrDefault(x => x.IsVisible);
}
