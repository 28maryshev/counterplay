using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Counterplay;

/// <summary>
/// Пользовательские настройки интерфейса: что показывать на каждом экране.
/// Лежат рядом с пулами (%APPDATA%\Counterplay\settings.json) и переживают
/// обновления программы.
///
/// Принцип: настройка ВЫКЛЮЧАЕТ элемент, а не включает. По умолчанию всё
/// включено — человек, который в настройки не заходил, видит программу целиком;
/// а тот, кому мешает конкретный блок, гасит именно его. Исключение —
/// <see cref="ReadyPhase"/>: строка «Готов · фаза» по умолчанию скрыта.
/// </summary>
public sealed class AppSettings
{
    // ── Экран ожидания ──────────────────────────────────────────────────────
    public bool ReadyRank    { get; set; } = true;   // эмблема, ник, ранг, LP, прогресс
    public bool ReadyLast5   { get; set; } = true;   // последние 5 игр с LP
    public bool ReadyWinrate { get; set; } = true;   // блок «винрейт + график»
    public bool ReadyPool    { get; set; } = true;   // пул чемпионов и его режимы
    // Предупреждение «как собрать пул» уже показано (окно пулов, первое открытие без пулов).
    public bool PoolFirstTipShown { get; set; }
    public bool ReadyChamps  { get; set; } = true;   // полоса «винрейт за 30 дней»
    public bool ReadyBeta    { get; set; } = true;   // плашка беты и поддержки
    public bool ReadyDonate  { get; set; } = true;   // кнопка «Поддержать Counterplay»
    // Строка фазы (Готов / Лобби / Драфт). С 26.11.2026 по умолчанию ВЫКЛЮЧЕНА:
    // служебная строка крупным шрифтом посреди экрана ожидания, человеку она
    // ничего не даёт. Включается в настройках; у старых файлов гасит миграция 1 → 2.
    public bool ReadyPhase   { get; set; }

    /// <summary>
    /// Винрейты в окне пулов: за всё время, а не за последние 30 дней.
    ///
    /// Запоминается, потому что это способ смотреть, а не разовое действие:
    /// кто играет помногу — смотрит месяц, кто редко — всю историю.
    /// </summary>
    public bool WinratesAllTime { get; set; }

    /// <summary>
    /// То же для связок, и НАМЕРЕННО отдельной настройкой.
    ///
    /// Слева игр много, и месяц показывает форму. У связки игр в разы меньше, и
    /// тот же месяц оставит от неё одну-две: там обычно нужна вся история.
    /// Один переключатель на обе половины заставлял бы выбирать за обе сразу.
    /// </summary>
    /// <remarks>
    /// По умолчанию ВКЛЮЧЕНО, в отличие от левой половины. Связки копятся
    /// медленно: в первый день после обновления месячное окно оставило бы от
    /// них одну-две, и раздел выглядел бы пустым при живых данных.
    /// </remarks>
    public bool DuoWinratesAllTime { get; set; } = true;

    /// <summary>
    /// Размер, положение и разделение окна пулов — как у окна подбора.
    ///
    /// Человек один раз ставит окно удобно; возвращать его в середину экрана
    /// при каждом открытии значит заставлять делать это снова. Ноль в размере —
    /// «ещё не двигали», тогда берётся размер по умолчанию.
    /// </summary>
    public double PoolWinLeft { get; set; }
    public double PoolWinTop { get; set; }
    public double PoolWinWidth { get; set; }
    public double PoolWinHeight { get; set; }
    /// Доля верхней части (пулы) от высоты окна: 0.25…0.85, по умолчанию 0.58.
    public double PoolSplit { get; set; } = 0.58;

    /// Что рисовать на графике: "winrate" — процент побед, "rating" — движение
    /// ранга по дивизионам, "off" — только цифры без графика.
    public string ChartMode { get; set; } = "rating";

    /// Окно графика в днях: 30 — текущая форма, 90 — тренд за сезон.
    public int ChartDays { get; set; } = 90;

    /// Очередь, которая открывается по умолчанию: "solo", "flex", "normal",
    /// "aram" или "last" — последняя выбранная в профиле, а пока не выбирали —
    /// где больше игр (SessionTracker, SelectedQueue).
    public string DefaultQueue { get; set; } = "last";

    /// Компактная карточка ранга: мельче эмблема, без полосы прогресса.
    public bool ReadyCompact { get; set; }

    // ── Драфт (продолжение) ─────────────────────────────────────────────────
    /// Сколько рекомендаций показывать в списке.
    public int DraftCount { get; set; } = 8;

    /// Показывать чемпионов, которых нет на аккаунте (красная рамка).
    public bool DraftUnowned { get; set; } = true;

    /// Поменять команды местами: моя справа, враги слева.
    public bool DraftMirror { get; set; }

    // ── Общие ───────────────────────────────────────────────────────────────
    /// Непрозрачность окна, 0.5…1.0.
    public double Opacity { get; set; } = 1.0;

    /// Всегда поверх других окон. По умолчанию оверлей уходит за окно клиента,
    /// когда активен клиент, — так он не закрывает собой пол-экрана.
    public bool AlwaysOnTop { get; set; }

    /// Не прятаться в трей на время игры. Riot разрешает подсказки только в
    /// драфте, поэтому в игре окно остаётся пустым — это лишь про то, видно его
    /// или нет.
    public bool KeepDuringGame { get; set; }

    /// Масштаб интерфейса: 0.9 / 1.0 / 1.15.
    public double FontScale { get; set; } = 1.0;

    /// Под какое разрешение клиента подгонять окно: "auto" — считать с самого
    /// клиента, иначе одно из значений его настроек (1024/1280/1600/1920).
    /// Клиент на 1024×576 занимает четверть экрана, и оверлей «под 1920» рядом с
    /// ним выглядит громадным — масштаб должен идти за клиентом.
    public string ClientSize { get; set; } = "auto";

    // ── Драфт ───────────────────────────────────────────────────────────────
    /// Подбор целиком. Выключен — в драфте окно уходит в трей, а программа
    /// остаётся информационной панелью: ранг, форма, чемпионы за месяц.
    public bool DraftEnabled    { get; set; } = true;

    /// <summary>
    /// Личное мастерство в оценке: наигранность на чемпионе (игры за месяц,
    /// очки мастерства, флор пула), свой винрейт на нём и свой счёт против
    /// соперника (строка карточки и баны). Выключено — подбор голый, по одним
    /// данным чемпионов: сила в патче, матчапы, синергия, состав. Читает сам
    /// движок (<see cref="RecommendationEngine"/>, часть Comfort).
    /// </summary>
    public bool DraftPersonal   { get; set; } = true;

    /// <summary>
    /// Режим «Тролл-пики»: в нормалах вместо обычного подбора — редкие пики и
    /// необычные сборки из наших матчей, которые всё же подходят драфту
    /// (TrollPicks). В ранкеде не действует. Включается, а не выключается: по
    /// умолчанию подбор обычный.
    /// </summary>
    public bool DraftTroll      { get; set; }

    public bool DraftRolePool   { get; set; } = true;  // все чемпионы роли до пика
    public bool DraftReasons    { get; set; } = true;  // текстовые доводы в карточках
    public bool DraftMetrics    { get; set; } = true;  // полоски показателей
    public bool DraftItems      { get; set; } = true;  // предметы против кандидата
    public bool DraftHover      { get; set; } = true;  // подсветки при наведении
    public bool DraftCombos     { get; set; } = true;  // связки команды и скобки
    public bool DraftDamage     { get; set; } = true;  // полоса физ/маг урона
    public bool DraftArch       { get; set; } = true;  // значки архетипа и стиль команды
    public bool DraftSideIcons  { get; set; } = true;  // синергии у своих / контры у врагов
    public bool DraftChampTip   { get; set; } = true;  // карточка чемпиона при наведении на слот
    public bool DraftRunes      { get; set; } = true;  // панель рун и сборки после пика

    // ── Фразы в чат драфта (ChatPhrases) ────────────────────────────────────
    /// Полоса кнопок-фраз внизу центра драфта.
    public bool DraftPhrases { get; set; } = true;
    /// <summary>
    /// Фразы по аккаунтам: ключ — puuid аккаунта в клиенте, "" — пока аккаунт
    /// неизвестен; значение — язык фраз и кнопки (<see cref="PhraseSet"/>).
    /// null — у всех стандартные. Менять только через ChatPhrases (новым
    /// словарём): Clone делит словарь с оригиналом. Имя новое, не Phrases и не
    /// ChatButtons: так звались поля сборок 25.11 другого вида, и чтение их в
    /// словарь уронило бы весь файл настроек.
    /// </summary>
    public Dictionary<string, PhraseSet>? PhraseSets { get; set; }

    // ── Окно в драфте ───────────────────────────────────────────────────────
    /// Куда ставить оверлей, когда начинается драфт:
    ///   "right"    — справа от клиента (как было);
    ///   "cover"    — точно поверх окна клиента;
    ///   "allies"   — поверх, но левая часть клиента (наши пики) видна;
    ///   "center"   — поверх, но центр с сеткой чемпионов виден;
    ///   "remember" — там, где окно стояло в конце прошлого драфта.
    /// По умолчанию — "remember": окно возвращается туда, где его оставили. Пока
    /// вспоминать нечего (первый запуск), работает как "center".
    public string DraftPlacement { get; set; } = "remember";

    /// Запомненное положение окна (для "remember"). 0 = ещё не запоминали.
    public double DraftLeft   { get; set; }
    public double DraftTop    { get; set; }
    public double DraftWidth  { get; set; }
    public double DraftHeight { get; set; }

    /// Места и размеры окон «Быстрый выбор», «Свои руны», «Настроить»:
    /// «окно:слева,сверху,ширина,высота;…». Читает <see cref="PlaceOf"/>.
    public string LoadoutWindows { get; set; } = "";

    /// Память места окна под именем <paramref name="name"/> (WindowScale.Apply).
    public static WindowPlace PlaceOf(string name) => new(
        () => Places().GetValueOrDefault(name) is { Length: 4 } v ? (v[0], v[1], v[2], v[3]) : default,
        (l, t, w, h) =>
        {
            var all = Places();
            all[name] = [l, t, w, h];
            Current.LoadoutWindows = string.Join(";", all.Select(kv => kv.Key + ":" + string.Join(",",
                kv.Value.Select(x => x.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)))));
            SaveQuiet();
        });

    private static Dictionary<string, double[]> Places()
    {
        var res = new Dictionary<string, double[]>();
        foreach (var part in (Current.LoadoutWindows ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = part.IndexOf(':');
            if (i <= 0) continue;
            var nums = part[(i + 1)..].Split(',').Select(x => double.TryParse(x,
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)
                ? d : double.NaN).ToArray();
            if (nums.Length == 4 && nums.All(double.IsFinite)) res[part[..i]] = nums;
        }
        return res;
    }

    // ── Баны ────────────────────────────────────────────────────────────────
    public bool BansTierList { get; set; } = true;     // тир-лист под списком банов
    /// С чего тир-лист под банами начинает каждый драфт: "picks" — тир и
    /// винрейт (кого брать), "bans" — кого чаще всего банят в патче. Задаётся в
    /// настройках; кнопка над тир-листом переключает вид только на этот драфт.
    public string BansTierMode { get; set; } = "picks";

    // ── Ревизия файла ───────────────────────────────────────────────────────
    /// Версия схемы ui.json. Нужна для разовых миграций: без неё не отличить
    /// «человек выбрал это значение» от «значение досталось от старого
    /// умолчания». У файла, записанного до появления поля, здесь 0.
    public int Rev { get; set; }

    private const int SchemaRev = 2;

    /// Настройки по умолчанию для НОВОЙ установки и для кнопки сброса: ревизия
    /// сразу текущая, иначе миграция при следующем запуске примет свежий файл
    /// за старый и переиграет выбор человека.
    public static AppSettings Defaults() => new() { Rev = SchemaRev };

    // ── Хранение ────────────────────────────────────────────────────────────
    // ОТДЕЛЬНЫЙ файл, не settings.json: там живёт свободный key-value стор
    // (язык, автозапуск), который пишется как JsonObject. Сериализация нашего
    // класса в тот же файл затирала бы соседние ключи — язык слетал бы при
    // первом же изменении настроек интерфейса.
    private static string Path_ => System.IO.Path.Combine(
        AppPaths.Root, "ui.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
        { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// Как записан файл — для синхронизации: она правит его в обход класса и
    /// пишет тем же видом, чтобы не плодить различий на пустом месте.
    internal static JsonSerializerOptions FileJson => JsonOpts;

    /// <summary>
    /// Поля, которые принадлежат КОМПЬЮТЕРУ, а не человеку: где и какого
    /// размера окна. Синхронизация их не переносит — мониторы у компьютеров
    /// разные, и окно со второго монитора одного оказалось бы за краем другого.
    /// </summary>
    public static readonly string[] MachineKeys =
    [
        nameof(DraftLeft), nameof(DraftTop), nameof(DraftWidth), nameof(DraftHeight),
        nameof(PoolWinLeft), nameof(PoolWinTop), nameof(PoolWinWidth), nameof(PoolWinHeight),
        nameof(LoadoutWindows),
    ];

    private static AppSettings? _current;

    public static AppSettings Current
    {
        get
        {
            if (_current != null) return _current;
            try
            {
                if (File.Exists(Path_))
                    _current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path_))?.Normalize();
            }
            catch { /* битый файл — вернёмся к значениям по умолчанию */ }
            if (_current is { _migrated: true }) SaveQuiet();   // миграция — один раз
            return _current ??= Defaults();
        }
    }

    /// Приводит значения к допустимым. ui.json — обычный файл: его правят руками,
    /// его может обрезать сбойная запись, а поля в нём переживают обновления
    /// программы, где набор допустимых значений успел поменяться. Цена ошибки
    /// высокая: прозрачность 0 или 100 карточек в драфте человек уже не починит
    /// сам — окно к тому моменту не видно или не отвечает.
    private AppSettings Normalize()
    {
        Opacity    = double.IsFinite(Opacity)   ? Math.Clamp(Opacity, 0.5, 1.0)   : 1.0;
        FontScale  = double.IsFinite(FontScale) ? Math.Clamp(FontScale, 0.8, 1.5) : 1.0;
        DraftCount = Math.Clamp(DraftCount, 3, 12);
        if (ChartDays is not (30 or 90)) ChartDays = 90;
        if (ChartMode is not ("winrate" or "rating" or "off")) ChartMode = "rating";
        if (DefaultQueue is not ("last" or "solo" or "flex" or "normal" or "aram")) DefaultQueue = "last";
        if (ClientSize is not ("auto" or "1024" or "1280" or "1600" or "1920")) ClientSize = "auto";
        if (DraftPlacement is not ("right" or "cover" or "allies" or "center" or "remember"))
            DraftPlacement = "remember";
        if (BansTierMode is not ("picks" or "bans")) BansTierMode = "picks";
        PhraseSets = ChatPhrases.NormalizeSets(PhraseSets);

        // Запомненная геометрия: мусор здесь — это окно нулевого размера или
        // окно за пределами всех мониторов. Просто забываем её, тогда раскладка
        // отработает как на первом запуске.
        if (!double.IsFinite(DraftLeft) || !double.IsFinite(DraftTop) ||
            !double.IsFinite(DraftWidth) || !double.IsFinite(DraftHeight) ||
            DraftWidth < 200 || DraftHeight < 200)
            (DraftLeft, DraftTop, DraftWidth, DraftHeight) = (0, 0, 0, 0);

        Migrate();
        return this;
    }

    private bool _migrated;

    /// Разовые переносы значений при смене умолчаний. Файл пишется после
    /// каждого драфта (запоминается положение окна), поэтому у всех, кто уже
    /// играл, старое умолчание лежит на диске как явный выбор — без миграции
    /// новое умолчание увидели бы только чистые установки.
    private void Migrate()
    {
        if (Rev >= SchemaRev) return;

        // Rev 0 → 1: график ранга вместо винрейта. Отличить осознанный выбор
        // винрейта от доставшегося умолчания нельзя — переносим всех, кто на
        // винрейте; вернуть обратно можно одним щелчком в настройках.
        if (Rev < 1 && ChartMode == "winrate")
        {
            ChartMode = "rating";
            Log.Write("миграция настроек: график ранга вместо винрейта");
        }

        // Rev 1 → 2: строка фазы «Готов · …» скрыта по умолчанию. До этого она
        // была включена у всех и лежит в файле как true — гасим всем; вернуть
        // можно одним щелчком в настройках.
        if (Rev < 2 && ReadyPhase)
        {
            ReadyPhase = false;
            Log.Write("миграция настроек: строка фазы скрыта");
        }

        Rev = SchemaRev;
        _migrated = true;
    }

    /// Сохранить молча — без перерисовки оверлея. Для служебных записей вроде
    /// запомненного положения окна: они не меняют вид, а перерисовка посреди
    /// драфта дорога и заметна.
    public static void SaveQuiet()
    {
        // Песочница настройки не пишет: она сохранила бы их целиком из своей
        // памяти и откатила то, что успели поменять в боевой программе.
        if (Sandbox.Active) return;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path_)!);
            var tmp = Path_ + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, JsonOpts));
            File.Move(tmp, Path_, overwrite: true);
        }
        catch { /* не критично */ }
    }

    /// Сохранить и сообщить окну, что пора перерисоваться.
    public static void Save()
    {
        // В песочнице — только в памяти, окно всё равно перерисовывается (см. SaveQuiet).
        if (Sandbox.Active) { Changed?.Invoke(); return; }
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path_)!);
            // Пишем во временный файл и подменяем: обрыв на середине записи
            // (выключили питание, убили процесс) не оставит обрезанный JSON,
            // который потом не прочитается.
            var tmp = Path_ + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, JsonOpts));
            File.Move(tmp, Path_, overwrite: true);
        }
        catch { /* не критично: настройки просто не переживут перезапуск */ }
        Changed?.Invoke();
    }

    /// Копия для правки в окне настроек: пока не нажали «Применить», оверлей
    /// живёт по старым значениям и не дёргается на каждый щелчок.
    public AppSettings Clone() => (AppSettings)MemberwiseClone();

    /// Принять отредактированную копию: сохранить и перерисовать оверлей.
    public static void Apply(AppSettings edited)
    {
        // В журнал — ЧТО именно изменилось. Без этого по жалобе «стало криво»
        // приходится гадать, какие настройки у человека стоят.
        var before = Current;
        // Массив (кнопки фраз) сравниваем и пишем по содержимому: по ссылке
        // любая копия «изменилась», а в журнал ушло бы «ChatButton[]».
        static string Shown(object? v) => v is System.Collections.IEnumerable e and not string
            ? "[" + string.Join(" | ", e.Cast<object>()) + "]" : $"{v}";
        var changes = typeof(AppSettings).GetProperties()
            .Where(p => p.CanRead && p.CanWrite)
            .Select(p => (p.Name, Old: Shown(p.GetValue(before)), New: Shown(p.GetValue(edited))))
            .Where(x => x.Old != x.New)
            .Select(x => $"{x.Name} {x.Old}→{x.New}")
            .ToList();
        if (changes.Count > 0) Log.Write("настройки: " + string.Join(", ", changes));

        _current = edited;
        Save();
        // Принятая правка (окно настроек, окно фраз) — сразу и на сервер
        // синхронизации, а не с ближайшим запуском или концом игры: закрыли
        // программу — на другом компьютере её не дождались бы до следующего
        // запуска этого. Без пароля и аккаунта — ничего не делает.
        if (changes.Count > 0) _ = SyncClient.AfterEditAsync(PoolStore.AccountPuuid, "правка настроек");
    }

    /// Вернуть всё к «показывать целиком».
    public static void Reset()
    {
        Log.Write("настройки сброшены к значениям по умолчанию");
        _current = Defaults();
        Save();
    }

    /// <summary>
    /// Файл подменила синхронизация — забыть то, что в памяти, и перерисоваться.
    ///
    /// Без этого пришедшие настройки не применялись до перезапуска, а до него
    /// их затирало первое же сохранение из памяти (файл пишется после каждого
    /// драфта: запоминается место окна) — и они уезжали обратно старыми.
    /// </summary>
    public static void Reload()
    {
        _current = null;
        Changed?.Invoke();
    }

    /// Настройки изменились — оверлей применяет их без перезапуска.
    public static event Action? Changed;
}
