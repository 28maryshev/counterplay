namespace Counterplay;

/// <summary>
/// Страница рун, которую игрок собирает сам, — правила клиента без окна: одна
/// руна в ряду, во вторичном дереве две из разных рядов, деревья не совпадают.
/// Третья вторичная вытесняет ту, что выбрана раньше, — как в клиенте. Новый
/// черновик пуст: деревья и руны игрок прокликивает сам, готовую берёт Load.
/// </summary>
public sealed class RuneDraft(
    Func<int, (int Style, int Row)?> slotOf, IReadOnlyList<RunePage> popular)
{
    /// Осколки по рядам. В справочнике Riot их нет, ряды — как в клиенте.
    public static readonly int[][] ShardRows =
        [[5008, 5005, 5007], [5008, 5010, 5001], [5011, 5013, 5001]];

    public int Primary { get; private set; }
    public int Sub { get; private set; }
    public int[] Perks { get; private set; } = new int[4];
    public int[] Shards { get; private set; } = new int[3];

    // В порядке нажатий: первая — кандидат на вытеснение.
    private List<int> _second = [];
    public IReadOnlyList<int> Secondary => _second;

    // Что было выбрано в дереве до ухода с него: вернулся — руны на месте.
    private readonly Dictionary<int, int[]> _wasPrimary = [];
    private readonly Dictionary<int, List<int>> _wasSecond = [];

    public bool Complete => Primary != 0 && Sub != 0 && Perks.All(p => p != 0)
                            && _second.Count == 2 && Shards.All(s => s != 0);

    /// Взять готовую страницу. Руны, которых в справочнике уже нет, остаются
    /// пустыми местами: клиент страницу с ними не примет.
    public void Load(RunePage p)
    {
        Primary = p.Primary;
        Sub = p.Sub == p.Primary ? 0 : p.Sub;
        Perks = new int[4];
        foreach (var id in p.Perks)
            if (slotOf(id) is { } s && s.Style == Primary && s.Row is >= 0 and < 4) Perks[s.Row] = id;
        _second = [];
        foreach (var id in p.Secondary) AddSecond(id);
        for (var i = 0; i < 3; i++)
            Shards[i] = i < p.Shards.Count && ShardRows[i].Contains(p.Shards[i]) ? p.Shards[i] : ShardRows[i][0];
    }

    /// Вернуть недособранный выбор как был: пустые места остаются пустыми.
    public void Restore(RunePage p)
    {
        (Primary, Sub) = (p.Primary, p.Sub);
        for (var i = 0; i < 4; i++) Perks[i] = i < p.Perks.Count ? p.Perks[i] : 0;
        for (var i = 0; i < 3; i++) Shards[i] = i < p.Shards.Count ? p.Shards[i] : 0;
        _second = [.. p.Secondary.Where(id => id != 0)];
    }

    /// Ничего не выбрано.
    public bool Empty => Primary == 0 && Sub == 0 && Shards.All(s => s == 0);

    public void SetPrimary(int style)
    {
        if (style == Primary) return;
        Remember();
        // Новое основное было вторичным — деревья меняются местами.
        if (style == Sub) { Sub = Primary; _second = SecondFor(Sub); }
        Primary = style;
        Perks = _wasPrimary.GetValueOrDefault(style)?.ToArray() ?? PerksFrom(style);
    }

    public void SetSub(int style)
    {
        if (style == Sub || style == Primary) return;
        Remember();
        Sub = style;
        _second = SecondFor(style);
    }

    /// Клик по руне. true — страница изменилась.
    public bool Pick(int rune)
    {
        if (slotOf(rune) is not { } s) return false;
        if (s.Style == Primary)
        {
            if (Perks[s.Row] == rune) return false;
            Perks[s.Row] = rune;
            return true;
        }
        return AddSecond(rune);
    }

    public bool PickShard(int row, int shard)
    {
        if (Shards[row] == shard || !ShardRows[row].Contains(shard)) return false;
        Shards[row] = shard;
        return true;
    }

    public RunePage ToPage() => new(Primary, Sub, [.. Perks],
        [.. _second.OrderBy(r => slotOf(r)?.Row ?? 0)], [.. Shards], 0, 0);

    private bool AddSecond(int rune)
    {
        if (slotOf(rune) is not { } s || s.Style != Sub || s.Row == 0 || _second.Contains(rune)) return false;
        var same = _second.FindIndex(r => slotOf(r)?.Row == s.Row);
        if (same >= 0) _second.RemoveAt(same);
        else if (_second.Count == 2) _second.RemoveAt(0);
        _second.Add(rune);
        return true;
    }

    private void Remember()
    {
        if (Primary != 0) _wasPrimary[Primary] = [.. Perks];
        if (Sub != 0) _wasSecond[Sub] = [.. _second];
    }

    // Новое дерево — сразу с ходовыми рунами чемпиона, если с ним играют:
    // поправить одну быстрее, чем прокликать четыре.
    private int[] PerksFrom(int style)
    {
        var perks = new int[4];
        if (popular.FirstOrDefault(p => p.Primary == style) is { } page)
            foreach (var id in page.Perks)
                if (slotOf(id) is { } s && s.Style == style && s.Row is >= 0 and < 4) perks[s.Row] = id;
        return perks;
    }

    private List<int> SecondFor(int style)
    {
        if (_wasSecond.TryGetValue(style, out var was)) return [.. was];
        return popular.FirstOrDefault(p => p.Sub == style)?.Secondary
            .Where(id => slotOf(id) is { } s && s.Style == style && s.Row > 0).Take(2).ToList() ?? [];
    }
}
