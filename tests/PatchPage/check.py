# -*- coding: utf-8 -*-
"""
PatchPage — выгрузка страниц патча сайта (pipeline/export_patch.py).

Проигрывает выход патча 27.1 (в данных 17.1) на временной базе:
  1. по 17.1 матчей мало — страницы 17.1 нет, свежая 16.24 говорит, что 17.1
     набирается, и сколько набрано;
  2. 17.1 готов — его страница сравнивает с 16.24, пометка «набирается» ушла;
  3. 16.23 ушёл из базы — его файл на сайте остался нетронутым;
  4. связки с малой выборкой и роли не чемпиона не попадают.

    python tests/PatchPage/check.py        # 0 — всё хорошо, 1 — нет
"""
import json
import sqlite3
import subprocess
import sys
import tempfile
from pathlib import Path

sys.stdout.reconfigure(encoding='utf-8')
ROOT = Path(__file__).resolve().parents[2]
TMP = Path(tempfile.mkdtemp(prefix='cp-patchpage-'))
DB, OUT = TMP / 'data.db', TMP / 'draft'
OUT.mkdir()
failures = []


def check(name, ok, got=''):
    print(('  ok  ' if ok else '  ПЛОХО  ') + name + ('' if ok else f' — {got}'))
    if not ok:
        failures.append(name)


con = sqlite3.connect(DB)
con.execute('CREATE TABLE base_wr (champion_id, role, tier_bucket, patch, games, wins)')


def fill(patch, champs, games, wins):
    con.execute('DELETE FROM base_wr WHERE patch=?', (patch,))
    con.executemany('INSERT INTO base_wr VALUES (?,?,?,?,?,?)',
                    [(c, 'top', 'emerald', patch, games, wins) for c in range(1, champs + 1)])
    # чужой бакет не должен подмешаться
    con.execute("INSERT INTO base_wr VALUES (1,'top','gold',?,99999,0)", (patch,))
    con.commit()


def export():
    r = subprocess.run([sys.executable, str(ROOT / 'pipeline' / 'export_patch.py'),
                        '--db', str(DB), '--out', str(OUT)], capture_output=True)
    check('выгрузка отработала', r.returncode == 0, r.stderr.decode(errors='replace')[-400:])
    return {p.name: json.loads(p.read_text(encoding='utf-8')) for p in OUT.glob('*.json')}


print('1. новый патч набирается')
fill('16.23', 20, 10000, 5000)
fill('16.24', 20, 10000, 5100)
con.execute("INSERT INTO base_wr VALUES (1,'mid','emerald','16.24',1000,500)")
con.execute("INSERT INTO base_wr VALUES (30,'top','emerald','16.24',2999,1500)")
con.execute("INSERT INTO base_wr VALUES (30,'top','emerald','16.23',9000,4500)")
# своя роль — от 15% игр: у 31-го топ — 4000 из 104 000
for p in ('16.23', '16.24'):
    con.execute("INSERT INTO base_wr VALUES (31,'top','emerald',?,4000,2000)", (p,))
    con.execute("INSERT INTO base_wr VALUES (31,'jungle','emerald',?,100000,50000)", (p,))
fill('17.1', 7, 200, 100)          # 7 из 23 связок 16.24
f = export()
check('страницы 17.1 нет', set(f) == {'patch-16.24.json'}, set(f))
nxt = f['patch-16.24.json']['next']
check('17.1 набирается', nxt and nxt['patch'] == '17.1' and 0.35 < nxt['coverage'] < 0.5, nxt)
rows = {(r[0], r[1]): r[2:] for r in f['patch-16.24.json']['rows']}
check('сырые числа своего бакета', rows.get((1, 'top')) == [10000, 5000, 10000, 5100], rows.get((1, 'top')))
check('малая выборка отсеяна', (30, 'top') not in rows and (1, 'mid') not in rows)
check('чужая роль отсеяна, своя осталась', (31, 'top') not in rows and (31, 'jungle') in rows)

print('2. новый патч готов')
fill('17.1', 20, 8000, 4240)
f = export()
new = f.get('patch-17.1.json')
check('страница 17.1 против 16.24', new and new['prev'] == '16.24' and len(new['rows']) == 20, new and new['prev'])
check('никто не набирается', new and new['next'] is None and f['patch-16.24.json']['next'] is None)

print('3. старый патч ушёл из базы')
before = (OUT / 'patch-16.24.json').read_bytes()
con.execute("DELETE FROM base_wr WHERE patch='16.23'")
con.commit()
f = export()
check('страница 16.24 осталась как была', (OUT / 'patch-16.24.json').read_bytes() == before)

con.close()
print('ПЛОХО: ' + ', '.join(failures) if failures else 'всё хорошо')
sys.exit(1 if failures else 0)
