# -*- coding: utf-8 -*-
"""
SpellMatchup — сборщик пишет заклинания призывателя против врагов.

Повод (31.12.2026): владелец — «какие суммонерки чаще берут против определённых
чемпионов»; пара хранилась только по своему чемпиону и роли (spell_wr).

Меряет на временной базе с настоящей схемой (collect.init_db) и настоящим
разбором матча (collect.process_match): один ранкед-матч. Ждём:
  1. у каждого игрока — его пара против каждого из пяти врагов;
  2. «на линии»: топ, лес, мид — враг той же роли, бот — оба бот-лейнера;
  3. номера в паре по возрастанию, на какой клавише Флеш — не важно;
  4. без разбивки по эло, победы — у выигравших; второй такой же матч
     прибавляет игры, а не строки;
  5. старая база без таблицы получает её при запуске;
  6. в базу игрокам таблица не уезжает, а уборка старых патчей её видит.
Рабочих баз не трогает, сети не нужно.

    python tests/SpellMatchup/check.py        # 0 — всё хорошо, 1 — нет
"""
import os
import sqlite3
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
TMP = Path(tempfile.mkdtemp(prefix='cp-spellmatchup-'))
os.environ.update(DB_PATH=str(TMP / 'none.db'), CONTROL_DIR=str(TMP / 'control'),
                  GITHUB_TOKEN='test', DISCORD_WEBHOOK='')
sys.path.insert(0, str(ROOT / 'pipeline'))
sys.stdout.reconfigure(encoding='utf-8')
import collect          # noqa: E402
import prune_db         # noqa: E402
import publish_data     # noqa: E402

failures = []
ROLES = ['TOP', 'JUNGLE', 'MIDDLE', 'BOTTOM', 'UTILITY']


def match(n: int) -> dict:
    """Команда 100 — чемпионы 1..5 (выиграла), 200 — 11..15; роли по порядку.
    У первой команды Флеш на D (4,14), у второй на F (12,4)."""
    parts = []
    for team, base, win, d, f in ((100, 1, True, 4, 14), (200, 11, False, 12, 4)):
        for i, pos in enumerate(ROLES):
            parts.append({'teamId': team, 'teamPosition': pos, 'championId': base + i, 'win': win,
                          'summoner1Id': d, 'summoner2Id': f})
    return {'metadata': {'matchId': f'EUW1_{n}'},
            'info': {'queueId': collect.QUEUE_RANKED, 'gameVersion': '16.24.1.1',
                     'gameDuration': 30 * 60, 'participants': parts, 'teams': []}}


def check(what: str, ok: bool, detail: str):
    print(f"  [{'ок' if ok else 'ПЛОХО'}] {what}  — {detail}")
    if not ok:
        failures.append(what)


con = collect.init_db(str(TMP / 'data.db'))
con.execute('DROP TABLE spell_matchup')     # база, собранная до 31.12
con.commit()
con.close()
con = collect.init_db(str(TMP / 'data.db'))
collect.process_match(con, match(1), 'emerald', 'EMERALD')
con.commit()

SQL = "SELECT champion_id, role, vs_champion_id, vs_lane, spells, games, wins FROM spell_matchup"
rows = con.execute(SQL).fetchall()
foes, lane = {}, {}
for c, r, vs, on, sp, g, w in rows:
    foes.setdefault(c, set()).add(vs)
    if on:
        lane.setdefault(c, set()).add(vs)
check("у каждого — пара против всех пяти врагов",
      len(rows) == 50 and foes.get(1) == set(range(11, 16)) and foes.get(14) == set(range(1, 6)),
      f"строк {len(rows)}, топ 1: {foes.get(1)}")
check("на линии: топ, лес, мид — своя роль, бот — оба",
      [lane.get(c) for c in (1, 2, 13, 4, 15)] == [{11}, {12}, {3}, {14, 15}, {4, 5}],
      str(lane))
check("пара по возрастанию номеров",
      {(c < 10, sp) for c, _, _, _, sp, _, _ in rows} == {(True, '4,14'), (False, '4,12')},
      str({sp for *_, sp, _, _ in rows}))
collect.process_match(con, match(2), 'gold', 'GOLD')
con.commit()
again = con.execute(SQL).fetchall()
check("без эло, второй матч прибавил игры, а не строки",
      len(again) == 50 and all(g == 2 and w == (2 if c < 10 else 0) for c, *_, g, w in again),
      f"строк {len(again)}")
check("в базу игрокам не уезжает", 'spell_matchup' not in publish_data.ENGINE_TABLES, "ENGINE_TABLES")
arc = TMP / '16.24.db'
prune_db.write_archive(con, '16.24', arc, troll=False)
n = sqlite3.connect(arc).execute('SELECT COUNT(*) FROM spell_matchup').fetchone()[0]
check("в полный архив патча попадает", n == 50, f"строк {n}")

print()
print("ИТОГ: заклинания против врагов пишутся" if not failures else f"ИТОГ: провалено — {len(failures)}")
sys.exit(1 if failures else 0)
