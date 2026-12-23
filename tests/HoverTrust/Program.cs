using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Counterplay;

namespace Counterplay.Tests;

/// <summary>
/// Союзник показал чемпиона, но ещё не взял. Владелец (22.11.2026): «в
/// определённой степени будет срабатывать синергия с ним, а по большей части
/// работать блайндпик, потому что ты пикаешь первый»; на парах линий — стрелок
/// и саппорт, лес и мид, лес и топ — синергия повышенная, и в списке часть
/// чемпионов надёжны вслепую, а часть помечена «Хорош с показанным: …». До
/// того наведённый считался как взятый, и на раннем пике наведённый стрелок
/// решал список саппорта целиком.
///
/// 1. Строки тега и подсказки на всех языках.
/// 2. Всё, что оценка берёт от союзника, у наведённого напарника по паре
///    линий — ровно HOVER_TRUST_PAIR от взятого, у прочих — HOVER_TRUST
///    (оба 0,4 с 07.12.2026; было 0,6 и 0,4): сдвиг оценки каждого кандидата против пустого слота и полоска
///    синергии. Пустой слот — с этим чемпионом в банах. Ожидание вслепую
///    (слагаемые lane и duo) из сравнения вычтено: из поля соперника
///    наведённый уходит своей долей, взятый и забаненный — целиком, это
///    отдельное правило, его держит tests/HoverField.
/// 3. Два наведённых — напарник и прочий: каждый со своим весом (смесь
///    наборов в Shown.cs).
/// 4. Наведённый в свой ход (чемпион в слоте, ход не кончился) — наведённый.
/// 5. Союзник быстро перебирает (HeldPicks) — тот, на ком держим подбор, с
///    весом наведённого.
/// 6. Взявший рядом с наведённым: взявший — целиком.
/// 7. Напарник по пати — целиком, даже наведённый: договариваетесь голосом.
/// 8. Подсказка напарнику: мой наведённый пик — целиком, как взятый.
/// 9. Тег «Хорош с показанным: Юнара» — у тех, кто с ней заметно лучше, пока
///    она наведена; у взятой и у наведённого не напарника — нет.
///
/// Плюс замер для справки: по шести парам — сколько из первых шести под
/// показанного, сколько с тегом, сколько надёжных вслепую.
///
/// База матчей — настоящая, только чтение; пулы, пати и история — свои.
/// </summary>
internal static class Program
{
    private static int _fails;

    private const int Yunara = 804, Jinx = 222, Samira = 360, Ezreal = 81, Kaisa = 145;
    private const int Braum = 201, LeeSin = 64, Malphite = 54, Ahri = 103;
    private const long MeId = 1001, FriendId = 1002;
    // HOVER_TRUST, HOVER_TRUST_PAIR в Weights.cs. Пара была 0,6 до 07.12.2026:
    // синергия по парам ролей подняла вес стрелка у саппорта (и наоборот) в 1,6
    // раза, и на 0,6 наведённый стрелок двигал оценки почти как видимый
    // соперник (Visible: 2,43 против 2,55). Вложенная смесь (пункты 3, 6) при
    // равных весах вырождается, но формула та же — пусть держит.
    private const double Trust = 0.4, TrustPair = 0.4;

    [STAThread]
    private static int Main()
    {
        // Своя папка вместо папки игрока — до первого обращения к хранилищам.
        AppPaths.RootOverride = Path.Combine(Path.GetTempPath(), "counterplay-test-root", "HoverTrust");
        if (Directory.Exists(AppPaths.RootOverride)) Directory.Delete(AppPaths.RootOverride, recursive: true);
        Directory.CreateDirectory(AppPaths.RootOverride);
        var real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Counterplay");
        DataDb.DirOverride = real;   // база матчей — настоящая, только чтение
        // Справочник имён — копией к себе: в выводе нужны имена, а не номера.
        var dd = Path.Combine(AppPaths.RootOverride, "ddragon");
        Directory.CreateDirectory(dd);
        foreach (var f in new[] { "champion-ru_RU.json", "champion-ru_RU.ver" })
        {
            var src = Path.Combine(real, "ddragon", f);
            if (File.Exists(src)) File.Copy(src, Path.Combine(dd, f), overwrite: true);
        }
        PoolStore.DirOverride = Path.Combine(AppPaths.RootOverride, "pools");
        Directory.CreateDirectory(PoolStore.DirOverride);
        PoolStore.Reload();
        Console.OutputEncoding = Encoding.UTF8;
        Log.FileDisabled = true;
        Loc.Init();   // английская база строк — запасная для всех языков
        Loc.SetLanguage("ru");
        DataDragon.LoadFromCache("ru_RU");

        Strings();
        TagWidth();
        var db = RecommendationEngine.FindDb();
        if (db is null) { Check("база матчей есть", false, "подбор не проверить"); return Done(); }
        using var engine = RecommendationEngine.Create(db, "emerald");
        engine.Mastery = new Dictionary<int, long>();

        Weight(engine);
        TwoHovered(engine);
        OwnTurn(engine);
        Held(engine);
        LockedAndHovered(engine);
        Mate(engine);
        MateHint(engine);
        Tag(engine);
        Measure(engine);
        FoeShown(engine);
        Visible(engine, full: Environment.GetEnvironmentVariable("CP_VISIBLE_FULL") == "1");
        return Done();
    }

    // ── 1а. Тег влезает в карточку ──────────────────────────────────────────

    /// Место под текст тега: колонка имени в карточке пика — 230
    /// (PickCardTemplates.xaml), чип (TagTemplate) — отступы 6 и 9, рамка 1+1,
    /// значок 13 и зазор 5, справа 5 до соседа. Столько же — MaxWidth текста в
    /// TagTemplate: длиннее переносится на вторую строку.
    private const double TagTextRoom = 230 - (6 + 9) - 2 - (13 + 5) - 5;

    /// <summary>
    /// Тег «С показанным: …» на каждом языке со всеми именами чемпионов этого
    /// языка (справочник Data Dragon с диска игрока, только чтение; нет
    /// справочника языка — английские имена) и цифрой «+3,9». Меряем тем же
    /// шрифтом, что в окне: Ubuntu Sans SemiBold 12. До 22.11 тег «Хорош с
    /// показанным: Юнара +3,9%» был шире места (205 из 190) и обрезался краем
    /// колонки. Теперь: с девятью именами из десяти — одна строка, с самыми
    /// длинными («Нуну и Виллумп») — не больше двух, и шаблон правда переносит.
    /// </summary>
    private static void TagWidth()
    {
        Console.WriteLine("── тег влезает в карточку ──");
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "assets", "fonts")))
            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar));
        if (dir is null) { Check("папка шрифтов найдена", false, AppContext.BaseDirectory); return; }
        var family = new System.Windows.Media.FontFamily(
            new Uri(Path.Combine(dir, "assets", "fonts") + Path.DirectorySeparatorChar), "./#Ubuntu Sans");
        var face = new System.Windows.Media.Typeface(family, System.Windows.FontStyles.Normal,
            System.Windows.FontWeights.SemiBold, System.Windows.FontStretches.Normal);
        double W(string s) => new System.Windows.Media.FormattedText(s, System.Globalization.CultureInfo.InvariantCulture,
            System.Windows.FlowDirection.LeftToRight, face, 12, System.Windows.Media.Brushes.White, 1.0)
            .WidthIncludingTrailingWhitespace;

        var dd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Counterplay", "ddragon");
        var locales = new Dictionary<string, string>
        {
            ["ru"] = "ru_RU", ["en"] = "en_US", ["de"] = "de_DE", ["es"] = "es_ES", ["fr"] = "fr_FR",
            ["it"] = "it_IT", ["pl"] = "pl_PL", ["pt"] = "pt_BR", ["tr"] = "tr_TR", ["uk"] = "uk_UA",
            ["ja"] = "ja_JP", ["ko"] = "ko_KR", ["zh"] = "zh_CN", ["th"] = "th_TH", ["vi"] = "vi_VN",
        };
        // Справочник языка — из кэша игрока (только чтение), а нет там — из
        // своей папки. Программа держит справочник только на языке игрока:
        // 02.12 на машине с русской программой английского не было, и пункт
        // падал «справочника имён на диске нет», а прочие языки мерились
        // английскими именами. Недостающие скачиваем к себе, не к игроку.
        var own = Path.Combine(AppPaths.RootOverride!, "ddragon");
        string? FileOf(string loc) => new[] { dd, own }
            .Select(d => Path.Combine(d, $"champion-{loc}.json")).FirstOrDefault(File.Exists);
        var missing = locales.Values.Where(l => FileOf(l) is null).ToList();
        foreach (var l in missing) DataDragon.LoadAsync(l, CancellationToken.None).GetAwaiter().GetResult();
        if (missing.Count > 0)
        {
            Console.WriteLine($"   справочник скачан к себе: {string.Join(", ", missing)}");
            DataDragon.LoadFromCache("ru_RU");   // имена в выводе — снова русские
        }
        List<(string Key, string Name)>? Names(string loc)
        {
            var f = FileOf(loc);
            if (f is null) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(f));
            return [.. doc.RootElement.GetProperty("data").EnumerateObject()
                         .Select(c => (c.Value.GetProperty("key").GetString() ?? "", c.Value.GetProperty("name").GetString() ?? ""))];
        }
        var en = Names("en_US");
        if (en is null) { Check("справочник имён на диске", false, dd); return; }
        var bad = new List<string>();
        var twoLines = new List<string>();
        foreach (var (lang, loc) in locales)
        {
            var names = Names(loc);
            var src = names is null ? "имена en" : "свои имена";
            names ??= en;
            Loc.SetLanguage(lang);
            string Text(string name) => Loc.T("pickTag.shown", name, "+3,9");
            var widest = names.MaxBy(n => W(Text(n.Name)));
            var yunara = names.FirstOrDefault(n => n.Key == Yunara.ToString()).Name ?? "Yunara";
            var w = W(Text(widest.Name));
            var oneLine = names.Count(n => W(Text(n.Name)) <= TagTextRoom) / (double)names.Count;
            Console.WriteLine($"   {lang} ({src}): «{Text(yunara)}» {W(Text(yunara)):F0}, " +
                              $"в одну строку {100 * oneLine:F0}% имён, шире всех «{Text(widest.Name)}» {w:F0} из {TagTextRoom:F0}");
            if (oneLine < 0.9 || W(Text(yunara)) > TagTextRoom) bad.Add($"{lang} {100 * oneLine:F0}%");
            // Две строки: перенос по словам теряет хвост строки — запас в 20 пикселей.
            if (w > 2 * TagTextRoom - 20) twoLines.Add($"{lang} {w:F0}");
        }
        Loc.SetLanguage("ru");
        Check("тег в одну строку с девятью именами из десяти и с Юнарой, на всех языках", bad.Count == 0,
              bad.Count == 0 ? $"место {TagTextRoom:F0}" : string.Join(", ", bad));
        Check("с самым длинным именем — не больше двух строк", twoLines.Count == 0, string.Join(", ", twoLines));

        // Шаблон тега переносит текст на ту же ширину, а не режет его краем колонки.
        var xaml = File.ReadAllText(Path.Combine(dir, "src", "Ui", "Overlay", "OverlayResources.xaml"));
        // Шаблон — до следующего ресурса, а не до первого </DataTemplate>: с
        // 09.12.2026 в подсказке и на теге тролл-пика свои вложенные шаблоны
        // (сборка, три предмета), и на первом же из них текст тега терялся.
        var at   = xaml.IndexOf(@"x:Key=""TagTemplate""", StringComparison.Ordinal);
        var next = at < 0 ? -1 : xaml.IndexOf("x:Key=", at + 1, StringComparison.Ordinal);
        var body = at < 0 ? "" : next < 0 ? xaml[at..] : xaml[at..next];
        var text = Regex.Match(body, @"<TextBlock Text=""\{Binding Text\}""[^>]*>", RegexOptions.Singleline).Value;
        Check("в TagTemplate текст переносится на ширине места",
              text.Contains(@"TextWrapping=""Wrap""") && text.Contains($@"MaxWidth=""{TagTextRoom:F0}"""),
              text.Length == 0 ? "TextBlock тега не найден" : Regex.Replace(text, @"\s+", " "));
    }

    // ── 10. Соперник на линии виден ─────────────────────────────────────────

    /// <summary>
    /// Владелец (22.11): вслепую — синергия с показанным частью, а когда
    /// соперник на линии уже виден, «веса сильно пойдут в сторону
    /// контрпика». Так и выходит без отдельного веса: знание соперника
    /// разбрасывает оценки в 2–5 раз сильнее наведённого напарника, и
    /// большинство первых шести — под соперника. Проверка держит это с
    /// запасом (разброс от соперника не меньше полутора от напарника, под
    /// соперника в шестёрке больше, чем под напарника) и печатает, что было
    /// бы на других весах пары (0,6 — как было до 07.12.2026). По три напарника и три соперника на пару
    /// линий; CP_VISIBLE_FULL=1 — по пять, как в замере 22.11.
    /// </summary>
    private static void Visible(RecommendationEngine engine, bool full)
    {
        Console.WriteLine("── соперник на линии виден, напарник по паре навёл ──");
        var cases = new (string Me, string Pos, string PPos, int[] Partners, int[] Foes)[]
        {
            ("саппорт", "utility", "bottom",  [Yunara, Jinx, Samira, Ezreal, Kaisa], [412, 117, 111, 89, 267]),
            ("стрелок", "bottom",  "utility", [117, 111, 412, 267, 89],              [222, 51, 81, 145, 202]),
            ("мид",     "middle",  "jungle",  [64, 59, 234, 60, 121],                [103, 157, 134, 238, 61]),
            ("лес",     "jungle",  "middle",  [157, 61, 103, 517, 163],              [64, 104, 121, 234, 56]),
            ("лес",     "jungle",  "top",     [122, 54, 24, 164, 516],               [64, 104, 121, 234, 56]),
            ("топ",     "top",     "jungle",  [64, 59, 234, 60, 121],                [122, 86, 24, 17, 516]),
        };
        var ts = new[] { TrustPair, 0.6, 0.3, 0.2 };
        var take = full ? 5 : 3;
        foreach (var c in cases)
        {
            double sdAlly = 0, sdFoe = 0, n = 0, tagged = 0;
            var fromPartner = new double[ts.Length]; var fromFoe = new double[ts.Length];
            foreach (var p in c.Partners.Take(take))
            foreach (var f in c.Foes.Take(take))
            {
                if (p == f) continue;
                var foe = new DraftPlayer(10, f, 0, c.Pos, false);
                var me = new DraftPlayer(0, 0, 0, c.Pos, true);
                DraftState D(bool partner, bool withFoe)
                {
                    var team = partner ? new List<DraftPlayer> { me, Ally(1, p, c.PPos, false) } : [me];
                    var s = Draft(c.Pos) with { MyTeam = team, Me = me };
                    var bans = new List<int>();
                    if (!partner) bans.Add(p);
                    if (!withFoe) bans.Add(f);
                    s = s with { MyTeamBans = bans };
                    return withFoe ? s with { TheirTeam = [foe], DirectOpponent = foe } : s;
                }
                var a  = Scores(engine, D(true, true));    // напарник навёл, соперник виден
                var b  = Scores(engine, D(false, true));   // без напарника, соперник виден
                var cc = Scores(engine, D(true, false));   // напарник навёл, соперника нет (вслепую)
                var d  = Scores(engine, D(false, false));  // никого
                var ids = a.Keys.Intersect(b.Keys).Intersect(cc.Keys).Intersect(d.Keys).ToList();
                sdAlly += Sd([.. ids.Select(id => a[id].Score - b[id].Score)]);
                sdFoe  += Sd([.. ids.Select(id => a[id].Score - cc[id].Score)]);
                tagged += engine.Recommend(D(true, true), 6).Count(r => ShownTag(r, p) is not null);
                n++;
                for (int i = 0; i < ts.Length; i++)
                {
                    var k = ts[i] / TrustPair;   // вклад наведённого линеен по весу
                    double At(int id) => b[id].Score + k * (a[id].Score - b[id].Score);
                    double Ct(int id) => d[id].Score + k * (cc[id].Score - d[id].Score);
                    var top = ids.OrderByDescending(At).Take(6).ToList();
                    var noPartner = ids.OrderByDescending(id => b[id].Score).Take(6).ToHashSet();
                    var noFoe = ids.OrderByDescending(Ct).Take(6).ToHashSet();
                    fromPartner[i] += top.Count(id => !noPartner.Contains(id));
                    fromFoe[i]     += top.Count(id => !noFoe.Contains(id));
                }
            }
            Check($"{c.Me} (напарник {c.PPos}): соперник двигает оценки сильнее наведённого напарника",
                  sdFoe >= 1.5 * sdAlly, $"разброс {sdFoe / n:F2} против {sdAlly / n:F2}");
            Check($"{c.Me} (напарник {c.PPos}): в шестёрке под соперника больше, чем под напарника",
                  fromFoe[0] > fromPartner[0],
                  $"{fromFoe[0] / n:F1} против {fromPartner[0] / n:F1}, с тегом «с показанным» {tagged / n:F1}");
            Console.WriteLine("       на других весах пары: " + string.Join("  ", ts.Skip(1).Select((t, i) =>
                $"{t:F1} — под напарника {fromPartner[i + 1] / n:F1}, под соперника {fromFoe[i + 1] / n:F1}")));
        }
    }

    private static double Sd(List<double> x)
    {
        var m = x.Average();
        return Math.Sqrt(x.Average(v => (v - m) * (v - m)));
    }

    // ── 1. Строки ───────────────────────────────────────────────────────────

    private static void Strings()
    {
        Console.WriteLine("── строки ──");
        // Строки встроены в программу ресурсом — читаем их из репозитория.
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "assets", "i18n")))
            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar));
        if (dir is null) { Check("папка строк найдена", false, AppContext.BaseDirectory); return; }
        var docs = Directory.GetFiles(Path.Combine(dir, "assets", "i18n"), "*.json")
            .ToDictionary(Path.GetFileNameWithoutExtension, f => JsonDocument.Parse(File.ReadAllText(f)).RootElement);
        foreach (var (key, slots) in new[] { ("pickTag.shown", "{0},{1}"), ("reason.shownPair", "{0}") })
        {
            var bad = docs.Where(kv => Get(kv.Value, key) is not { } v || Slots(v) != slots)
                          .Select(kv => kv.Key).ToList();
            Check($"{key}: на всех языках, места {slots}", docs.Count == 15 && bad.Count == 0,
                  bad.Count == 0 ? $"{docs.Count} языков" : string.Join(", ", bad));
        }
        // Веса оценки игроку не называем (владелец, 22.11): в подсказке тега
        // ни процента, ни цифры.
        var leak = docs.Where(kv => Get(kv.Value, "reason.shownPair") is { } v
                                    && Regex.IsMatch(Regex.Replace(v, @"\{\d\}", ""), @"[%\d]"))
                       .Select(kv => kv.Key).ToList();
        Check("reason.shownPair: без цифр и процентов", leak.Count == 0, string.Join(", ", leak));

        static string? Get(JsonElement root, string key)
        {
            var parts = key.Split('.');
            return root.TryGetProperty(parts[0], out var sec) && sec.TryGetProperty(parts[1], out var v)
                ? v.GetString() : null;
        }
        static string Slots(string s) => string.Join(",", Regex.Matches(s, @"\{\d\}").Select(m => m.Value).Order());
    }

    // ── 2. Вес наведённого ──────────────────────────────────────────────────

    private static void Weight(RecommendationEngine engine)
    {
        Console.WriteLine("── наведённый весит долю взятого ──");
        foreach (var adc in new[] { Yunara, Jinx, Samira, Ezreal, Kaisa })
            Share(engine, $"саппорту — наведённый стрелок {DataDragon.Name(adc)}", Ally(1, adc, "bottom", false), TrustPair);
        // Прочие линии саппорту не пара: топ и мид — 0,4.
        Share(engine, "саппорту — наведённый топ (не пара)", Ally(3, Malphite, "top", false), Trust);
        Share(engine, "саппорту — наведённый мид (не пара)", Ally(4, Ahri, "middle", false), Trust);
        // Пары в обе стороны: стрелку — саппорт, миду и топу — лес, лесу — мид и топ.
        Share(engine, "стрелку — наведённый саппорт", Ally(1, Braum, "utility", false), TrustPair, "bottom");
        Share(engine, "миду — наведённый лес", Ally(1, LeeSin, "jungle", false), TrustPair, "middle");
        Share(engine, "топу — наведённый лес", Ally(1, LeeSin, "jungle", false), TrustPair, "top");
        Share(engine, "лесу — наведённый мид", Ally(1, Ahri, "middle", false), TrustPair, "jungle");
        Share(engine, "лесу — наведённый топ", Ally(1, Malphite, "top", false), TrustPair, "jungle");
        Share(engine, "лесу — наведённый саппорт (не пара)", Ally(1, Braum, "utility", false), Trust, "jungle");
    }

    /// Сдвиг оценки каждого кандидата от наведённого — ровно trust от сдвига
    /// от взятого; полоска синергии — так же.
    private static void Share(RecommendationEngine engine, string what, DraftPlayer hovered, double trust,
                              string myPos = "utility")
    {
        var champ = hovered.PickIntentId;
        var locked = hovered with { ChampionId = champ, PickIntentId = 0 };
        var none = Scores(engine, Draft(myPos) with { MyTeamBans = [champ] });
        var h    = Scores(engine, Draft(myPos, hovered));
        var l    = Scores(engine, Draft(myPos, locked));
        var ids = h.Keys.Intersect(l.Keys).Intersect(none.Keys).ToList();
        var worst = ids.Max(id => Math.Abs((NoField(h[id]) - NoField(none[id])) - trust * (NoField(l[id]) - NoField(none[id]))));
        var worstSyn = ids.Max(id => Math.Abs((h[id].SynergyDelta - none[id].SynergyDelta)
                                              - trust * (l[id].SynergyDelta - none[id].SynergyDelta)));
        var moved = ids.Count(id => Math.Abs(NoField(l[id]) - NoField(none[id])) > 0.01);
        Check($"{what}: сдвиг и синергия — {trust:F1} от взятого",
              ids.Count > 20 && moved > 10 && worst < 1e-9 && worstSyn < 1e-9,
              $"кандидатов {ids.Count}, сдвинутых {moved}, расхождение {worst:E1} / {worstSyn:E1}");
    }

    // ── 3. Два наведённых ───────────────────────────────────────────────────

    private static void TwoHovered(RecommendationEngine engine)
    {
        Console.WriteLine("── наведены стрелок (пара) и мид (не пара) ──");
        var adcH = Ally(1, Yunara, "bottom", false);
        var midH = Ally(4, Ahri, "middle", false);
        var adcL = adcH with { ChampionId = Yunara, PickIntentId = 0 };
        var midL = midH with { ChampionId = Ahri, PickIntentId = 0 };
        var both    = Scores(engine, Draft("utility", adcH, midH));
        var all     = Scores(engine, Draft("utility", adcL, midL));
        var adcOnly = Scores(engine, Draft("utility", adcL) with { MyTeamBans = [Ahri] });
        var none    = Scores(engine, Draft("utility") with { MyTeamBans = [Yunara, Ahri] });
        // Вложенная смесь: оба — Trust; только стрелок — TrustPair − Trust; никого — остальное.
        var ids = both.Keys.Intersect(all.Keys).Intersect(adcOnly.Keys).Intersect(none.Keys).ToList();
        var worst = ids.Max(id => Math.Abs(NoField(both[id])
            - (Trust * NoField(all[id]) + (TrustPair - Trust) * NoField(adcOnly[id]) + (1 - TrustPair) * NoField(none[id]))));
        Check($"стрелок — {TrustPair:F1}, мид — {Trust:F1}, оба сразу", ids.Count > 20 && worst < 1e-9,
              $"кандидатов {ids.Count}, расхождение {worst:E1}");
    }

    // ── 4. Наведённый в свой ход ────────────────────────────────────────────

    private static void OwnTurn(RecommendationEngine engine)
    {
        Console.WriteLine("── наведённый в свой ход ──");
        // В свой ход клиент кладёт наведённого в championId ещё до лока.
        var ownTurn = Draft("utility", new DraftPlayer(1, Yunara, 0, "bottom", false)) with { ActiveCells = [1] };
        var hover   = Scores(engine, Draft("utility", Ally(1, Yunara, "bottom", false)));
        var turn    = Scores(engine, ownTurn);
        Check("в свой ход до лока — как наведённый", Same(turn, hover), Diff(turn, hover));
        var done   = Scores(engine, ownTurn with { ActiveCells = [] });
        var locked = Scores(engine, Draft("utility", Ally(1, Yunara, "bottom", true)));
        Check("ход кончился — взятый", Same(done, locked), Diff(done, locked));
    }

    // ── 4а. Показанный враг ─────────────────────────────────────────────────

    /// <summary>
    /// Враг показал чемпиона, но не взял (владелец, 08.12.2026: в песочнице
    /// враги наводят «как живые люди», и «алгоритм срабатывает на 0,4, как это
    /// в проде сейчас» у союзников). Вся оценка — смесь: HOVER_TRUST от
    /// расчёта, где враг взял, остальное — где его нет. Правило «взял» — то
    /// же, что у союзников: в свой ход до лока (чемпион в championId, ячейка в
    /// ActiveCells) — показанный, без хода — взятый. Раскладка по
    /// слагаемым смешана вместе со счётом и сходится с ним.
    /// </summary>
    private static void FoeShown(RecommendationEngine engine)
    {
        Console.WriteLine("── враг показал Зои (мид), я саппорт ──");
        const int Zoe = 142;
        DraftState With(DraftPlayer foe) => Draft("utility") with { TheirTeam = [foe] };
        var none   = Scores(engine, With(new DraftPlayer(5, 0, 0, "", false)));
        var locked = Scores(engine, With(new DraftPlayer(5, Zoe, 0, "", false)));
        var hover  = Scores(engine, With(new DraftPlayer(5, 0, Zoe, "", false)));
        var ids = hover.Keys.Intersect(locked.Keys).Intersect(none.Keys).ToList();
        var worst = ids.Max(id => Math.Abs(hover[id].Score - (Trust * locked[id].Score + (1 - Trust) * none[id].Score)));
        var moved = ids.Count(id => Math.Abs(locked[id].Score - none[id].Score) > 0.01);
        Check($"показанный враг — {Trust:F1} от взятого, остальное — как без него",
              ids.Count > 20 && moved > 10 && worst < 1e-9,
              $"кандидатов {ids.Count}, сдвинутых {moved}, расхождение {worst:E1}");
        Check("Зои, которую показал враг, мне не советуют", !hover.ContainsKey(Zoe), "");

        var turn = Scores(engine, With(new DraftPlayer(5, Zoe, 0, "", false)) with { ActiveCells = [5] });
        Check("враг в свой ход до лока — как показанный", Same(turn, hover), Diff(turn, hover));

        var gap = hover.Values.Max(r => Math.Abs((r.Facts?.Parts?.Sum(p => p.Points) ?? double.NaN) - r.Score));
        Check("с показанным врагом раскладка по слагаемым сходится со счётом", gap < 1e-9, $"расхождение {gap:E1}");
    }

    // ── 5. Быстро перебирает ────────────────────────────────────────────────

    private static void Held(RecommendationEngine engine)
    {
        Console.WriteLine("── союзник быстро перебирает ──");
        var held = Draft("utility", Ally(1, Jinx, "bottom", false))
                   with { HeldPicks = new Dictionary<int, int> { [1] = Yunara } };
        var a = Scores(engine, held);
        var b = Scores(engine, Draft("utility", Ally(1, Yunara, "bottom", false)));
        Check("держим подбор на Юнаре — как наведённая Юнара", Same(a, b), Diff(a, b));
    }

    // ── 6. Взявший и наведённый вместе ──────────────────────────────────────

    private static void LockedAndHovered(RecommendationEngine engine)
    {
        Console.WriteLine("── взявший лесник и наведённый стрелок ──");
        var jg    = Ally(2, LeeSin, "jungle", true);
        var only  = Scores(engine, Draft("utility", jg) with { MyTeamBans = [Yunara] });
        var mixed = Scores(engine, Draft("utility", jg, Ally(1, Yunara, "bottom", false)));
        var both  = Scores(engine, Draft("utility", jg, Ally(1, Yunara, "bottom", true)));
        var ids = mixed.Keys.Intersect(both.Keys).Intersect(only.Keys).ToList();
        var worst = ids.Max(id => Math.Abs((NoField(mixed[id]) - NoField(only[id]))
                                           - TrustPair * (NoField(both[id]) - NoField(only[id]))));
        Check($"от лесника — целиком, от наведённого стрелка — {TrustPair:F1}", worst < 1e-9,
              $"кандидатов {ids.Count}, расхождение {worst:E1}");
        var none = Scores(engine, Draft("utility") with { MyTeamBans = [Yunara] });
        var moved = ids.Count(id => none.ContainsKey(id) && Math.Abs(NoField(only[id]) - NoField(none[id])) > 0.01);
        Check("взявший лесник двигает оценку (иначе пункт выше ничего не проверял)", moved > 20,
              $"сдвинутых {moved}");
    }

    // ── 7. Напарник по пати ─────────────────────────────────────────────────

    private static void Mate(RecommendationEngine engine)
    {
        Console.WriteLine("── напарник по пати ──");
        Party.Update(Json(Lobby(MeId, FriendId)));
        PoolStore.Current().DuoPools.Add(new DuoPool
        {
            Id = "t", FriendName = "друг",
            Mine = new() { ["support"] = [Braum] }, Friend = new() { ["adc"] = [Yunara] },
        });
        PoolStore.SetActive(PoolKind.Duo, "t");
        try
        {
            var hover  = Scores(engine, Draft("utility", Friend(locked: false)));
            var locked = Scores(engine, Draft("utility", Friend(locked: true)));
            Check("наведённый напарник — как взятый", Same(hover, locked), Diff(hover, locked));
            var stranger = Scores(engine, Draft("utility", Ally(1, Yunara, "bottom", false)));
            var strangerLocked = Scores(engine, Draft("utility", Ally(1, Yunara, "bottom", true)));
            Check("а не напарник — с весом наведённого", !Same(stranger, strangerLocked),
                  Diff(stranger, strangerLocked));
        }
        finally
        {
            PoolStore.SetActive(PoolKind.Duo, null);
            Party.Update(Json(Lobby(MeId)));
        }
    }

    // ── 8. Подсказка напарнику ──────────────────────────────────────────────

    private static void MateHint(RecommendationEngine engine)
    {
        Console.WriteLine("── подсказка напарнику ──");
        var half = new Dictionary<string, List<int>> { ["adc"] = [Yunara, Jinx, Samira, Ezreal, Kaisa] };
        DraftState Mine(bool locked)
        {
            var me = new DraftPlayer(0, locked ? Braum : 0, locked ? 0 : Braum, "utility", true);
            return Draft("utility") with { MyTeam = [me], Me = me };
        }
        var hover  = engine.PartnerScores(Mine(false), half, "adc");
        var locked = engine.PartnerScores(Mine(true), half, "adc");
        var worst = hover.Keys.Max(id => Math.Abs(hover[id] - locked[id]));
        Check("мой наведённый Браум — как взятый", hover.Count == 5 && worst < 1e-9,
              string.Join(", ", hover.Select(kv => $"{DataDragon.Name(kv.Key)} {kv.Value:F2}/{locked[kv.Key]:F2}")));
    }

    // ── 9. Тег «Хорош с показанным» ─────────────────────────────────────────

    /// Тег синергии с именем чемпиона: у обычного тега синергии имени нет
    /// («Синергия +2,1%», «Хук + добивание +1,4%»).
    private static PickTag? ShownTag(Recommendation r, int champ) =>
        r.Badges?.Tags.FirstOrDefault(t => t.Kind == "synergy" && t.Text.Contains(DataDragon.Name(champ)));

    private static void Tag(RecommendationEngine engine)
    {
        Console.WriteLine("── тег «Хорош с показанным» ──");
        var hover = engine.Recommend(Draft("utility", Ally(1, Yunara, "bottom", false)), 8);
        var tagged = hover.Where(r => ShownTag(r, Yunara) is not null).ToList();
        var braum = engine.Recommend(Draft("utility", Ally(1, Yunara, "bottom", false)), 1, [Braum]).Single();
        var bt = ShownTag(braum, Yunara);
        Check("у Браума с наведённой Юнарой — тег с её именем",
              bt is not null && bt.Text.StartsWith(Loc.T("pickTag.shown", DataDragon.Name(Yunara), "")[..10]),
              bt is not null ? $"«{bt.Text}», подсказка: {bt.Tip.Replace("\n", " | ")}"
                             : string.Join(", ", braum.Badges?.Tags.Select(t => t.Text) ?? []));
        // Раскладка оценки по слагаемым (PickFacts.Parts) — для разборов «что и
        // сколько дало»: её сумма и есть оценка.
        var partsGap = hover.Max(r => Math.Abs((r.Facts?.Parts?.Sum(p => p.Points) ?? double.NaN) - r.Score));
        Check("раскладка оценки по слагаемым сходится со счётом", partsGap < 1e-9, $"расхождение {partsGap:E1}");
        var firstLine = bt?.Tip.Split('\n')[0] ?? "";
        Check("в подсказке тега нет веса оценки", bt is not null && !Regex.IsMatch(firstLine, @"[%\d]"),
              $"«{firstLine}»");
        Check("в восьмёрке помечена часть, а не все", tagged.Count > 0 && tagged.Count < hover.Count,
              $"{tagged.Count} из {hover.Count}: " + string.Join(", ", tagged.Select(r => DataDragon.Name(r.ChampionId))));

        var locked = engine.Recommend(Draft("utility", Ally(1, Yunara, "bottom", true)), 8);
        Check("взятая Юнара — тега нет, обычная синергия", locked.All(r => ShownTag(r, Yunara) is null),
              string.Join(", ", locked.SelectMany(r => r.Badges?.Tags.Where(t => t.Kind == "synergy").Select(t => t.Text) ?? [])));
        var top = engine.Recommend(Draft("utility", Ally(3, Malphite, "top", false)), 8);
        Check("наведённый топ саппорту не пара — тега нет", top.All(r => ShownTag(r, Malphite) is null), "");
    }

    // ── Замер для справки ───────────────────────────────────────────────────

    private static void Measure(RecommendationEngine engine)
    {
        Console.WriteLine("── замер: я пикаю первым, врагов нет, напарник по паре навёл ──");
        var cases = new (string Me, string Pos, string PPos, int[] Champs)[]
        {
            ("саппорт", "utility", "bottom",  [Yunara, Jinx, Samira, Ezreal, Kaisa]),
            ("стрелок", "bottom",  "utility", [117, 111, 412, 267, 89]),
            ("мид",     "middle",  "jungle",  [64, 59, 234, 60, 121]),
            ("лес",     "jungle",  "middle",  [157, 61, 103, 517, 163]),
            ("лес",     "jungle",  "top",     [122, 54, 24, 164, 516]),
            ("топ",     "top",     "jungle",  [64, 59, 234, 60, 121]),
        };
        static bool Safe(Recommendation r) => r.Badges?.Tags.Any(t => t.Kind == "blind" && t.Sign > 0) == true;
        foreach (var c in cases)
        {
            double fresh = 0, safe = 0, tag = 0;
            foreach (var ch in c.Champs)
            {
                var none = engine.Recommend(Draft(c.Pos) with { MyTeamBans = [ch] }, 6)
                                 .Select(r => r.ChampionId).ToHashSet();
                var h = engine.Recommend(Draft(c.Pos, Ally(1, ch, c.PPos, false)), 6);
                fresh += h.Count(r => !none.Contains(r.ChampionId));
                safe  += h.Count(Safe);
                tag   += h.Count(r => ShownTag(r, ch) is not null);
                if (ch == c.Champs[0])
                    Console.WriteLine($"   {c.Me} с наведённым {DataDragon.Name(ch)}: " + string.Join(", ", h.Select(r =>
                        DataDragon.Name(r.ChampionId)
                        + (ShownTag(r, ch) is not null ? " [с показанным]" : "")
                        + (Safe(r) ? " [надёжен вслепую]" : ""))));
            }
            var n = c.Champs.Length;
            Console.WriteLine($"   {c.Me,-7} напарник {c.PPos,-7}: из шести под показанного {fresh / n:F1}, " +
                              $"с тегом {tag / n:F1}, надёжных вслепую {safe / n:F1}");
        }
    }

    // ── драфты ──────────────────────────────────────────────────────────────

    private static DraftPlayer Ally(int cell, int champ, string pos, bool locked) =>
        new(cell, locked ? champ : 0, locked ? 0 : champ, pos, false);

    private static DraftPlayer Friend(bool locked) =>
        new(1, locked ? Yunara : 0, locked ? 0 : Yunara, "bottom", false, FriendId, $"puuid-{FriendId}");

    /// Я на позиции pos пикаю первым, врагов не видно.
    private static DraftState Draft(string pos, params DraftPlayer[] allies)
    {
        var me = new DraftPlayer(0, 0, 0, pos, true, MeId, $"puuid-{MeId}");
        return new DraftState(
            MyTeam: [me, .. allies], TheirTeam: [], MyTeamBans: [], TheirTeamBans: [],
            Me: me, MyPosition: pos, DirectOpponent: null,
            ExposedToCounter: true, InBanPhase: false, Bench: [], IsAram: false,
            MyPickActionId: -1, MyPickInProgress: false, ActiveCells: [],
            FirstPickCell: -1, MyBanActionId: -1, MyBanInProgress: false);
    }

    private static Dictionary<int, Recommendation> Scores(RecommendationEngine e, DraftState s) =>
        e.Recommend(s, 300).ToDictionary(r => r.ChampionId);

    /// Оценка без ожидания вслепую (слагаемые lane и duo): врагов в этих
    /// драфтах нет, и оба слагаемых — поле соперника, где наведённый весит
    /// по своему правилу (BlindField, tests/HoverField).
    private static double NoField(Recommendation r) =>
        r.Score - (r.Facts?.Parts?.Where(p => p.Key is "lane" or "duo").Sum(p => p.Points) ?? double.NaN);

    private static bool Same(Dictionary<int, Recommendation> a, Dictionary<int, Recommendation> b) =>
        a.Count == b.Count && a.Keys.All(id => b.TryGetValue(id, out var r) && Math.Abs(r.Score - a[id].Score) < 1e-9);

    private static string Diff(Dictionary<int, Recommendation> a, Dictionary<int, Recommendation> b)
    {
        var ids = a.Keys.Intersect(b.Keys).ToList();
        return ids.Count == 0 ? "пусто" : $"наибольшая разница {ids.Max(id => Math.Abs(a[id].Score - b[id].Score)):F3}";
    }

    private static string Lobby(long me, params long[] mates)
    {
        var members = string.Join(",", new[] { me }.Concat(mates).Select(
            id => $$"""{"summonerId":{{id}},"puuid":"puuid-{{id}}","gameName":"Игрок{{id}}","tagLine":"RU"}"""));
        return $$"""{"localMember":{"summonerId":{{me}},"puuid":"puuid-{{me}}"},"members":[{{members}}]}""";
    }

    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement.Clone();

    private static int Done()
    {
        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? $"ИТОГ: наведённый напарник по паре весит {TrustPair:F1} от взятого, прочие — {Trust:F1}, тег на месте"
                                      : $"ИТОГ: провалено — {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    private static void Check(string what, bool ok, string detail)
    {
        Console.WriteLine($"  [{(ok ? "ок" : "ПЛОХО")}] {what}  — {detail}");
        if (!ok) _fails++;
    }
}
