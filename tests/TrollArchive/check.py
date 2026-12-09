# -*- coding: utf-8 -*-
"""
TrollArchive — архив старых патчей на коллекторе (prune_db, с 09.12.2026):
уборка держит в рабочей базе KEEP_PATCHES патчей, а старый перед удалением
уезжает в archive/ рядом с базой, и тролль-выгрузка читает архив вместе с
базой. Владелец: «храни больше данных… сделай очистку при пороге, как в
хранилище сборок на Cloudflare».

  1. после уборки в базе — KEEP_PATCHES свежих патчей, старые — в архиве:
     полный (все таблицы с эло как есть) и сводка тролль-пиков (сумма по эло);
  2. повторная уборка ничего не дублирует и архив не переписывает;
  3. архив, который не записался (ошибка), патч из базы не удаляет;
  4. порог: архив больше доли лимита — сначала уходят старые полные архивы,
     потом старые сводки, последние MIN_TROLL_PATCHES сводок — никогда;
  5. тролль-выгрузка (export_troll.run) берёт патчи базы и архива вместе.

Своя временная база с настоящей схемой (collect.init_db). Сеть: справочник
предметов Data Dragon (без него выгрузка всё равно идёт, без классов).

    python tests/TrollArchive/check.py        # 0 — всё хорошо, 1 — нет
"""
import os
import shutil
import sqlite3
import sys
import tempfile
from pathlib import Path

sys.stdout.reconfigure(encoding='utf-8')

ROOT = Path(__file__).resolve().parents[2]
TMP = Path(tempfile.mkdtemp(prefix='cp-trollarchive-'))
DB = TMP / 'data.db'
os.environ['DB_PATH'] = str(DB)          # prune_db читает путь при импорте
sys.path.insert(0, str(ROOT / 'pipeline'))
import collect                       # noqa: E402
import prune_db                      # noqa: E402
import export_troll as et            # noqa: E402

failures: list[str] = []


def check(ok: bool, what: str):
    print(f'  {"ok  " if ok else "FAIL"} {what}')
    if not ok:
        failures.append(what)


PATCHES = ['16.18', '16.19', '16.20', '16.21', '16.22', '16.23']
con = collect.init_db(str(DB))
for p in PATCHES:
    for tier in ('gold', 'emerald'):     # два эло — сводка должна их сложить
        con.execute('INSERT INTO base_wr VALUES (?,?,?,?,?,?)', (17, 'support', tier, p, 500, 260))
        con.execute('INSERT INTO base_wr VALUES (?,?,?,?,?,?)', (17, 'top', tier, p, 20000, 10100))
        con.execute('INSERT INTO item_build VALUES (?,?,?,?,?,?,?)', (17, 'support', '3020,3118,6653', tier, p, 100, 52))
        con.execute('INSERT INTO spell_wr VALUES (?,?,?,?,?,?,?)', (17, 'support', '4,14', tier, p, 500, 260))
        con.execute('INSERT INTO keystone_wr VALUES (?,?,?,?,?,?,?)', (17, 'support', 8229, tier, p, 500, 260))
        con.execute('INSERT INTO matchup (champion_id, role, vs_champion_id, tier_bucket, patch, games, wins) '
                    'VALUES (?,?,?,?,?,?,?)', (17, 'top', 86, tier, p, 50, 25))
con.commit()
con.close()

ARC = DB.with_name('archive')
prune_db.BUDGET_S = 300

print('1. уборка: свежие в базе, старые в архиве')
prune_db.main()
db = sqlite3.connect(str(DB))
left = sorted({r[0] for r in db.execute('SELECT patch FROM base_wr')})
check(left == PATCHES[-prune_db.KEEP_PATCHES:], f'в базе {left}')
check(not db.execute("SELECT 1 FROM matchup WHERE patch IN ('16.18','16.19')").fetchone(),
      'старые патчи ушли и из прочих таблиц')
db.close()
files = sorted(f.name for f in ARC.glob('*.db'))
check(files == ['16.18.db', '16.19.db', 'troll-16.18.db', 'troll-16.19.db'], f'архив: {files}')
full = sqlite3.connect(str(ARC / '16.18.db'))
check(full.execute("SELECT COUNT(*), COUNT(DISTINCT tier_bucket) FROM matchup").fetchone() == (2, 2),
      'полный архив — все таблицы с эло как есть (matchup, два эло)')
full.close()
tr = sqlite3.connect(str(ARC / 'troll-16.18.db'))
check(tr.execute("SELECT games, wins FROM base_wr WHERE role='support'").fetchone() == (1000, 520),
      'сводка тролль-пиков — сумма по эло (500 + 500 игр)')
check(not tr.execute("SELECT name FROM sqlite_master WHERE name='matchup'").fetchone(),
      'в сводке только таблицы тролль-пиков')
tr.close()

print('2. повторная уборка')
mtime = (ARC / '16.18.db').stat().st_mtime
prune_db.main()
check((ARC / '16.18.db').stat().st_mtime == mtime and len(list(ARC.glob('*.db'))) == 4,
      'архив не переписан и не задвоен')

print('3. архив не записался — патч остаётся в базе')
db = sqlite3.connect(str(DB))
for tier in ('gold',):
    db.execute('INSERT INTO base_wr VALUES (?,?,?,?,?,?)', (17, 'support', tier, '16.24', 500, 250))
    db.execute('INSERT INTO base_wr VALUES (?,?,?,?,?,?)', (17, 'support', tier, '16.25', 500, 250))
db.commit()
db.close()
real = prune_db.write_archive
def broken(*a, **k):
    raise sqlite3.OperationalError('disk I/O error')
prune_db.write_archive = broken
prune_db.main()
prune_db.write_archive = real
db = sqlite3.connect(str(DB))
still = {r[0] for r in db.execute('SELECT patch FROM base_wr')}
check({'16.20', '16.21'} <= still and not (ARC / 'troll-16.20.db').exists(),
      f'16.20 и 16.21 не в архиве — в базе остались: {sorted(still)}')
check(not list(ARC.glob('*.tmp')), 'недописанных файлов не осталось')
db.close()

print('4. порог архива')
prune_db.main()                                   # теперь 16.20 и 16.21 уезжают
prune_db.MIN_TROLL_PATCHES = 3
prune_db.ARCHIVE_LIMIT_MB = 0.001                  # «тесно» — режем всё, что можно
prune_db.enforce_archive_quota()
files = sorted(f.name for f in ARC.glob('*.db'))
check(not [f for f in files if not f.startswith('troll-')], f'сначала уходят полные архивы: {files}')
check(files == ['troll-16.19.db', 'troll-16.20.db', 'troll-16.21.db'],
      f'потом старые сводки, последние {prune_db.MIN_TROLL_PATCHES} — остаются: {files}')

print('5. тролль-выгрузка — база и архив вместе')
out = TMP / 'out' / 'v1'
out.mkdir(parents=True)
data = et.run(str(DB), out, log=lambda m: None)
check(data is not None and data['patches'][:3] == ['16.19', '16.20', '16.21'],
      f'патчи выгрузки: {data and data["patches"]}')

shutil.rmtree(TMP, ignore_errors=True)
print()
print('ВСЁ ХОРОШО' if not failures else f'ПРОВАЛЕНО: {len(failures)}')
sys.exit(1 if failures else 0)
