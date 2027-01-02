using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using Counterplay;

namespace Counterplay.Tests;

// Вкладка «Клиент Лиги»: каждая кнопка меняет условный клиент, а окно «Свои руны»
// видит это тем же путём, что и настоящий.
internal static partial class Program
{
    private static void LeagueClient(Window panel, OverlayWindow overlay, string? snap)
    {
        void Hit(string text)
        {
            Click(Descendants(panel).OfType<Button>().First(b => b.Content as string == text));
            for (var i = 0; i < 3; i++) Pump();
        }
        var lcu = TestMode.Lcu;
        lcu.DelayMs = 0;
        overlay.ShowLoadoutWindow = ShowHidden;
        LoadoutAsk.InDraft = () => false;
        var asked = new List<string>();
        LoadoutAsk.Choose = (_, _, text, _) => { asked.Add(text); return 0; };
        LoadoutAsk.Sure = (_, _, _) => true;
        overlay.ConnectLoadouts(lcu.Http(), CancellationToken.None);

        Hit("Клиент Лиги");
        var says = Get<TextBlock>(panel, "_clientSays")!;
        Check("вкладка открыта, видно, что лежит в слотах", says.IsVisible && says.Text.Contains("Shen - Top*"), says.Text);
        if (snap is { Length: > 0 }) Snap(panel, snap, "panel-client.png");
        var o = overlay.OpenOwnRunes();
        for (var i = 0; i < 4; i++) Pump();
        string Slots() => $"{o.Board.Slots.Length}: {string.Join(",", o.Board.Slots.Select(p => p?.Name ?? "—"))}";

        Hit("5");
        Check("слотов стало пять", o.Board.Slots.Length == 5, Slots());
        Hit("2");
        Check("слотов стало два", o.Board.Slots.Length == 2, Slots());
        Hit("Нет клиента");
        Check("клиент пропал", !o.Board.Online, Slots());
        Hit("Отвечает");
        Check("и вернулся", o.Board.Online && o.Board.Slots.Length == 2, Slots());
        Hit("Отказывает");
        Check("отказывает", lcu.Now == SandboxLcu.Mood.Refuses && o.Board.Online, Slots());
        Hit("Отвечает");

        Hit($"Запас до {Loadouts.MaxReserve}");
        Check("запас полон", o.Board.ReserveFull && Loadouts.Reserve.Count == 50, $"{Loadouts.Reserve.Count}");
        Hit("Очистить запас");
        Check("запас пуст", Loadouts.Reserve.Count == 0, $"{Loadouts.Reserve.Count}");

        var home = Slots();
        Hit("Сменить аккаунт");
        Check("другой аккаунт — слоты пустые", Slots() == "2: —,—", Slots());
        Hit("Сменить аккаунт");
        Check("третий — свои страницы", Slots() == "2: Чужая 1,Чужая 2", Slots());
        Hit("Сменить аккаунт");
        Check("вернулись — прежние страницы на месте", Slots() == home, $"{Slots()}, было {home}");

        var was = says.Text;
        var key = o.Board.Slots[0]!.Perks[0];
        Hit("Изменить в клиенте");
        o.Close();
        o = overlay.OpenOwnRunes();
        for (var i = 0; i < 4; i++) Pump();
        Check("страницу поменяли в клиенте — окно видит", o.Board.Slots[0]!.Perks[0] != key, $"{key} → {o.Board.Slots[0]!.Perks[0]}");
        Hit("До игры 0:30");
        Check("отсчёт до игры пошёл", DraftClock.Left() is > 25 and <= 30, $"{DraftClock.Left()}");
        DraftClock.Stop();
        o.Close();
        Pump();
        MovedRunesWindow? News() => System.Windows.Application.Current.Windows.OfType<MovedRunesWindow>().FirstOrDefault(x => x.IsVisible);
        foreach (var (button, sign) in new[] { ("Уведомление: аккаунт", Loc.T("own.newsFrom", "Main")), ("Уведомление: обновление", Loc.T("own.newsOld")) })
        {
            Hit(button);
            for (var i = 0; i < 5; i++) Pump();
            Check($"«{button}» показывает окно", News() is { } n && Descendants(n).OfType<TextBlock>().Any(t => t.Text == sign), News() is null ? "окна нет" : "окно есть");
            if (News() is { } shown && snap is { Length: > 0 }) Snap(shown, snap, $"news-{(button.EndsWith("ние") ? "update" : "account")}.png");
            News()?.Close();
            Pump();
        }
        asked.Clear();
        Hit("С другого компьютера");
        for (var i = 0; i < 5; i++) Pump();
        Check("пришло с другого компьютера — спросили и сложили", asked.Count >= 1 && Loadouts.Reserve.Any(p => p.Name == "С ноутбука 1") && !Loadouts.HasIncoming,
              $"вопросов {asked.Count}, в запасе {Loadouts.Reserve.Count}");
        Hit("Очистить запас");
        Hit("3");
        Hit("Предметы и руны (Counterplay AI)");
    }
}
