using System.Text.Json;

namespace Counterplay;

/// <summary>
/// Какие заклинания берут на чемпионе против каждого врага (pipeline/export_spells.py).
/// Врага, против которого на этой роли собрано мало игр, в файле нет; не набралось
/// ни одного — нет и самого раздела, и пара Counterplay AI не показывается.
/// </summary>
public sealed record SpellVs(
    IReadOnlyList<SpellVs.Usual> Base,
    // Враг → во сколько раз чаще обычного берут каждую пару из Base (по порядку).
    IReadOnlyDictionary<int, IReadOnlyList<double>> Foes)
{
    /// Пара, доля игр с ней по всей базе и винрейт в последних патчах.
    public sealed record Usual(int A, int B, double Share, double Winrate);

    /// r — файл связки целиком. null — базы ещё не набралось.
    public static SpellVs? Parse(JsonElement r)
    {
        if (!r.TryGetProperty("spellVs", out var el) || el.ValueKind != JsonValueKind.Object) return null;
        var usual = el.GetProperty("base").EnumerateArray().Select(p =>
        {
            var ids = p.GetProperty("spells");
            return new Usual(ids[0].GetInt32(), ids[1].GetInt32(),
                             p.GetProperty("share").GetDouble(), p.GetProperty("wr").GetDouble());
        }).ToList();
        var foes = new Dictionary<int, IReadOnlyList<double>>();
        foreach (var f in el.GetProperty("foes").EnumerateObject())
        {
            var lifts = f.Value.EnumerateArray().Select(x => x.GetDouble()).ToList();
            if (lifts.Count == usual.Count) foes[int.Parse(f.Name)] = lifts;
        }
        return usual.Count > 0 && foes.Count > 0 ? new(usual, foes) : null;
    }
}
