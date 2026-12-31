using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace Counterplay;

/// <summary>
/// «Свои руны» и «Свои предметы» вне драфта: две кнопки в окне пулов и в
/// настройках (владелец, 31.12). Открывают те же окна, что нижний блок драфта;
/// у предметов сперва выбирают чемпиона — страницы у каждого свои.
/// </summary>
internal static class LoadoutMenu
{
    /// Две кнопки в ряд. Окна открываются поверх <paramref name="host"/>, а
    /// кнопку даёт он же (в пулах и настройках — общий вид <see cref="PoolUi.Btn"/>).
    public static StackPanel Row(Window host, Func<string, Button> make)
    {
        var runes = make(Loc.T("own.runes"));
        runes.Click += (_, _) => { if (!CloseOwned<OwnRunesWindow>(host)) Overlay?.OpenOwnRunes(host); };
        var items = make(Loc.T("own.items"));
        items.Margin = new Thickness(8, 0, 0, 0);
        items.Click += (_, _) =>
        {
            if (!CloseOwned<ChampionPickerWindow>(host) && !CloseOwned<ItemPagesWindow>(host)) PickChampion(host);
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        row.Children.Add(runes);
        row.Children.Add(items);
        return row;
    }

    /// Повторное нажатие закрывает то, что открыло первое.
    private static bool CloseOwned<T>(Window host) where T : Window
    {
        if (host.OwnedWindows.OfType<T>().FirstOrDefault(w => w.IsVisible) is not { } open) return false;
        open.Close();
        return true;
    }

    private static OverlayWindow? Overlay =>
        System.Windows.Application.Current?.Windows.OfType<OverlayWindow>().FirstOrDefault();

    /// Чемпионы, у которых страницы уже есть, — первыми: чаще идут править их.
    internal static ChampionPickerWindow? PickChampion(Window host)
    {
        if (Overlay is not { } overlay) return null;
        var ids = DataDragon.GetAllIconUrls().Keys.GroupBy(DataDragon.Name)
            .Where(g => !string.IsNullOrEmpty(g.Key)).ToDictionary(g => g.Key, g => g.First());
        var picker = new ChampionPickerWindow([.. ids.Keys.Order(StringComparer.CurrentCulture)], ids, [],
            overlay.Engine, first: Loadouts.ItemChampions, firstTitle: Loc.T("own.withPages")) { Owner = host };
        picker.Closed += async (_, _) =>
        {
            if (picker.Result == 0) return;
            try { await overlay.OpenItemPagesAsync(picker.Result, host); }
            catch (Exception ex) { Log.Write($"страницы предметов не открылись: {ex.Message}"); }
        };
        overlay.ShowLoadoutWindow(picker);
        return picker;
    }
}
