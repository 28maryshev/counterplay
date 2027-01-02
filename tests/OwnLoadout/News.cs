using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Counterplay;

namespace Counterplay.Tests;

// «Руны с других аккаунтов» (владелец, 02.01.2027): вошли в аккаунт — что добавилось в
// запас. Один раз об одном и том же, не в драфте и не в игре, без записей в клиент.
internal static partial class Program
{
    private static string Fresh => string.Join(",", Loadouts.News().Added.Select(p => p.Name).Order());

    private static async Task NewsData()
    {
        Console.WriteLine("что нового в запасе:");
        Clean();
        var (a, b) = (Holds(A, 3, ("А1", 8437), ("А2", 8439)), Holds(B, 2, ("Б1", 8465)));
        using var pc = new Pc(a);
        await pc.Board(a);
        Loadouts.AddRunes("А запас", With(8010));
        Check("один аккаунт — говорить не о чем", !Loadouts.News().Any, Fresh);
        await pc.Board(b);
        Check("вошли во второй — страницы первого", Fresh == "А запас,А1,А2" && Loadouts.News().Copies == 0, Fresh);
        Loadouts.Told(B, Loadouts.News());
        Check("прочитали — больше не говорим", !Loadouts.News().Any, Fresh);
        Loadouts.Reload();
        Check("и после перезапуска", !Loadouts.News().Any, Fresh);
        await pc.Board(a);
        Check("на первом — страницы второго", Fresh == "Б1", Fresh);
        Loadouts.Told(A, Loadouts.News());
        a.Add("А3", With(8021));
        await pc.Board(a);
        await pc.Board(b);
        Check("на первом появилась страница — говорим только о ней", Fresh == "А3", Fresh);

        // Прочитанное на одном компьютере прочитано и на другом.
        var before = Disk;
        Loadouts.Told(B, Loadouts.News());
        Disk = Loadouts.Merge(before, Disk).Body;
        Loadouts.Reload();
        Check("прочитано на другом компьютере — здесь тоже", !Loadouts.News().Any, Fresh);
        Check("слияние сходится", Loadouts.Merge(Disk, before).Body == Disk);

        foreach (var (file, added, copies) in new[] { ("refused", "", 11), ("full", "А1,А2,А3", 0), ("replaced", "", 0) })
        {
            Clean();
            var old = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Old", file + ".json")))!;
            Disk = old["File"]!.ToJsonString();
            Loadouts.Reload();
            Loadouts.Reload();
            var c = old["Clients"]!.AsArray()[file == "full" ? 1 : 0]!;
            await pc.Board(Holds((string)c["Id"]!, (int)c["Owned"]!, [.. c["Pages"]!.AsArray().Select(p => ((string)p!["Name"]!, (int)p["Key"]!))]));
            Loadouts.Reload();   // файл уже переписан без повторов, а сказать о них ещё не успели
            var n = Loadouts.News();
            var runes = old["File"]!["Runes"]!.AsArray().Count;
            Check($"файл 1.5.0 «{file}»: переехавшие и повторы названы верно", Fresh == added && n.Copies == (copies > 0 ? runes - Loadouts.Reserve.Count : 0), $"{Fresh}; повторов {n.Copies} из {runes}, осталось {Loadouts.Reserve.Count}");
            if (file == "full")
            {
                // 1.5.0 на другом компьютере отметки «переехала» не знает и пишет файл без неё.
                static int Moved(string body) => JsonNode.Parse(body)!["Runes"]!.AsArray().Count(x => (bool?)x!["Moved"] == true);
                var (mine, there) = (Disk, JsonNode.Parse(Disk)!);
                foreach (var x in there["Runes"]!.AsArray()) x!.AsObject().Remove("Moved");
                Check("  отметка «переехала» переживает компьютер с 1.5.0", Moved(mine) > 0
                      && Moved(Loadouts.Merge(mine, there.ToJsonString()).Body) == Moved(mine)
                      && Moved(Loadouts.Merge(there.ToJsonString(), mine).Body) == Moved(mine), Moved(mine));
            }
            Loadouts.Told(Loadouts.Here!, n);
            Loadouts.Reload();
            Check("  и только один раз", !Loadouts.News().Any);
        }
        Clean();
    }

    private static MovedRunesWindow? Notice => System.Windows.Application.Current.Windows.OfType<MovedRunesWindow>().FirstOrDefault(x => x.IsVisible);

    private static void NewsWindow(OverlayWindow w, string? shots)
    {
        Console.WriteLine("окно «Руны с других аккаунтов»:");
        Clean();
        w.UpdateRecommendations(null, null); Pump();
        var lcu = new SandboxLcu { DelayMs = 5 };
        w.ConnectLoadouts(lcu.Http(), None);
        // ShowHidden сам отнимает фокус у любого окна: чего хотело наше, смотрим до него.
        bool? takesFocus = null;
        var show = w.ShowLoadoutWindow;
        w.ShowLoadoutWindow = x => { if (x is MovedRunesWindow) takesFocus = x.ShowActivated; show(x); };
        w.ShowReadyPhase("Lobby"); Wait(0.5);
        Check("один аккаунт — окна нет", Notice is null);
        Loadouts.AddRunes("Hwei ADC", With(8229));
        lcu.Enter("sandbox-2", ("Чужая 1", With(8021)), ("Чужая 2", With(8465)));
        var was = lcu.Names;
        w.ShowReadyPhase("ReadyCheck"); Wait(0.5);
        Check("примите игру — не мешаем", Notice is null);
        w.ShowReadyPhase("Lobby"); Wait(0.6);
        var n = Notice;
        Check("вошли в другой аккаунт — окно само", n is not null);
        if (n is null) return;
        Check("фокуса не забирает и поверх игры не лезет", takesFocus == false && !n.IsActive && !n.Topmost);
        Check("слева слоты, справа новые и откуда они", Says(n, "Чужая 1") && Says(n, "Shen - Top") && Says(n, "Hwei ADC")
              && Says(n, Loc.T("own.newsAdded", 3)) && ByText(n, Loc.T("own.newsFrom", "Main")).Count() == 3);
        Snap(n, shots, "30-news.png");
        n.Height = n.MinHeight; n.Width = n.MinWidth; Pump();
        Snap(n, shots, "31-news-low.png");
        bool Inside(string text) => ByText(n, text).First() is FrameworkElement t
            && t.TransformToAncestor(n).TransformBounds(new Rect(t.RenderSize)) is var r && r.Bottom <= n.ActualHeight && r.Right <= n.ActualWidth;
        Check("в самом маленьком окне обе кнопки на виду", Inside(Loc.T("own.newsOpen")) && Inside(Loc.T("own.newsClose")));
        w.ShowReadyPhase("Lobby"); Wait(0.5);
        Check("ещё одна смена фазы — окно то же", Notice == n);
        w.UpdateRecommendations(null, Draft()); Pump();
        Check("начался драфт — убрали", Notice is null);
        w.ShowReadyPhase("Lobby"); Wait(0.5);
        Check("и в драфте не появляется", Notice is null);
        w.UpdateRecommendations(null, null); Pump();
        w.ShowReadyPhase("Lobby"); Wait(0.6);
        Check("драфт кончился — сказали: прочитать не успел", Notice is not null);
        w.SetGameActive(true); Pump();
        Check("началась игра — убрали", Notice is null);
        w.SetGameActive(false); Pump();
        w.ShowReadyPhase("Lobby"); Wait(0.6);
        if (Notice is not { } again) { Check("после игры — снова", false); return; }
        Press(ByText(again, Loc.T("own.newsClose")).First()); Pump();
        w.ShowReadyPhase("Lobby"); Wait(0.6);
        Check("закрыл сам — второй раз не показываем", Notice is null);
        lcu.Enter(SandboxLcu.Home);
        w.ShowReadyPhase("Lobby"); Wait(0.6);
        Check("вернулись — о страницах второго", Notice is { } back && Says(back, Loc.T("own.newsAdded", 2)) && Says(back, Loc.T("own.newsFrom", "Smurf 2")));
        lcu.Enter("sandbox-3", ("Третья", With(8112)));
        w.ShowReadyPhase("Lobby"); Wait(0.6);
        Check("сменили аккаунт при открытом окне — оно уже о новом", Notice is { Account: "sandbox-3" } third && Says(third, "Третья"), Notice?.Account);
        lcu.Enter(SandboxLcu.Home);
        w.ShowReadyPhase("Lobby"); Wait(0.6);
        Check("  а непрочитанное на прежнем не пропало", Notice is { Account: SandboxLcu.Home } home && Says(home, Loc.T("own.newsAdded", 3)), Notice?.Account);
        if (Notice is { } last) Press(ByText(last, Loc.T("own.newsOpen")).First());
        Wait(0.6);
        Check("кнопка открывает «Свои руны»", Open<OwnRunesWindow>() is not null && Notice is null);
        Open<OwnRunesWindow>()?.Close(); Wait(0.3);
        Loadouts.ForgetTold();
        w.ShowReadyPhase("Lobby"); Wait(0.6);
        var before = Notice;
        w.OpenOwnRunes(); Wait(0.3);
        Check("открыл «Свои руны» сам — окно убрали", before is not null && Notice is null);
        Open<OwnRunesWindow>()?.Close(); Wait(0.3);
        Loadouts.ForgetTold();
        w.ShowReadyPhase("Lobby"); Wait(0.6);
        before = Notice;
        w.Close(); Pump();   // в песочнице крестик прячет в трей
        Check("программа ушла в трей — и окно с ней", before is not null && Notice is null);
        Check("в клиент ничего не писали", was.StartsWith("Чужая 1") && lcu.Names.StartsWith("Shen - Top"), lcu.Names);
        Clean();
    }
}
