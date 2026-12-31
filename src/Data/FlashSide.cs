using System.IO;
using System.Text.Json;

namespace Counterplay;

/// <summary>
/// На какой клавише игрок держит Флеш — D (1) или F (2). Узнаём из прошлых игр:
/// в истории матчей клиента у каждой игры лежат оба заклинания по местам.
///
/// Раньше сторону брали только из текущего выбора в клиенте, а он после смены
/// заклинаний, чужого компьютера или нового аккаунта бывает любым.
///
/// Решает большинство последних игр с Флешем, а не одна: разовая перестановка
/// привычку не меняет. Игрок переставил Флеш в нашем окне — это сильнее истории,
/// пока не сыграны новые игры: дальше снова судим по ним.
///
/// Память — своя у каждого аккаунта (puuid), в flash-side.json: историю клиент
/// отдаёт не сразу, а сторона нужна в первом же драфте.
/// </summary>
public static class FlashSide
{
    public const int Flash = 4;

    /// Сколько последних игр с Флешем решают.
    private const int Recent = 5;

    private sealed class Entry
    {
        public int Slot { get; set; }          // 1 — D, 2 — F, 0 — не знаем
        public int ManualSlot { get; set; }    // переставил сам в окне
        public long ManualAt { get; set; }     // когда, unix-секунды
    }

    private sealed class Store
    {
        public string Last { get; set; } = "";
        public Dictionary<string, Entry> Accounts { get; set; } = [];
    }

    private static readonly object Lock = new();
    private static Store? _store;
    private static string? _root;   // папка, из которой прочитано (проверки и песочница её меняют)

    /// Песочница помнит клавишу у себя: привычку игрока она не меняет.
    private static string Dir => Sandbox.Active ? Sandbox.Dir : AppPaths.Root;

    private static string FilePath => Path.Combine(Dir, "flash-side.json");

    private static Store Load()
    {
        if (_store is not null && _root == Dir) return _store;
        _root = Dir;
        try
        {
            if (File.Exists(FilePath))
                _store = JsonSerializer.Deserialize<Store>(File.ReadAllText(FilePath));
            else _store = null;
        }
        catch { _store = null; /* битый файл — узнаем заново из истории */ }
        return _store ??= new Store();
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_store));
        }
        catch { /* не записалось — узнаем из истории в следующий раз */ }
    }

    /// 1 — D, 2 — F; null — ещё не знаем.
    public static int? Slot
    {
        get
        {
            lock (Lock)
            {
                var s = Load();
                return s.Accounts.GetValueOrDefault(s.Last) is { Slot: 1 or 2 } e ? e.Slot : null;
            }
        }
    }

    // Где Флеш стоит в клиенте сейчас. Только на время работы: привычкой это не
    // считается, но пока прошлых игр не видно, лучше подсказки нет.
    private static (string Account, int Slot) _seen;

    /// Выбор в клиенте: какое заклинание на D и какое на F.
    public static void See(long d, long f)
    {
        if (d != Flash && f != Flash) return;
        lock (Lock) _seen = (Load().Last, d == Flash ? 1 : 2);
    }

    /// То же из сессии драфта (/lol-champ-select/v1/session): у игрока там оба заклинания.
    public static void SeeDraft(JsonElement session)
    {
        if (session.ValueKind != JsonValueKind.Object
            || !session.TryGetProperty("myTeam", out var team) || team.ValueKind != JsonValueKind.Array) return;
        var cell = Long(session, "localPlayerCellId", -1);
        foreach (var p in team.EnumerateArray())
            if (cell >= 0 && Long(p, "cellId", -1) == cell) See(Long(p, "spell1Id"), Long(p, "spell2Id"));
    }

    /// Чей это клиент: сторона у каждого аккаунта своя.
    public static void SetAccount(string? puuid)
    {
        if (string.IsNullOrEmpty(puuid)) return;
        lock (Lock)
        {
            if (Load().Last == puuid) return;
            _store!.Last = puuid;
            Save();
        }
    }

    /// Игрок сам поставил Флеш на эту клавишу в нашем окне.
    public static void SetManual(int slot, long now)
    {
        if (slot is not (1 or 2)) return;
        lock (Lock)
        {
            var s = Load();
            if (!s.Accounts.TryGetValue(s.Last, out var e)) s.Accounts[s.Last] = e = new Entry();
            e.Slot = e.ManualSlot = slot;
            e.ManualAt = now;
            Save();
        }
    }

    /// История матчей клиента, как её отдал /lol-match-history (корень ответа):
    /// в каждой игре participants — только сам игрок.
    public static void Learn(JsonElement history, string owner)
    {
        if (!history.TryGetProperty("games", out var wrap) || wrap.ValueKind != JsonValueKind.Object
            || !wrap.TryGetProperty("games", out var arr) || arr.ValueKind != JsonValueKind.Array) return;

        var games = new List<(long At, int Slot)>();
        foreach (var g in arr.EnumerateArray())
        {
            if (!g.TryGetProperty("participants", out var parts) || parts.ValueKind != JsonValueKind.Array
                || parts.GetArrayLength() == 0) continue;
            // При смене аккаунта клиент успевает отдать чужую историю.
            if (g.TryGetProperty("participantIdentities", out var ids) && ids.ValueKind == JsonValueKind.Array
                && ids.GetArrayLength() > 0 && ids[0].TryGetProperty("player", out var pl)
                && pl.TryGetProperty("puuid", out var pu) && pu.GetString() is { Length: > 0 } puuid
                && puuid != owner) continue;
            var slot = Long(parts[0], "spell1Id") == Flash ? 1 : Long(parts[0], "spell2Id") == Flash ? 2 : 0;
            if (slot != 0) games.Add((Long(g, "gameCreation") / 1000, slot));
        }

        lock (Lock)
        {
            var s = Load();
            s.Last = owner;
            var had = s.Accounts.TryGetValue(owner, out var e);
            e ??= new Entry();
            var slot = Decide(games, e.ManualSlot, e.ManualAt);
            if (slot == 0 || had && e.Slot == slot) return;
            e.Slot = slot;
            s.Accounts[owner] = e;
            Save();
            Log.Write($"Флеш по прошлым играм: клавиша {(slot == 1 ? "D" : "F")}");
        }
    }

    private static long Long(JsonElement e, string name, long none = 0) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : none;

    /// Большинство последних игр; поровну — как в самой свежей. Игры до ручной
    /// перестановки не в счёт; новых ещё нет — ручная.
    private static int Decide(List<(long At, int Slot)> games, int manual, long manualAt)
    {
        var last = games.Where(g => manual == 0 || g.At > manualAt)
                        .OrderByDescending(g => g.At).Take(Recent).ToList();
        if (last.Count == 0) return manual;
        int d = last.Count(g => g.Slot == 1), f = last.Count - d;
        return d == f ? last[0].Slot : d > f ? 1 : 2;
    }

    /// Пара по местам: Флеш — на своей клавише. Прошлых игр не видели — как стоит
    /// в клиенте, и там не видно — на D: клавиша во всех парах всегда одна (владелец
    /// 31.12 увидел в песочнице Флеш то на D, то на F). Без Флеша — порядок как есть.
    public static (int D, int F) Arrange(int a, int b)
    {
        if (a != Flash && b != Flash) return (a, b);
        int slot;
        lock (Lock) slot = Slot ?? (_seen.Slot != 0 && _seen.Account == Load().Last ? _seen.Slot : 1);
        var other = a == Flash ? b : a;
        return slot == 1 ? (Flash, other) : (other, Flash);
    }
}
