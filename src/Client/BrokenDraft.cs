namespace Counterplay;

/// <summary>
/// Сорванный драфт: кого показали враги, пока кто-то не вышел.
///
/// Владелец (31.12): «после того как кто-то ливнул из драфта и начался
/// следующий драфт, шанс что его пикнут ещё раз очень большой, и его стоит
/// банить». Поиск идёт среди тех же людей, поэтому следующий драфт получает
/// этих чемпионов (<see cref="DraftState.LastFoes"/>), и баны учитывают их
/// (RecommendationEngine.Bans).
///
/// Действует на один следующий драфт той же очереди и не дольше
/// <see cref="Keep"/>. Драфт дошёл до игры — прошлое забыто: соперники уже
/// другие. Помним только номера чемпионов, в памяти программы; ни имён, ни
/// идентификаторов игроков здесь нет.
/// </summary>
public sealed class BrokenDraft
{
    /// Дольше поиск не длится, а кто ушёл играть — уже не встретится.
    public static readonly TimeSpan Keep = TimeSpan.FromMinutes(20);

    private readonly HashSet<int> _shown = [];
    private bool _open;                 // идёт драфт, который мы видим
    private long _gameId;
    private int _queue;
    private IReadOnlyList<int>? _active;   // чьи пики учитывает идущий драфт
    private (int[] Foes, int Queue, DateTime At)? _last;

    /// Кого помним с сорванного драфта; пусто — некого.
    public IReadOnlyList<int> Foes => _last?.Foes ?? [];

    /// Снимок драфта: запоминает показанное врагами и отдаёт драфт с пиками
    /// прошлого, сорванного. Решается в начале драфта и до конца не меняется.
    public DraftState Observe(DraftState draft, int queue, DateTime now)
    {
        // Конец прошлого драфта прошёл мимо нас, а игра уже другая — сорвался.
        if (_open && draft.GameId != 0 && _gameId != 0 && draft.GameId != _gameId) Ended(played: false, now);
        if (!_open)
        {
            _open = true;
            _shown.Clear();
            _queue = queue;
            _active = _last is { } l && l.Queue == queue && now - l.At <= Keep ? l.Foes : null;
        }
        if (draft.GameId != 0) _gameId = draft.GameId;
        foreach (var p in draft.TheirTeam)
            if (p.EffectiveChampionId > 0) _shown.Add(p.EffectiveChampionId);
        return _active is null ? draft : draft with { LastFoes = _active };
    }

    /// <summary>Драфт кончился: игрой или срывом. Нет драфта — ничего.</summary>
    public void Ended(bool played, DateTime now)
    {
        if (played) _last = null;
        // Сорвался раньше, чем враги что-то показали, — помним прежний, пока не
        // вышел его срок: люди в поиске всё те же.
        else if (_open && _shown.Count > 0)
        {
            _last = ([.. _shown], _queue, now);
            Log.Write($"драфт сорвался: враги показали {string.Join(", ", _shown.Select(DataDragon.Name))}");
        }
        _open = false;
        _gameId = 0;
        _active = null;
        _shown.Clear();
    }

    /// Фаза клиента вне драфта: сорвался он или началась игра.
    public void OnPhase(string phase, DateTime now)
    {
        if (phase == "ChampSelect") return;
        Ended(played: phase is not ("" or "None" or "Lobby" or "Matchmaking" or "ReadyCheck"), now);
    }
}
