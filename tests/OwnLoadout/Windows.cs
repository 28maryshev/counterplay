using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Counterplay;

namespace Counterplay.Tests;

// Панель драфта и окна «Быстрый выбор», «Свои руны», «Настроить».
internal static partial class Program
{
    private static readonly System.Windows.Media.Brush Green = LoadoutUi.Green;

    private static void Window(RecommendationEngine engine, string? shots)
    {
        Console.WriteLine("панель:");
        Clean();
        FlashSide.SetAccount(Me);
        FlashSide.SetManual(2, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        RunesClient.UseMock = true;
        var s = AppSettings.Current;
        s.DraftRunes = true;
        (s.DraftWidth, s.DraftHeight, s.DraftPlacement, s.DraftLeft, s.DraftTop) = (1320, 800, "remember", -32000, -32000);
        var w = new OverlayWindow { FollowClient = false, SandboxMode = true, ShowLoadoutWindow = ShowHidden };
        LoadoutAsk.InDraft = () => false;   // закрытие и драфт — Leave.cs
        ShowHidden(w);
        RunePage? runes = null;
        IReadOnlyList<int>? spells = null, items = null;
        Loadouts.ItemPage? page = null;
        bool accepts = true, full = false;
        var lcu = new SandboxLcu { DelayMs = 0 };
        w.ConnectLoadouts(lcu.Http(), CancellationToken.None);
        lcu.RunesChanged += w.ClientRunesChanged;
        var real = w.ApplyRunesHandler!;
        w.ApplyRunesHandler = (p, id, name) =>
        {
            runes = p;
            return full || !accepts ? Task.FromResult<RunesSent>(full ? Sent.ReserveFull : Sent.Refused) : real(p, id, name);
        };
        w.ApplySpellsHandler = x => { spells = x; return Task.FromResult(accepts ? Sent.Ok : Sent.Refused); };
        w.ExportBuildHandler = (_, full, _, _, _, _) => { items = full; return Task.FromResult(accepts ? Sent.Ok : Sent.Refused); };
        w.ExportItemPageHandler = (p, _) => { page = p; return Task.FromResult(accepts ? Sent.Ok : Sent.Refused); };
        T Get<T>(string name) => (T)w.FindName(name);
        Border Apply() => Get<Border>("ApplyRunesBtn");
        string Note() => Get<TextBlock>("ApplyRunesNote").Text;

        w.SetEngine(engine);
        // Пики ещё идут: подбора нет, его места блёклые и не нажимаются.
        w.UpdateRecommendations(engine.Recommend(Draft(false), 6), Draft(false), engine);
        ShowRunes(w, Shen);
        Wait(2);
        var cards = Cards(w);
        Check("рун две карточки: лучшая и место подбора", cards.Count == 2 && !cards[0].IsAi && cards[1] is { IsAi: true, Index: -1 });
        Check("сборок две строки: лучшая и место подбора", Rows(w).Count == 2 && Rows(w)[1].Index < 0);
        Check("пара AI до конца пиков не нажимается", w.SpellsAt(3) is null);
        Check("базы по врагам ещё нет — нет и места под пару AI", Get<StackPanel>("SpellPairs").Children.Count == 3);
        w.ChooseSpells(3);
        Check("и выбор остаётся прежним", Selected(w) == 0, Selected(w));
        Snap(w, shots, "0-picking.png");

        w.UpdateRecommendations(engine.Recommend(Draft(), 6), Draft(), engine);
        Wait(1.5);
        Check("пики кончились — подбор рун и предметов на месте", Cards(w)[1].Index == 1 && Rows(w)[1].Index == 1);
        Check("пики кончились, базы нет — пары AI нет", w.SpellsAt(3) is null && Get<StackPanel>("SpellPairs").Children.Count == 3);
        AiSpells(w, () => Get<StackPanel>("SpellPairs"), shots);
        var stats = RunesClient.GetAsync(Shen, "top", CancellationToken.None).GetAwaiter().GetResult()!;
        Check("первая страница — лучшая по винрейту", Math.Abs(double.Parse(Cards(w)[0].WinrateText.TrimEnd('%'))
              - Math.Round(RunesClient.Choices(stats, 122).Max(c => c.Winrate + c.VsDelta), 1)) < 0.11, Cards(w)[0].WinrateText);
        Check("Флеш на F", w.SpellsAt(0) is { F: 4 }, w.SpellsAt(0));

        Console.WriteLine("зелёное:");
        w.ChooseSpells(0);
        accepts = false;
        Press(Get<Border>("SpellsExportBtn")); Wait(0.2);
        Check("клиент не принял заклинания — не зелёное", !Greens(Get<StackPanel>("SpellPairs")).Any());
        accepts = true;
        Press(Get<Border>("SpellsExportBtn")); Wait(0.2);
        Check("принял — зелёная ровно выбранная пара", Greens(Get<StackPanel>("SpellPairs")).ToList() is [{ Tag: 0 }] && spells is [_, 4]);
        Check("и сама кнопка «Экспорт»", Get<Border>("SpellsExportBtn").BorderBrush == Green);
        Snap(w, shots, "8-spells-sent.png");
        w.ChooseSpells(1);
        Check("выбрана другая пара — кнопка обычная", Get<Border>("SpellsExportBtn").BorderBrush != Green);
        w.ChooseSpells(0);
        Check("вернулись к отправленной — снова зелёная", Get<Border>("SpellsExportBtn").BorderBrush == Green);

        Check("руны не применены — кнопка не зелёная, подпись про клиент", Apply().BorderBrush != Green && Note() == Loc.T("own.inClient", "Shen - Top"), Note());
        w.RuneOption_Click(new Border { Tag = 0 }, Click());
        Check("выбрана, но не применена — рамка карточки жёлтая", Gold(Cards(w)[0].BorderBrush), Cards(w)[0].BorderBrush);
        accepts = false;
        Press(Apply()); Wait(0.2);
        Check("клиент отказал — не зелёная, рамка жёлтая", Apply().BorderBrush != Green && Gold(Cards(w)[0].BorderBrush));
        full = true;
        Press(Apply()); Wait(0.6);
        var room = Open<OwnRunesWindow>();
        Check("запас полон — просим освободить место и открываем «Свои руны»", Apply().BorderBrush != Green
              && Get<TextBlock>("RunesStatus").Text == Loc.T("own.fullApply") && room is not null && ByText(room, Loc.T("own.roomRunes", Loadouts.MaxReserve, DataDragon.Name(Shen))).Any());
        Snap(w, shots, "10-full.png");
        if (room is not null) { Snap(room, shots, "10-full-own.png"); room.Close(); }
        accepts = true;
        full = false;
        Press(Apply()); Wait(0.2);
        var keystone = RuneIcons.NameOf(runes!.Perks[0]);
        Check("применили — зелёная, снизу — что применено", Apply().BorderBrush == Green && Note() == Loc.T("runes.inGame", keystone), Note());
        Check("и рамка карточки зелёная", Cards(w)[0].BorderBrush == Green, Cards(w)[0].BorderBrush);
        w.RuneOption_Click(new Border { Tag = 1 }, Click());
        Check("выбрали другую — у неё рамка жёлтая, зелёная осталась у той, что в игре",
              Cards(w)[0].BorderBrush == Green && (Gold(Cards(w)[1].BorderBrush) || Loadouts.Same(PageOf(w, 1), runes)), Cards(w)[1].BorderBrush);
        var same = Loadouts.Same(runes, runes);
        Check("выбрана другая карточка — не зелёная, подпись осталась",
              (Apply().BorderBrush != Green) == same && Note().Contains(keystone));

        w.ExportBuild_Click(new Border { Tag = 0 }, Click()); Wait(0.2);
        Check("сборка выгружена — зелёная ровно её кнопка", Rows(w)[0].ExportStroke == Green && Rows(w)[1].ExportStroke != Green && items?.Count == 6);

        Check("рамка строки зелёная вместе с кнопкой", Rows(w)[0].RowStroke == Green && Rows(w)[1].RowStroke != Green);
        w.BuildRow_Click(new Border { Tag = 1 }, Click());
        Check("выбрали другую сборку — рамка у неё жёлтая, выгруженная зелёная", Gold(Rows(w)[1].RowStroke) && Rows(w)[0].RowStroke == Green);
        Wait(0.3);
        Snap(w, shots, "9-frames.png");

        Swap(w, () => spells);
        QuickRunes(w, shots, () => runes, Apply, Note);
        OwnRunes(w, shots, () => runes, Apply, Note);
        ItemPages(w, shots, () => page);
        Lists(w);
        Menu(w, shots, () => page);

        Snap(w, shots, "1-panel.png");
        foreach (var width in new[] { 1000.0, 1320 })
        {
            w.Width = width; Wait(0.4);
            foreach (var n in new[] { "SwapKeysBtn", "SpellsExportBtn", "OwnItemsExport", "ApplyRunesBtn" })
            {
                var el = Get<FrameworkElement>(n);
                var bar = Get<FrameworkElement>("RunesBar");
                var right = el.TransformToAncestor(bar).Transform(new System.Windows.Point(el.ActualWidth, 0)).X;
                if (right > bar.ActualWidth + 0.5) Check($"ширина {width}: {n} помещается", false, $"{right:0} из {bar.ActualWidth:0}");
            }
            var pairs = Get<StackPanel>("SpellPairs");
            var last = pairs.Children.OfType<FrameworkElement>().Last();
            var gap = last.TransformToVisual(Get<Border>("SpellsExportBtn")).Transform(new System.Windows.Point(last.ActualWidth, 0)).X;
            Check($"ширина {width}: пары заклинаний не обрезаны", gap <= 0, $"заходят под «Экспорт» на {gap:0}");
            var row = All<ItemsControl>(Get<ItemsControl>("BuildList")).First(i => i.Items.Count == 6);
            var cut = row.ActualWidth - ((FrameworkElement)VisualTreeHelper.GetParent(row)).ActualWidth;
            Check($"ширина {width}: видны все шесть предметов", cut < 0.5 && row.ActualWidth >= 170, $"{cut:0}, {row.ActualWidth:0}");
            var name = Get<TextBlock>("OwnItemsName");
            Check($"ширина {width}: название своей страницы " + (width < 1300 ? "ушло" : "видно"), name.Text == "▾" == width < 1300 && name.ActualWidth > 0, name.Text);
            var bar0 = Get<FrameworkElement>("RunesBar");
            double At(FrameworkElement el, double x = 0) => el.TransformToAncestor(bar0).Transform(new System.Windows.Point(x, 0)).X;
            var cols = Enumerable.Range(0, 3).Select(i => At((FrameworkElement)Get<StackPanel>("OwnItemsMini").Children[i])
                - At((FrameworkElement)VisualTreeHelper.GetChild(row.ItemContainerGenerator.ContainerFromIndex(i), 0))).ToList();
            Check($"ширина {width}: предметы страницы ровно под колонками сборок", cols.All(d => Math.Abs(d) < 0.8), string.Join(" ", cols.Select(d => d.ToString("0.0"))));
            if (width > 1300)
            {
                var ai = All<TextBlock>(Get<ItemsControl>("BuildList")).First(t => t.IsVisible && t.Inlines.Count > 1);
                var d = At(name, name.ActualWidth) - At(ai, ai.ActualWidth);
                Check("название кончается на одной линии с «CounterPlay AI»", Math.Abs(d) < 1.5, d.ToString("0.0"));
            }
            if (width < 1300) Snap(w, shots, "5-narrow.png");
        }

        ShowRunes(w, Braum); Wait(0.5);
        Check("другой чемпион — ничего не зелёное, подписи нет", Apply().BorderBrush != Green && !Note().StartsWith(Loc.T("runes.inGame", ""))
              && !Greens(Get<StackPanel>("SpellPairs")).Any() && Rows(w)[0].ExportStroke != Green
              && Get<Border>("OwnItemsExport").BorderBrush != Green);
        Check("и страниц предметов у него нет", Get<TextBlock>("OwnItemsName").Text == Loc.T("own.itemsNone"));
        w.SandboxMode = false;
        w.Close();
        RunesClient.UseMock = false;
    }

    /// База набралась (в файле связки появился раздел) — пара AI появляется сама.
    private static void AiSpells(OverlayWindow w, Func<StackPanel> pairs, string? shots)
    {
        var plain = RunesClient.GetAsync(Shen, "top", CancellationToken.None).GetAwaiter().GetResult()!;
        void Show(SpellVs? vs) { w.ShowRunes(plain with { SpellVs = vs }, Shen, DataDragon.Name(Shen), "top", 122); Wait(0.4); }
        Show(Versus(3));
        Check("набралась база — пара AI появилась и выбрана", pairs().Children.Count == 4 && w.SpellsAt(3) is { F: 4, D: 1 }
              && w.SelectedSpells == 3, w.SpellsAt(3));
        Snap(w, shots, "9-ai-spells.png");
        var few = Versus(3);
        Show(few with { Foes = few.Foes.Where(x => x.Key != 122).ToDictionary() });
        Check("против одного из пяти игр мало — пары нет", pairs().Children.Count == 3 && w.SpellsAt(3) is null);
        Show(null);
        Check("и без базы её снова нет, выбрана ходовая", pairs().Children.Count == 3 && w.SelectedSpells == 0);
    }

    private static void Swap(OverlayWindow w, Func<IReadOnlyList<int>?> sent)
    {
        var asked = "";
        var before = w.SpellsAt(0);
        w.AskSwap = t => { asked = t; return false; };
        Press((UIElement)w.FindName("SwapKeysBtn"));
        Check("«D ⇄ F» спрашивает и до ответа ничего не меняет",
              asked.StartsWith(Loc.T("own.swapAsk")) && asked.EndsWith(Loc.T("own.swapNow")) && w.SpellsAt(0) == before && FlashSide.Slot == 2, asked);
        w.AskSwap = _ => true;
        Press((UIElement)w.FindName("SwapKeysBtn"));
        Wait(0.2);
        Check("«Поменять» — Флеш на D и запомнен, пара уже была в клиенте — ушла и туда",
              w.SpellsAt(0) is { D: 4 } && FlashSide.Slot == 1 && Greens((StackPanel)w.FindName("SpellPairs")).Any() && sent() is [4, _], string.Join(",", sent()!));
        Press((UIElement)w.FindName("SwapKeysBtn"));
        Wait(0.2);
        Check("вернули — снова ровно то, что в клиенте", Greens((StackPanel)w.FindName("SpellPairs")).Any());
    }

    private static void QuickRunes(OverlayWindow w, string? shots, Func<RunePage?> sent, Func<Border> apply, Func<string> note)
    {
        Console.WriteLine("«Быстрый выбор»:");
        Press((UIElement)w.FindName("QuickRunesBtn"));
        Wait(1.5);
        var q = w.OpenQuickRunes()!;
        Check("открылся пустым: ни дерева, ни рун, ни статов", q.IsVisible && q.Picker.Draft is
              { Primary: 0, Sub: 0, Secondary.Count: 0, Complete: false } e && e.Perks.Concat(e.Shards).All(x => x == 0));
        Snap(q, shots, "2-quick-empty.png");
        Border Round(string name) => All<Border>(q).First(b => b.Tag as string == name);
        var trees = RuneIcons.Trees.Select(t => t.Style).ToHashSet();
        var treeNames = trees.Select(RuneIcons.StyleName).ToHashSet();
        var circles = All<Border>(q).Where(b => b.Tag is string { Length: > 0 }).ToLookup(b => treeNames.Contains((string)b.Tag));
        Check("горят только деревья, остальное тёмное и не нажимается", circles[true].All(b => b.Opacity == 1)
              && circles[false].Any() && circles[false].All(b => b is { Opacity: < 0.2, IsHitTestVisible: false }));
        Check("пока не всё выбрано — «Экспортировать» и «В слот» не нажимаются",
              !((Border)VisualTreeHelper.GetParent(ByText(q, Loc.T("own.export")).First())).IsEnabled
              && !((Border)VisualTreeHelper.GetParent(ByText(q, Loc.T("own.toSlot")).First())).IsEnabled);
        void Fill()
        {
            Press(All<Border>(q).First(b => b.Tag as string == RuneIcons.StyleName(8400)));
            Check("дерево выбрано — руны в нём ожили, но ни одна не выбрана", q.Picker.Draft.Primary == 8400
                  && q.Picker.Draft.Perks.All(x => x == 0) && Round(RuneIcons.NameOf(8439)) is { IsHitTestVisible: true, Opacity: < 0.5 });
            Press(All<Border>(q).Last(b => b.Tag as string == RuneIcons.StyleName(8300)));
            foreach (var id in new[] { 8437, 8446, 8429, 8451, 8306, 8345 }) Press(Round(RuneIcons.NameOf(id)));
            for (var r = 0; r < 3; r++)
                Press(All<Border>(q).Where(b => b.Tag as string == Loc.T($"runes.shard.{RuneDraft.ShardRows[r][0]}")).ElementAt(r == 1 ? 1 : 0));
        }
        Fill();
        Check("прокликали всё — страница полная", q.Picker.Draft.Complete, string.Join(",", q.Picker.Draft.ToPage().Perks));
        var tips = All<Border>(q).Where(b => b.Tag is string { Length: > 0 }).ToList();
        var sizes = tips.Where(b => b.ActualWidth > 0).Select(b => Math.Round(b.ActualWidth)).GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        Console.WriteLine("    иконки: " + string.Join(", ", sizes.Select(x => $"{x.Key}×{x.Value}")));
        Snap(q, shots, "2-quick.png");
        Check("руны собирают самому — под курсором описания нет",
              ((FrameworkElement)ByTag(q, RuneIcons.NameOf(8439))).ToolTip is null);
        Press(ByTag(q, RuneIcons.NameOf(8439)));
        Press(ByText(q, Loc.T("own.export")).First());
        Wait(0.3);
        Check("«Экспортировать» отдал выбранное и закрыл окно", sent()?.Perks[0] == 8439 && !q.IsVisible, sent()?.Perks[0]);
        Check("кнопка на панели зелёная с этой руной", apply().BorderBrush == Green && note().Contains(RuneIcons.NameOf(8439)), note());
        Check("зелёная и рамка «Быстрого выбора», у карточек рамок нет", ((Border)w.FindName("QuickRunesBtn")).BorderBrush == Green
              && Cards(w).All(c => c.BorderBrush != Green && !Gold(c.BorderBrush)));
        Press(apply()); Wait(0.2);
        Check("«Применить» ещё раз отправляет её же, а не карточку", sent()?.Perks[0] == 8439 && note().Contains(RuneIcons.NameOf(8439)), sent()?.Perks[0]);

        q = w.OpenQuickRunes()!;
        Wait(0.4);
        Press((UIElement)w.FindName("QuickRunesBtn"));
        Check("повторное нажатие «Быстрый выбор» закрывает окно", !q.IsVisible);
        q = w.OpenQuickRunes()!;
        Wait(0.4);
        Fill();
        Press(ByTag(q, RuneIcons.NameOf(8465)));
        Press(ByText(q, Loc.T("own.toSlot")).First());
        Wait(0.2);
        var slots = All<TextBlock>(q).Where(t => t.Text.StartsWith("1 · ") || t.Text.StartsWith("2 · ") || t.Text.StartsWith("3 · ")).ToList();
        Check("«В слот» показывает три слота и запас", slots.Count == 3 && ByText(q, Loc.T("own.toReserve")).Any(), slots.Count);
        var third = slots[2].Text[4..];
        Press(slots[2]);
        Wait(0.6);
        Check("страница в слоте, прежняя названа", ByText(q, Loc.T("own.savedToSlotMoved", 3, third)).Any(), third);
        q.Close();
    }

    private static void OwnRunes(OverlayWindow w, string? shots, Func<RunePage?> sent, Func<Border> apply, Func<string> note)
    {
        Console.WriteLine("«Свои руны»:");
        string[] names = ["Танк", "Поддержка", "Против магов", "Мид", "Лес"];
        int[] keys = [8437, 8439, 8112, 8010, 8465];
        for (var i = 0; i < names.Length; i++) Loadouts.AddRunes(names[i], With(keys[i]));
        Press((UIElement)w.FindName("OwnRunesBtn"));
        Wait(1.5);
        var o = w.OpenOwnRunes();
        Press((UIElement)w.FindName("OwnRunesBtn"));
        Check("повторное нажатие «Свои руны» закрывает окно", !o.IsVisible);
        o = w.OpenOwnRunes(); Wait(1);
        Check("слотов три, все заняты", o.Board.Slots.Length == 3 && o.Board.Slots.All(p => p is not null));
        Snap(o, shots, "3-own.png");
        var icon = All<System.Windows.Controls.Image>(o).First(i => i.ToolTip is System.Windows.Controls.ToolTip);
        Tip(icon, RuneIcons.NameOf(o.Board.Slots[0]!.Perks[0]), shots, "6-tip-rune.png");   // готовая страница: описание есть
        Press(ByText(o, Loc.T("own.toSlot")).First());
        Check("«В слот» — на слотах «Сюда»", ByText(o, Loc.T("own.here")).Count() == 3);
        var moved = o.Board.Reserve[0].Name;
        Press(ByText(o, Loc.T("own.here")).First());
        Check("страница в слоте, прежняя в запасе", o.Board.Slots[0]?.Name == moved && o.Board.Reserve.Any(p => p.Name == "Shen - Top"));
        Press(ByText(o, Loc.T("own.saveLayout")).First());
        Wait(0.8);
        Check("расположение сохранено", !o.Board.Dirty && ByText(o, Loc.T("own.layoutSaved")).Any());
        Press(ByText(o, Loc.T("own.enable")).First());
        Wait(0.4);
        Check("«Включить» — в слоте «В игре», на панели зелёная кнопка с именем страницы",
              ByText(o, Loc.T("own.inGame")).Count() == 1 && apply().BorderBrush == Green && note() == Loc.T("runes.inGame", moved), note());
        Check("зелёная рамка перешла к «Своим рунам»", ((Border)w.FindName("OwnRunesBtn")).BorderBrush == Green
              && Gold(((Border)w.FindName("QuickRunesBtn")).BorderBrush));
        var before = sent();
        Press(apply()); Wait(0.2);
        Check("она уже в слоте — «Применить» копию не заводит", ReferenceEquals(sent(), before));
        Press(ByText(o, "✎").First());
        Wait(0.2);
        Check("карандаш открывает правку здесь же", ByText(o, Loc.T("own.save")).Any());
        Check("и в правке описаний рун нет", ((FrameworkElement)ByTag(o.Picker!, RuneIcons.NameOf(8439))).ToolTip is null);
        Snap(o, shots, "3-edit.png");
        Press(ByText(o, Loc.T("own.cancel")).First());
        var count = o.Board.Reserve.Count;
        Press(ByText(o, "✎").Last());
        Wait(0.2);
        Press(ByText(o, Loc.T("own.delete")).First());
        Check("первое нажатие «Удалить» только переспрашивает", o.Board.Reserve.Count == count);
        Wait(0.6);
        Press(ByText(o, Loc.T("own.deleteSure")).First());
        Check("второе удаляет", o.Board.Reserve.Count == count - 1);
        o.Close();
    }

    private static void ItemPages(OverlayWindow w, string? shots, Func<Loadouts.ItemPage?> sent)
    {
        Console.WriteLine("«Настроить»:");
        ItemIcons.WarmAsync(ItemCatalog.All.Select(i => i.Id), CancellationToken.None).GetAwaiter().GetResult();
        Press((UIElement)w.FindName("OwnItemsSet"));
        Wait(1.5);
        var p = w.OpenItemPages()!;
        Press((UIElement)w.FindName("OwnItemsSet"));
        Check("повторное нажатие «Настроить» закрывает окно", !p.IsVisible);
        p = w.OpenItemPages()!; Wait(1);
        Check("первая страница собрана из лучшей сборки", p.Page.Sections.Count == 4
              && p.Page.Sections[2].Items.Select(i => i.Id).SequenceEqual(Rows(w).Count > 0 ? Best() : []), p.Page.Print());
        Console.WriteLine("    каталог: " + string.Join(", ", Enum.GetValues<ItemCatalog.Class>().Select(c =>
            $"{ItemPagesWindow.NameOf(c)} {ItemCatalog.Find(c, ItemCatalog.Stat.None, "").Count()}")));
        foreach (var c in Enum.GetValues<ItemCatalog.Class>().Skip(1))
            Console.WriteLine($"    {ItemPagesWindow.NameOf(c)}: " + string.Join(", ",
                ItemCatalog.Find(c, ItemCatalog.Stat.None, "").Take(14).Select(i => ItemIcons.NameOf(i.Id))));
        Check("каталог не пуст, повторов нет", p.Shown.Count > 100 && p.Shown.Distinct().Count() == p.Shown.Count
              && p.Shown.Select(ItemIcons.NameOf).Distinct().Count() == p.Shown.Count,
              $"{p.Shown.Count}: " + string.Join(", ", p.Shown.GroupBy(ItemIcons.NameOf).Where(g => g.Count() > 1).Select(g => $"{g.Key} {string.Join("/", g)}")));
        Snap(p, shots, "4-items.png");
        var tile = All<StackPanel>(p).First(x => x.Tag is 3143 or 3068);
        Tip(tile, ItemIcons.NameOf((int)tile.Tag), shots, "6-tip-item.png");
        Press(ByText(p, Loc.T("own.save")).First());   // на панели — только сохранённая
        Wait(0.2);
        Tip((FrameworkElement)((StackPanel)w.FindName("OwnItemsMini")).Children[0], "", shots, null);
        p.Choose(ItemCatalog.Class.Tank);
        var tanks = p.Shown.Count;
        p.Choose(ItemCatalog.Stat.Armor);
        var armor = p.Shown.Count;
        p.Choose(ItemCatalog.Stat.Haste);
        Check("фильтры сужают, несколько сразу — всё нужно вместе", tanks > armor && armor > p.Shown.Count && p.Shown.Count > 0,
              $"{tanks} > {armor} > {p.Shown.Count}");
        Wait(0.3);   // каталог перерисовывается не сразу
        Snap(p, shots, "4-filter.png");
        p.Choose(ItemCatalog.Stat.None);
        p.Choose(ItemCatalog.Class.All);
        var box = All<System.Windows.Controls.TextBox>(p).First();
        box.Text = ItemIcons.NameOf(3031) is var ie ? ie[..Math.Min(5, ie.Length)] : "";   // по-китайски короче
        Wait(0.2);
        Check("поиск находит", p.Shown.Contains(3031) && p.Shown.Count < 10, p.Shown.Count);
        box.Text = "";

        p.Highlight(3);
        p.Click(3031, -1, -1);
        p.Click(3031, -1, -1);
        Check("клик добавляет в текущий раздел, повтор — ещё один", p.Page.Sections[3].Items[^1] is { Id: 3031, Count: 2 });
        var at = p.Page.Sections[3].Items.Count - 1;
        p.Click(3031, 3, at);
        p.Click(3031, 3, at);
        Check("клик на странице убирает по одному", p.Page.Sections[3].Items.All(i => i.Id != 3031));
        var first = p.Page.Sections[2].Items[0].Id;
        p.Move(2, 0, 0, -1);
        Check("предмет переехал в другой раздел", p.Page.Sections[0].Items[^1].Id == first && p.Page.Sections[2].Items.All(i => i.Id != first));
        Press(ByText(p, Loc.T("own.undo")).First());
        Check("«Отменить» возвращает последнюю правку", p.Page.Sections[2].Items[0].Id == first);

        var cell = All<StackPanel>(p).Last(x => x.Tag is int id && id == first);
        var cross = All<Border>(cell).First(b => b.Background == LoadoutUi.Cross);
        Check("крестика не видно, пока не навели", cross.Visibility == Visibility.Hidden);
        cell.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseEnterEvent });
        Check("навели — красный крестик в правом верхнем углу", cross.Visibility == Visibility.Visible
              && cross.HorizontalAlignment == System.Windows.HorizontalAlignment.Right && cross.VerticalAlignment == VerticalAlignment.Top);
        Snap(p, shots, "8-cross.png");
        p.Click(first, -1, -1);   // теперь этот предмет в разделе дважды или в двух
        var had = p.Page.Sections[2].Items.Count;
        cross = All<Border>(All<StackPanel>(p).Last(x => x.Tag is int id && id == first)).First(b => b.Background == LoadoutUi.Cross);
        Press(cross);
        Check("нажали — предмета в разделе нет совсем", p.Page.Sections.SelectMany(s => s.Items).Count(i => i.Id == first) < 2
              && p.Page.Sections.Sum(s => s.Items.Count) > 0, had);
        Press(ByText(p, Loc.T("own.undo")).First());
        Press(ByText(p, Loc.T("own.undo")).First());
        Press(ByText(p, Loc.T("own.export")).First());
        Wait(0.3);
        var export = (Border)w.FindName("OwnItemsExport");
        Check("«Экспортировать» отдал страницу, кнопка на панели зелёная",
              sent()?.Print() == p.Page.Print() && export.BorderBrush == Green);
        Check("сборка больше не зелёная: набор в клиенте один", Rows(w).All(r => r.ExportStroke != Green));
        var face = (Border)w.FindName("OwnItemsBtn");
        Check("рамка своей страницы зелёная, у сборок рамок нет", face.BorderBrush == Green
              && Rows(w).All(r => r.RowStroke != Green && !Gold(r.RowStroke)));
        Snap(w, shots, "9-own-sent.png");
        p.Click(3031, -1, -1);
        Wait(0.8);
        Check("правка ещё не записана: ждёт «Сохранить»", p.Dirty && Loadouts.SelectedFor(Shen)!.Print() != p.Page.Print());
        Press(ByText(p, Loc.T("own.save")).First());
        Check("страница поменялась — рамка снова жёлтая", Gold(face.BorderBrush), face.BorderBrush);
        Check("«Сохранить» записало, зелёное погасло: в игре прежняя", !p.Dirty && ByText(p, Loc.T("own.saved")).Any()
              && export.BorderBrush != Green && Loadouts.SelectedFor(Shen)!.Print() == p.Page.Print());
        var choose = LoadoutAsk.Choose;
        var asked = 0;
        LoadoutAsk.Choose = (_, _, _, _) => { asked++; return 1; };
        var kept = p.Page.Print();
        p.Click(3143, -1, -1);
        w.HideRunes(); Wait(0.2);
        Check("драфт сменился, а правки не сохранены — окно не закрыто и не спрашивает", p.IsVisible && asked == 0);
        ShowRunes(w, Shen); Wait(0.4);
        p.Close();
        Check("закрывают несохранённое — вопрос; «не сохранять» — на диске прежнее", asked == 1 && Loadouts.SelectedFor(Shen)!.Print() == kept);
        LoadoutAsk.Choose = choose;
        p = w.OpenItemPages()!; Wait(0.5);
        Press(ByText(p, Loc.T("own.export")).First());
        Wait(0.3);
        p.NewPage();
        Check("новая страница — с полным набором, сама не записывается", p.Page.Sections.Count == 4
              && p.Page.Sections.All(s => s.Items.Count > 0) && p.Page.Sections[2].Items.Select(i => i.Id).SequenceEqual(Best()) && Loadouts.ItemsFor(Shen).Count == 1);
        Press(ByText(p, Loc.T("own.save")).First());
        Check("«Сохранить» записывает её, и она выбрана", Loadouts.ItemsFor(Shen).Count == 2
              && Loadouts.SelectedFor(Shen)!.Print() == p.Page.Print());
        Press(ByText(p, Loc.T("own.delete")).First());
        Check("«Удалить» сначала переспрашивает", Loadouts.ItemsFor(Shen).Count == 2);
        Wait(0.6);
        Press(ByText(p, Loc.T("own.deleteSure")).First());
        Check("потом удаляет, открыта прежняя", Loadouts.ItemsFor(Shen).Count == 1 && export.BorderBrush == Green);
        p.Close();

        static IEnumerable<int> Best() => RunesClient.GetAsync(Shen, "top", CancellationToken.None).GetAwaiter().GetResult()!
            .Builds.MaxBy(b => b.Winrate)!.Items;
    }

    /// Описание под курсором: название, что делает, и всё это читается.
    private static void Tip(FrameworkElement el, string name, string? shots, string? file)
    {
        // Содержимое — из подсказки в невидимое окно: два родителя сразу нельзя.
        var tip = (System.Windows.Controls.ToolTip)el.ToolTip;
        var body = (UIElement?)Tips.Fill(tip);
        tip.Content = null;
        var box = new Window
        {
            Content = new Border { Child = body, Padding = new Thickness(11, 9, 11, 9),
                                   Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x14, 0x1C, 0x28)) },
            SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None, AllowsTransparency = true, Opacity = 0, ShowInTaskbar = false, ShowActivated = false,
        };
        box.Show();
        Wait(0.2);
        var texts = All<TextBlock>(box).ToList();
        var said = string.Join(" ", texts.Select(t => new System.Windows.Documents.TextRange(t.ContentStart, t.ContentEnd).Text)).Trim();
        Check("описание под курсором: " + (name.Length > 0 ? name : "предмет своей страницы"), said.Contains(name) && said.Length > name.Length + 30, said);
        Check("и оно светлое на тёмном", texts.Count > 1 && texts.All(t => t.Foreground is System.Windows.Media.SolidColorBrush { Color: var c } && c.R + c.G + c.B > 350));
        if (file is not null) Snap(box, shots, file);
        box.Close();
    }

    private static List<OverlayWindow.RuneOptionVm> Cards(OverlayWindow w) => [.. ((Grid)w.FindName("RuneGrid"))
        .Children.OfType<ContentPresenter>().Select(c => c.Content).OfType<OverlayWindow.RuneOptionVm>()];

    private static List<OverlayWindow.BuildRowVm> Rows(OverlayWindow w) =>
        [.. ((ItemsControl)w.FindName("BuildList")).ItemsSource as IEnumerable<OverlayWindow.BuildRowVm> ?? []];

    private static IEnumerable<Border> Greens(StackPanel p) => p.Children.OfType<Border>().Where(b => b.BorderBrush == Green);

    private static bool Gold(System.Windows.Media.Brush b) =>
        b is SolidColorBrush { Color: { A: 0xFF, R: 0xC8, G: 0x9B, B: 0x3C } };

    private static RunePage PageOf(OverlayWindow w, int card) => (RunePage)typeof(OverlayWindow).GetMethod("PageAt",
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(w, [card])!;

    private static int Selected(OverlayWindow w) => (int)typeof(OverlayWindow).GetField("_spellSelected",
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;

    private static System.Windows.Input.MouseButtonEventArgs Click() =>
        new(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent };

    private static UIElement ByTag(DependencyObject root, string name) => All<Border>(root).First(b => b.Tag is string s && s == name);
}
