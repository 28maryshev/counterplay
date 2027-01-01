namespace Counterplay;

// Подбор предметов — по картине всего драфта (DraftPicture) и выбранным рунам.
// Владелец (01.01.2027): «все эти механики нужно добавить в Counterplay AI —
// подбор рун и предметов». Состав врагов разбирает EnemyComp; здесь — то, чего
// по составу не видно: чего не хватает самому чемпиону и что уже дают руны.
//
// Матчами эти поправки пока не проверены: предметы вместе с врагами сбор пишет
// только в новой таблице (pipeline/match_sample.py), проверка — tests/AiRunes/Sample.cs.
// Поэтому веса у них ниже, чем у задач состава, и
// предмет всё равно только из тех, что на чемпионе собирают и с которыми он
// не проигрывает.
public static partial class BuildAdvisor
{
    // Слабость чемпиона против склада соперников на линии, п.п.: меньше — не повод
    // тратить слот.
    private const double WeakEdge = 1.5;

    /// Предмет с кнопкой под Космическое знание: он чаще готов. Столько п.п.
    /// винрейта это стоит при выборе из равных предметов.
    private const double ActiveBonus = 0.5;

    /// Задачи, которых не видно по составу, — дописать к списку.
    private static void AddByDraft(List<Need> defense, List<Need> pressure, EnemyComp comp,
                                   DraftPicture d, bool iAmMagic)
    {
        bool Has(string kind) => defense.Concat(pressure).Any(n => n.Kind == kind);
        void Put(List<Need> to, string kind, double weight, string why)
        {
            if (!Has(kind)) to.Add(new Need(kind, weight, why, ReferenceEquals(to, defense)));
        }

        var classes = DataDragon.ClassTags(d.Me);
        var beefy = classes.Contains("Tank") || classes.Contains("Fighter");
        if (d.Immobile && !beefy && d.Engagers >= 2)
            Put(defense, "survive", 1.0, Loc.T("build.immobile", d.Engagers));

        // Слабое место чемпиона на роли — и соперник по линии как раз такой.
        if (d.Opponent is not { } o || ChampProfiles.Of(o) is not { } foe
            || ChampProfiles.Of(d.Me, d.Role) is not { } mine) return;
        bool Weak(string group) => mine.Weak.GetValueOrDefault(group) <= -WeakEdge && foe.Is(group);
        var name = DataDragon.Name(o);
        if (Weak("tank") && comp.Tanks > 0)
            Put(pressure, iAmMagic ? "magicpen" : "armorpen", 0.9, Loc.T("build.weakTank", name));
        if (!beefy && (Weak("assassin") || Weak("diver")))
            Put(defense, "survive", 0.9, Loc.T("build.weakDive", name));
    }

    /// Стойкость уже есть в рунах — слот под неё менее срочный, чем остальное.
    private static void EaseByRunes(List<Need> defense, RunePage? runes)
    {
        if (runes is null || !runes.Shards.Contains(RuneAdvisor.ShardTenacity)
            && !runes.Perks.Concat(runes.Secondary).Contains(RuneAdvisor.Unflinching)) return;
        for (var i = 0; i < defense.Count; i++)
            if (defense[i].Kind == "tenacity") defense[i] = defense[i] with { Weight = defense[i].Weight * 0.7 };
    }

    /// Чем берём лучший из подходящих: винрейт предмета, приглушённый объёмом, и
    /// прибавка за кнопку, если взято Космическое знание.
    private static double ItemScore(ItemStat i, RunePage? runes) =>
        50 + (i.Winrate - 50) * i.Games / (i.Games + 100.0)
        + (runes is not null && runes.Perks.Concat(runes.Secondary).Contains(RuneAdvisor.CosmicInsight)
           && ItemFacts.Of(i.Id) is { } f && (f.Stasis || f.Cleanse) ? ActiveBonus : 0);
}
