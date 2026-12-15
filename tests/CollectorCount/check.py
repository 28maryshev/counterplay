# -*- coding: utf-8 -*-
"""
CollectorCount — круг сбора не пересчитывает матчи в базе (журнал
2026-12-15-patch-focus, раздел «Почему сбор замедлился вдвое»).

Сбор звал COUNT(*) по processed_matches каждые 10 матчей в каждом из 15
потоков, а пульс статуса демона — раз в 30 секунд. COUNT(*) проходит индекс
match_id целиком: на 15 млн отметок это 349 МБ при файловом кэше контейнера
334 МБ. Проход раз в несколько секунд выталкивал из кэша всё, что нужно записи
матчей, она шла с диска, и сбор с ноября замедлился вдвое (~205 → ~100 тыс.
матчей в сутки). Теперь счёт в круге — в памяти.

Что меряет:
  1. за круг ровно два COUNT(*) по processed_matches — на старте и в конце, —
     сколько бы матчей ни собралось;
  2. счётчик в памяти (collect.live_count) посреди круга равен настоящему
     COUNT(*), а итог круга — приросту базы;
  3. пульс статуса во время круга берёт счётчик круга, вне круга считает сам,
     но не чаще раза в COUNT_EVERY.

Временная база с настоящей схемой (collect.init_db), Riot подменён, рабочих баз
не трогает. Пара секунд.

    python tests/CollectorCount/check.py        # 0 — всё хорошо, 1 — нет
"""
import io
import os
import sqlite3
import sys
import tempfile
from pathlib import Path

sys.stdout.reconfigure(encoding='utf-8')   # вывод в файл на Windows — cp1251

ROOT = Path(__file__).resolve().parents[2]
TMP = Path(tempfile.mkdtemp(prefix='cp-collectorcount-'))
DB = TMP / 'data.db'
os.environ.update(DB_PATH=str(DB), CONTROL_DIR=str(TMP / 'control'),
                  GITHUB_TOKEN='', DISCORD_WEBHOOK='')
(TMP / 'control').mkdir()
sys.path.insert(0, str(ROOT / 'pipeline'))
import collect                       # noqa: E402
import collector_service as svc      # noqa: E402

collect.RATE_DELAY = 0.0001                       # 0 делит на ноль в строке лога
collect.load_completed_items = lambda: set()      # без Data Dragon
POS = {v: k for k, v in collect.POSITION_MAP.items()}
POOL = {r: [i * 10 + k for k in range(1, 4)] for i, r in enumerate(collect.POSITION_MAP.values(), 1)}
failures: list[str] = []
COUNT_SQL = 'COUNT(*) FROM PROCESSED_MATCHES'


def check(ok: bool, msg: str):
    print(('  ok  ' if ok else '  FAIL ') + msg)
    if not ok:
        failures.append(msg)


def fake_match(mid: str, n: int) -> dict:
    parts = []
    for role, pool in POOL.items():
        for team, champ in ((100, pool[n % 3]), (200, pool[(n + 1) % 3])):
            parts.append({'teamId': team, 'teamPosition': POS[role],
                          'championId': champ, 'win': team == 100})
    return {'metadata': {'matchId': mid},
            'info': {'queueId': 420, 'gameVersion': '16.24.555.1', 'gameCreation': 1,
                     'participants': parts, 'teams': []}}


def true_count() -> int:
    con = sqlite3.connect(DB)
    try:
        return con.execute('SELECT COUNT(*) FROM processed_matches').fetchone()[0]
    finally:
        con.close()


class League:
    def entries(self, platform, queue, tier, division, page=1):
        return [{'puuid': f'{platform}:{tier}:{division}:{page}:{i}'} for i in range(5)]


_mids = iter(range(1, 10 ** 9))    # номера матчей сквозные на все круги


class Match:
    """Три новых матча на игрока; посреди круга сверяет счётчик с базой."""

    def __init__(self):
        self.seen: list[tuple[int | None, int]] = []

    def matchlist_by_puuid(self, regional, puuid, **kw):
        return [f'EUW1_{next(_mids)}' for _ in range(3)]

    def by_id(self, regional, mid):
        if int(mid.split('_')[1]) % 37 == 0:      # время от времени
            self.seen.append((collect.live_count(), true_count()))
            self.seen.append((svc.status_matches(), true_count()))
        return fake_match(mid, int(mid.split('_')[1]))


class Watcher:
    def __init__(self):
        self.league, self.match, self.summoner = League(), Match(), None


# Каждый SQL сбора — в список: так видно, сколько раз считали матчи.
statements: list[str] = []
_init_db = collect.init_db


def traced_init_db(path):
    con = _init_db(path)
    con.set_trace_callback(lambda sql: statements.append(sql.upper()))
    return con


collect.init_db = traced_init_db


def run(cap: int):
    w = Watcher()
    collect.LolWatcher = lambda key, timeout=None: w
    statements.clear()
    log = io.StringIO()
    _stdout, sys.stdout = sys.stdout, log           # сбор печатает строку на игрока
    try:
        added = collect.run_continuous('RGAPI-test', str(DB), ['euw1'], ['emerald'], 30, cap)
    finally:
        sys.stdout = _stdout
    return w, added, sum(COUNT_SQL in s for s in statements)


print('1. сколько раз круг считает матчи')
_, added1, counts1 = run(60)
_, added2, counts2 = run(600)
print(f'     круг на {added1} матчей: COUNT(*) {counts1}; на {added2}: {counts2}')
check(counts1 == 2 and counts2 == 2, 'COUNT(*) за круг — два, на старте и в конце, '
                                     'сколько бы матчей ни собралось')

print('2. счётчик круга')
before = true_count()
w, added, _ = run(300)
check(len(w.match.seen) >= 10 and all(a == b for a, b in w.match.seen),
      f'посреди круга счётчик в памяти и пульс статуса = COUNT(*) '
      f'({len(w.match.seen)} сверок)')
check(added == true_count() - before == 300, f'итог круга = прирост базы ({added})')
check(collect.live_count() is None, 'круг кончился — счётчика нет, статус считает сам')

print('3. пульс статуса вне круга')
svc._counted = (float('-inf'), None)
calls = []
_db_matches = svc.db_matches
svc.db_matches = lambda: calls.append(1) or _db_matches()
now = [1000.0]
svc.time.monotonic = lambda: now[0]
a = svc.status_matches()
now[0] += svc.COUNT_EVERY - 1
b = svc.status_matches()
now[0] += 2
c = svc.status_matches()
check(a == b == c == true_count() and len(calls) == 2,
      f'вне круга COUNT(*) не чаще раза в {svc.COUNT_EVERY} с ({len(calls)} за три пульса)')

print()
print('ИТОГ:', 'всё хорошо' if not failures else f'провалов {len(failures)}')
sys.exit(1 if failures else 0)
