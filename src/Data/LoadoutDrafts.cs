using System.IO;
using System.Text.Json;

namespace Counterplay;

/// <summary>
/// Черновики окон со своими рунами и предметами (loadouts.draft.json): недособранный
/// «Быстрый выбор», правка страницы, перестановка слотов, страница предметов.
///
/// Пишутся на диск с каждой правкой: окно закрылось в драфте без вопроса, началась
/// игра, погас свет — открыли снова, и всё на месте. Это не сохранённые страницы:
/// в синхронизацию черновики не едут.
/// </summary>
public static class LoadoutDrafts
{
    /// Правка одной страницы рун.
    public sealed class PageDraft
    {
        public string? Id { get; set; }          // null — новая страница
        public Loadouts.SavedRunes? Was { get; set; }   // какой была до правки
        public Loadouts.SavedRunes Page { get; set; } = new();
        public bool Open { get; set; } = true;   // правку оставили открытой
    }

    /// Место на доске: страница из слота клиента (её номер по порядку) или своя.
    public sealed class Place
    {
        public int Client { get; set; } = -1;
        public Loadouts.SavedRunes Page { get; set; } = new();
    }

    /// Несохранённая расстановка. Base — слоты клиента, которые игрок переставлял:
    /// другие там страницы — расстановка к ним не подходит.
    public sealed class LayoutDraft
    {
        public string Account { get; set; } = "";
        public string Base { get; set; } = "";
        public List<Place?> Slots { get; set; } = [];
    }

    private sealed class Store
    {
        public Dictionary<int, Loadouts.SavedRunes> Quick { get; set; } = [];   // чемпион → выбор
        public PageDraft? Edit { get; set; }
        public LayoutDraft? Layout { get; set; }
        public Dictionary<string, Loadouts.ItemPage> Items { get; set; } = [];  // номер страницы → правки
    }

    /// Старше — драфт давно кончился, просто программу закрыли раньше.
    private static readonly TimeSpan QuickLife = TimeSpan.FromMinutes(20);

    private static string FilePath => Path.Combine(Loadouts.Dir, "loadouts.draft.json");

    private static Store Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<Store>(File.ReadAllText(FilePath)) is { } s)
            {
                s.Quick ??= [];
                s.Items ??= [];
                return s;
            }
        }
        catch (Exception ex) { Log.Write($"черновики рун не прочитались: {ex.Message}"); }
        return new Store();
    }

    private static void Edited(Action<Store> edit)
    {
        var s = Load();
        var was = JsonSerializer.Serialize(s);
        edit(s);
        var now = JsonSerializer.Serialize(s);
        if (now == was) return;
        try
        {
            Directory.CreateDirectory(Loadouts.Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, now);
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) { Log.Write($"черновик не записался: {ex.Message}"); }
    }

    // ── «Быстрый выбор»: живёт один драфт ───────────────────────────────────

    public static RunePage? QuickOf(int champ) =>
        Load().Quick.GetValueOrDefault(champ) is { } q && Loadouts.Now() - q.At < QuickLife.TotalMilliseconds ? q.ToPage() : null;

    public static void SetQuick(int champ, RunePage? page) => Edited(s =>
    {
        if (page is null) s.Quick.Remove(champ);
        else if (!s.Quick.TryGetValue(champ, out var was) || !Loadouts.Same(was.ToPage(), page))
            s.Quick[champ] = Loadouts.SavedRunes.From("", page);
    });

    public static void DraftOver() => Edited(s => s.Quick.Clear());

    // ── «Свои руны» ─────────────────────────────────────────────────────────

    public static PageDraft? Edit
    {
        get => Load().Edit;
        set => Edited(s => s.Edit = value);
    }

    public static LayoutDraft? LayoutOf(string? account) =>
        Load().Layout is { } l && l.Account == (account ?? "") ? l : null;

    /// null — расстановка этого аккаунта сохранена; чужую не трогаем.
    public static void SetLayout(string? account, LayoutDraft? layout) => Edited(s =>
    {
        if (layout is not null) { layout.Account = account ?? ""; s.Layout = layout; }
        else if (s.Layout?.Account == (account ?? "")) s.Layout = null;
    });

    // ── «Настроить» ─────────────────────────────────────────────────────────

    public static Loadouts.ItemPage? ItemsOf(string id) => Load().Items.GetValueOrDefault(id);

    public static IReadOnlyList<Loadouts.ItemPage> ItemsFor(int champ) => [.. Load().Items.Values.Where(p => p.Champ == champ)];

    public static void SetItems(Loadouts.ItemPage page) => Edited(s => s.Items[page.Id] = page);

    public static void DropItems(string id) => Edited(s => s.Items.Remove(id));

    // ── Что осталось после игры ─────────────────────────────────────────────

    /// Правка или расстановка рун ждёт в «Своих рунах».
    public static bool HasRunes => Load() is var s && (s.Edit is not null || s.Layout is not null);

    /// Первая несохранённая страница предметов.
    public static Loadouts.ItemPage? FirstItems => Load().Items.Values.FirstOrDefault();
}
