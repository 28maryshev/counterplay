using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Counterplay;

/// <summary>
/// Свои руны и предметы игрока (loadouts.json): запас страниц рун, расстановка
/// по слотам клиента и страницы предметов каждого чемпиона.
///
/// Файл один на все аккаунты, а страница помнит свой: в слотах — только страницы
/// вошедшего, в запасе — его запасные и всё с других аккаунтов (владелец, 02.01.2027;
/// Loadouts.Accounts.cs). Слияние между компьютерами — Loadouts.Merge.cs.
/// </summary>
public static partial class Loadouts
{
    /// Страниц в запасе — не больше (владелец, 02.01.2027; прежде 20).
    public const int MaxReserve = 50;

    /// Название страницы — не длиннее: столько помещается в клиенте Лиги.
    public const int MaxName = 30;

    public sealed class SavedRunes
    {
        public string Id { get; set; } = NewId();
        public string Name { get; set; } = "";
        public int Primary { get; set; }
        public int Sub { get; set; }
        public int[] Perks { get; set; } = [];
        public int[] Secondary { get; set; } = [];
        public int[] Shards { get; set; } = [];
        public long At { get; set; }
        /// С какого аккаунта страница; null — с тех времён, когда этого не помнили.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Account { get; set; }
        /// Переехала в запас из прежней общей расстановки: игрок её туда не клал.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Moved { get; set; }

        public static SavedRunes From(string name, RunePage p, string? id = null) => new()
        {
            Id = id ?? NewId(), Name = Clip(name), Primary = p.Primary, Sub = p.Sub,
            Perks = [.. p.Perks], Secondary = [.. p.Secondary], Shards = [.. p.Shards], At = Now(), Account = Here,
        };

        public RunePage ToPage() => new(Primary, Sub, Perks, Secondary, Shards, 0, 0);
    }

    public sealed class ItemCount
    {
        public int Id { get; set; }
        public int Count { get; set; } = 1;
        public string? Name { get; set; }   // как назывался: уберут из игры — скажем, что пропало
    }

    public sealed class ItemSection
    {
        public string Name { get; set; } = "";
        /// Какой это был блок набора (<see cref="SetBlock"/>); пусто — завёл игрок. Название
        /// он меняет, а сборку на панели надо узнать и под другим.
        public string Kind { get; set; } = "";
        public List<ItemCount> Items { get; set; } = [];
    }

    /// Раздел со сборкой: в него добавляет щелчок, и он — лицо страницы на панели.
    public static int CoreOf(ItemPage p) =>
        p.Sections.FindIndex(s => s.Kind == SetBlock.Core) is var i and >= 0 ? i
        : Math.Min(1, Math.Max(0, p.Sections.Count - 1));

    /// Страница предметов: разделы, как их покажет магазин в игре.
    public sealed class ItemPage
    {
        public string Id { get; set; } = NewId();
        public int Champ { get; set; }
        public string Name { get; set; } = "";
        public List<ItemSection> Sections { get; set; } = [];
        public long At { get; set; }

        /// Содержимое одной строкой: выгружено ли в клиент именно это.
        public string Print() => Name + "|" + string.Join("|", Sections.Select(s =>
            s.Name + ":" + string.Join(",", s.Items.Select(i => $"{i.Id}x{i.Count}"))));
    }

    public sealed class Account
    {
        // Прежние поля: их читает программа старше 02.01.2027 на другом компьютере.
        public string Seen { get; set; } = "";
        public string Layout { get; set; } = "";
        public long At { get; set; }

        /// Основные страницы аккаунта — что стояло в его слотах, когда видели в последний раз.
        public List<SavedRunes> Slots { get; set; } = [];
        public long SlotsAt { get; set; }

        /// Ник — подписать страницу в уведомлении.
        public string Name { get; set; } = "";
        /// Страницы других аккаунтов, о которых на этом уже сказали (<see cref="Key"/>).
        public List<string> Told { get; set; } = [];
    }

    internal sealed class Store
    {
        /// Чьё это хозяйство: копии одного файла на двух компьютерах сливаются
        /// молча, у чужой — спрашиваем игрока.
        public string Lineage { get; set; } = "";
        /// Хозяйства, на которые игрок уже ответил «добавить» или «заменить»:
        /// их старые копии в строках других аккаунтов — не повод спросить снова.
        public List<string> Absorbed { get; set; } = [];
        public List<SavedRunes> Runes { get; set; } = [];
        public List<ItemPage> Items { get; set; } = [];
        public Dictionary<int, string> Selected { get; set; } = [];     // чемпион → страница предметов
        // Прежняя общая расстановка: при чтении её страницы уходят в запас (Settle).
        public List<SavedRunes> Slots { get; set; } = [];
        /// Страниц расстановки в файле уже не было: их разобрали по запасу.
        internal bool Settled;
        /// О сложенных повторах прежней версии сказано.
        public bool Tidied { get; set; }
        public string SlotsRev { get; set; } = "";
        public long SlotsAt { get; set; }
        public Dictionary<string, Account> Accounts { get; set; } = [];
        public Dictionary<string, long> Deleted { get; set; } = [];     // убранное: номер → когда

        /// Игрок сам ничего не сохранял. Снимки слотов не в счёт: они пишутся сами.
        internal bool Empty => Runes.Count == 0 && Items.Count == 0 && Slots.Count == 0;
    }

    private static Store? _store;
    private static string? _root;

    /// Песочница держит своё в своей папке: страницы игрока она не трогает.
    internal static string Dir => Sandbox.Active ? Sandbox.Dir : AppPaths.Root;

    private static string FilePath => Path.Combine(Dir, "loadouts.json");

    /// Растёт с каждой записью: окну видно, менялось ли что-нибудь.
    public static int Version { get; private set; }

    /// Сохранённое поменялось — открытым окнам перечитать. Приходит из любого потока.
    public static event Action? Changed;

    private static void Touch()
    {
        Version++;
        Changed?.Invoke();
    }

    internal static string NewId() => Guid.NewGuid().ToString("N")[..12];
    internal static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    internal static string Clip(string s)
    {
        s = s.Trim();
        return s.Length > MaxName ? s[..MaxName].Trim() : s;
    }

    /// Прочитать с диска заново — файл переписала синхронизация.
    public static void Reload() { _store = null; Touch(); }

    private static Store Load()
    {
        if (_store is not null && _root == Dir) return _store;
        _root = Dir;
        _store = null;
        try
        {
            if (File.Exists(FilePath))
            {
                _store = ParseRaw(File.ReadAllText(FilePath));
                _copies = Math.Max(_copies, Settle(_store));   // до записи файл читают не раз
            }
        }
        catch (Exception ex)
        {
            // Битый файл не затираем молча: это сохранённое игроком.
            Log.Write($"свои руны и предметы не прочитались: {ex.Message}");
            try { File.Copy(FilePath, FilePath + ".broken", overwrite: true); } catch { }
        }
        _store ??= new Store();
        if (_store.Lineage.Length == 0) _store.Lineage = NewId();
        return _store;
    }

    /// Разобрать файл; недописанные страницы отбрасываем, чтобы окно на них не споткнулось.
    internal static Store Parse(string json)
    {
        var s = ParseRaw(json);
        Settle(s);
        return s;
    }

    /// То же, но прежняя расстановка ещё на своём месте: слиянию важно, чья она новее.
    private static Store ParseRaw(string json)
    {
        var s = JsonSerializer.Deserialize<Store>(json) ?? new Store();
        s.Lineage ??= "";
        s.SlotsRev ??= "";
        s.Runes ??= []; s.Items ??= []; s.Slots ??= [];
        s.Absorbed ??= [];
        s.Selected ??= []; s.Accounts ??= []; s.Deleted ??= [];
        static bool Bad(SavedRunes? r) => r?.Id is null || r.Name is null
            || r.Perks is not { Length: 4 } || r.Secondary is null || r.Shards is not { Length: 3 };
        s.Runes.RemoveAll(Bad);
        s.Settled = s.Slots.Count == 0;
        s.Slots.RemoveAll(Bad);
        foreach (var id in s.Accounts.Where(a => a.Value is null).Select(a => a.Key).ToList()) s.Accounts.Remove(id);
        foreach (var a in s.Accounts.Values) { (a.Slots ??= []).RemoveAll(Bad); a.Name ??= ""; a.Told ??= []; }
        s.Items.RemoveAll(p => p?.Id is null || p.Name is null || p.Sections is null
                               || p.Sections.Any(x => x?.Name is null || x.Items is null || x.Items.Any(i => i is null)));
        return s;
    }

    private static bool Save()
    {
        var ok = Write();
        Touch();
        return ok;
    }

    private static bool Write()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            // Через соседний файл: оборванная запись не испортит сохранённое.
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_store));
            File.Move(tmp, FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"свои руны и предметы не записались: {ex.Message}");
            return false;
        }
    }

    // ── Руны ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Запас, каким его видит игрок: сохранённые страницы и основные страницы других
    /// аккаунтов. Того, что стоит в слотах этого, здесь нет, и ни одна не повторяется.
    /// </summary>
    public static IReadOnlyList<SavedRunes> Reserve
    {
        get
        {
            var s = Load();
            var seen = new HashSet<string>(_standing);
            return [.. s.Runes.Concat(OthersMains(s)).Where(r => seen.Add(Key(r)))];
        }
    }

    public static bool ReserveFull => Taken(Reserve) >= MaxReserve;

    /// Запас целиком — как в окне «Свои руны». Больше <see cref="MaxReserve"/> не берём.
    public static bool SetReserve(IReadOnlyList<SavedRunes> pages)
    {
        if (Taken(pages) > MaxReserve) return false;
        // И те, которых в запасе сейчас не видно: их страница стоит в слоте.
        var s = Load();
        foreach (var p in s.Runes.Concat(OthersMains(s)).Where(r => pages.All(p => p.Id != r.Id)).ToList()) Remove(p);
        return Keep(pages);
    }

    /// <summary>
    /// Игрок удалил страницу запаса. Вместе с ней — её двойники, иначе на её месте
    /// показался бы следующий. Основную страницу другого аккаунта не трогаем: в его
    /// клиенте она стоит, а из запаса её только убираем.
    /// </summary>
    internal static bool Remove(SavedRunes page)
    {
        var s = Load();
        var (key, now) = (Key(page), Now());
        foreach (var r in s.Runes.Where(r => r.Id == page.Id || Key(r) == key).ToList()) { s.Runes.Remove(r); s.Deleted[r.Id] = now; }
        foreach (var r in OthersMains(s).Where(r => Key(r) == key).ToList()) s.Deleted[r.Id] = now;
        return Save();
    }

    /// <summary>
    /// Страницу поправили: она остаётся у своего аккаунта. Правка основной с другого
    /// аккаунта — новая страница: в его клиенте стоит прежняя.
    /// </summary>
    /// <param name="inReserve">Правили в запасе — правленая и занимает там место прежней.
    /// Поправленная уже в слоте место в запасе прежней оставляет.</param>
    internal static void Edited(SavedRunes fresh, bool inReserve)
    {
        var s = Load();
        if (Mains(s).FirstOrDefault(r => r.Id == fresh.Id) is { } main)
        {
            if (inReserve) s.Deleted[main.Id] = Now();
            (fresh.Id, fresh.Account) = (NewId(), Here);
        }
        else if (s.Runes.Find(r => r.Id == fresh.Id)?.Account is { } whose) fresh.Account = whose;
    }

    /// <summary>
    /// Записать страницы запаса и убрать названные. Чего нет ни там, ни там — остаётся:
    /// страница могла прийти мимо окна («Применить руны», синхронизация), и окно о ней
    /// не знает. Предел не проверяем: лишняя страница в запасе лучше потерянной.
    /// </summary>
    internal static bool Keep(IReadOnlyList<SavedRunes> pages, IReadOnlyCollection<string>? gone = null)
    {
        var s = Load();
        foreach (var id in gone ?? [])
            if (s.Runes.RemoveAll(r => r.Id == id) > 0) s.Deleted[id] = Now();
        var list = new List<SavedRunes>();
        foreach (var x in pages.DistinctBy(p => p.Id).Where(p => gone?.Contains(p.Id) != true))
        {
            var p = x;
            if (IsMain(s, p.Id))
            {
                // Основная другого аккаунта лежит в его снимке, вторая копия не нужна.
                // Убрали и просят назад — возвращаем запасной страницей.
                if (!s.Deleted.TryGetValue(p.Id, out var hid) || hid < p.At) continue;
                p = SavedRunes.From(p.Name, p.ToPage());
                p.Account = x.Account;
            }
            // Вернулась в запас — новее отметки об удалении, иначе её убрало бы слияние.
            if (s.Deleted.Remove(p.Id)) p.At = Now();
            list.Add(s.Runes.Find(r => r.Id == p.Id) is { } have && have.At > p.At ? have : p);
        }
        var known = list.Select(p => p.Id).ToHashSet();
        s.Runes = [.. list, .. s.Runes.Where(r => !known.Contains(r.Id))];
        return Save();
    }

    /// В запас. false — полон или не записалось.
    public static bool AddRunes(string name, RunePage page) => StoreRunes(name, page) is not null;

    /// То же, но с номером новой страницы: её могут попросить обратно.
    internal static string? StoreRunes(string name, RunePage page)
    {
        var s = Load();
        if (ReserveFull) return null;
        var fresh = SavedRunes.From(name, page);
        s.Runes.Add(fresh);
        return Save() ? fresh.Id : null;
    }

    /// Есть ли такая страница в запасе (по самим рунам, не по названию).
    public static bool HasRunes(RunePage page) => Load().Runes.Any(r => Same(r.ToPage(), page));

    public static bool Same(RunePage a, RunePage b) => Print(a) == Print(b);

    /// Страница одной строкой; порядок вторичных рун не значит ничего.
    public static string Print(RunePage p) =>
        $"{p.Primary}/{p.Sub}/{string.Join(",", p.Perks)}/{string.Join(",", p.Secondary.Order())}/{string.Join(",", p.Shards)}";

    // ── Предметы ────────────────────────────────────────────────────────────

    /// Страницы предметов чемпиона: у каждого чемпиона свои.
    public static IReadOnlyList<ItemPage> ItemsFor(int champ) => [.. Load().Items.Where(i => i.Champ == champ)];

    /// Чемпионы, у которых есть хоть одна страница.
    public static IReadOnlyList<int> ItemChampions => [.. Load().Items.Select(i => i.Champ).Distinct()];

    /// Выбранная страница чемпиона; выбранной нет — первая, страниц нет — null.
    public static ItemPage? SelectedFor(int champ)
    {
        var all = ItemsFor(champ);
        var id = Load().Selected.GetValueOrDefault(champ);
        return all.FirstOrDefault(p => p.Id == id) ?? all.FirstOrDefault();
    }

    public static void Select(int champ, string id)
    {
        var s = Load();
        if (s.Selected.GetValueOrDefault(champ) == id) return;
        s.Selected[champ] = id;
        Save();
    }

    /// Записать страницу предметов (новую или правленую) и сделать её выбранной.
    public static bool SaveItems(ItemPage page)
    {
        var s = Load();
        page.At = Now();
        foreach (var it in page.Sections.SelectMany(x => x.Items))
            if (ItemIcons.InPatch(it.Id) && ItemIcons.NameOf(it.Id) is var n && n[0] != '#') it.Name = n;
        var i = s.Items.FindIndex(p => p.Id == page.Id);
        if (i >= 0) s.Items[i] = page; else s.Items.Add(page);
        s.Deleted.Remove(page.Id);
        s.Selected[page.Champ] = page.Id;
        return Save();
    }

    public static void RemoveItems(string id)
    {
        var s = Load();
        if (s.Items.RemoveAll(p => p.Id == id) == 0) return;
        s.Deleted[id] = Now();
        Save();
    }
}
