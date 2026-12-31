# -*- coding: utf-8 -*-
"""
CollectorBackup — ночной бэкап ставит сбор на паузу, а не останавливает его, и
«собрано за ключ» считается за весь ключ.

Повод: с 29.12.2026 снимок базы и его архив каждую ночь опускали свободное
место ниже порога, и сбор вставал по DiskLow — лишняя публикация, уборка, круг с
начала. А счёт за ключ после остановки шёл заново: в Discord было «+82 270», хотя
до остановки тем же ключом собрано ещё 117 662.

Что меряет:
  1. пауза: места мало и бэкап жив — круг ждёт и сам продолжается, DiskLow нет,
     ни один матч не потерян, пауза одна на все потоки;
  2. защита цела: без бэкапа, при упавшем (отметка не обновляется), зависшем
     (идёт дольше потолка) и битой отметке — DiskLow; бэкап упал посреди паузы —
     тоже; конец бэкапа между двумя проверками нехваткой не считается;
  3. «стоп» круга (истёк ключ) паузу прерывает;
  4. счёт за ключ складывается через остановку по диску, уборку, переспрос и
     перезапуск демона; новый ключ считает с нуля;
  5. ops/backup-collector.sh ставит отметку на время работы и снимает её при
     удаче и при сбое, а второй запуск чужую отметку не трогает.

Riot, диск, Discord и rclone подменены, база временная. Секунд двадцать.

    python tests/CollectorBackup/check.py        # 0 — всё хорошо, 1 — нет
"""
import io
import os
import shutil
import sqlite3
import subprocess
import sys
import tempfile
import threading
import time
from collections import namedtuple
from pathlib import Path

sys.stdout.reconfigure(encoding='utf-8')

ROOT = Path(__file__).resolve().parents[2]
TMP = Path(tempfile.mkdtemp(prefix='cp-collectorbackup-'))
DB = TMP / 'data.db'
CONTROL = TMP / 'control'
CONTROL.mkdir()
os.environ.update(DB_PATH=str(DB), CONTROL_DIR=str(CONTROL), GITHUB_TOKEN='', DISCORD_WEBHOOK='')
sys.path.insert(0, str(ROOT / 'pipeline'))
import collect                       # noqa: E402
import collector_service as svc      # noqa: E402

MARK = CONTROL / 'backup'
Usage = namedtuple('Usage', 'total used free')
disk = {'free': 50e9}
collect.shutil = type('S', (), {'disk_usage': staticmethod(lambda p: Usage(60e9, 0, disk['free']))})
collect.RATE_DELAY = 0.0001
collect.PAUSE_POLL = 0.05
collect.load_completed_items = lambda: set()
LOW, OK = 1e6, 50e9
failures: list[str] = []


def check(ok: bool, msg: str):
    print(('  ok  ' if ok else '  FAIL ') + msg)
    if not ok:
        failures.append(msg)


def mark(started_ago: float = 60, pulse_ago: float = 0, text: str | None = None):
    now = time.time()
    MARK.write_text(text if text is not None else str(int(now - started_ago)))
    os.utime(MARK, (now - pulse_ago, now - pulse_ago))


def unmark():
    """Снять отметку. На Windows файл не удалить, пока его кто-то читает."""
    for _ in range(100):
        try:
            return MARK.unlink(missing_ok=True)
        except PermissionError:
            time.sleep(0.01)


def count() -> int:
    con = sqlite3.connect(DB)
    try:
        return con.execute('SELECT COUNT(*) FROM processed_matches').fetchone()[0]
    finally:
        con.close()


def raises_disk_low(fn) -> bool:
    """Бросил ли DiskLow за 5 секунд. Поток — чтобы вечная пауза роняла пункт, а
    не вешала проверку."""
    res: list[bool] = []

    def body():
        try:
            fn()
            res.append(False)
        except collect.DiskLow:
            res.append(True)
    t = threading.Thread(target=body, daemon=True)
    t.start()
    t.join(5)
    return bool(res and res[0])


# ---- подменённый Riot: по три новых матча на игрока ----
POS = {v: k for k, v in collect.POSITION_MAP.items()}
_ids, _ids_lock = iter(range(1, 10 ** 9)), threading.Lock()
on_match = lambda n: None            # noqa: E731 — вмешаться на n-м матче круга


class Riot:
    def __init__(self):
        self.league = self.match = self
        self.summoner = None
        self.n = 0

    def entries(self, platform, queue, tier, division, page=1):
        return [{'puuid': f'{platform}:{tier}:{division}:{page}:{time.time_ns()}:{i}'} for i in range(5)]

    def matchlist_by_puuid(self, regional, puuid, **kw):
        with _ids_lock:
            return [f'X_{next(_ids)}' for _ in range(3)]

    def by_id(self, regional, mid):
        with _ids_lock:
            self.n += 1
            n = self.n
        on_match(n)
        return {'metadata': {'matchId': mid},
                'info': {'queueId': 420, 'gameVersion': '16.24.555.1', 'gameCreation': 1, 'teams': [],
                         'participants': [{'teamId': t, 'teamPosition': POS[r], 'championId': i * 2 + (t == 200) + 1,
                                           'win': t == 100}
                                          for i, r in enumerate(collect.POSITION_MAP.values()) for t in (100, 200)]}}


collect.LolWatcher = lambda key, timeout=None: Riot()


def run(cap: int, regions=('euw1',)):
    out, sys.stdout = sys.stdout, io.StringIO()
    try:
        return collect.run_continuous('RGAPI-test', str(DB), list(regions), ['emerald'], 30, cap)
    finally:
        sys.stdout = out


print('1. пауза на время бэкапа')
collect._db_file = str(DB)
collect.MIN_FREE_MB = 900
collect.BACKUP_MARK = str(MARK)
pauses: list = []
collect.on_pause = lambda low: pauses.append(low)
during: list[int] = []


def backup_window(n):
    if n != 20:
        return
    mark()
    disk['free'] = LOW

    def finish():
        time.sleep(0.6)
        during.append(count())
        time.sleep(0.6)
        during.append(count())
        disk['free'] = OK
        unmark()
    threading.Thread(target=finish).start()


on_match = backup_window
try:
    added = run(60, ('euw1', 'na1', 'kr'))
    stopped = False
except collect.DiskLow:
    added, stopped = 0, True
on_match = lambda n: None            # noqa: E731
check(not stopped, 'места мало из-за бэкапа — круг не остановлен')
check(len(during) == 2 and during[0] == during[1] > 0, f'на паузе в базу ничего не пишется ({during})')
check(added >= 60 and added == count(), f'после паузы круг дособрал своё, матчи не потеряны ({added})')
check(len(pauses) == 2 and pauses[0] is not None and pauses[1] is None,
      f'три потока — одна пауза: «встали» и «пошли» по разу ({len(pauses)})')

print('2. защита от настоящей нехватки')
collect._stop = threading.Event()    # прошлый круг кончился по лимиту и оставил «стоп»
disk['free'] = LOW
unmark()
check(raises_disk_low(collect.wait_disk), 'бэкапа нет — DiskLow')
mark(pulse_ago=collect.BACKUP_PULSE_SEC + 5)
check(raises_disk_low(collect.wait_disk), 'бэкап упал: отметка не обновляется — DiskLow')
mark(started_ago=collect.BACKUP_MAX_SEC + 5)
check(raises_disk_low(collect.wait_disk), 'бэкап завис: идёт дольше потолка — DiskLow')
mark(text='')
check(raises_disk_low(collect.wait_disk), 'битая отметка — DiskLow')
mark()
threading.Timer(0.3, lambda: mark(pulse_ago=collect.BACKUP_PULSE_SEC + 5)).start()
t0 = time.time()
check(raises_disk_low(collect.wait_disk) and time.time() - t0 > 0.2, 'бэкап умер посреди паузы — пауза кончилась, DiskLow')

# Бэкап кончается ровно между двумя проверками: место уже есть, отметки уже нет.
real_check = collect.check_disk
def ends_after_check():              # noqa: E302
    try:
        real_check()
    finally:
        if MARK.exists():
            disk['free'] = OK
            unmark()
disk['free'] = LOW
mark()
collect.check_disk = ends_after_check
check(not raises_disk_low(collect.wait_disk), 'бэкап кончился сразу после проверки места — это не нехватка')
collect.check_disk = real_check

print('3. стоп круга')
disk['free'] = LOW
mark()
collect._stop = threading.Event()
threading.Timer(0.3, collect._stop.set).start()
t0 = time.time()
check(raises_disk_low(collect.wait_disk) and time.time() - t0 < 2, 'стоп круга прерывает паузу')
check(collect._paused == 0, 'счётчик паузы вернулся в ноль')
disk['free'] = OK
unmark()

print('4. счёт за весь ключ')


class Done(BaseException):
    """Конец сценария: main() крутится вечно."""


sent: list[str] = []
svc.notify = sent.append
svc.requests = None
svc.time = type('T', (), {'time': staticmethod(time.time), 'monotonic': staticmethod(time.monotonic),
                          'sleep': staticmethod(lambda s: None)})
svc.threading = type('Th', (), {'Thread': lambda *a, **k: type('X', (), {'start': lambda s: None})(),
                                'Lock': threading.Lock})
svc.key_alive = lambda key: alive.pop(0)
published: list[tuple[int, str]] = []


def add_matches(n: int):
    con = sqlite3.connect(DB)
    with con:
        con.executemany('INSERT INTO processed_matches VALUES (?, 1)', ((f'S_{next(_ids)}',) for _ in range(n)))
    con.close()


def fake_publish(got, why='round'):
    """Публикация с уборкой: 30 старых отметок удалены и учтены в prune_meta."""
    published.append((got, why))
    con = sqlite3.connect(DB)
    with con:
        con.execute('CREATE TABLE IF NOT EXISTS prune_meta (key TEXT PRIMARY KEY, value INTEGER)')
        con.execute('DELETE FROM processed_matches WHERE rowid IN (SELECT rowid FROM processed_matches LIMIT 30)')
        con.execute("INSERT INTO prune_meta VALUES ('matches_pruned', 30) "
                    'ON CONFLICT(key) DO UPDATE SET value = value + 30')
    con.close()


svc.publish_db = fake_publish
statuses: list[dict] = []
_set = svc.set_status
svc.set_status = lambda **f: (statuses.append(f), _set(**f))


def scenario(steps, key='RGAPI-one'):
    """Гоняет main() по кругам: шаг — (сколько собрано, чем кончился круг)."""
    svc.KEY_FILE.write_text(key)
    todo = list(steps)

    def fake_round(*a):
        if not todo:
            raise Done
        n, err = todo.pop(0)
        add_matches(n)
        if err is None:
            return n
        if isinstance(err, (collect.DiskLow, collect.KeyExpired)):
            err.collected = n
        raise err
    svc.collect.run_continuous = fake_round

    def wait_key(since=None):
        k = svc.read_key()
        if not k:
            raise Done
        return k
    svc.wait_for_key = wait_key
    out, sys.stdout, err_, sys.stderr = sys.stdout, io.StringIO(), sys.stderr, io.StringIO()
    try:
        svc.main()
    except Done:
        pass
    finally:
        sys.stdout, sys.stderr = out, err_


def said(part: str) -> str:
    return next((m for m in sent if part in m), '')


alive = [None, False]                # первый отказ — «спросить не вышло», второй — ключ мёртв
scenario([(100, collect.DiskLow(1, 2)), (40, None), (7, RuntimeError('сеть')),
          (20, collect.KeyExpired(401)), (5, collect.KeyExpired(401))])
check('+100.' in said('Сбор остановлен'), 'остановка по диску: +100')
check('+167**' in said('Riot отказал'), 'переспрос после 401: +167 — всё, что собрано до него')
check('+172**' in said('Ключ истёк'), f'«Ключ истёк» — за весь ключ, 100+40+7+20+5 ({said("Ключ истёк")[:60]!r})')
check(published[-1] == (172, 'key') and published[0] == (100, 'disk'),
      f'публикация «за истёкший ключ» — та же сумма ({published})')
col = [s for s in statuses if s.get('state') == 'collecting']
check(svc.TALLY_FILE.exists() and 'RGAPI' not in svc.TALLY_FILE.read_text(), 'самого ключа в файле счёта нет')

sent.clear()
scenario([(50, collect.DiskLow(1, 2))], 'RGAPI-two')         # …и тут контейнер перезапустили
sent.clear()
statuses.clear()
alive = [False]
base_before = count()
scenario([(8, collect.KeyExpired(401))], 'RGAPI-two')
check('+58**' in said('Ключ истёк'), 'новый ключ считает с нуля, перезапуск демона счёт не сбросил (+58)')
first = next(s for s in statuses if s.get('state') == 'collecting')
check(base_before - first['base_matches'] == 50, '`/collect status` тоже показывает весь ключ')

print('5. отметка в ops/backup-collector.sh')
bash = next((b for b in (r'C:\Program Files\Git\bin\bash.exe', shutil.which('bash')) if b and Path(b).exists()), None)
if not bash:
    check(False, 'нет bash — скрипт бэкапа не проверен')
else:
    home = TMP / 'home'
    data = home / 'counterplay-collector' / 'data'
    ctl = home / 'counterplay-collector' / 'control'
    bin_ = TMP / 'bin'
    for d in (data, ctl, bin_):
        d.mkdir(parents=True)
    sqlite3.connect(data / 'data.db').executescript('CREATE TABLE t(a); INSERT INTO t VALUES (1);')
    stubs = {
        # Хранилище — папка. На заливке записываем, что в этот миг лежит в отметке.
        'rclone': '''case "$1" in
  copyto) cat "$HOME/counterplay-collector/control/backup" >> "$HOME/seen" 2>/dev/null || echo none >> "$HOME/seen"
          [ -z "$FAIL_UPLOAD" ] || exit 1; mkdir -p "$HOME/r2"; cp "$2" "$HOME/r2/" ;;
  size) f="$HOME/r2/$(basename "$3")"; [ -f "$f" ] && echo "{\\"bytes\\": $(stat -c %s "$f")}" || echo '{"bytes": 0}' ;;
esac''',
        'flock': '[ -z "$LOCKED" ]',
        'python3': f'exec "{Path(sys.executable).as_posix()}" "$@"',
    }
    for name, body in stubs.items():
        (bin_ / name).write_text('#!/bin/bash\n' + body + '\n', encoding='utf-8', newline='\n')
        (bin_ / name).chmod(0o755)

    def backup(**env):
        (home / 'seen').unlink(missing_ok=True)
        e = {k: v for k, v in os.environ.items() if k not in ('BACKUP_PASSPHRASE', 'DISCORD_WEBHOOK')}
        e.update(STUBS=bin_.as_posix(), FAKE_HOME=home.as_posix(), PYTHONUTF8='1', **env)
        cmd = ('to() { if command -v cygpath > /dev/null; then cygpath -u "$1"; else echo "$1"; fi; }; '
               'export HOME="$(to "$FAKE_HOME")" PATH="$(to "$STUBS"):$PATH"; '
               f'bash "{(ROOT / "ops" / "backup-collector.sh").as_posix()}"')
        r = subprocess.run([bash, '-c', cmd], env=e, capture_output=True, text=True, encoding='utf-8', timeout=120)
        seen = (home / 'seen').read_text().split() if (home / 'seen').exists() else []
        return r, seen

    m = ctl / 'backup'
    r, seen = backup()
    check(r.returncode == 0 and seen and all(s.isdigit() and abs(int(s) - time.time()) < 120 for s in seen),
          f'пока идёт бэкап, в отметке время его начала (код {r.returncode}, {seen}) {r.stderr[-300:] if r.returncode else ""}')
    check(not m.exists(), 'бэкап удался — отметка снята')
    r, seen = backup(FAIL_UPLOAD='1')
    check(r.returncode == 1 and seen and not m.exists(), 'заливка упала — отметка снята')
    m.write_text('123')
    r, _ = backup(LOCKED='1')
    check(r.returncode == 0 and m.exists() and m.read_text() == '123', 'второй запуск чужую отметку не трогает')

print()
print('ИТОГ:', 'всё хорошо' if not failures else f'провалов {len(failures)}')
shutil.rmtree(TMP, ignore_errors=True)
sys.exit(1 if failures else 0)
