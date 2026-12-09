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
                // Редкость — только у офф-роли (как редко чемпион на этой
                // роли). У необычной сборки своей роли «редкость» считалась из
                // той же доли класса, что и необычность, и шла вторым бонусом
                // за один факт.
                var pts = W_TROLL_RARE * (t.IsBuild ? 0 : t.Rare) + W_TROLL_NOVEL * t.Novel;
                // Случайность игры (TrollPicks.Luck): своя в каждом драфте.
                var luck = W_TROLL_LUCK * (2 * TrollPicks.Luck(state.GameId, r.ChampionId) - 1);
                if (r.Facts is not { Parts: { } parts } f)
                    return r with { Score = r.Score + pts + luck };
                // Не зависящее от драфта — с долей TROLL_STATIC_KEEP (Weights):
                // сила в патче — нулём.
                (string Key, double Points)[] kept = [.. parts.Select(p =>
                    TROLL_STATIC_KEEP.TryGetValue(p.Key, out var k) ? (p.Key, p.Points * k) : p),
                    ("troll", pts), ("luck", luck)];
                return r with { Score = kept.Sum(p => p.Points), Facts = f with { Parts = kept } };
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
    /// Тег тролл-пика — сама сборка: что это за сборка («Крит-сборка»), три
    /// ключевых предмета иконками на теге, вся сборка и кейстоун — в подсказке
    /// (окно, TagVm). Слово «тролль» не нужно: в режиме тролли все (владелец,
    /// 09.12: «вместо „Тролль саппорт“ сразу описывать билд»). В подсказке —
    /// чем сборка необычна и как часто так играют. Value — необычность
    /// сборки вместе с редкостью: самый странный из показанных горит ярче.
    /// </summary>
    public static PickTag TrollTag(TrollPick t)
    {
        var champ = DataDragon.Name(t.ChampionId);
        var role = RoleWord(t.Role);
        var cls = t.BuildClass ?? t.Class;
        var text = cls is null ? Loc.T("troll.tagRole", role) : Upper(Loc.T($"troll.cls.{cls}"));

        var tip = new List<string>();
        // Известная тролль-сборка сообщества — первой строкой.
        if (t.Meme) tip.Add(Loc.T("troll.tipMeme"));
        // Чем необычна: класс сборки на этой роли у всех и у самого чемпиона.
        if (cls is not null && t.Build.Count > 0)
            tip.Add(Loc.T("troll.tipNovel", champ, Loc.T($"troll.cls.{cls}"), role,
                          t.RoleClassShare.ToString("0.0"), t.ChampClassShare.ToString("0.0")));
        if (t.IsBuild)
            tip.Add(Loc.T("troll.tipBuild", t.ClassShare.ToString("0.0"), t.Games.ToString("N0")));
        else
        {
            // «1 из N» читается проще, чем «0,04% игр роли».
            var oneIn = t.RoleShare > 0 ? Math.Round(100 / t.RoleShare) : 0;
            tip.Add(Loc.T("troll.tipRole", champ, role, t.Share.ToString("0.0"), oneIn.ToString("N0"),
                          t.Winrate.ToString("0.0"), t.Games.ToString("N0")));
        }
        return new PickTag("troll", 1, text, string.Join("\n", tip), Math.Max(t.Novel, t.Rare))
        {
            Items = t.Build, KeyItems = t.KeyItems, Keystone = t.Keystone,
        };
    }

    /// Первая буква заглавной — по языку программы («крит-сборка» → «Крит-сборка»).
    private static string Upper(string s)
    {
        if (s.Length == 0) return s;
        System.Globalization.CultureInfo culture;
        try { culture = System.Globalization.CultureInfo.GetCultureInfo(Loc.Current); }
        catch (System.Globalization.CultureNotFoundException) { culture = System.Globalization.CultureInfo.InvariantCulture; }
        return char.ToUpper(s[0], culture) + s[1..];
    }
}
