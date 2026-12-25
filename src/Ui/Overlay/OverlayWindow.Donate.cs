using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace Counterplay;

// Донаты на экране ожидания: в одном ряду кнопка «Угости нас кофе»
// (Donatello, главная, красная) и кнопка «Patreon» (подписка, нейтральная).
// Между ними может стоять Ko-fi — сейчас выключена, см. KofiShown.
//
// Донаты — только просьба: все функции бесплатны, донатеру ничего не
// открывается. Блок живёт лишь на экране ожидания, в драфте и в игре его нет.
// Donatello — разово, от €5: карты Visa и Mastercard стран ЕС и криптовалюта
// (так на 25.12.2026; откроются карты других стран — поправить подсказку
// ready.donateTip). Patreon — каждый месяц: разовых донатов у него нет, зато его
// знают все и карту он принимает сам. Выбор — журнал 2026-12-01-donations.
//
// Над кнопками — полоса сбора на цель из админки сайта (DonateGoal): заголовок,
// «$42 из $250», заливка. Спрашиваем при запуске и раз в полчаса, как
// сообщения на плашке.
public partial class OverlayWindow
{
    public const string DonateUrl = "https://donatello.to/CounterPlay";
    public const string KofiUrl = "https://ko-fi.com/counterplay";
    public const string PatreonUrl = "https://www.patreon.com/cw/Counterplay";

    /// Показывать ли кнопку Ko-fi рядом с Donatello. Вернуть её — поставить
    /// true: кнопка, адрес, подсказка на 15 языках и проверка уже на месте.
    internal static readonly bool KofiShown = false;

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

    private void Kofi_Click(object sender, RoutedEventArgs e)
    {
        Log.Write("донат: открыт Ko-fi");
        OpenUrl(KofiUrl);
    }

    private void Patreon_Click(object sender, RoutedEventArgs e)
    {
        Log.Write("донат: открыт Patreon");
        OpenUrl(PatreonUrl);
    }

    // ── Полоса сбора ─────────────────────────────────────────────────────

    private DispatcherTimer? _donateGoalTimer;

    // Сколько заливки видно хотя бы при одном донате: тоньше полоска не
    // читается, и первый донат выглядел бы как ноль.
    private const double DonateMinShare = 0.03;

    private static readonly Brush DonateAmountBrush = new SolidColorBrush(Color.FromRgb(0xF3, 0xDA, 0xD6));

    private static readonly Brush DonateFillGold = new SolidColorBrush(Color.FromRgb(0xC8, 0xA2, 0x4C));

    private Brush? _donateFillNormal;

    private void StartDonateGoalWatch()
    {
        KofiBtn.Visibility = KofiShown ? Visibility.Visible : Visibility.Collapsed;

        DonateGoal.LoadCached();   // полоса на месте ещё до ответа сети
        ApplyDonateGoal();
        _ = RefreshDonateGoalAsync();

        _donateGoalTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        _donateGoalTimer.Tick += async (_, _) => await RefreshDonateGoalAsync();
        _donateGoalTimer.Start();
    }

    private async Task RefreshDonateGoalAsync()
    {
        if (await DonateGoal.RefreshAsync()) await Dispatcher.InvokeAsync(ApplyDonateGoal);
    }

    /// Рисует полосу по текущей цели; цели нет — прячет её и возвращает
    /// обычную подпись. Зовётся и при смене языка: заголовок приходит на всех.
    public void ApplyDonateGoal()
    {
        var g = DonateGoal.Current();
        if (g is null)
        {
            DonateGoalBox.Visibility = Visibility.Collapsed;
            DonateNoteText.Visibility = Visibility.Collapsed;
            DonateWhyText.Visibility = Visibility.Visible;
            return;
        }

        DonateGoalTitle.Text = g.Title;
        DonateGoalAmount.Text = g.Reached
            ? Loc.T("ready.donateReached")
            : Loc.T("ready.donateRaised",
                DonateGoal.Money(g.Raised, g.Currency, floor: true),
                DonateGoal.Money(g.Target, g.Currency));

        var share = g.Raised > 0 ? Math.Max(g.Share, DonateMinShare) : 0;
        // Доля — звёздными колонками: ширина колонки сайдбара бывает разной.
        DonateGoalFillCol.Width = new GridLength(share, GridUnitType.Star);
        DonateGoalRestCol.Width = new GridLength(1 - share, GridUnitType.Star);
        _donateFillNormal ??= DonateGoalFill.Background;
        DonateGoalFill.Background = g.Reached ? DonateFillGold : _donateFillNormal;
        DonateGoalAmount.Foreground = g.Reached ? DonateFillGold : DonateAmountBrush;

        var note = string.IsNullOrWhiteSpace(g.Note) ? null : g.Note;
        DonateNoteText.Text = note ?? "";
        DonateNoteText.Visibility = note is null ? Visibility.Collapsed : Visibility.Visible;
        DonateWhyText.Visibility = note is null ? Visibility.Visible : Visibility.Collapsed;
        DonateGoalBox.Visibility = Visibility.Visible;
    }

}
