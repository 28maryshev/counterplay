#!/usr/bin/env python3
"""Выборка матчей целиком: кто, с какими предметами и рунами и против кого.

Зачем (01.01.2027, владелец о предметах Counterplay AI: «подбираются пока только
по правилам, без проверки на матчах»). Прочие таблицы — суммы: item_wr знает
предмет чемпиона, но не врагов, drafts — врагов, но не предметы. «Предмет против
такого состава» и «руна в долгой игре» из сумм не восстановить, а считать суммы
под каждый такой вопрос — это десятки миллионов строк. Поэтому каждый
SAMPLE_EVERY-й матч пишется целиком, одной короткой строкой, и любой вопрос
задаётся потом.

Строка: патч, эло, минуты, победившая команда и players — 10 игроков подряд
(команда 100, потом 200; в команде — порядок ROLES), у каждого 16 чисел по два
байта: чемпион, 6 завершённых предметов, 6 рун (главная, три своего дерева, две
второго), 3 осколка. Пусто — ноль. Игроков и номера матча в строке нет.

Уборка держит столько же патчей, сколько drafts (prune_db.RAW_TABLES), в архив и
в базу игрокам таблица не идёт.
"""
import struct

ROLES = ('top', 'jungle', 'mid', 'adc', 'support')
SAMPLE_EVERY = 4
ITEMS, PERKS, SHARDS = 6, 6, 3
WIDTH = 1 + ITEMS + PERKS + SHARDS
PACK = struct.Struct(f'<{10 * WIDTH}H')

# Обычная таблица с rowid: уборка удаляет порциями по нему.
DDL = """
    CREATE TABLE IF NOT EXISTS match_sample (
        patch       TEXT,
        tier_bucket TEXT,
        minutes     INTEGER,
        win_team    INTEGER,   -- 100 или 200
        players     BLOB       -- см. match_sample.py
    );
"""


def sampled(match_id: str) -> bool:
    """По номеру матча, а не случайно: повторный разбор решает так же."""
    tail = match_id.rsplit('_', 1)[-1]
    return tail.isdigit() and int(tail) % SAMPLE_EVERY == 0


def _fit(ids, n: int) -> list[int]:
    """Ровно n чисел; что не влезает в два байта — ноль."""
    ids = [i if isinstance(i, int) and 0 <= i <= 0xFFFF else 0 for i in list(ids)[:n]]
    return ids + [0] * (n - len(ids))


def player(champion: int, items, perks, shards) -> list[int]:
    return _fit([champion], 1) + _fit(items, ITEMS) + _fit(perks, PERKS) + _fit(shards, SHARDS)


def unpack(blob: bytes) -> list[dict]:
    """Обратно: десять игроков, пустые места выброшены (у рун порядок важен — как есть)."""
    v, out = PACK.unpack(blob), []
    for i in range(10):
        p = v[i * WIDTH:(i + 1) * WIDTH]
        out.append({'team': 100 if i < 5 else 200, 'role': ROLES[i % 5], 'champion': p[0],
                    'items': [x for x in p[1:1 + ITEMS] if x],
                    'perks': list(p[1 + ITEMS:1 + ITEMS + PERKS]), 'shards': list(p[-SHARDS:])})
    return out


def record(con, match_id, patch, tier_bucket, duration, teams, parse_items, parse_perks) -> bool:
    """Записать матч, если он в выборке и обе команды полные. teams —
    {команда: {роль: участник}} из process_match."""
    if not sampled(match_id) or any(r not in teams.get(t, {}) for t in (100, 200) for r in ROLES):
        return False
    values, win_team = [], None
    for team in (100, 200):
        for role in ROLES:
            p = teams[team][role]
            if p.get('win'):
                win_team = team
            runes = parse_perks(p)
            perks = [int(x) for x in runes[3].replace('|', ',').split(',') if x] if runes else []
            shards = [int(x) for x in runes[4].split(',') if x] if runes else []
            values += player(p['championId'], parse_items(p), perks, shards)
    if win_team is None:
        return False
    con.execute('INSERT INTO match_sample (patch, tier_bucket, minutes, win_team, players) '
                'VALUES (?, ?, ?, ?, ?)', (patch, tier_bucket, duration // 60, win_team, PACK.pack(*values)))
    return True
