# -*- coding: utf-8 -*-
"""
PatchFocus — пока новый патч не готов, сбор берёт только его игры (журнал
2026-12-15-patch-focus).

Сбор брал у игрока 30 последних игр за 30 дней, и через неделю после выхода
16.24 матчей нового патча среди собранных было меньше трети: он не набирал
порог готовности 70% и держал сайт и программу на прошлом патче дольше обычного.
Теперь окно matchlist, пока новейший патч не готов, начинается с начала патча
(pipeline/patch_focus.py).

Четыре части:
  1. запись: начало патча — самая ранняя игра среди разобранных, в каком бы
     порядке они ни шли; не-ранкед не считается;
  2. focus: окно с начала патча (минус запас) только пока новейший патч не готов;
     единственный патч, готовый патч и неизвестное начало — обычное окно;
  3. окно: пересчёт не чаще раза в REFRESH, пол в 30 дней, строка в логе на
     каждую смену;
  4. сбор: на подменённом Riot с историей «игра в сутки, последние 7 дней —
     новый патч» без окна новый патч — около четверти собранного, с окном —
     почти всё; позднее начало сползает к настоящему; готов патч — снова 30
     дней.

Временная база с настоящей схемой (collect.init_db), Riot подменён, рабочих баз
не трогает. Несколько секунд.

    python tests/PatchFocus/check.py        # 0 — всё хорошо, 1 — нет
"""
import io
import shutil
import sqlite3
import sys
import tempfile
import threading
import time
from pathlib import Path

sys.stdout.reconfigure(encoding='utf-8')   # вывод в файл на Windows — cp1251

ROOT = Path(__file__).resolve().parents[2]
TMP = Path(tempfile.mkdtemp(prefix='cp-patchfocus-'))
sys.path.insert(0, str(ROOT / 'pipeline'))
import collect                       # noqa: E402
import freshness                     # noqa: E402
import patch_focus                   # noqa: E402

collect.RATE_DELAY = 0.0001                       # 0 делит на ноль в строке лога
collect.load_completed_items = lambda: set()      # без Data Dragon
freshness.READY_MIN_GAMES = 300   # порог готовности под маленькую базу проверки

DAY = 86400
NOW = time.time()
PATCH_T = NOW - 7 * DAY          # новый патч вышел неделю назад
OLD, NEW = '16.23', '16.24'
POS = {v: k for k, v in collect.POSITION_MAP.items()}
POOL = {r: [i * 10 + k for k in range(1, 4)] for i, r in enumerate(collect.POSITION_MAP.values(), 1)}
failures: list[str] = []


def check(ok: bool, msg: str):
    print(('  ok  ' if ok else '  FAIL ') + msg)
    if not ok:
        failures.append(msg)


def fake_match(mid: str, n: int, created: float, queue: int = 420) -> dict:
    """Ранкед-матч патча по времени игры. Чемпионы по кругу от n: каждый
    чемпион роли играет ровно в двух матчах из трёх — покрытие растёт ровно."""
    patch = NEW if created >= PATCH_T else OLD
    parts = []
    for role, pool in POOL.items():
        for team, champ in ((100, pool[n % 3]), (200, pool[(n + 1) % 3])):
            parts.append({'teamId': team, 'teamPosition': POS[role],
                          'championId': champ, 'win': team == 100})
    return {'metadata': {'matchId': mid},
            'info': {'queueId': queue, 'gameVersion': f'{patch}.555.1',
                     'gameCreation': int(created * 1000),
                     'participants': parts, 'teams': []}}


def base_db(name: str) -> sqlite3.Connection:
    """База с полным прошлым патчем: 600 матчей 16.23 трёхнедельной давности —
    каждый чемпион роли по 400 игр, покрытие 15 из 15."""
    con = collect.init_db(str(TMP / name))
    for i in range(600):
        collect.process_match(con, fake_match(f'EUN1_{i}', i, NOW - 21 * DAY), 'emerald')
    con.commit()
    return con


def first_game(con, patch):
    r = con.execute('SELECT first_game FROM patch_start WHERE patch=?', (patch,)).fetchone()
    return r[0] if r else None


# ─────────────────────────── 1. запись ───────────────────────────
print('1. запись начала патча')
con = collect.init_db(str(TMP / 'one.db'))
for k, days in enumerate((3, 6, 2)):      # не по порядку: самая ранняя — вторая
    collect.process_match(con, fake_match(f'EUW1_{k}', k, NOW - days * DAY), 'emerald')
collect.process_match(con, fake_match('EUW1_9', 9, NOW - 6.5 * DAY, queue=440), 'emerald')
con.commit()
check(first_game(con, NEW) == int(NOW - 6 * DAY),
      'начало патча — самая ранняя из разобранных игр, не первая и не последняя')
check(first_game(con, OLD) is None, 'флекс (не соло/дуо) начало патча не двигает')
con.close()

# ─────────────────────────── 2. focus ───────────────────────────
print('2. когда окно сужается')
con = base_db('two.db')
check(patch_focus.focus(con) == (None, None), 'один патч в базе — окно обычное')
for k in range(5):
    collect.process_match(con, fake_match(f'EUW1_{k}', k, NOW - (6 - k) * DAY), 'emerald')
con.commit()
patch, start = patch_focus.focus(con)
check(patch == NEW and start == int(NOW - 6 * DAY) - patch_focus.MARGIN,
      'новый патч не готов — окно с самой ранней его игры минус запас')
con.execute('DELETE FROM patch_start')
check(patch_focus.focus(con) == (NEW, None), 'начало патча неизвестно — окно обычное')
for k in range(5, 500):
    collect.process_match(con, fake_match(f'EUW1_{k}', k, NOW - DAY), 'emerald')
con.commit()
check(patch_focus.focus(con) == (None, None), 'новый патч готов — окно обычное')
con.close()

# ─────────────────────────── 3. окно ───────────────────────────
print('3. пересчёт окна')
con = base_db('three.db')
for k in range(5):
    collect.process_match(con, fake_match(f'EUW1_{k}', k, NOW - 5 * DAY), 'emerald')
con.commit()
clock = [NOW]
said: list[str] = []
w = patch_focus.Window(con, 30, threading.RLock(), clock=lambda: clock[0],
                       log=lambda s, **kw: said.append(s))
start5 = int(NOW - 5 * DAY) - patch_focus.MARGIN
check(w.start() == start5 and w.patch == NEW and len(said) == 1 and NEW in said[0],
      'новый патч не готов — окно с его начала, строка в логе')
collect.process_match(con, fake_match('EUW1_77', 77, NOW - 6 * DAY), 'emerald')
con.commit()
clock[0] += patch_focus.REFRESH - 1
check(w.start() == start5 and len(said) == 1, 'до REFRESH окно не пересчитывается')
clock[0] += 2
check(w.start() == int(NOW - 6 * DAY) - patch_focus.MARGIN and len(said) == 2,
      'после REFRESH окно сползло к более ранней игре')
con.execute('UPDATE patch_start SET first_game=? WHERE patch=?', (int(NOW - 40 * DAY), NEW))
con.commit()
clock[0] += patch_focus.REFRESH
check(w.start() == int(clock[0] - 30 * DAY) and 'старше' in said[-1],
      'начало патча старше 30 дней — пол окна 30 дней')
for k in range(100, 600):
    collect.process_match(con, fake_match(f'EUW1_{k}', k, NOW - DAY), 'emerald')
con.commit()
clock[0] += patch_focus.REFRESH
check(w.start() == int(clock[0] - 30 * DAY) and w.patch is None and 'готов' in said[-1],
      'патч готов — снова 30 дней, строка в логе')
con.close()


# ─────────────────────────── 4. сбор ───────────────────────────
class League:
    def entries(self, platform, queue, tier, division, page=1):
        return [{'puuid': f'{platform}:{tier}:{division}:{page}:{i}'} for i in range(5)]


class Match:
    """У каждого игрока игра в сутки за 30 дней, в своё время суток; последние
    7 дней — новый патч. matchlist честно режет по startTime, свежие первыми."""

    def __init__(self):
        self.pid: dict[str, int] = {}
        self.got: list[str] = []          # патчи разобранных матчей, по порядку
        self.starts: list[int] = []

    def _when(self, p: int, d: int) -> float:
        return NOW - d * DAY - (p * 7919 % 1000) / 1000 * DAY

    def matchlist_by_puuid(self, regional, puuid, queue=None, count=20, start_time=0):
        p = self.pid.setdefault(puuid, len(self.pid) + 1)
        self.starts.append(start_time)
        ids = [f'EUW1_{p * 100 + d}' for d in range(30) if self._when(p, d) >= start_time]
        return ids[:count]

    def by_id(self, regional, mid):
        n = int(mid.split('_')[1])
        created = self._when(n // 100, n % 100)
        self.got.append(NEW if created >= PATCH_T else OLD)
        return fake_match(mid, n, created)


class Watcher:
    def __init__(self):
        self.league, self.match, self.summoner = League(), Match(), None


def run(con_name: str, cap: int, watcher=None, before=None):
    """Круг сбора emerald на euw1 до cap новых матчей. Вернёт (watcher, лог)."""
    w = watcher or Watcher()
    if before:
        before()
    collect.LolWatcher = lambda key, timeout=None: w
    log = io.StringIO()
    _stdout, sys.stdout = sys.stdout, log           # сбор печатает строку на игрока
    try:
        collect.run_continuous('RGAPI-test', str(TMP / con_name), ['euw1'], ['emerald'], 30, cap)
    finally:
        sys.stdout = _stdout
    return w, log.getvalue()


def share_new(got):
    return sum(p == NEW for p in got) / max(1, len(got))


print('4. сбор')
patch_focus.REFRESH = 0          # пересчёт на каждом игроке: в проверке он дёшев
base_db('base4.db').close()

shutil.copy(TMP / 'base4.db', TMP / 'plain.db')
real_focus = patch_focus.focus
patch_focus.focus = lambda con: (None, None)        # как было: окно всегда 30 дней
plain, _ = run('plain.db', 240)
patch_focus.focus = real_focus
print(f'     без окна: нового патча {share_new(plain.match.got):.0%} из {len(plain.match.got)}')
check(share_new(plain.match.got) < 0.35, 'без окна новый патч — меньшинство собранного (как было)')

shutil.copy(TMP / 'base4.db', TMP / 'focus.db')
foc, out = run('focus.db', 240)
after_first = foc.match.got[30:]                    # первый игрок — ещё обычное окно
print(f'     с окном: нового патча {share_new(after_first):.0%} из {len(after_first)} '
      f'(после первого игрока)')
check(share_new(after_first) >= 0.85, 'с окном почти всё собранное — новый патч')
check('[окно] патч 16.24 ещё не готов — беру только его игры' in out, 'строка окна в логе сбора')
con = sqlite3.connect(TMP / 'focus.db')
fg = first_game(con, NEW)
con.close()
check(fg is not None and fg < PATCH_T + DAY, 'начало патча записано у самого выхода патча')

# Позднее начало: первой попалась игра суточной давности. Окно должно сползти
# к настоящему началу, а не застрять на сутках.
shutil.copy(TMP / 'base4.db', TMP / 'late.db')
con = sqlite3.connect(TMP / 'late.db')
collect.process_match(con, fake_match('EUW1_99999900', 0, NOW - DAY), 'emerald')
con.commit()
con.close()
late, _ = run('late.db', 240)
con = sqlite3.connect(TMP / 'late.db')
fg = first_game(con, NEW)
con.close()
print(f'     позднее начало сползло на {(NOW - DAY - fg) / DAY:.1f} сут., '
      f'до выхода патча осталось {(fg - PATCH_T) / 3600:.0f} ч')
# Пересчёт здесь — на каждом игроке, и шаг — MARGIN, только если у игрока есть
# игра в запасе; в бою пересчёт раз в 10 минут охватывает сотни игроков.
check(fg <= NOW - 3 * DAY, 'позднее начало сползает к выходу патча (без запаса застряло бы)')
check(share_new(late.match.got) >= 0.85, 'и всё это время собирался новый патч')

# Патч набрал готовность — окно снова 30 дней, старые игры опять идут.
cont, out = run('focus.db', 600, before=lambda: setattr(patch_focus, 'REFRESH', 0))
con = sqlite3.connect(TMP / 'focus.db')
ready = freshness.is_ready(con, NEW, OLD)
con.close()
flip = out.find('[окно] патч 16.24 готов — снова 30 дней')
check(ready and flip >= 0, 'патч набрал готовность — в логе «снова 30 дней»')
floor_ok = [s for s in cont.match.starts if s < PATCH_T - DAY]
check(len(floor_ok) > 0 and share_new(cont.match.got[-120:]) < 0.5,
      'после готовности окно снова 30 дней — старые игры собираются')

shutil.rmtree(TMP, ignore_errors=True)
print()
print('ИТОГ:', 'всё хорошо' if not failures else f'провалов {len(failures)}')
sys.exit(1 if failures else 0)
