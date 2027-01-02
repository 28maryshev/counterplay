using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;

namespace Counterplay;

// Панель песочницы — условный клиент Лиги (SandboxLcu): что он отвечает, сколько
// даёт слотов, какой в нём аккаунт. Всё, что с настоящим клиентом бывает раз в
// месяц, здесь — одной кнопкой. Страницы и запас песочницы лежат в её папке,
// настоящие не трогаются. Живёт в нижней карточке (TestPanel.Layout.cs → BottomCard).
sealed partial class TestPanel
{
    private readonly TextBlock _clientSays = new()
    { Foreground = DimFg, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };

    // Аккаунты по кругу: свой, пустой, с чужими страницами.
    private int _clientAccount;
    private string? _homeAccount;

    private static SandboxLcu Lcu => TestMode.Lcu;

    private UIElement ClientBody()
    {
        var body = new StackPanel();
        WrapPanel Row(string caption)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 5) };
            var c = Caption(caption, 11.5);
            c.Width = 62;
            row.Children.Add(c);
            body.Children.Add(row);
            return row;
        }
        Button Add(WrapPanel row, string text, string tip, Action act)
        {
            var b = StyleButton(new Button(), text, tip, BtnKind.Plain);
            b.Padding = new Thickness(7, 2, 7, 2);
            b.Margin = new Thickness(0, 0, 4, 2);
            b.Click += (_, _) => { act(); ShowClient(); };
            row.Children.Add(b);
            return b;
        }
        // Кнопки, из которых включена одна.
        void Choice<T>(WrapPanel row, T now, Action<T> set, params (T Value, string Text, string Tip)[] all)
        {
            var made = new List<(T, Button)>();
            void Light(T v) { foreach (var (x, b) in made) Mark(b, Equals(x, v), BtnKind.Plain); }
            foreach (var (v, text, tip) in all) made.Add((v, Add(row, text, tip, () => { set(v); Light(v); })));
            Light(now);
        }

        Choice(Row("Ответ"), Lcu.Now, SetMood,
            (SandboxLcu.Mood.Fine, "Отвечает", "Клиент всё принимает"),
            (SandboxLcu.Mood.Refuses, "Отказывает", "Читать даёт, на любую запись — отказ"),
            (SandboxLcu.Mood.Silent, "Молчит", "Не отвечает вовсе — программа ждёт три секунды и говорит об этом"),
            (SandboxLcu.Mood.Off, "Нет клиента", "Клиент закрыт. «Отвечает» — запустился снова"));
        var slots = Row("Слотов");
        Choice(slots, Lcu.Owned, n => { Lcu.Give(n); Reconnect(); }, (2, "2", "Как на новом аккаунте"), (3, "3", "Обычный аккаунт"), (5, "5", "Докупил страницы"));
        Add(slots, $"Запас до {Loadouts.MaxReserve}", "Заполнить запас рун: «Применить руны» попросит освободить место", FillReserve);
        Add(slots, "Очистить запас", "Убрать все страницы запаса песочницы", () => Loadouts.SetReserve([]));
        var life = Row("Случай");
        Add(life, "Сменить аккаунт", "По кругу: пустые слоты, чужие страницы, снова свой. В слотах — только его страницы, основные прочих — в запасе", NextAccount);
        Add(life, "Уведомление: аккаунт", "Вошёл в другой аккаунт, и в запас добавились страницы прежнего: окно «Руны с других аккаунтов»", NewsAccount);
        Add(life, "Уведомление: обновление", "Первый запуск после обновления со старым файлом: повторы сложены, прежнее расположение — в запасе. Запас песочницы заменяется", NewsUpdate);
        Add(life, "С другого компьютера", "Пришли руны и предметы, собранные отдельно, — программа спросит, что оставить", FromComputer);
        Add(life, "Изменить в клиенте", "Игрок сам поменял ключевую руну включённой страницы: зелёное должно погаснуть", () => Lcu.EditCurrent(NextKeystone()));
        Add(life, "До игры 0:30", "Финализация: отсчёт в шапке окон рун и предметов", () => DraftClock.Set(new DraftTimer("FINALIZATION", 30000, 30000, false)));
        body.Children.Add(_clientSays);

        void Changed() => Dispatcher.InvokeAsync(ShowClient);
        Lcu.RunesChanged += Changed;
        Closed += (_, _) =>
        {
            Lcu.RunesChanged -= Changed;
            Lcu.Now = SandboxLcu.Mood.Fine;
            DraftClock.Stop();
        };
        ShowClient();
        return new ScrollViewer
        {
            Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    /// Что сейчас лежит в условном клиенте; включённая страница — со звёздочкой.
    private void ShowClient() => _clientSays.Text =
        $"В слотах: {(Lcu.Names is { Length: > 0 } n ? n : "пусто")}\nВ магазине: {(Lcu.Sets is { Count: > 0 } s ? string.Join(", ", s) : "пусто")}";

    private void SetMood(SandboxLcu.Mood mood)
    {
        Lcu.Now = mood;
        Reconnect();
    }

    /// Клиент закрылся или запустился — окну говорим так же, как настоящая программа.
    private void Reconnect() =>
        _overlay.ConnectLoadouts(Lcu.Now == SandboxLcu.Mood.Off ? null : Lcu.Http(), CancellationToken.None);

    private static void FillReserve()
    {
        var pages = Loadouts.Reserve.ToList();
        for (var i = pages.Count; i < Loadouts.MaxReserve; i++)
            pages.Add(Loadouts.SavedRunes.From($"Запас {i + 1}", SandboxLcu.Mage with { Shards = [5008, 5008, 5001 + i] }));
        Loadouts.SetReserve(pages);
    }

    private int _keystone;
    private int NextKeystone() => new[] { 8439, 8465, 8437 }[_keystone++ % 3];

    private void NextAccount()
    {
        _homeAccount ??= PoolStore.AccountPuuid;
        _clientAccount = (_clientAccount + 1) % 3;
        var id = _clientAccount == 0 ? _homeAccount : $"test-account-runes-{_clientAccount}";
        (string, RunePage)[] pages = _clientAccount == 2
            ? [("Чужая 1", SandboxLcu.Tank with { Perks = [8465, 8446, 8429, 8451] }), ("Чужая 2", SandboxLcu.Mage with { Perks = [8128, 8126, 8140, 8135] })] : [];
        Lcu.Enter(_clientAccount == 0 ? SandboxLcu.Home : id!, pages);
        PoolStore.SetAccount(id, "TEST");
        LoadoutSync.Forget();   // «Потом» прошлой проверки не в счёт
        _overlay.RefreshPoolMode();
        _overlay.FollowAccount();
    }

    private void NewsAccount()
    {
        Loadouts.ForgetTold();
        NextAccount();
        ShowNews();
    }

    /// Такой файл оставляла 1.5.0 после отказов «Max pages reached».
    private void NewsUpdate()
    {
        static Loadouts.SavedRunes Page(string name, RunePage p) { var r = Loadouts.SavedRunes.From(name, p); r.Account = null; return r; }
        var support = SandboxLcu.Tank with { Perks = [8465, 8446, 8429, 8451] };
        var old = new Loadouts.Store
        {
            Lineage = "sandbox-old",
            Runes = [Page("Hwei ADC", SandboxLcu.Mage with { Perks = [8128, 8126, 8140, 8135] }), Page("Shen - Top", SandboxLcu.Tank),
                     Page("Shen - Top", SandboxLcu.Tank), Page("Ahri - Mid", SandboxLcu.Mage), Page("Ahri - Mid", SandboxLcu.Mage)],
            Slots = [Page("Shen - Top", SandboxLcu.Tank), Page("Taric", support), Page("Jinx", SandboxLcu.Mage with { Perks = [8112, 8139, 8140, 8135] })],
            SlotsRev = "old", SlotsAt = Loadouts.Now(),
        };
        System.IO.File.WriteAllText(System.IO.Path.Combine(Loadouts.Dir, "loadouts.json"), JsonSerializer.Serialize(old));
        Loadouts.ForgetClient();
        Loadouts.Reload();
        ShowNews();
    }

    /// Драфт песочницы идёт всегда, поэтому показываем и посреди него.
    private async void ShowNews()
    {
        foreach (var w in LoadoutWindows.Open.ToList()) w.Close();
        var board = new SlotBoard(() => _overlay.Slots);
        await board.ReadAsync();
        _overlay.ShowMoved(board, anyway: true);
    }

    private void FromComputer()
    {
        var there = new Loadouts.Store
        {
            Lineage = "sandbox-" + Guid.NewGuid().ToString("N"),
            Runes = [Loadouts.SavedRunes.From("С ноутбука 1", SandboxLcu.Tank with { Perks = [8439, 8446, 8429, 8451] }),
                     Loadouts.SavedRunes.From("С ноутбука 2", SandboxLcu.Mage with { Perks = [8128, 8126, 8140, 8135] })],
            Items = [new Loadouts.ItemPage { Champ = 98, Name = "С ноутбука", Sections = [new() { Name = "Кор", Items = [new() { Id = 3068 }] }] }],
        };
        Loadouts.Hold(JsonSerializer.Serialize(there));
        LoadoutSync.Forget();
        _overlay.FollowAccount();
    }
}
