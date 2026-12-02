using System.Windows;

namespace Counterplay;

// Донаты на экране ожидания: в одном ряду кнопка «Угости нас кофе» (Ko-fi,
// главная, красная) и кнопка «Patreon» (подписка, нейтральная).
//
// Донаты — только просьба: все функции бесплатны, донатеру ничего не
// открывается. Блок живёт лишь на экране ожидания, в драфте и в игре его нет.
// Ko-fi — разово: 0% с разовых донатов, платят картой или PayPal без
// регистрации. Patreon — каждый месяц: разовых донатов у него нет, зато его
// знают все и карту он принимает сам. Выбор — журнал 2026-12-01-donations.
public partial class OverlayWindow
{
    public const string DonateUrl = "https://ko-fi.com/counterplay";
    public const string PatreonUrl = "https://www.patreon.com/cw/Counterplay";

    /// Чем открыть адрес в браузере. Дымовая проверка подменяет, чтобы нажать
    /// кнопку и не открыть настоящий браузер.
    internal static Action<string> OpenUrl = DefaultOpenUrl;

    private static void DefaultOpenUrl(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url)
            {
                UseShellExecute = true
            });
        }
        catch { /* нет браузера/URL битый — молча игнорируем */ }
    }

    private void Donate_Click(object sender, RoutedEventArgs e)
    {
        Log.Write("донат: открыта страница поддержки");
        OpenUrl(DonateUrl);
    }

    private void Patreon_Click(object sender, RoutedEventArgs e)
    {
        Log.Write("донат: открыт Patreon");
        OpenUrl(PatreonUrl);
    }
}
