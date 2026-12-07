namespace Counterplay;

/// <summary>
/// Чем и сколько бьёт чемпион — для баланса урона команды, дыр «нужен маг/физик»
/// и того, кто у врага что покупает.
///
/// Игрок из Discord (07.12.2026): Алистар считался физиком, хотя 78% его урона
/// — магия, а Брэнд и Сорака весили в балансе одинаково. Тип брался из оценок
/// Data Dragon (attack против magic), и каждый чемпион шёл за единицу. Замер по
/// базе (золото, 16.21–16.23) нашёл 13 расхождений с метками, и не только у
/// саппортов: Гвен, Локк и Ког'Мао по меткам физики, а бьют магией; Бел'Вет и
/// Киана — наоборот.
///
/// Теперь чемпион вносит в команду урон в «средних чемпионах»: его урон за игру,
/// делённый на средний по всем играм, раскладывается по долям физ/маг из
/// замеров (таблица champion_damage). Средняя команда — около пяти единиц;
/// стрелок или маг — 1,0–1,6, саппорт-танк и энчантер — 0,25–0,5. Кай'Са и
/// Варус делятся почти пополам. Чистый урон ни в какую сторону не идёт: от него
/// не оденешься.
///
/// Нет замеров (старая база, проверка без движка) — метка Data Dragon за единицу
/// целиком, как было до 07.12. Замеры ставит движок при сборке
/// (<see cref="Use"/>): последний собранный и действует. Это готовый словарь,
/// базу он не держит.
/// </summary>
public static class ChampionDamage
{
    /// Доли урона за игру (физ/маг/чистый, в сумме 1) и объём: урон за игру,
    /// делённый на средний по всем чемпионам.
    public readonly record struct Measured(double Phys, double Magic, double True, double Volume);

    /// Сколько урона одного типа — «заметно»: половина среднего чемпиона.
    /// Магия саппорта-танка (Алистар 0,31, Треш 0,33, Сорака 0,22) — ниже,
    /// магия мидера (Люкс 0,93, Брэнд 1,08) и магического танка (Мальфит 0,70) — выше.
    public const double REAL = 0.5;

    /// Команда «почти одного типа»: другого меньше пятой части урона. Тот же
    /// порог, на котором сделан шаг штрафа за перекос (ItemValue.STACK_STEP:
    /// команды с >80% одного типа заметно теряют винрейт).
    private const double ONE_TYPE = 0.8;

    /// Сколько урона этого типа должно быть у команды, чтобы о перекосе говорить
    /// всерьёз: до 07.12 — три чемпиона по меткам. Кэрри приносит 0,8–1,3, и
    /// трое набирают от 2,5 (Джинкс, Зед и Дариус — 2,9: у Дариуса пятая часть
    /// урона чистая); двое кэрри с саппортом-танком — нет.
    private const double ONE_TYPE_MIN = 2.5;

    private static IReadOnlyDictionary<int, Measured> _measured = new Dictionary<int, Measured>();

    /// Поставить замеры. Зовёт движок при сборке.
    public static void Use(IReadOnlyDictionary<int, Measured> measured) => _measured = measured;

    /// Урон в команду, в средних чемпионах: физический и магический.
    public static (double Ad, double Ap) Units(int id)
    {
        if (_measured.TryGetValue(id, out var m)) return (m.Volume * m.Phys, m.Volume * m.Magic);
        return DataDragon.IsApChampion(id) ? (0, 1) : DataDragon.IsAdChampion(id) ? (1, 0) : (0, 0);
    }

    /// Урон набора чемпионов, в средних чемпионах.
    public static (double Ad, double Ap) Sum(IEnumerable<int> ids)
    {
        double ad = 0, ap = 0;
        foreach (var id in ids) { var (d, p) = Units(id); ad += d; ap += p; }
        return (ad, ap);
    }

    /// Бьёт преимущественно магией: по замерам — магии больше, чем физики; без
    /// замеров — по метке.
    public static bool IsAp(int id) =>
        _measured.TryGetValue(id, out var m) ? m.Magic > m.Phys : DataDragon.IsApChampion(id);

    /// Бьёт преимущественно физикой.
    public static bool IsAd(int id) =>
        _measured.TryGetValue(id, out var m) ? m.Phys > m.Magic : DataDragon.IsAdChampion(id);

    /// Приносит заметный магический урон (закрывает дыру «нужен маг»).
    public static bool BringsAp(int id) => Units(id).Ap >= REAL;

    /// Приносит заметный физический урон.
    public static bool BringsAd(int id) => Units(id).Ad >= REAL;

    /// Команда бьёт почти одной физикой: её не меньше чем у трёх кэрри, а магии
    /// меньше пятой части урона.
    public static bool MostlyPhysical((double Ad, double Ap) t) =>
        t.Ad >= ONE_TYPE_MIN && t.Ap < (1 - ONE_TYPE) * (t.Ad + t.Ap);

    /// Команда бьёт почти одной магией.
    public static bool MostlyMagic((double Ad, double Ap) t) =>
        t.Ap >= ONE_TYPE_MIN && t.Ad < (1 - ONE_TYPE) * (t.Ad + t.Ap);
}
