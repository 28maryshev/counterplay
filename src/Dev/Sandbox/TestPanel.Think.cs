namespace Counterplay;

// Панель песочницы — раздумья ботов в авто-драфте: показать чемпиона до пика,
// передумать; союзник — ещё и заранее, до своего хода.
sealed partial class TestPanel
{
    // Владелец, 07.12: «пусть они иногда показывают чемпионов прежде чем
    // пикать, иногда переключают показанных, типа передумывают — как у врагов,
    // так и у союзников». До этого бот в свой момент брал чемпиона сразу, из
    // пустого слота, а наводили только союзники на объявлении в фазе банов.
    //
    // Наведение бота — то же, что любое наведение песочницы (_hoverCells), и
    // окно получает его так, как прислал бы клиент (Recompute): в свой ход —
    // в championId, ход не завершён; союзник до хода — наведением; враг до
    // хода — пуст. Подбор считает показанного с весом HOVER_TRUST (владелец,
    // 08.12: «как будто живые люди пикают… алгоритм срабатывает на 0,4»). В
    // панели наведённый — полупрозрачный (PaintHovers).

    // Клетка → моменты, когда бот наводит: первое наведение или «передумал».
    // В свой ход — до момента пика (_pickAt), его не двигают.
    private readonly Dictionary<int, List<DateTime>> _thinkAt = new();

    // Как бот ведёт себя в свой ход, если ничего не показывал: доля тех, кто
    // берёт сразу, и тех, кто передумывает (остальные наводят и берут его же).
    // Живые люди почти всегда сначала наводят (владелец, 08.12: «показывают
    // своих чемпионов, и могут передумать и показать других 1-2 раза и
    // пикнуть другого»); до этого было 30% и 25%.
    private const double LockStraightShare = 0.10;
    private const double ChangeMindShare   = 0.30;
    // Показал до своего хода (объявил) — в свой ход передумывает с этой долей.
    private const double ChangeShownShare  = 0.30;
    // Авто-драфт с нуля: столько союзников-ботов показывают, кого возьмут, ещё
    // до своего хода (как на объявлении, которого без фазы банов нет); из них
    // передумывают ещё до хода — эта доля.
    private const double DeclareShare        = 0.40;
    private const double DeclareChangeShare  = 0.20;

    // Между сменами наведения — не меньше трёх секунд: «глянул и передумал», а
    // не перебор по сетке. Быстрее трёх секунд подбор в бою держит центр на
    // прежнем (AllyWaver.FastGap), а песочница этого не разыгрывает.
    private const double MindGapMin = 3, MindGapMax = 7;

    /// <summary>
    /// Раздумья бота в его ход: когда наводить и сколько раз передумать.
    /// Зовёт <see cref="StartTurn"/> после того, как дал клетке момент пика;
    /// момент можно отодвинуть, чтобы раздумьям хватило времени, но не позже
    /// <see cref="BotPickMaxSeconds"/>. Выбранного руками бот не трогает.
    /// </summary>
    private void PlanTurnThinking(int cell, DateTime now)
    {
        _thinkAt.Remove(cell);
        if (UserChoice(cell)) return;

        var pick  = _pickAt[cell];
        var times = new List<DateTime>();
        var r = _rng.NextDouble();
        if (CellChamp(cell) != 0)
        {
            // Показал заранее: чаще берёт показанного, иногда передумывает.
            if (r < ChangeShownShare) times.Add(now.AddSeconds(2 + _rng.NextDouble() * 4));
        }
        else if (r >= LockStraightShare)
        {
            // Навёл через секунду-четыре; кто передумывает — ещё раз или два.
            var at = now.AddSeconds(1 + _rng.NextDouble() * 3);
            times.Add(at);
            if (r >= 1 - ChangeMindShare)
                for (int k = 1 + _rng.Next(2); k > 0; k--)
                    times.Add(at = at.AddSeconds(MindGapMin + _rng.NextDouble() * (MindGapMax - MindGapMin)));
        }
        if (times.Count == 0) return;

        // Последнего наведённого держит пару-тройку секунд, потом берёт.
        var latest = now.AddSeconds(BotPickMaxSeconds);
        var wanted = times[^1].AddSeconds(2 + _rng.NextDouble() * 2);
        if (wanted > pick) pick = wanted < latest ? wanted : latest;
        times.RemoveAll(t => t > pick.AddSeconds(-1));
        _pickAt[cell] = pick;
        if (times.Count > 0) _thinkAt[cell] = times;
    }

    /// <summary>
    /// Авто-драфт с нуля: часть союзников-ботов показывает, кого возьмёт, в
    /// первые секунды пиков, а кто-то из них и передумывает, пока ждёт хода.
    /// Враги — никогда: до своего хода враг в клиенте пуст, его наведение
    /// видно только в его ход (владелец, 08.12: «они не могут показывать
    /// чемпионов прежде чем наступила их очередь пикать»). После фазы банов не
    /// зовётся: там это сделало объявление (<c>PlanHovers</c>). Первая группа
    /// ходит сразу — её раздумья ставит <see cref="StartTurn"/>.
    /// </summary>
    private void PlanDeclares(DateTime now, int meCell)
    {
        for (int cell = 0; cell < 5; cell++)
        {
            if (cell == meCell || CellChamp(cell) != 0 || !TurnAhead(cell)) continue;
            if (_rng.NextDouble() >= DeclareShare) continue;
            var times = new List<DateTime> { now.AddSeconds(1 + _rng.NextDouble() * 5) };
            if (_rng.NextDouble() < DeclareChangeShare)
                times.Add(times[0].AddSeconds(MindGapMin + 3 + _rng.NextDouble() * 5));
            _thinkAt[cell] = times;
        }
    }

    /// <summary>
    /// Такт раздумий (из <see cref="SimTick"/>, после пиков): у кого подошёл
    /// момент — наводит нового чемпиона. Клетка, чей ход уже прошёл, и та, где
    /// чемпиона выбрали руками, раздумья бросают. В свой ход момент пика важнее:
    /// пробил — бот берёт, кого навёл (это делает <see cref="SimTick"/>).
    /// </summary>
    private void ThinkTick(int[] group, DateTime now)
    {
        foreach (var (cell, times) in _thinkAt.ToList())
        {
            if (times.Count == 0) { _thinkAt.Remove(cell); continue; }
            if (now < times[0]) continue;
            var inTurn = group.Contains(cell);
            if ((!inTurn && !TurnAhead(cell)) || UserChoice(cell)) { _thinkAt.Remove(cell); continue; }
            if (inTurn && (!_pickAt.TryGetValue(cell, out var pick) || now >= pick)) continue;
            times.RemoveAt(0);
            BotHover(cell);
        }
    }

    /// Бот наводит чемпиона своей роли — другого, чем наводил.
    private void BotHover(int cell)
    {
        var was   = CellChamp(cell);
        var champ = BotCandidate(cell);
        if (champ == 0) return;
        // Наведённый на объявлении лежит в _planned и закрыт для всех ботов;
        // передумал — чемпион снова свободен. Сюда доходят только ботовые клетки.
        _planned.Remove(cell);
        // Наведение — до установки: смена слота сразу пересчитывает драфт, и
        // в этот миг клетка не должна выглядеть взятой (враг — тем более).
        _hoverCells.Add(cell);
        _autoSetting = true;
        (cell < 5 ? _ally[cell] : _enemy[cell - 5]).SelectedItem = _nameById[champ];
        _autoSetting = false;
        _autoPicked.Add(cell);
        var who = cell < 5 ? $"союзник {cell}" : $"враг {cell}";
        Log.Write(was == 0
            ? $"песочница: {who} навёл {_nameById[champ]}"
            : $"песочница: {who} передумал: {_nameById.GetValueOrDefault(was, "?")} → {_nameById[champ]}");
    }

    /// Чемпион в клетке выбран руками (не ботом): раздумья его не трогают.
    private bool UserChoice(int cell) => CellChamp(cell) != 0 && !_autoPicked.Contains(cell);

    /// Ход клетки идёт сейчас (авто-драфт).
    private bool InTurn(int cell) =>
        _simTurn >= 0 && _simTurn < _simGroups.Length && _simGroups[_simTurn].Contains(cell);
}
