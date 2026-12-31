using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Counterplay;
using Button = System.Windows.Controls.Button;

namespace Counterplay.Tests;

// Кнопки окна настроек — общего вида программы, и подписи влезают на всех языках.
internal static partial class Program
{
    private static void SettingsButtons(string? shots)
    {
        Console.WriteLine("кнопки настроек:");
        var was = Loc.Current;
        // Пароль — в папке проверки: с ним в строке синхронизации две кнопки, а не одна.
        SyncPassword.Set("test");
        foreach (var lang in Loc.Languages.Select(l => l.Code))
        {
            Loc.SetLanguage(lang);
            var w = new SettingsWindow();
            ShowHidden(w); Wait(0.3);
            var all = All<Button>(w).ToList();
            var body = all.Where(b => b.Content as string != "✕").ToList();
            var alien = body.Where(b => b.Style != PoolUi.ButtonStyle && b.Style != PoolUi.GoldStyle).Select(b => b.Content).ToList();
            var gold = body.Where(b => b.Style == PoolUi.GoldStyle).Select(b => b.Content as string).ToList();
            // Правый край — внутри содержимого прокрутки: дальше кнопку срезало бы.
            var view = All<ScrollViewer>(w).First();
            var cut = body.Where(b => b.TranslatePoint(new System.Windows.Point(b.ActualWidth, 0), view).X > view.ViewportWidth - 10)
                          .Select(b => b.Content).ToList();
            Check($"{lang}: вид общий, золотая одна — «Применить»", body.Count >= 6 && alien.Count == 0
                  && gold.SequenceEqual([Loc.T("settings.apply")]), string.Join(", ", alien.Concat(gold)));
            Check($"{lang}: все кнопки помещаются", cut.Count == 0, string.Join(", ", cut));
            Snap(w, shots, $"8-settings-{lang}-top.png");
            view.ScrollToEnd(); Wait(0.1);
            Snap(w, shots, $"8-settings-{lang}-end.png");
            if (lang == "ru")
            {
                var apply = Btn(w, "settings.apply")[0];
                Check("без правок «Применить» погашена", !apply.IsEnabled && apply.Opacity < 1);
                Click(Btn(w, "settings.reset")[0]); Wait(0.2);
                apply = Btn(w, "settings.apply")[0];
                Check("после правки горит", apply.IsEnabled && apply.Opacity == 1);
                view = All<ScrollViewer>(w).First(); view.ScrollToEnd(); Wait(0.1);
                Snap(w, shots, "8-settings-ru-dirty.png");
            }
            w.Close(); Wait(0.05);
        }
        AppSettings.Current.PoolFirstTipShown = true;   // подсказка первого раза закрыла бы кнопки
        var pools = new PoolSettingsWindow(() => { });
        ShowHidden(pools); Wait(0.4);
        var sync = Btn(pools, "sync.now");
        Check("в пулах синхронизация того же вида, но ниже", sync.Count == 1 && sync[0].Style == PoolUi.ButtonStyle
              && sync[0].ActualHeight < 22, sync.FirstOrDefault()?.ActualHeight);
        Snap(pools, shots, "8-pools-sync.png");
        pools.Close();
        SyncPassword.Set(null);
        Loc.SetLanguage(was);
    }
}
