# -*- coding: utf-8 -*-
"""
MatchSample — сборщик пишет каждый четвёртый матч целиком (match_sample.py).

Повод (01.01.2027): владелец — предметы Counterplay AI «подбираются пока только
по правилам, без проверки на матчах»: предмета вместе с врагами сбор не хранил.

Меряет на временной базе настоящим разбором матча (collect.process_match):
  1. пишется каждый четвёртый номер, ремейк — нет; повтор решает так же;
  2. строка читается обратно: чемпион, роль, предметы, руны по порядку, осколки;
     размещение байтов — то, которое читает проверка на C# (tests/AiRunes/Sample.cs);
  3. номер больше двух байт и нехватка рун матч не роняют;
  4. старая база получает таблицу при запуске;
  5. уборка держит её столько же, сколько drafts, в архив и игрокам она не идёт;
  6. сколько места занимает матч.
Рабочих баз не трогает, сети не нужно.

    python tests/MatchSample/check.py        # 0 — всё хорошо, 1 — нет
"""
import os
import sqlite3
import struct
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
TMP = Path(tempfile.mkdtemp(prefix='cp-matchsample-'))
DB = TMP / 'data.db'
os.environ.update(DB_PATH=str(DB), CONTROL_DIR=str(TMP / 'control'), GITHUB_TOKEN='test', DISCORD_WEBHOOK='')
sys.path.insert(0, str(ROOT / 'pipeline'))
sys.stdout.reconfigure(encoding='utf-8')
import collect          # noqa: E402
import match_sample     # noqa: E402
import prune_db         # noqa: E402
import publish_data     # noqa: E402

failures = []
POS = ['TOP', 'JUNGLE', 'MIDDLE', 'BOTTOM', 'UTILITY']
collect.COMPLETED_ITEMS = {3026, 3031, 3046, 3006, 223172}


def check(what: str, ok: bool, detail=''):
    print(f"  [{'ок' if ok else 'ПЛОХО'}] {what}  — {detail}")
    if not ok:
        failures.append(what)


def match(n: int, patch='16.24', remake=False, perks=True) -> dict:
    """Команда 200 — чемпионы 11..15 — выиграла; участники идут вразнобой."""
    page = {'statPerks': {'offense': 5008, 'flex': 5010, 'defense': 5011},
            'styles': [{'style': 8000, 'selections': [{'perk': x} for x in (8008, 9111, 9104, 8014)]},
                       {'style': 8300, 'selections': [{'perk': x} for x in (8345, 8347)]}]}
    parts = []
    for team, base in ((200, 11), (100, 1)):
        for i, pos in reversed(list(enumerate(POS))):
            parts.append({'teamId': team, 'teamPosition': pos, 'championId': base + i, 'win': team == 200,
                          'item0': 3046, 'item1': 3026, 'item2': 1001, 'item3': 223172, 'item4': 0,
                          'gameEndedInEarlySurrender': remake, **({'perks': page} if perks else {})})
    return {'metadata': {'matchId': f'EUW1_{n}'},
            'info': {'queueId': collect.QUEUE_RANKED, 'gameVersion': f'{patch}.1.1', 'gameDuration': 31 * 60 + 20,
                     'participants': parts, 'teams': []}}


con = collect.init_db(str(DB))
con.execute('DROP TABLE match_sample')      # база, собранная до 01.01
con.commit()
con.close()
con = collect.init_db(str(DB))
for n in range(1000, 1008):
    collect.process_match(con, match(n), 'emerald', 'EMERALD')
collect.process_match(con, match(1008, remake=True), 'emerald', 'EMERALD')
con.commit()
rows = con.execute('SELECT patch, tier_bucket, minutes, win_team, players FROM match_sample').fetchall()
check('каждый четвёртый матч, ремейк — нет', len(rows) == 2, f'строк {len(rows)} из 8 матчей и ремейка')
check('патч, эло, минуты, победитель', rows[0][:4] == ('16.24', 'emerald', 31, 200), rows[0][:4])
ps = match_sample.unpack(rows[0][4])
check('игроки по порядку команд и ролей',
      [(p['team'], p['role'], p['champion']) for p in ps]
      == [(t, r, b + i) for t, b in ((100, 1), (200, 11)) for i, r in enumerate(match_sample.ROLES)])
check('предметы — завершённые, номер больше двух байт выпал', ps[0]['items'] == [3026, 3046], ps[0]['items'])
check('руны по порядку и осколки',
      ps[9]['perks'] == [8008, 9111, 9104, 8014, 8345, 8347] and sorted(ps[9]['shards']) == [5008, 5010, 5011], ps[9])
raw = struct.unpack('<160H', rows[0][4])
check('байты — как их читает проверка на C#', len(rows[0][4]) == 320 and raw[16 * 7] == 13 and raw[7] == 8008)
check('матч без рун пишется с нулями',
      collect.process_match(con, match(1012, perks=False), 'gold', 'GOLD')
      and match_sample.unpack(con.execute("SELECT players FROM match_sample WHERE tier_bucket='gold'").fetchone()[0])[0]['perks'] == [0] * 6)

for patch in ('16.20', '16.21', '16.22', '16.23'):
    collect.process_match(con, match(int(patch[3:]) * 400, patch), 'gold', 'GOLD')
con.commit()
con.close()
prune_db.BUDGET_S = 300
prune_db.main()
con = sqlite3.connect(str(DB))
left = {t: sorted(r[0] for r in con.execute(f'SELECT DISTINCT patch FROM {t}')) for t in ('match_sample', 'drafts')}
check('уборка держит столько же патчей, сколько drafts',
      left['match_sample'] == left['drafts'] == ['16.23', '16.24'], left)
archives = list((TMP / 'archive').glob('1*.db'))
have = [sqlite3.connect(str(a)).execute("SELECT COUNT(*) FROM sqlite_master WHERE name='match_sample'").fetchone()[0]
        for a in archives]
check('в архив не идёт', archives and not any(have), [a.name for a in archives])
check('игрокам не уезжает', 'match_sample' not in publish_data.ENGINE_TABLES)
con.close()

size = sqlite3.connect(str(TMP / 'size.db'))
size.executescript(match_sample.DDL)
blob = bytes(match_sample.PACK.size)
size.executemany('INSERT INTO match_sample VALUES (?, ?, ?, ?, ?)', (('16.24', 'emerald', 31, 200, blob) for _ in range(50000)))
size.commit()
pages = size.execute('PRAGMA page_count').fetchone()[0] * size.execute('PRAGMA page_size').fetchone()[0]
size.close()
check('матч — меньше 400 байт', pages / 50000 < 400, f'{pages / 50000:.0f} байт; патч (700 тыс. в выборке) — {pages / 50000 * 7e5 / 1e6:.0f} МБ')

print()
print('ИТОГ: матчи пишутся целиком' if not failures else f'ИТОГ: провалено — {len(failures)}')
sys.exit(1 if failures else 0)
