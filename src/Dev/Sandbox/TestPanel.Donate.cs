using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Counterplay;

// Панель песочницы — сбор донатов: своя цель для полосы над кнопками «Угости
// нас кофе» и «Patreon» на экране ожидания. Владелец 02.12: «чтобы я мог
// видеть как это выглядит прежде чем в релиз пускать».
//
// Живёт в нижней карточке панели, вторым видом рядом с разбором подбора рун
// (переключатель в заголовке, TestPanel.Layout.cs → BottomCard): отдельной
// карточке места нет — на экране высотой 760 она съедала разбор рун целиком.
//
// Галочка включена — окно показывает цель из полей, а не с сайта
// (DonateGoal.Frozen + Use); любая правка поля сразу перерисовывает полосу.
// Выключена или панель закрыта (и при переходе в боевой режим) — снова то,
// что на сайте: подставная цель не должна дожить до настоящей работы.
sealed partial class TestPanel
{
    private readonly CheckBox _donateOwn = new()
    {
        Content = "Своя цель",
        ToolTip = "Включено — полоса на экране ожидания берёт цель из этих полей, а не с сайта. "
                + "Выключено — снова цель из админки сайта (если её нет — полосы нет)",
    };

    // Заголовок и пояснение тянутся по ширине панели (NaN): с постоянной
    // шириной ряд вылезал за край наименьшего окна.
    private readonly TextBox _donateTitle  = DonateField("Сертификат подписи программы", double.NaN);
    private readonly TextBox _donateNote   = DonateField("Чтобы Windows не пугал при установке", double.NaN);
    private readonly TextBox _donateRaised = DonateField("60", 46);
    private readonly TextBox _donateTarget = DonateField("250", 46);

    private static TextBox DonateField(string text, double width) => new()
    {
        Text = text, Width = width, Padding = new Thickness(4, 2, 4, 2),
        Background = PlainBg, Foreground = PlainFg, BorderBrush = PlainBorder,
        CaretBrush = System.Windows.Media.Brushes.White,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// Тело вида «Сбор донатов» в нижней карточке.
    private UIElement DonateBody()
    {
        _donateOwn.Foreground = TextFg;
        _donateOwn.VerticalAlignment = VerticalAlignment.Center;
        _donateOwn.Margin = new Thickness(0, 0, 10, 0);
        _donateOwn.Checked   += (_, _) => ApplyDonate();
        _donateOwn.Unchecked += (_, _) => ApplyDonate();
        foreach (var f in new[] { _donateTitle, _donateNote, _donateRaised, _donateTarget })
            f.TextChanged += (_, _) => { if (_donateOwn.IsChecked == true) ApplyDonate(); };

        // Готовые суммы: пустая полоса, первый донат, половина, собрано, цели нет.
        Button Quick(string text, string tip, Action set)
        {
            var b = StyleButton(new Button(), text, tip, BtnKind.Plain);
            b.Padding = new Thickness(7, 2, 7, 2);
            b.Margin = new Thickness(0, 0, 4, 0);
            b.Click += (_, _) => { set(); _donateOwn.IsChecked = true; ApplyDonate(); };
            return b;
        }
        decimal Target() => ParseMoney(_donateTarget.Text) is > 0 and var t ? t : 250;
        string Num(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        var row1 = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        row1.Children.Add(_donateOwn);
        row1.Children.Add(Caption("$"));
        _donateRaised.Margin = new Thickness(3, 0, 6, 0);
        _donateRaised.ToolTip = "Сколько собрано";
        row1.Children.Add(_donateRaised);
        row1.Children.Add(Caption("из $"));
        _donateTarget.Margin = new Thickness(3, 0, 10, 0);
        _donateTarget.ToolTip = "Цель сбора";
        row1.Children.Add(_donateTarget);
        row1.Children.Add(Quick("0", "Пустая полоса — как в первый день сбора", () => _donateRaised.Text = "0"));
        row1.Children.Add(Quick("$3", "Первый донат: видно не меньше 3% заливки", () => _donateRaised.Text = "3"));
        row1.Children.Add(Quick("50%", "Половина цели", () => _donateRaised.Text = Num(Target() / 2)));
        row1.Children.Add(Quick("100%", "Цель достигнута: «Собрано — спасибо!» золотом",
            () => _donateRaised.Text = Num(Target())));
        row1.Children.Add(Quick("Нет цели", "Цели нет: полосы нет, кнопки как раньше",
            () => _donateTarget.Text = "0"));

        // Заголовок и пояснение — в два столбца по ширине панели.
        var row2 = new Grid { Margin = new Thickness(0, 7, 0, 0) };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star),
                                  GridLength.Auto, new GridLength(1, GridUnitType.Star) })
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        void Put(UIElement e, int col) { Grid.SetColumn(e, col); row2.Children.Add(e); }
        Put(Caption("Заголовок"), 0);
        _donateTitle.Margin = new Thickness(6, 0, 10, 0);
        _donateTitle.ToolTip = "Над полосой слева. Текст показывается как написан, на любом языке окна";
        Put(_donateTitle, 1);
        Put(Caption("Пояснение"), 2);
        _donateNote.Margin = new Thickness(6, 0, 0, 0);
        _donateNote.ToolTip = "Строка под кнопками. Пусто — обычная «Всегда бесплатно · $3 — на развитие Counterplay»";
        Put(_donateNote, 3);

        var hint = Caption("видно на экране «Лобби · Ready / пул»", 11);
        hint.Foreground = DimFg;
        hint.Margin = new Thickness(0, 6, 0, 0);

        var body = new StackPanel();
        body.Children.Add(row1);
        body.Children.Add(row2);
        body.Children.Add(hint);

        Closed += (_, _) => { if (_donateOwn.IsChecked == true) ResetDonate(); };
        return new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    private bool _donateTabSeen;

    /// Вкладку открыли. В первый раз «Своя цель» включается сама: человек
    /// пришёл посмотреть полосу, и пустое окно (цели на сайте ещё нет) выглядит
    /// так, будто ничего не сделано (владелец 03.12).
    private void DonateTabOpened()
    {
        if (_donateTabSeen) return;
        _donateTabSeen = true;
        if (_donateOwn.IsChecked != true) _donateOwn.IsChecked = true;
    }

    /// Цель из полей — в окно; галочка снята — вернуть цель с сайта.
    private void ApplyDonate()
    {
        if (_donateOwn.IsChecked != true) { ResetDonate(); return; }

        var title = _donateTitle.Text.Trim();
        var note = _donateNote.Text.Trim();
        // Текст один — кладём и в английский, и в русский: окно возьмёт его
        // на любом языке интерфейса (у настоящей цели — переводы из админки).
        var json = JsonSerializer.Serialize(new
        {
            goal = new
            {
                id = "sandbox",
                title = new { en = title, ru = title },
                note = note.Length == 0 ? null : new { en = note, ru = note },
                raised = ParseMoney(_donateRaised.Text) ?? 0,
                target = ParseMoney(_donateTarget.Text) ?? 0,
                currency = "USD",
            }
        });
        DonateGoal.Frozen = true;
        DonateGoal.Use(json);
        _overlay.ApplyDonateGoal();
    }

    /// Снова цель с сайта: сохранённый ответ сразу, свежий — когда ответит.
    private void ResetDonate()
    {
        DonateGoal.Frozen = false;
        DonateGoal.Use(null);
        DonateGoal.LoadCached();
        _overlay.ApplyDonateGoal();
        _ = RefreshSiteGoalAsync();
    }

    private async Task RefreshSiteGoalAsync()
    {
        if (await DonateGoal.RefreshAsync() && _donateOwn.IsChecked != true)
            _overlay.ApplyDonateGoal();
    }

    private static decimal? ParseMoney(string s) =>
        decimal.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var v)
        && v >= 0 ? v : null;
}
