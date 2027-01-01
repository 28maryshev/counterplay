using System.Reflection;
using System.Text.Json;

namespace Counterplay;

/// <summary>
/// Профили чемпионов для Counterplay AI: что умеет набор умений, на каком складе
/// соперников чемпион проседает на каждой роли, как он играет по длине матча и
/// какие осколки на нём берут. Файл assets/champ-profiles.json собирает
/// pipeline/build_rune_profiles.py — прогон всех героев после каждого патча.
///
/// Профиля может не быть (новый чемпион, битый файл): тогда <see cref="Of"/>
/// отдаёт null, и подбор работает по правилам, которым профиль не нужен.
/// </summary>
public static class ChampProfiles
{
    /// Осколки ячейки: доля, % игр; побед к самому ходовому осколку ячейки, п.п.,
    /// и на скольких играх это видно (у самого ходового — 0 и 0).
    public sealed record Shard(double Share, double Diff, int Games);

    public sealed record RoleProfile(
        IReadOnlyDictionary<string, double> Weak, IReadOnlyDictionary<string, double> Strong,
        (double Early, double Mid, double Late)? Tempo,
        IReadOnlyList<IReadOnlyDictionary<int, Shard>> Shards)
    {
        /// На сколько чаще чемпион выигрывает линию, чем проигрывает, % игр (null —
        /// данных нет), и поправки к ожидаемому против отдельных соперников.
        public double? Lane { get; init; }
        public IReadOnlyDictionary<int, double> LaneVs { get; init; } = new Dictionary<int, double>();
    }

    public sealed record Profile(
        IReadOnlySet<string> Kit, int Dash, double ManaRounds,
        IReadOnlyDictionary<string, RoleProfile> Roles)
    {
        /// Уйти самому нечем: ни одного рывка, даже в ульте. Скачок — всё, что есть.
        public bool Immobile => Dash == 0 && !Kit.Contains("ultDash");

        /// Склады, к которым чемпион относится как соперник, — те же, по которым
        /// прогон ищет слабые стороны (foe_groups в build_rune_profiles.py).
        public bool Is(string group) => group switch
        {
            "diver"   => Kit.Contains("melee") && Dash > 0,
            "poke"    => !Kit.Contains("melee") && Dash == 0,
            "cc"      => Kit.Contains("hardCc"),
            _         => Kit.Contains(group),
        };
    }

    private static readonly Lazy<IReadOnlyDictionary<int, Profile>> Loaded = new(Load);

    public static Profile? Of(int champ) => Loaded.Value.GetValueOrDefault(champ);

    public static RoleProfile? Of(int champ, string role) => Of(champ)?.Roles.GetValueOrDefault(role);

    /// Перевес на линии: на сколько чаще выигрывает её champ, чем foe, % игр.
    /// Ожидаемое — разница двух средних, плюс поправка самой пары, если игр на неё
    /// хватило. foe = null — против среднего героя роли. null — данных нет.
    public static double? LaneLead(int champ, int? foe, string role)
    {
        if (Of(champ, role) is not { Lane: { } mine } me) return null;
        if (foe is not { } f) return mine;
        return Of(f, role)?.Lane is { } his ? mine - his + me.LaneVs.GetValueOrDefault(f) : null;
    }

    private static IReadOnlyDictionary<int, Profile> Load()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            var name = asm.GetManifestResourceNames().First(n => n.EndsWith("champ-profiles.json"));
            using var s = asm.GetManifestResourceStream(name)!;
            using var doc = JsonDocument.Parse(s);
            return Parse(doc.RootElement);
        }
        catch (Exception ex)
        {
            Log.Write($"профили чемпионов не прочитались: {ex.Message}");
            return new Dictionary<int, Profile>();
        }
    }

    public static IReadOnlyDictionary<int, Profile> Parse(JsonElement root) =>
        root.GetProperty("champions").EnumerateObject().ToDictionary(c => int.Parse(c.Name), c => new Profile(
            c.Value.GetProperty("kit").EnumerateArray().Select(x => x.GetString()!).ToHashSet(),
            c.Value.GetProperty("dash").GetInt32(),
            c.Value.GetProperty("mana").GetDouble(),
            c.Value.GetProperty("roles").EnumerateObject().ToDictionary(r => r.Name, r => Role(r.Value))));

    private static RoleProfile Role(JsonElement r)
    {
        Dictionary<string, double> Map(string n) => r.TryGetProperty(n, out var el)
            ? el.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.GetDouble()) : [];
        (double, double, double)? tempo = r.TryGetProperty("tempo", out var t)
            ? (t[0].GetDouble(), t[1].GetDouble(), t[2].GetDouble()) : null;
        var shards = new List<IReadOnlyDictionary<int, Shard>>();
        if (r.TryGetProperty("shards", out var sh))
        {
            var wr = r.TryGetProperty("shardWr", out var w) ? w : default;
            for (var i = 0; i < sh.GetArrayLength(); i++)
            {
                var top = sh[i].EnumerateObject().MaxBy(x => x.Value.GetDouble()).Name;
                var slot = new Dictionary<int, Shard>();
                foreach (var x in sh[i].EnumerateObject())
                    // Разницы нет, а осколок не самый ходовой — судить о нём не по чему.
                    if (wr.ValueKind == JsonValueKind.Array && wr[i].TryGetProperty(x.Name, out var d))
                        slot[int.Parse(x.Name)] = new(x.Value.GetDouble(), d[0].GetDouble(), d[1].GetInt32());
                    else if (x.Name == top)
                        slot[int.Parse(x.Name)] = new(x.Value.GetDouble(), 0, 0);
                shards.Add(slot);
            }
        }
        return new RoleProfile(Map("weak"), Map("strong"), tempo, shards)
        {
            Lane = r.TryGetProperty("lane", out var lane) ? lane.GetDouble() : null,
            LaneVs = Map("laneVs").ToDictionary(x => int.Parse(x.Key), x => x.Value),
        };
    }
}
