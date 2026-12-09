namespace Counterplay;

// Движок подбора — режим «Тролл-пики» (нормалы, TrollPicks): кандидаты роли —
// тролл-пики, счёт тот же, что у обычных (матчапы, синергия, дыры состава,
// стиль), — так они «немного подходят драфту»; сверху надбавка за редкость
// (W_TROLL_RARE, Weights). На карточке первым — фиолетовый тег «Тролль».
public sealed partial class RecommendationEngine
{
    /// Тролл-пики моей роли, если в этом драфте режим действует; иначе null —
    /// обычный подбор.
    private static IReadOnlyList<TrollPick>? TrollPool(DraftState state, string myRole) =>
        TrollPicks.Active(state) && TrollPicks.ForRole(myRole) is { Count: > 0 } pool ? pool : null;

    /// <summary>
    /// Надбавка за редкость тролл-пикам — в счёт, в разбор по слагаемым
    /// (Parts: их сумма — Score) и в порядок. Чемпион не тролль на этой роли
    /// (мой обычный пик, наведённый) — без изменений.
    /// </summary>
    private static List<Recommendation> TrollScore(List<Recommendation> ordered, DraftState state, string myRole)
    {
        if (!TrollPicks.Active(state)) return ordered;
        return [.. ordered
            .Select(r =>
            {
                if (TrollPicks.Find(r.ChampionId, myRole) is not { } t) return r;
                var pts = W_TROLL_RARE * t.Rare;
                return r with
                {
                    Score = r.Score + pts,
                    Facts = r.Facts is { Parts: { } parts } f ? f with { Parts = [.. parts, ("troll", pts)] } : r.Facts,
                };
            })
            .OrderByDescending(r => r.Score)];
    }

    /// Теги карточки с тегом «Тролль» первым — у тролл-пика в тролл-режиме.
    private static PickBadges? WithTrollTag(PickBadges? badges, DraftState state, int champId, string myRole) =>
        TrollPicks.Active(state) && TrollPicks.Find(champId, myRole) is { } t
            ? (badges ?? PickBadges.Empty) with { Tags = [TrollTag(t), .. (badges ?? PickBadges.Empty).Tags] }
            : badges;

    /// Роль словами игрока («саппорт», «лес»), а не заголовком тир-листа
    /// («ПОДДЕРЖКА»): те же слова, что у фраз в чат, — они есть на всех языках.
    public static string RoleWord(string dbRole) => Loc.T($"phrases.roles.{dbRole}");

    /// <summary>
    /// Тег тролл-пика: что в нём необычного (роль или сборка) и цифры — как
    /// часто так играют и с каким исходом. Value — редкость: самый редкий из
    /// показанных горит ярче.
    /// </summary>
    public static PickTag TrollTag(TrollPick t)
    {
        var champ = DataDragon.Name(t.ChampionId);
        var role = RoleWord(t.Role);
        if (t.IsBuild)
        {
            var cls = Loc.T($"troll.cls.{t.Class}");
            return new PickTag("troll", 1, Loc.T("troll.tagBuild", cls),
                Loc.T("troll.tipBuild", champ, cls, role, t.ClassShare.ToString("0.0"), t.Games.ToString("N0")),
                t.Rare);
        }
        // «1 из N» читается проще, чем «0,04% игр роли».
        var oneIn = t.RoleShare > 0 ? Math.Round(100 / t.RoleShare) : 0;
        return new PickTag("troll", 1, Loc.T("troll.tagRole", role),
            Loc.T("troll.tipRole", champ, role, t.Share.ToString("0.0"), oneIn.ToString("N0"),
                  t.Winrate.ToString("0.0"), t.Games.ToString("N0")),
            t.Rare);
    }
}
