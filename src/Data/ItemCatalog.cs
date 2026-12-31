using System.Text.RegularExpressions;

namespace Counterplay;

/// <summary>
/// Магазин окна «Настроить»: какие характеристики даёт предмет и кому он нужен.
///
/// Характеристики — из описания предмета в данных Riot (блок &lt;stats&gt;), «эффекты
/// при атаке» — из меток. Классов магазина в этих данных нет, поэтому класс
/// выводим из характеристик: крит и скорость атаки — стрелкам, пробивание с
/// силой атаки — убийцам, броня без урона — танкам.
/// </summary>
public static class ItemCatalog
{
    [Flags]
    public enum Stat
    {
        None = 0,
        Ad = 1, Crit = 2, AttackSpeed = 4, OnHit = 8, ArmorPen = 16,
        Ap = 32, Mana = 64, MagicPen = 128,
        Health = 256, Armor = 512, MagicResist = 1024,
        Haste = 2048, Move = 4096, Vamp = 8192,
    }

    public enum Class { All, Fighter, Marksman, Assassin, Mage, Tank, Support }

    /// Столбик фильтров — группами, как в магазине игры.
    public static readonly Stat[][] Filters =
    [
        [Stat.Ad, Stat.Crit, Stat.AttackSpeed, Stat.OnHit, Stat.ArmorPen],
        [Stat.Ap, Stat.Mana, Stat.MagicPen],
        [Stat.Health, Stat.Armor, Stat.MagicResist],
        [Stat.Haste, Stat.Move, Stat.Vamp],
    ];

    public sealed record Entry(int Id, Stat Stats, IReadOnlySet<Class> Classes);

    private static IReadOnlyDictionary<int, string[]>? _from;
    private static IReadOnlyList<Entry> _all = [];

    /// Предметы магазина, дорогие первыми.
    public static IReadOnlyList<Entry> All
    {
        get
        {
            if (ReferenceEquals(_from, ItemIcons.Shop)) return _all;
            _from = ItemIcons.Shop;
            return _all = [.. _from
                .Select(kv => Read(kv.Key, kv.Value, ItemIcons.EnglishOf(kv.Key)))
                .OrderByDescending(e => ItemIcons.CostOf(e.Id)).ThenBy(e => e.Id)];
        }
    }

    /// Подходит ли предмет: класс, все выбранные характеристики сразу и поиск.
    public static IEnumerable<Entry> Find(Class cls, Stat stats, string query) => All.Where(e =>
        (cls == Class.All || e.Classes.Contains(cls))
        && (e.Stats & stats) == stats
        && (query.Length == 0 || ItemIcons.NameOf(e.Id).Contains(query, StringComparison.CurrentCultureIgnoreCase)));

    internal static Entry Read(int id, string[] tags, string english)
    {
        var stats = StatsOf(tags, english);
        return new Entry(id, stats, ClassesOf(stats, tags, english));
    }

    private static Stat StatsOf(string[] tags, string english)
    {
        var s = Stat.None;
        var block = Regex.Match(english, "<stats>(.*?)</stats>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        if (block.Success)
        {
            foreach (var line in Regex.Split(block.Groups[1].Value, @"<br\s*/?>", RegexOptions.IgnoreCase))
            {
                var t = Regex.Replace(line, "<[^>]+>", " ");
                bool Says(string w) => t.Contains(w, StringComparison.OrdinalIgnoreCase);
                if (Says("Magic Penetration")) s |= Stat.MagicPen;
                else if (Says("Armor Penetration") || Says("Lethality")) s |= Stat.ArmorPen;
                else if (Says("Attack Damage")) s |= Stat.Ad;
                else if (Says("Critical Strike Chance")) s |= Stat.Crit;
                else if (Says("Attack Speed")) s |= Stat.AttackSpeed;
                else if (Says("Ability Power")) s |= Stat.Ap;
                else if (Says("Mana")) s |= Stat.Mana;
                else if (Says("Health")) s |= Stat.Health;
                else if (Says("Magic Resist")) s |= Stat.MagicResist;
                else if (Says("Armor")) s |= Stat.Armor;
                else if (Says("Haste")) s |= Stat.Haste;
                else if (Says("Move")) s |= Stat.Move;
                else if (Says("Life Steal") || Says("Omnivamp") || Says("Vamp")) s |= Stat.Vamp;
            }
        }
        else
            // Английского описания нет (сеть оборвалась) — хватит и меток.
            foreach (var tag in tags)
                s |= tag switch
                {
                    "Damage" => Stat.Ad, "CriticalStrike" => Stat.Crit, "AttackSpeed" => Stat.AttackSpeed,
                    "ArmorPenetration" => Stat.ArmorPen, "SpellDamage" => Stat.Ap,
                    "Mana" or "ManaRegen" => Stat.Mana, "MagicPenetration" => Stat.MagicPen,
                    "Health" => Stat.Health, "Armor" => Stat.Armor, "SpellBlock" => Stat.MagicResist,
                    "AbilityHaste" or "CooldownReduction" => Stat.Haste,
                    "Boots" or "NonbootsMovement" => Stat.Move, "LifeSteal" or "SpellVamp" => Stat.Vamp,
                    _ => Stat.None,
                };
        if (tags.Contains("OnHit")) s |= Stat.OnHit;
        if (tags.Contains("Boots")) s |= Stat.Move;
        return s;
    }

    private static IReadOnlySet<Class> ClassesOf(Stat s, string[] tags, string english)
    {
        var c = new HashSet<Class>();
        bool Has(Stat x) => (s & x) != 0;
        var consumable = tags.Contains("Consumable") || tags.Contains("Trinket");
        var boots = tags.Contains("Boots");
        var defence = Has(Stat.Armor) || Has(Stat.MagicResist);

        // Зелья, тотемы и простые сапоги нужны всем.
        if (consumable || boots && (s & ~(Stat.Move | Stat.OnHit)) == 0)
            return Enum.GetValues<Class>().Where(x => x != Class.All).ToHashSet();

        if (Has(Stat.Ad))
        {
            if (Has(Stat.Health) || defence || Has(Stat.Vamp) && !Has(Stat.Crit) || Has(Stat.Haste) && !Has(Stat.Crit)) c.Add(Class.Fighter);
            if (Has(Stat.Crit) || Has(Stat.AttackSpeed) || Has(Stat.Vamp) && !Has(Stat.Health)) c.Add(Class.Marksman);
            if (Has(Stat.ArmorPen) && !Has(Stat.Crit)) c.Add(Class.Assassin);
            // Голая сила атаки — заготовка для всех, кто бьёт физически.
            if (s == Stat.Ad) c.UnionWith([Class.Fighter, Class.Marksman, Class.Assassin]);
        }
        else if (Has(Stat.Crit) || Has(Stat.AttackSpeed))
        {
            c.Add(Class.Marksman);
            if (!Has(Stat.Crit)) c.Add(Class.Fighter);
        }
        else if (Has(Stat.ArmorPen)) c.Add(Class.Assassin);

        // Предмет поддержки: золото на линии, лечение и щиты, помощь союзнику.
        var text = Regex.Replace(english, "<[^>]+>", " ");
        var ally = tags.Contains("GoldPer") || tags.Contains("Aura") && !Has(Stat.Ad) && Regex.IsMatch(text, "\\b(ally|allies|allied)\\b", RegexOptions.IgnoreCase)
                   || text.Contains("Heal and Shield Power", StringComparison.OrdinalIgnoreCase);
        if (ally) c.Add(Class.Support);

        if (Has(Stat.Ap) && !ally || Has(Stat.MagicPen) || s == Stat.Mana) c.Add(Class.Mage);
        if (!Has(Stat.Ad) && !Has(Stat.Ap) && !Has(Stat.AttackSpeed) && !Has(Stat.Crit)
            && (defence || Has(Stat.Health))) c.Add(Class.Tank);
        if (boots && defence) c.Add(Class.Fighter);
        if (boots && Has(Stat.Haste)) c.UnionWith([Class.Assassin, Class.Mage, Class.Support]);
        if (s == Stat.Haste) c.UnionWith([Class.Fighter, Class.Assassin, Class.Mage, Class.Support]);
        if (s == Stat.Move) c.UnionWith([Class.Support, Class.Assassin]);
        return c;
    }
}
