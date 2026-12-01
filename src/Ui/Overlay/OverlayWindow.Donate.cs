using System.Windows;

namespace Counterplay;

// Кнопка «Поддержать Counterplay» на экране ожидания.
//
// Донаты — только просьба: все функции бесплатны, донатеру ничего не
// открывается. Кнопка живёт лишь на экране ожидания, в драфте и в игре её нет.
// Сервис — Ko-fi: 0% с разовых донатов, платят картой или PayPal без
// регистрации (выбор по географии игроков — журнал 2026-12-01-donations).
public partial class OverlayWindow
{
    public const string DonateUrl = "https://ko-fi.com/counterplay";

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
}
