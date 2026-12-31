using System.IO;
using System.Text;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Баны после сорванного драфта (владелец, 31.12): кого враги показали, пока
/// кто-то не вышел, в следующем драфте возьмут снова — такие поднимаются в
/// советах банов и подписаны «Из прошлого драфта».
///
/// 1. Память (BrokenDraft): только сорванный, только следующий драфт той же
///    очереди, не дольше Keep; дошёл до игры — забыт; сорвался, пока враги
///    ничего не показали, — помним прежний.
/// 2. Баны: показанный поднимается, если мешает моим, и подписан; никого
///    запрещённого (мой, наведённый союзником, забаненный) прибавка не
///    возвращает; без прошлого драфта советы прежние, без подписи.
///
/// База матчей — настоящая, только чтение; журнал и пулы — свои.
/// </summary>
internal static class Program
{
    private static int _fails;
    private const int Sona = 37, Braum = 201, Soraka = 16, Nami = 267, Leona = 89, Lux = 99, Sion = 14;
    private static readonly string[] Roles = ["top", "jungle", "middle", "bottom", "utility"];
    private static readonly DateTime T = new(2026, 12, 31, 20, 0, 0, DateTimeKind.Utc);

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        AppPaths.RootOverride = Path.Combine(Path.GetTempPath(), "counterplay-test-root", "BrokenDraft");
        try { Directory.Delete(AppPaths.RootOverride, true); } catch { }
        Directory.CreateDirectory(AppPaths.RootOverride);
        Log.FileDisabled = true;
        PoolStore.DirOverride = AppPaths.RootOverride;
        PoolStore.Reload();
        DataDb.DirOverride = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Counterplay");
        Loc.SetLanguage("ru");
        Memory();
        if (RecommendationEngine.FindDb() is not { } db) Console.WriteLine("базы нет — баны проверять нечем");
        else
        {
            await DataDragon.LoadAsync("ru_RU", CancellationToken.None);
            using var engine = RecommendationEngine.Create(db, "emerald");
            engine.Mastery = new Dictionary<int, long>();
            Bans(engine);
        }
        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ИТОГ: баны помнят сорванный драфт и ничего лишнего" : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    private static void Memory()
    {
        Console.WriteLine("память:");
        var b = new BrokenDraft();
        string Next(long id, int min, int queue = 420, params int[] foes)
        {
            var d = b.Observe(State(foes, id), queue, T.AddMinutes(min));
            return d.LastFoes is { } l ? string.Join(",", l.Order()) : "—";
        }
        Check("первый драфт — помнить некого", Next(1, 0) == "—", "");
        Next(1, 1, 420, Leona); Next(1, 2, 420, Leona, Lux);
        b.OnPhase("ChampSelect", T.AddMinutes(2));
        b.OnPhase("Matchmaking", T.AddMinutes(2));
        b.OnPhase("ReadyCheck", T.AddMinutes(3));
        Check("сорвался — следующий знает обоих, с первого снимка", Next(2, 4) == "89,99", Next(2, 4));
        Check("и весь драфт, даже если срок вышел посреди него", Next(2, 40) == "89,99", "");
        b.OnPhase("Lobby", T.AddMinutes(5));
        Check("сорвался до пиков врагов — помним прежний", Next(3, 6) == "89,99", "");
        Next(3, 7, 420, Sion);
        b.OnPhase("Matchmaking", T.AddMinutes(8));
        Check("сорвался ещё раз — помним только последний", Next(4, 9) == "14", Next(4, 9));
        Next(4, 9, 420, Leona);
        b.OnPhase("GameStart", T.AddMinutes(10)); b.OnPhase("InProgress", T.AddMinutes(10));
        b.OnPhase("EndOfGame", T.AddMinutes(12)); b.OnPhase("Lobby", T.AddMinutes(12));
        Check("дошёл до игры — забыт", Next(5, 13) == "—", Next(5, 13));

        Next(5, 13, 420, Leona); b.OnPhase("Lobby", T.AddMinutes(14));
        Check("другая очередь — другие соперники", Next(6, 15, queue: 440) == "—", "");
        b.OnPhase("Lobby", T.AddMinutes(15));
        Check("прошло больше срока — забыт", Next(7, 14 + (int)BrokenDraft.Keep.TotalMinutes + 1) == "—", "");
        Next(7, 40, 420, Lux);
        Check("смены фазы не видели, но игра другая — сорвался", Next(8, 41) == "99", "");
    }

    private static void Bans(RecommendationEngine engine)
    {
        Console.WriteLine("\nбаны (саппорт: Сона, Браум, Сорака, Нами):");
        var mark = Loc.T("reason.lastDraft");
        Check("подпись — «Из прошлого драфта»", mark == "Из прошлого драфта", mark);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var times = Enumerable.Range(0, SessionTracker.PlayHistory.KeepTimes).Select(i => now - i * 86400L).ToArray();
        int[] pool = [Sona, Braum, Soraka, Nami];
        SessionTracker.HistoryOverride = new SessionTracker.PlayHistory(
            pool.ToDictionary(c => c, _ => (15, 8)), pool.ToDictionary(c => c, _ => times), 60, now);
        try
        {
            var was = engine.RecommendBans(State([], 1), top: 40).ToList();
            Check("прошлого нет — подписи нет", was.All(b => !b.Reasons.Contains(mark)), "");
            // Кто мешает, но до пятёрки не дотянул, — и кого мои сами бьют.
            var rising = was.Skip(5).Take(6).ToList();
            var up = 0;
            foreach (var r in rising)
            {
                var got = engine.RecommendBans(State([], 1) with { LastFoes = [r.ChampionId] }, top: 40).ToList();
                var (i0, i1) = (was.FindIndex(b => b.ChampionId == r.ChampionId), got.FindIndex(b => b.ChampionId == r.ChampionId));
                if (i1 < 5) up++;
                Check($"{DataDragon.Name(r.ChampionId)}: был {i0 + 1}-м, стал {i1 + 1}-м, подписан первой строкой, вторая — чем плох",
                      i1 >= 0 && i1 < i0 && got[i1].Score > r.Score && got[i1].Reasons[0] == mark && got[i1].Reasons.Length >= 2,
                      i1 < 0 ? "нет" : string.Join(" · ", got[i1].Reasons.Take(2)));
                Check("   подписан только он", got.Count(b => b.Reasons.Contains(mark)) == 1, "");
            }
            Check("кто-то из них вошёл в пятёрку", up > 0, $"{up} из {rising.Count}");

            // Безобидный — кто не набирает очков вовсе: его мои бьют сами.
            var scored = engine.RecommendBans(State([], 1), top: 500).Select(b => b.ChampionId).ToHashSet();
            var shown = Roles.Select(RecommendationEngine.LcuToDbRole).SelectMany(r => engine.PickRates(r).Where(p => p.Value >= 1).Select(p => p.Key))
                .Distinct().Where(c => !scored.Contains(c) && !pool.Contains(c)).Take(5).ToList();
            Check("есть кого проверить", shown.Count > 0, string.Join(", ", shown.Select(DataDragon.Name)));
            var harmless = engine.RecommendBans(State([], 1) with { LastFoes = shown });
            Check("показанные, но безобидные пятёрку не заняли", harmless.Select(b => b.ChampionId).SequenceEqual(was.Take(5).Select(b => b.ChampionId)),
                  string.Join(", ", harmless.Select(b => DataDragon.Name(b.ChampionId))));

            var top = was[0].ChampionId;
            var d = State([], 1, ally: Leona) with { LastFoes = [Sona, Leona, top], MyTeamBans = [top] };
            var no = engine.RecommendBans(d, top: 40).Select(b => b.ChampionId).ToList();
            Check("мой, показанный союзником и забаненный — не советуются",
                  !no.Contains(Sona) && !no.Contains(Leona) && !no.Contains(top), "");
        }
        finally { SessionTracker.HistoryOverride = null; }
    }

    private static DraftState State(int[] foes, long gameId, int ally = 0)
    {
        var my = Enumerable.Range(0, 5).Select(i => new DraftPlayer(i, 0, i == 3 ? ally : 0, Roles[i], i == 4)).ToList();
        var their = Enumerable.Range(0, 5).Select(i => new DraftPlayer(5 + i, i < foes.Length ? foes[i] : 0, 0, "", false)).ToList();
        return new DraftState(my, their, [], [], my[4], "utility", null, false, true, [], false,
                              -1, false, [], 0, 1, true, GameId: gameId);
    }

    private static void Check(string what, bool ok, string got)
    {
        Console.WriteLine($"  {(ok ? "✓" : "✗")} {what}{(got.Length > 0 ? $" — {got}" : "")}");
        if (!ok) _fails++;
    }
}
