"""
collect.py — автономный сбор матч-статистики и агрегация в data.db.

Регионы собираются ПАРАЛЛЕЛЬНО (поток на регион). Внутри региона master берётся
до вычерпания, остальные бакеты — кругами с нормой новых матчей на круг
(ROUND_QUOTA: emerald втрое больше gold и silver). Riot считает лимит на пару
(ключ, хост роутинга), поэтому euw1/na1/kr жмутся одновременно и дают кратный
прирост; регионы с общим хостом MATCH-V5 (euw1+eun1 → europe) сами встают в
очередь в лимитере этого хоста и лимит не нарушают.

Когда бакет вычерпан (игроки кончились или просела доля новых матчей) — до конца
прохода регион его пропускает. Ctrl+C — мягкая остановка с сохранением и
подсказкой команды публикации базы на сервер.

Запуск одной командой (ключ спросит сам):
    python pipeline\\collect.py

Порядок сбора по умолчанию: бакеты сверху вниз (master → emerald → gold →
silver), регионы параллельно по приоритету (euw1 → na1 → kr → остальные).
Флаги --key/--tier/--region остаются для ручного управления:
    python collect.py --key RGAPI-xxxx --tier master --region euw1,na1,kr

Матчи и игроки дедуплицируются глобально — повторный запуск только дополняет базу.
Dev-ключ: 100 req / 2 мин — скрипт сам следит за лимитом.
"""

import argparse
import json
import shutil
import sqlite3
import threading
import time
import sys
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path

import requests  # зависимость riotwatcher — для перехвата сетевых обрывов

import match_sample  # выборка матчей целиком: предметы и руны вместе с врагами
import patch_focus  # окно сбора: пока новый патч не готов — только его игры

try:
    from riotwatcher import LolWatcher, ApiError
except ImportError:
    sys.exit('Установи зависимость: pip install riotwatcher')

# ---------- Регион ----------

REGION_LCU   = 'euw1'    # League-V4, Summoner-V4 (платформенный роутинг) — дефолт
REGION_MATCH = 'europe'  # MATCH-V5 (региональный роутинг) — дефолт

# Платформа (League-V4/Summoner-V4) → регион (MATCH-V5).
# Имя слева — то, что подаётся в --region.
# Платформы Riot. Список живой: серверы сливают и переименовывают, а мёртвая
# платформа тихо съедает время — её хост просто не резолвится, и каждый запрос
# уходит в лестницу повторов (см. обработчик сети ниже).
#   ph2 (Филиппины) и th2 (Таиланд) закрыты — игроки переехали на sg2;
#   me1 (Ближний Восток) наоборот появился и раньше не собирался.
PLATFORM_TO_REGIONAL = {
    'euw1': 'europe', 'eun1': 'europe', 'tr1': 'europe', 'ru': 'europe', 'me1': 'europe',
    'na1': 'americas', 'br1': 'americas', 'la1': 'americas', 'la2': 'americas',
    'kr': 'asia', 'jp1': 'asia',
    'oc1': 'sea', 'sg2': 'sea', 'tw2': 'sea', 'vn2': 'sea',
}

# ---------- Бакеты эло ----------
# Бакет — то, по чему база делится для программы. Он набирается из нескольких
# тиров, и число при тире — его доля в очереди игроков бакета: игроки тиров идут
# вперемешку в этой пропорции. До 28.10 дивизионы шли подряд, и до второго тира
# обход почти не доходил: emerald был почти чистым Emerald (Diamond — только на
# LAN/LAS), gold — Gold, silver — Silver, Iron не попадал никогда.

TIER_BUCKETS: dict[str, dict[str, int]] = {
    'silver':  {'SILVER': 2, 'BRONZE': 2, 'IRON': 1},
    'gold':    {'GOLD': 1, 'PLATINUM': 1},
    'emerald': {'EMERALD': 2, 'DIAMOND': 1},
    'master':  {},   # апекс: свои списки лиг без дивизионов (APEX_LEAGUES)
}
DIVISIONS = ('I', 'II', 'III', 'IV')

# Апекс-лиги master-бакета: метод League-V4 → тир, который пишем матчу.
APEX_LEAGUES = (('challenger_by_queue', 'challenger'),
                ('grandmaster_by_queue', 'grandmaster'),
                ('masters_by_queue', 'master'))

# Порядок сбора по умолчанию: бакеты от высшего эло к низшему…
BUCKET_PRIORITY = ['master', 'emerald', 'gold', 'silver']
# …но не каждый до упора. Master (апекс невелик) берётся до вычерпания, а
# остальные идут кругами: за круг бакет даёт не больше стольких новых матчей.
# Пока бакет шёл до вычерпания, на больших серверах emerald не кончался никогда,
# и silver/gold там не собирались вовсе (16.20: ноль на NA, KR, BR, LAN, LAS,
# VN, TR). Emerald остаётся главным — втрое больше каждого из прочих.
ROUND_QUOTA = {'emerald': 3000, 'gold': 1000, 'silver': 1000}
# …а внутри бакета — сначала три больших сервера, затем все остальные.
REGION_PRIORITY = ['euw1', 'na1', 'kr'] + \
    [r for r in PLATFORM_TO_REGIONAL if r not in ('euw1', 'na1', 'kr')]

# teamPosition из MATCH-V5 → наш ключ роли
POSITION_MAP = {
    'TOP':     'top',
    'JUNGLE':  'jungle',
    'MIDDLE':  'mid',
    'BOTTOM':  'adc',
    'UTILITY': 'support',
}

QUEUE_RANKED = 420   # RANKED_SOLO_5x5

# Кросс-ролевые пары для botlane_matchup: ВСЕ сочетания ролей, кроме одинаковых
# (та же роль — это прямой оппонент, он живёт в таблице matchup). По замерам
# чистый сигнал кросс-матчапов (~1.8 пп) сильнее большинства синергий — движок
# использует их для слагаемого «против прочих врагов» вместо кривых same-role
# лукапов (см. RecommendationEngine, W_CROSS).
_ALL_ROLES = ('top', 'jungle', 'mid', 'adc', 'support')
CROSS_ROLES = {r: tuple(x for x in _ALL_ROLES if x != r) for r in _ALL_ROLES}

# Пауза между запросами. Лимит dev-ключа 100 req/2 мин = 50 req/min → теоретич.
# минимум 1.2 с. 1.25 с (~48 req/min) — у потолка, но с запасом на джиттер/429.
# Меняется флагом --delay (опускать ниже 1.2 рискованно: пойдут 429).
RATE_DELAY = 1.25

# Таймаут одного запроса к Riot (секунды). Без него requests ждёт ответа вечно:
# зависший сокет морозил поток региона, а вместе с ним и весь круг — демон стоял
# сутками, не публикуя базу и не прося новый ключ. Оборвавшийся запрос куда
# дешевле: api_call его просто повторит.
REQUEST_TIMEOUT = 30


# ---------- База данных ----------

# Одно соединение на все потоки + лок на доступ. Запись занимает микросекунды
# против 1.25 с ожидания API, так что конкуренции за лок практически нет, а
# SQLite не любит одновременные транзакции из разных потоков.
# RLock (а не Lock): mark_processed вызывается уже изнутри залоченного
# process_match — с обычным локом это был бы дедлок.
DB_LOCK = threading.RLock()


def init_db(path: str) -> sqlite3.Connection:
    # timeout/busy_timeout: раз в сутки по cron приходит prune_db.py, удаляет
    # полтора миллиона строк и делает TRUNCATE-чекпоинт под эксклюзивной
    # блокировкой. Со стандартными пятью секундами сбор просто падал с
    # «database is locked» и перезапускался. Две минуты ожидания — чистка
    # успевает закончиться, и сбор продолжается как ни в чём не бывало.
    con = sqlite3.connect(path, check_same_thread=False, timeout=120)
    con.executescript("""
        PRAGMA journal_mode = WAL;
        PRAGMA busy_timeout = 120000;

        CREATE TABLE IF NOT EXISTS processed_matches (
            match_id TEXT PRIMARY KEY,
            ts       INTEGER          -- когда обработан; по нему чистит prune_db
        );

        -- Базовый винрейт чемпиона на роли
        CREATE TABLE IF NOT EXISTS base_wr (
            champion_id  INTEGER,
            role         TEXT,
            tier_bucket  TEXT,
            patch        TEXT,
            games        INTEGER DEFAULT 0,
            wins         INTEGER DEFAULT 0,
            PRIMARY KEY (champion_id, role, tier_bucket, patch)
        );

        -- Где остановился обход лиг: следующий круг начинаем ОТСЮДА, а не с
        -- первой страницы. Иначе каждый ключ обходит одних и тех же игроков,
        -- чьи матчи уже собраны, и улов падает почти до нуля.
        CREATE TABLE IF NOT EXISTS collect_cursor (
            region     TEXT,
            bucket     TEXT,
            tier       TEXT,
            division   TEXT,
            page       INTEGER,
            updated_at INTEGER,
            PRIMARY KEY (region, bucket)
        );

        -- Недавно обойдённые игроки: их матчлист уже прочитан, повторно трогать
        -- смысла нет — экономим запросы на действительно новых.
        CREATE TABLE IF NOT EXISTS seen_players (
            puuid TEXT PRIMARY KEY,
            ts    INTEGER
        );

        -- Сила по времени игры (с 09.11.2026): игры и победы чемпиона на роли по
        -- длительности матча — bucket 0: до 25 минут, 1: 25–35, 2: дольше 35.
        -- Программа считает из неё, кто силён рано, а кто поздно (вместо меток
        -- aggressive/scale), и «кто сильнее к какой минуте» у обеих команд.
        CREATE TABLE IF NOT EXISTS duration_wr (
            champion_id  INTEGER,
            role         TEXT,
            tier_bucket  TEXT,
            patch        TEXT,
            bucket       INTEGER,
            games        INTEGER DEFAULT 0,
            wins         INTEGER DEFAULT 0,
            PRIMARY KEY (champion_id, role, tier_bucket, patch, bucket)
        );

        -- Баланс урона по чемпиону: сумма урона ПО ЧЕМПИОНАМ, разбитая по типам.
        -- Даёт реальные доли физ/маг/чистого вместо оценок «на глаз».
        CREATE TABLE IF NOT EXISTS champion_damage (
            champion_id  INTEGER,
            role         TEXT,
            tier_bucket  TEXT,
            patch        TEXT,
            games        INTEGER DEFAULT 0,
            phys         INTEGER DEFAULT 0,
            magic        INTEGER DEFAULT 0,
            trued        INTEGER DEFAULT 0,
            PRIMARY KEY (champion_id, role, tier_bucket, patch)
        );

        -- Противостояние на линии (один и тот же role у обоих).
        -- Линия (с 14.11.2026, см. LANE_COLS и lane_of): lane_games — игр, где
        -- у обоих есть флаги исхода линии из challenges; lane_won / lane_lost —
        -- выиграл / проиграл линию с явным перевесом (laningPhaseGoldExpAdvantage,
        -- у соперников взаимоисключающий); cs10_diff — сумма «мои миньоны к 10-й
        -- минус его» (у лесников — лесные). Ремейки не пишутся.
        CREATE TABLE IF NOT EXISTS matchup (
            champion_id    INTEGER,
            role           TEXT,
            vs_champion_id INTEGER,
            tier_bucket    TEXT,
            patch          TEXT,
            games          INTEGER DEFAULT 0,
            wins           INTEGER DEFAULT 0,
            lane_games     INTEGER DEFAULT 0,
            lane_won       INTEGER DEFAULT 0,
            lane_lost      INTEGER DEFAULT 0,
            cs10_diff      INTEGER DEFAULT 0,
            PRIMARY KEY (champion_id, role, vs_champion_id, tier_bucket, patch)
        );

        -- Синергия с союзником другой роли
        CREATE TABLE IF NOT EXISTS synergy (
            champion_id INTEGER,
            role        TEXT,
            ally_id     INTEGER,
            ally_role   TEXT,
            tier_bucket TEXT,
            patch       TEXT,
            games       INTEGER DEFAULT 0,
            wins        INTEGER DEFAULT 0,
            PRIMARY KEY (champion_id, role, ally_id, ally_role, tier_bucket, patch)
        );

        -- Кросс-ролевой матчап: (champion_id на role) против (vs_champion_id на vs_role).
        -- Изначально бот 2v2 (адк↔саппорт); теперь также джангл↔линии (jungle vs
        -- top/mid/adc/support и обратно) — кросс-лейн влияние по исследованиям значимо.
        CREATE TABLE IF NOT EXISTS botlane_matchup (
            champion_id    INTEGER,
            role           TEXT,
            vs_champion_id INTEGER,
            vs_role        TEXT,
            tier_bucket    TEXT,
            patch          TEXT,
            games          INTEGER DEFAULT 0,
            wins           INTEGER DEFAULT 0,
            PRIMARY KEY (champion_id, role, vs_champion_id, vs_role, tier_bucket, patch)
        );

        -- Полные драфты матчей: сырьё для калибровки весов движка (calibrate.py).
        -- slots: JSON-массив из 10 объектов {t: teamId, r: role, c: championId}.
        CREATE TABLE IF NOT EXISTS drafts (
            match_id    TEXT PRIMARY KEY,
            tier_bucket TEXT,
            patch       TEXT,
            win_team    INTEGER,   -- teamId победителя (100/200)
            slots       TEXT
        );

        -- Баны чемпионов (для presence в тир-листе: пик-рейт + бан-рейт).
        -- Считаем по матчу, не по роли — банят чемпиона, а не чемпиона-на-роли.
        CREATE TABLE IF NOT EXISTS champion_bans (
            champion_id INTEGER,
            tier_bucket TEXT,
            patch       TEXT,
            bans        INTEGER DEFAULT 0,
            PRIMARY KEY (champion_id, tier_bucket, patch)
        );

        -- ── Руны ────────────────────────────────────────────────────────────
        -- Кейстоун (главная руна) — самая плотная выборка, по ней и выбираем.
        CREATE TABLE IF NOT EXISTS keystone_wr (
            champion_id INTEGER,
            role        TEXT,
            keystone    INTEGER,
            tier_bucket TEXT,
            patch       TEXT,
            games       INTEGER DEFAULT 0,
            wins        INTEGER DEFAULT 0,
            PRIMARY KEY (champion_id, role, keystone, tier_bucket, patch)
        );

        -- Полная страница рун: перки (4 основных + 2 вторичных) и 3 осколка.
        -- Ключ длинный, выборки реже — берём самую популярную/лучшую в рамках
        -- выбранного кейстоуна.
        CREATE TABLE IF NOT EXISTS rune_page (
            champion_id   INTEGER,
            role          TEXT,
            keystone      INTEGER,
            primary_style INTEGER,
            sub_style     INTEGER,
            perks         TEXT,     -- "8112,8126,8138,8135|8304,8347" (осн.|вторич.)
            shards        TEXT,     -- "5008,5008,5001"
            tier_bucket   TEXT,
            patch         TEXT,
            games         INTEGER DEFAULT 0,
            wins          INTEGER DEFAULT 0,
            PRIMARY KEY (champion_id, role, keystone, primary_style, sub_style, perks, shards, tier_bucket, patch)
        );

        -- Кейстоун ПРОТИВ конкретного оппонента на линии. Выборка тонкая —
        -- в движке смешивается с базовой (темпер по объёму), а не заменяет её.
        CREATE TABLE IF NOT EXISTS keystone_matchup (
            champion_id    INTEGER,
            role           TEXT,
            vs_champion_id INTEGER,
            keystone       INTEGER,
            tier_bucket    TEXT,
            patch          TEXT,
            games          INTEGER DEFAULT 0,
            wins           INTEGER DEFAULT 0,
            PRIMARY KEY (champion_id, role, vs_champion_id, keystone, tier_bucket, patch)
        );

        -- Руна ПРОТИВ соперника на линии (с 19.11; кейстоун — с 20.11). Подбор
        -- рун в программе выбирает мелкие руны правилами по гайдам («против
        -- наскока — Костяная броня»); эта таблица — чтобы проверить их цифрами.
        -- Кейстоун против второго бот-лейнера отсюда же берёт выгрузка рун
        -- (vsDuo): keystone_matchup — только против оппонента той же роли. Соперник
        -- на топе, в лесу и миде — оппонент той же роли, на боте — оба вражеских
        -- бот-лейнера (линия два на два: Леона рядом с Кейтлин). Без разбивки по
        -- эло: выгрузка рун всё равно суммирует все, а так строк вчетверо меньше.
        CREATE TABLE IF NOT EXISTS rune_matchup (
            champion_id    INTEGER,
            role           TEXT,
            vs_champion_id INTEGER,
            vs_role        TEXT,
            perk           INTEGER,  -- кейстоун, руна основного дерева или вторичного
            patch          TEXT,
            games          INTEGER DEFAULT 0,
            wins           INTEGER DEFAULT 0,
            PRIMARY KEY (champion_id, role, vs_champion_id, vs_role, perk, patch)
        );

        -- ── Предметы ────────────────────────────────────────────────────────
        -- Винрейт отдельного предмета (плотно) — для «какой предмет собирать».
        CREATE TABLE IF NOT EXISTS item_wr (
            champion_id INTEGER,
            role        TEXT,
            item_id     INTEGER,
            tier_bucket TEXT,
            patch       TEXT,
            games       INTEGER DEFAULT 0,
            wins        INTEGER DEFAULT 0,
            PRIMARY KEY (champion_id, role, item_id, tier_bucket, patch)
        );

        -- Итоговый набор предметов (без расходников/тринкета), отсортированный.
        -- Порядка покупки в MATCH-V5 нет — он только в Timeline API.
        CREATE TABLE IF NOT EXISTS item_build (
            champion_id INTEGER,
            role        TEXT,
            items       TEXT,      -- "3078,3053,3742" (id по возрастанию)
            tier_bucket TEXT,
            patch       TEXT,
            games       INTEGER DEFAULT 0,
            wins        INTEGER DEFAULT 0,
            PRIMARY KEY (champion_id, role, items, tier_bucket, patch)
        );

        -- Заклинания призывателя (пара, отсортированная).
        CREATE TABLE IF NOT EXISTS spell_wr (
            champion_id INTEGER,
            role        TEXT,
            spells      TEXT,      -- "4,14"
            tier_bucket TEXT,
            patch       TEXT,
            games       INTEGER DEFAULT 0,
            wins        INTEGER DEFAULT 0,
            PRIMARY KEY (champion_id, role, spells, tier_bucket, patch)
        );

        -- Та же пара ПРОТИВ врагов (с 31.12.2026). Владелец: «какие суммонерки
        -- чаще берут против определённых чемпионов» — по ней программа подберёт
        -- пару под состав врага. Строка на каждого из пяти врагов: Очищение и
        -- Изнурение берут не только из-за своей линии. Вместо роли врага — стоит
        -- ли он на линии игрока (vs_lane; на боте — оба вражеских бот-лейнера), и
        -- без эло: ~1,1 млн строк на патч (~70 МБ) вместо 1,6 млн с ролями.
        CREATE TABLE IF NOT EXISTS spell_matchup (
            champion_id    INTEGER,
            role           TEXT,
            vs_champion_id INTEGER,
            vs_lane        INTEGER,   -- 1 — на линии игрока, 0 — нет
            spells         TEXT,      -- "4,14", как в spell_wr
            patch          TEXT,
            games          INTEGER DEFAULT 0,
            wins           INTEGER DEFAULT 0,
            PRIMARY KEY (champion_id, role, vs_champion_id, vs_lane, spells, patch)
        );
    """)

    con.executescript(match_sample.DDL)

    # Досоздание колонок в уже существующих базах: CREATE TABLE IF NOT EXISTS
    # трогает только новые файлы, а боевая база живёт с прошлых версий. Колонку
    # ts (когда матч обработан) читает уборка prune_db — по ней она отличает
    # записи, вышедшие из окна сбора, от свежих.
    cols = [c[1] for c in con.execute('PRAGMA table_info(processed_matches)')]
    if 'ts' not in cols:
        con.execute('ALTER TABLE processed_matches ADD COLUMN ts INTEGER')
        con.execute('CREATE INDEX IF NOT EXISTS idx_pm_ts ON processed_matches(ts)')
        con.execute("UPDATE processed_matches SET ts = strftime('%s','now') WHERE ts IS NULL")
        print('[схема] добавил processed_matches.ts', flush=True)

    # Линия в паре (14.11.2026): колонки matchup. ALTER ADD COLUMN в SQLite
    # меняет только схему — на гигабайтной таблице мгновенно; старые строки
    # читаются с нулями по умолчанию.
    cols = [c[1] for c in con.execute('PRAGMA table_info(matchup)')]
    for c in LANE_COLS:
        if c not in cols:
            con.execute(f'ALTER TABLE matchup ADD COLUMN {c} INTEGER DEFAULT 0')
            print(f'[схема] добавил matchup.{c}', flush=True)

    # Курсор обхода с 28.10 — на тир, а не на бакет. Строка бакета, уже
    # стоявшая на втором его тире (emerald → DIAMOND), переезжает на этот тир.
    con.execute('UPDATE OR IGNORE collect_cursor SET bucket = lower(tier) '
                'WHERE bucket <> lower(tier)')
    # Начало каждого патча по играм (15.12.2026) — для окна сбора, patch_focus.
    con.execute(patch_focus.SCHEMA)
    con.commit()

    # Разрез по серверу и тиру появился 28.10. Создание и заполнение из drafts —
    # одной транзакцией: оборвись запуск посередине, следующий начнёт заново, а
    # не примет пустую таблицу за готовую. Сбор начинается только после этого,
    # так что ни один матч не попадёт в таблицу дважды.
    if not con.execute("SELECT 1 FROM sqlite_master WHERE type='table' "
                       "AND name='region_wr'").fetchone():
        print('[схема] создаю region_wr/region_bans, переношу drafts…', flush=True)
        con.execute('BEGIN')
        for sql in REGION_TABLES:
            con.execute(sql)
        n = _backfill_region_wr(con)
        con.commit()
        print(f'[схема] region_wr: перенесено матчей из drafts — {n}', flush=True)
    return con


# Винрейт и баны по серверу и тиру — для тир-листа сайта с выбором сервера и
# тира. region — платформа из match_id ('euw1'); tier — тир игрока, через
# которого найден матч ('emerald', 'grandmaster'…). '' — матч собран до 28.10,
# когда тир не записывался: такие строки годятся только для разреза по бакету.
REGION_TABLES = (
    """CREATE TABLE region_wr (
            champion_id INTEGER,
            role        TEXT,
            region      TEXT,
            tier_bucket TEXT,
            tier        TEXT,
            patch       TEXT,
            games       INTEGER DEFAULT 0,
            wins        INTEGER DEFAULT 0,
            PRIMARY KEY (champion_id, role, region, tier_bucket, tier, patch)
        )""",
    """CREATE TABLE region_bans (
            champion_id INTEGER,
            region      TEXT,
            tier_bucket TEXT,
            tier        TEXT,
            patch       TEXT,
            bans        INTEGER DEFAULT 0,
            PRIMARY KEY (champion_id, region, tier_bucket, tier, patch)
        )""",
)


def _backfill_region_wr(con: sqlite3.Connection) -> int:
    """region_wr по матчам, собранным до появления таблицы: в drafts у каждого
    матча есть сервер (префикс match_id), бакет и все десять слотов. Тира там
    нет (tier=''), банов нет вовсе — region_bans копится только с новых матчей."""
    acc: dict[tuple, list[int]] = {}
    n = 0
    for mid, bucket, patch, win_team, slots in con.execute(
            'SELECT match_id, tier_bucket, patch, win_team, slots FROM drafts'):
        region = mid.split('_', 1)[0].lower()
        for s in json.loads(slots):
            a = acc.setdefault((s['c'], s['r'], region, bucket, patch), [0, 0])
            a[0] += 1
            a[1] += s['t'] == win_team
        n += 1
    con.executemany(
        """INSERT INTO region_wr (champion_id, role, region, tier_bucket, tier, patch, games, wins)
           VALUES (?, ?, ?, ?, '', ?, ?, ?)""",
        [(*k, g, w) for k, (g, w) in acc.items()])
    return n


def is_processed(con: sqlite3.Connection, match_id: str) -> bool:
    with DB_LOCK:
        return con.execute(
            'SELECT 1 FROM processed_matches WHERE match_id = ?', (match_id,)
        ).fetchone() is not None


def mark_processed(con: sqlite3.Connection, match_id: str) -> bool:
    """True — отметка новая (её и считает счётчик круга, _live)."""
    # ts нужен уборке (prune_db): по нему видно, что матч уже вне окна сбора.
    return con.execute("INSERT OR IGNORE INTO processed_matches (match_id, ts) "
                       "VALUES (?, strftime('%s','now'))", (match_id,)).rowcount == 1


# Колонки линии в matchup (с 14.11.2026). Их же publish_data пока не кладёт в
# базу программы (UNPUBLISHED): программа их не читает, а файл вырос бы зря.
LANE_COLS = ('lane_games', 'lane_won', 'lane_lost', 'cs10_diff')


def lane_of(p: dict, opp: dict, role: str):
    """Исход линии игрока p против соперника opp той же роли — из challenges.

    (won, lost, cs10_diff) или None, если у кого-то из двоих нет флага.
    Флаг laningPhaseGoldExpAdvantage — «выиграл линию с явным перевесом по
    золоту и опыту»; у соперников он взаимоисключающий (замер 14.11 на 590
    парах: ни разу не оба), явный победитель — примерно в четверти линий.
    Разница CS к 10-й: у лесников — лесные лагеря, у остальных — миньоны.
    """
    a, b = p.get('challenges') or {}, opp.get('challenges') or {}
    fa, fb = a.get('laningPhaseGoldExpAdvantage'), b.get('laningPhaseGoldExpAdvantage')
    if fa is None or fb is None:
        return None
    key = 'jungleCsBefore10Minutes' if role == 'jungle' else 'laneMinionsFirst10Minutes'
    cs = round((a.get(key) or 0) - (b.get(key) or 0))
    return int(bool(fa) and not fb), int(bool(fb) and not fa), cs


def upsert(con: sqlite3.Connection, table: str, key_cols: list, key_vals: list, win: bool):
    """Универсальный upsert: games+1, wins+int(win)."""
    placeholders = ', '.join('?' for _ in key_cols)
    cols = ', '.join(key_cols)
    conflict = ', '.join(key_cols)
    con.execute(
        f"""INSERT INTO {table} ({cols}, games, wins)
            VALUES ({placeholders}, 1, ?)
            ON CONFLICT ({conflict})
            DO UPDATE SET games = games + 1, wins = wins + ?""",
        key_vals + [int(win), int(win)]
    )


# ---------- Обработка одного матча ----------

def patch_of(game_version: str) -> str:
    """'14.10.428.5571' → '14.10'"""
    parts = game_version.split('.')
    return f'{parts[0]}.{parts[1]}' if len(parts) >= 2 else game_version


# Завершённые предметы (легендарки + ботинки). Заполняется из Data Dragon при
# старте: в инвентаре в конце матча полно КОМПОНЕНТОВ (рубин, кольчуга, плащ) —
# если считать их частью билда, ключи развалятся на мусорные комбинации.
COMPLETED_ITEMS: set[int] = set()


def load_completed_items() -> set[int]:
    """Из item.json Data Dragon: предметы, которые ни во что не собираются
    (вершина дерева), покупаемые и дорогие — плюс улучшенные ботинки."""
    try:
        v = requests.get('https://ddragon.leagueoflegends.com/api/versions.json', timeout=20).json()[0]
        data = requests.get(
            f'https://ddragon.leagueoflegends.com/cdn/{v}/data/en_US/item.json', timeout=30
        ).json()['data']
    except Exception as e:
        print(f'[!] Data Dragon недоступен ({e}) — предметы собираться не будут', flush=True)
        return set()

    done = set()
    for sid, it in data.items():
        gold = it.get('gold') or {}
        if not gold.get('purchasable'):
            continue
        maps = it.get('maps') or {}
        if not maps.get('11', True):
            continue                       # не Ущелье призывателей
        total = gold.get('total', 0)
        tags  = it.get('tags') or []

        # Ботинки — часть билда, даже если улучшаются дальше (со времён т3-ботинок
        # у ботинок 2-го уровня есть into, и общее правило «есть into = компонент»
        # их ошибочно выбрасывало). Базовые Boots (300 g) отсекаем порогом.
        if 'Boots' in tags and total >= 900:
            done.add(int(sid))
            continue

        if it.get('into'):
            continue                       # компонент (собирается во что-то)
        if total >= 1500:
            done.add(int(sid))             # легендарка

    print(f'Data Dragon {v}: завершённых предметов — {len(done)}')
    return done


def minor_perks(perks_str: str) -> list[int]:
    """«8008,9111,9104,8014|8473,8242» → мелкие руны: основного дерева без
    кейстоуна и обе вторичного."""
    main, _, secondary = perks_str.partition('|')
    out = [int(x) for x in main.split(',')[1:] if x]
    out += [int(x) for x in secondary.split(',') if x]
    return out


def lane_foes(enemy: dict, role: str) -> list[tuple[str, dict]]:
    """Кто бьёт игрока на линии: та же роль, а на боте — оба вражеских
    бот-лейнера (стрелок и саппорт стоят вместе всю линию)."""
    roles = ('adc', 'support') if role in ('adc', 'support') else (role,)
    return [(r, enemy[r]) for r in roles if r in enemy]


def parse_perks(p: dict):
    """Из participant.perks → (keystone, primary_style, sub_style, perks, shards).
    None, если структура неожиданная (старые/битые матчи)."""
    perks = p.get('perks') or {}
    styles = perks.get('styles') or []
    if len(styles) < 2:
        return None

    primary = next((s for s in styles if s.get('description') == 'primaryStyle'), styles[0])
    sub     = next((s for s in styles if s.get('description') == 'subStyle'),     styles[1])

    prim_sel = [sel.get('perk') for sel in (primary.get('selections') or [])]
    sub_sel  = [sel.get('perk') for sel in (sub.get('selections') or [])]
    if len(prim_sel) < 4 or len(sub_sel) < 2 or not all(prim_sel[:4]) or not all(sub_sel[:2]):
        return None

    stat = perks.get('statPerks') or {}
    shards = [stat.get('offense'), stat.get('flex'), stat.get('defense')]
    if not all(shards):
        return None

    keystone = prim_sel[0]
    perks_str  = ','.join(str(x) for x in prim_sel[:4]) + '|' + ','.join(str(x) for x in sub_sel[:2])
    shards_str = ','.join(str(x) for x in shards)
    return keystone, primary.get('style'), sub.get('style'), perks_str, shards_str


def parse_items(p: dict) -> list[int]:
    """Только ЗАВЕРШЁННЫЕ предметы из инвентаря, по возрастанию id.
    Компоненты, расходники и тринкеты отбрасываются (см. COMPLETED_ITEMS)."""
    ids = [p.get(f'item{i}') for i in range(7)]
    return sorted({i for i in ids if i and i in COMPLETED_ITEMS})


def process_match(con: sqlite3.Connection, match: dict, tier_bucket: str, tier: str = '') -> bool:
    """tier — тир игрока, через которого найден матч (идёт только в region_*).
    True — матч записан и отмечен разобранным впервые."""
    info  = match.get('info', {})
    patch = patch_of(info.get('gameVersion', '0.0'))
    region = match['metadata']['matchId'].split('_', 1)[0].lower()

    if info.get('queueId') != QUEUE_RANKED:
        return False  # пропускаем не-ранкед

    participants = info.get('participants', [])

    # Строим карту: teamId → {role → participant}
    teams: dict[int, dict[str, dict]] = {}
    for p in participants:
        pos = POSITION_MAP.get(p.get('teamPosition', ''))
        if not pos:
            continue
        teams.setdefault(p['teamId'], {})[pos] = p

    team_ids = list(teams.keys())
    if len(team_ids) != 2:
        return False

    patch_focus.record(con, patch, info.get('gameCreation'))

    # Баны команд → presence в тир-листе. championId = -1, если бан не сделан.
    for team in info.get('teams', []):
        for b in team.get('bans', []):
            bc = b.get('championId', 0)
            if bc and bc > 0:
                con.execute(
                    """INSERT INTO champion_bans (champion_id, tier_bucket, patch, bans)
                       VALUES (?, ?, ?, 1)
                       ON CONFLICT (champion_id, tier_bucket, patch)
                       DO UPDATE SET bans = bans + 1""",
                    (bc, tier_bucket, patch))
                con.execute(
                    """INSERT INTO region_bans (champion_id, region, tier_bucket, tier, patch, bans)
                       VALUES (?, ?, ?, ?, ?, 1)
                       ON CONFLICT (champion_id, region, tier_bucket, tier, patch)
                       DO UPDATE SET bans = bans + 1""",
                    (bc, region, tier_bucket, tier, patch))

    t1, t2 = team_ids[0], team_ids[1]

    # Отрезок длительности для duration_wr. gameDuration в MATCH-V5 — секунды
    # (с 11.20). Ремейки (досрочная сдача) про силу по времени ничего не говорят.
    duration = info.get('gameDuration', 0) or 0
    remake = any(p.get('gameEndedInEarlySurrender') for p in participants)
    dur_bucket = None if remake or duration <= 0 else 0 if duration < 25 * 60 else 1 if duration < 35 * 60 else 2
    lane_slot = {}   # (teamId, роль) → исход линии для слотов драфта (см. lane_of)

    for side_a, side_b in ((t1, t2), (t2, t1)):
        for role, p in teams[side_a].items():
            champ = p['championId']
            win   = p['win']

            # base WR
            upsert(con, 'base_wr',
                   ['champion_id', 'role', 'tier_bucket', 'patch'],
                   [champ, role, tier_bucket, patch], win)
            upsert(con, 'region_wr',
                   ['champion_id', 'role', 'region', 'tier_bucket', 'tier', 'patch'],
                   [champ, role, region, tier_bucket, tier, patch], win)
            if dur_bucket is not None:
                upsert(con, 'duration_wr',
                       ['champion_id', 'role', 'tier_bucket', 'patch', 'bucket'],
                       [champ, role, tier_bucket, patch, dur_bucket], win)

            # Баланс урона: суммы урона ПО ЧЕМПИОНАМ по типам (физ/маг/чистый).
            ph = p.get('physicalDamageDealtToChampions', 0) or 0
            mg = p.get('magicDamageDealtToChampions', 0) or 0
            tr = p.get('trueDamageDealtToChampions', 0) or 0
            if ph + mg + tr > 0:
                con.execute(
                    """INSERT INTO champion_damage
                           (champion_id, role, tier_bucket, patch, games, phys, magic, trued)
                       VALUES (?, ?, ?, ?, 1, ?, ?, ?)
                       ON CONFLICT (champion_id, role, tier_bucket, patch)
                       DO UPDATE SET games = games + 1,
                                     phys  = phys  + ?,
                                     magic = magic + ?,
                                     trued = trued + ?""",
                    (champ, role, tier_bucket, patch, ph, mg, tr, ph, mg, tr))

            # matchup — против оппонента той же роли, с исходом линии (lane_of)
            opp = teams[side_b].get(role)
            if opp:
                lane = None if remake else lane_of(p, opp, role)
                lw, ll, cs = lane or (0, 0, 0)
                lg = 1 if lane else 0
                con.execute(
                    """INSERT INTO matchup (champion_id, role, vs_champion_id, tier_bucket, patch,
                                            games, wins, lane_games, lane_won, lane_lost, cs10_diff)
                       VALUES (?, ?, ?, ?, ?, 1, ?, ?, ?, ?, ?)
                       ON CONFLICT (champion_id, role, vs_champion_id, tier_bucket, patch)
                       DO UPDATE SET games = games + 1, wins = wins + ?,
                                     lane_games = lane_games + ?, lane_won = lane_won + ?,
                                     lane_lost = lane_lost + ?, cs10_diff = cs10_diff + ?""",
                    (champ, role, opp['championId'], tier_bucket, patch,
                     int(win), lg, lw, ll, cs, int(win), lg, lw, ll, cs))
                if lane:
                    lane_slot[(p['teamId'], role)] = lw - ll

            # synergy — с каждым союзником другой роли
            for ally_role, ally in teams[side_a].items():
                if ally_role != role:
                    upsert(con, 'synergy',
                           ['champion_id', 'role', 'ally_id', 'ally_role', 'tier_bucket', 'patch'],
                           [champ, role, ally['championId'], ally_role, tier_bucket, patch], win)

            # Кросс-ролевые матчапы: все пары «моя роль ↔ чужая роль» врага.
            # Бот 2v2 и джангл↔линии — самые сильные, но и остальные пары несут
            # сигнал (замер: ~1.8 пп). Пишем в общую таблицу botlane_matchup.
            cross_roles = CROSS_ROLES.get(role, ())
            for cross_role in cross_roles:
                cross_opp = teams[side_b].get(cross_role)
                if cross_opp:
                    upsert(con, 'botlane_matchup',
                           ['champion_id', 'role', 'vs_champion_id', 'vs_role', 'tier_bucket', 'patch'],
                           [champ, role, cross_opp['championId'], cross_role, tier_bucket, patch], win)

            # ── Руны ────────────────────────────────────────────────────────
            runes = parse_perks(p)
            if runes:
                keystone, prim_style, sub_style, perks_str, shards_str = runes

                upsert(con, 'keystone_wr',
                       ['champion_id', 'role', 'keystone', 'tier_bucket', 'patch'],
                       [champ, role, keystone, tier_bucket, patch], win)

                upsert(con, 'rune_page',
                       ['champion_id', 'role', 'keystone', 'primary_style', 'sub_style',
                        'perks', 'shards', 'tier_bucket', 'patch'],
                       [champ, role, keystone, prim_style, sub_style,
                        perks_str, shards_str, tier_bucket, patch], win)

                # Кейстоун против прямого оппонента — поправка на матчап.
                if opp:
                    upsert(con, 'keystone_matchup',
                           ['champion_id', 'role', 'vs_champion_id', 'keystone', 'tier_bucket', 'patch'],
                           [champ, role, opp['championId'], keystone, tier_bucket, patch], win)

                # Руны против соперников на линии (см. rune_matchup). Кейстоун
                # тоже: на боте против второго бот-лейнера его больше нигде нет.
                for foe_role, foe in lane_foes(teams[side_b], role):
                    for perk in [keystone, *minor_perks(perks_str)]:
                        upsert(con, 'rune_matchup',
                               ['champion_id', 'role', 'vs_champion_id', 'vs_role', 'perk', 'patch'],
                               [champ, role, foe['championId'], foe_role, perk, patch], win)

            # ── Предметы ────────────────────────────────────────────────────
            items = parse_items(p)
            if items:
                for item_id in items:
                    upsert(con, 'item_wr',
                           ['champion_id', 'role', 'item_id', 'tier_bucket', 'patch'],
                           [champ, role, item_id, tier_bucket, patch], win)
                upsert(con, 'item_build',
                       ['champion_id', 'role', 'items', 'tier_bucket', 'patch'],
                       [champ, role, ','.join(str(i) for i in items), tier_bucket, patch], win)

            # ── Заклинания призывателя ──────────────────────────────────────
            s1, s2 = p.get('summoner1Id'), p.get('summoner2Id')
            if s1 and s2:
                spells = ','.join(str(x) for x in sorted((s1, s2)))
                upsert(con, 'spell_wr',
                       ['champion_id', 'role', 'spells', 'tier_bucket', 'patch'],
                       [champ, role, spells, tier_bucket, patch], win)

                lane = {r for r, _ in lane_foes(teams[side_b], role)}
                for foe_role, foe in teams[side_b].items():
                    upsert(con, 'spell_matchup',
                           ['champion_id', 'role', 'vs_champion_id', 'vs_lane', 'spells', 'patch'],
                           [champ, role, foe['championId'], int(foe_role in lane), spells, patch], win)

    # Полный драфт — сырьё для калибровки весов (calibrate.py).
    win_team = next((p['teamId'] for p in participants if p.get('win')), None)
    if win_team is not None:
        # l — исход линии (1 выиграл, −1 проиграл, 0 ровно; нет флагов — нет
        # ключа): калибровка вычитает сам матч из агрегатов линии (leave-one-out).
        slots = [{'t': tid, 'r': r, 'c': p['championId'],
                  **({'l': lane_slot[(tid, r)]} if (tid, r) in lane_slot else {})}
                 for tid, roles in teams.items() for r, p in roles.items()]
        con.execute(
            "INSERT OR IGNORE INTO drafts (match_id, tier_bucket, patch, win_team, slots) "
            "VALUES (?, ?, ?, ?, ?)",
            (match['metadata']['matchId'], tier_bucket, patch, win_team, json.dumps(slots)))

    # Ремейк ничего не говорит ни о предметах, ни о рунах.
    if dur_bucket is not None:
        match_sample.record(con, match['metadata']['matchId'], patch, tier_bucket, duration,
                            teams, parse_items, parse_perks)

    return mark_processed(con, match['metadata']['matchId'])


# ---------- API-вызов с retry ----------

class DiskLow(RuntimeError):
    """Места на диске впритык — сбор надо остановить, пока он не забил его совсем.

    Порог не фиксированный: публикация базы делает её ПОЛНУЮ копию (sqlite
    backup во временный файл), поэтому свободного места всегда должно хватать
    минимум на ещё одну базу. Иначе получим худший исход: диск забит, собранное
    не опубликовать, а SQLite рискует поймать обрыв записи.
    """

    def __init__(self, free_mb: float, need_mb: float):
        self.free_mb = round(free_mb)
        self.need_mb = round(need_mb)
        self.collected = 0
        super().__init__(f'Мало места: свободно {self.free_mb} МБ, нужно ≥ {self.need_mb} МБ')


# Минимум свободного места, МБ. 0 = проверка выключена (по умолчанию для CLI на
# своей машине, где диска вдоволь). Сервис на сервере выставляет своё значение.
MIN_FREE_MB = 0
_db_file = ''          # путь к базе; ставит run_continuous — для check_disk


def check_disk():
    """Бросает DiskLow, если места мало. Запас считаем от текущего веса базы:
    он растёт вместе с ней, поэтому порог не устаревает."""
    if MIN_FREE_MB <= 0 or not _db_file:
        return
    p = Path(_db_file)
    try:
        free = shutil.disk_usage(p.parent).free / 1e6
        db = p.stat().st_size / 1e6 if p.exists() else 0
    except OSError:
        return  # не смогли узнать — не мешаем сбору
    need = max(MIN_FREE_MB, db * 1.5)   # ×1.5: копия базы при публикации + запас
    if free < need:
        raise DiskLow(free, need)


# Ночной бэкап на несколько минут занимает место полным снимком базы и его
# архивом, а потом отдаёт обратно. С 29.12.2026 база выросла настолько, что в эти
# минуты свободного меньше порога check_disk, и сбор каждую ночь останавливался
# по DiskLow: лишняя публикация, уборка и круг с начала. Пока бэкап жив, нехватку
# места пережидаем на месте; остановка — только если бэкапа нет.
#
# Жив ли он, говорит отметка (ops/backup-collector.sh): внутри — unix-время
# начала, время изменения файла обновляется каждые 30 секунд. Упавший бэкап
# перестаёт её обновлять, зависший упирается в BACKUP_MAX_SEC — вечно паузу не
# держит ни тот ни другой.
BACKUP_MARK = ''           # путь к отметке; ставит сервис. Пусто — пауз нет
BACKUP_PULSE_SEC = 180     # отметку не обновляли дольше — бэкап умер
BACKUP_MAX_SEC = 7200      # дольше бэкап не идёт (худший за декабрь — 1 ч 48 мин)
PAUSE_POLL = 5             # секунд между проверками места на паузе
on_pause = None            # сервис: on_pause(DiskLow) — встали, on_pause(None) — пошли

_stop = threading.Event()  # «стоп» текущего круга: ставит run_continuous
_paused = 0                # сколько потоков-регионов ждут места
_pause_lock = threading.Lock()


def backup_running() -> bool:
    """Идёт ли сейчас бэкап — живой и не зависший."""
    if not BACKUP_MARK:
        return False
    try:
        mark = Path(BACKUP_MARK)
        pulse = mark.stat().st_mtime
        started = int(mark.read_text(encoding='utf-8'))
    except (OSError, ValueError):
        return False
    now = time.time()
    return now - pulse < BACKUP_PULSE_SEC and now - started < BACKUP_MAX_SEC


def _pause_changed(delta: int, low: DiskLow | None):
    """Встал или пошёл один поток. Сервису говорим о первом вставшем и о
    последнем ушедшем: потоков пятнадцать, а пауза одна."""
    global _paused
    with _pause_lock:
        _paused += delta
        if on_pause and _paused == (1 if delta > 0 else 0):
            try:
                on_pause(low)
            except Exception as e:
                print(f'[пауза] статус не обновился: {e}', flush=True)


def wait_disk():
    """check_disk для круга сбора: нехватку места, которую создал идущий бэкап,
    пережидает; любую другую бросает как есть (DiskLow)."""
    paused = False
    try:
        while True:
            # Бэкап спрашиваем ДО места: он сначала освобождает диск, потом
            # снимает отметку. В обратном порядке его конец между двумя
            # проверками выглядел бы настоящей нехваткой.
            backup = backup_running()
            try:
                check_disk()
                return
            except DiskLow as e:
                if not backup or _stop.is_set():
                    raise
                if not paused:
                    paused = True
                    _pause_changed(+1, e)
            _stop.wait(PAUSE_POLL)
    finally:
        if paused:
            _pause_changed(-1, None)


class KeyExpired(RuntimeError):
    """Dev-ключ истёк или отозван (401/403). Живёт 24 ч, так что за длинный
    прогон это норма: CLI печатает подсказку и выходит, сервис-коллектор шлёт
    уведомление в Discord и ждёт новый ключ, не теряя собранное."""

    HINT = ('API-ключ недействителен или истёк. Сгенерируй новый dev-ключ на '
            'developer.riotgames.com (он живёт 24 ч и аннулируется при регенерации) '
            'и запусти снова — собранное уже сохранено.')

    def __init__(self, code: int):
        self.code = code
        self.collected = 0   # сколько успели собрать до протухания (ставит run_continuous)
        super().__init__(f'[{code}] {self.HINT}')


class RateLimiter:
    """Держит паузу RATE_DELAY между вызовами ОДНОГО хоста роутинга.

    Riot считает лимит на пару (ключ, хост), поэтому у каждого хоста свой
    лимитер: euw1/na1/kr и europe/americas/asia жмутся независимо и параллельно.
    Планирование через next_at (а не sleep под локом) — потоки, целящие в один
    хост, честно встают в очередь, но не блокируют потоки других хостов.
    """

    def __init__(self, delay: float):
        self.delay = delay
        self._lock = threading.Lock()
        self._next_at = 0.0

    def wait(self):
        with self._lock:
            now = time.monotonic()
            slot = max(now, self._next_at)
            self._next_at = slot + self.delay
        pause = slot - now
        if pause > 0:
            time.sleep(pause)


_limiters: dict[str, RateLimiter] = {}
_limiters_lock = threading.Lock()


def limiter_for(host: str) -> RateLimiter:
    """Лимитер хоста (euw1 / europe / …). Создаётся лениво, один на хост."""
    with _limiters_lock:
        lim = _limiters.get(host)
        if lim is None:
            lim = _limiters[host] = RateLimiter(RATE_DELAY)
        return lim


def api_call(fn, *args, **kwargs):
    # Первый аргумент любого вызова riotwatcher — хост роутинга (euw1/europe/…),
    # по нему и выбираем лимитер: платформенные и региональные лимиты раздельны,
    # а euw1+eun1 корректно делят один лимит `europe` на MATCH-V5.
    host = str(args[0]) if args else 'global'
    limiter = limiter_for(host)
    net_retries = 0
    while True:
        try:
            limiter.wait()
            return fn(*args, **kwargs)
        except ApiError as e:
            code = e.response.status_code
            if code == 429:
                wait = int(e.response.headers.get('Retry-After', 10))
                print(f'  [429] Rate limit — жду {wait}s…', flush=True)
                time.sleep(wait)
            elif code in (401, 403):
                # Не sys.exit: сервис-коллектор ловит это, шлёт уведомление и
                # ждёт новый ключ. CLI ловит в main() и печатает ту же подсказку.
                raise KeyExpired(code)
            elif code == 404:
                return None  # ресурс не найден — пропускаем
            else:
                print(f'  [ApiError {code}] {e}', flush=True)
                return None
        except (requests.exceptions.RequestException, ConnectionError, OSError) as e:
            # Хост не резолвится — это не «связь моргнула», а закрытая платформа
            # (Riot сливает серверы: так ушли ph2 и th2). Повторять бессмысленно:
            # лестница из шести пауз — это 105 секунд на каждый запрос в пустоту.
            if 'Name or service not known' in str(e) or 'Temporary failure in name resolution' in str(e):
                print(f'  [сеть] хост «{host}» не существует — регион пропущен', flush=True)
                return None
            # Обрыв соединения / таймаут — НЕ роняем автономный прогон,
            # а ждём и повторяем с нарастающей паузой; после серии неудач — пропуск.
            net_retries += 1
            if net_retries > 6:
                print(f'  [сеть] не восстановилось ({type(e).__name__}) — пропускаю запрос', flush=True)
                return None
            wait = min(60, 5 * net_retries)
            print(f'  [сеть] {type(e).__name__}: {str(e)[:120]} — '
                  f'повтор через {wait}s (попытка {net_retries})', flush=True)
            time.sleep(wait)


# ---------- Перебор игроков бакета ----------

# Сколько дней не трогаем уже обойдённого игрока (его матчлист свежий).
RECENT_PLAYER_DAYS = 3


# Курсор хранится на сервер × тир: в колонке bucket с 28.10 лежит тир в нижнем
# регистре ('emerald', 'diamond'). Раньше курсор был один на бакет.
def _cursor_get(con, platform: str, key: str):
    with DB_LOCK:
        return con.execute(
            'SELECT tier, division, page FROM collect_cursor WHERE region=? AND bucket=?',
            (platform, key)).fetchone()


def _cursor_set(con, platform: str, key: str, tier: str, division: str, page: int):
    with DB_LOCK:
        con.execute(
            """INSERT INTO collect_cursor (region, bucket, tier, division, page, updated_at)
               VALUES (?,?,?,?,?,strftime('%s','now'))
               ON CONFLICT(region, bucket) DO UPDATE SET
                   tier=excluded.tier, division=excluded.division,
                   page=excluded.page, updated_at=excluded.updated_at""",
            (platform, key, tier, division, page))
        con.commit()


def _recently_seen(con, puuid: str) -> bool:
    with DB_LOCK:
        r = con.execute(
            "SELECT 1 FROM seen_players WHERE puuid=? AND ts > strftime('%s','now') - ?",
            (puuid, RECENT_PLAYER_DAYS * 86400)).fetchone()
    return r is not None


def mark_player_seen(con, puuid: str):
    with DB_LOCK:
        con.execute(
            """INSERT INTO seen_players (puuid, ts) VALUES (?, strftime('%s','now'))
               ON CONFLICT(puuid) DO UPDATE SET ts=excluded.ts""", (puuid,))
        con.commit()


def iter_players(watcher, platform: str, bucket: str, seen: set, con=None):
    """Бесконечно (пока есть страницы) выдаёт НОВЫХ игроков бакета парами
    (puuid, тир), тир — в нижнем регистре: он уходит матчу в region_wr. Для
    апекса (master/GM/challenger) — отдельные эндпоинты, для остальных —
    постраничный entries по дивизионам каждого тира. Когда кончились все тиры
    бакета — генератор завершается."""

    # Апекс-лиги: master-бакет тянем из challenger → GM → master.
    if bucket == 'master':
        for name, tier in APEX_LEAGUES:
            fn = getattr(watcher.league, name, None)
            if fn is None:
                continue
            league = api_call(fn, platform, 'RANKED_SOLO_5x5')
            for entry in (league or {}).get('entries', []):
                puuid = entry.get('puuid')
                if not puuid and entry.get('summonerId'):
                    summ = api_call(watcher.summoner.by_id, platform, entry['summonerId'])
                    puuid = summ['puuid'] if summ else None
                if puuid and puuid not in seen:
                    seen.add(puuid)
                    if con is not None and _recently_seen(con, puuid):
                        continue          # матчлист уже читали недавно
                    yield puuid, tier
        return

    # Тиры бакета идут вперемешку в пропорции TIER_BUCKETS: у emerald на двух
    # игроков Emerald один Diamond — сколько бы игроков ни успел взять круг.
    # Кончился тир — остальные идут дальше без него.
    weights = TIER_BUCKETS[bucket]
    gens = {t: _iter_tier(watcher, platform, t, seen, con) for t in weights}
    order = [t for t, w in weights.items() for _ in range(w)]
    while gens:
        for t in order:
            g = gens.get(t)
            if g is None:
                continue
            puuid = next(g, None)
            if puuid is None:
                del gens[t]
                continue
            yield puuid, t.lower()


def _iter_tier(watcher, platform: str, tier: str, seen: set, con=None):
    """НОВЫЕ puuid одного тира: дивизионы I…IV по кругу, с сохранённой позиции."""

    # Обычные тиры: листаем страницы дивизиона, пока не опустеют. Стартуем С
    # СОХРАНЁННОЙ ПОЗИЦИИ и идём по кругу — так каждый новый ключ берёт следующих
    # игроков, а не перечитывает первые страницы, уже собранные прошлым кругом.
    pairs = [(tier, d) for d in DIVISIONS]
    key = tier.lower()
    start_i, start_page = 0, 1
    cur = _cursor_get(con, platform, key) if con is not None else None
    if cur:
        t, d, pg = cur
        if (t, d) in pairs:
            start_i = pairs.index((t, d))
            start_page = max(1, int(pg or 1))

    for k in range(len(pairs)):
        _, division = pairs[(start_i + k) % len(pairs)]
        page = start_page if k == 0 else 1
        while True:
            entries = api_call(
                watcher.league.entries,
                platform, 'RANKED_SOLO_5x5', tier, division, page=page
            )
            if not entries:
                break  # дивизион исчерпан — к следующему
            page += 1
            # Позицию двигаем сразу: даже если круг прервётся (ключ/диск),
            # следующий запуск продолжит отсюда.
            if con is not None:
                _cursor_set(con, platform, key, tier, division, page)
            for entry in entries:
                puuid = entry.get('puuid')
                if not puuid and entry.get('summonerId'):
                    summ = api_call(watcher.summoner.by_id, platform, entry['summonerId'])
                    puuid = summ['puuid'] if summ else None
                if puuid and puuid not in seen:
                    seen.add(puuid)
                    if con is not None and _recently_seen(con, puuid):
                        continue          # матчлист уже читали недавно
                    yield puuid

    # Полный круг по дивизионам пройден — начинаем сначала (данные к этому
    # моменту успевают обновиться).
    if con is not None and pairs:
        _cursor_set(con, platform, key, pairs[0][0], pairs[0][1], 1)


# ---------- Сбор одного бакета ----------

# Окно для оценки «свежести» сбора: если на последних WINDOW проверенных матчах
# доля новых упала ниже SATURATION (бакет вычерпан) — переключаемся дальше.
import collections as _collections

# Как часто сбрасывать WAL в основную базу (в новых матчах). Реже — WAL пухнет,
# чаще — лишние паузы на запись.
CHECKPOINT_EVERY = 500

SAT_WINDOW = 250
SAT_MIN_NEW = 12  # < ~5% новых на окне → считаем бакет исчерпанным


def _pruned(con) -> int:
    """Сколько отметок разобранных матчей удалила уборка (prune_db)."""
    try:
        row = con.execute(
            "SELECT value FROM prune_meta WHERE key='matches_pruned'").fetchone()
        return row[0] if row else 0
    except sqlite3.OperationalError:
        return 0    # уборка ещё ни разу не запускалась — таблицы нет


def db_total(con) -> int:
    """Сколько матчей собрано всего. Уборка (prune_db) удаляет записи о старых
    матчах — они уже не могут прийти повторно, — поэтому к живым строкам
    прибавляем счётчик удалённых: иначе показанное людям число падало бы после
    каждой чистки, будто часть работы пропала.

    Дорого: COUNT(*) проходит весь индекс match_id. Внутри круга не звать — там
    live_total() (см. _live)."""
    with DB_LOCK:
        return con.execute('SELECT COUNT(*) FROM processed_matches').fetchone()[0] + _pruned(con)


# Счёт матчей, пока идёт круг, — в памяти: COUNT(*) на старте круга плюс каждая
# новая отметка «разобран». До 15.12.2026 круг звал COUNT(*) каждые 10 матчей в
# каждом из 15 потоков, а пульс статуса — раз в 30 секунд. COUNT(*) проходит
# индекс match_id целиком: на 15 млн отметок это 349 МБ при файловом кэше
# контейнера 334 МБ. Проход раз в несколько секунд вытеснял из кэша всё, что
# нужно записи матчей, и она шла с диска: сбор упёрся в диск и с ноября, по
# мере роста индекса, замедлился вдвое (~205 → ~100 тыс. матчей в сутки).
_live: dict | None = None     # {'count': отметок, 'pruned': удалено уборкой}


def live_count() -> int | None:
    """Строк в processed_matches сейчас, без запроса к базе, — пока идёт круг
    сбора (то же число, что дал бы COUNT(*)). Вне круга — None: считать самому."""
    live = _live
    return live['count'] if live else None


def live_total() -> int:
    """Как db_total, но из счётчика круга — для строк лога внутри круга."""
    live = _live
    return live['count'] + live['pruned'] if live else 0


def collect_bucket(watcher, con, platform: str, regional: str, bucket: str,
                   window: 'patch_focus.Window', cap: int, session_total: int,
                   quota: int = 0) -> tuple[int, bool]:
    """Собирает матчи бакета, пока: не кончатся игроки / не просядет частота /
    не достигнут общий лимит / не набрана норма круга quota (0 — без нормы).
    Начало окна matchlist спрашивается у window на каждом игроке: пока новый
    патч не готов, окно — с его начала (patch_focus).
    Возвращает (НОВЫХ матчей за бакет, вычерпан ли он): после нормы круга
    бакет не вычерпан — регион вернётся к нему следующим кругом.
    KeyboardInterrupt пробрасывается наверх (обрабатывается в run_continuous)."""

    seen: set[str] = set()
    recent = _collections.deque(maxlen=SAT_WINDOW)  # 1=новый матч, 0=дубликат
    collected = 0
    players = 0

    for puuid, tier in iter_players(watcher, platform, bucket, seen, con):
        players += 1
        print(f'  [{platform}/{bucket}/{tier}] игрок {players} · новых матчей за бакет {collected}', flush=True)

        match_ids = api_call(
            watcher.match.matchlist_by_puuid,
            regional, puuid, queue=QUEUE_RANKED, count=30, start_time=window.start()
        )
        mark_player_seen(con, puuid)   # матчлист прочитан — пропустим его N дней
        for mid in (match_ids or []):
            if is_processed(con, mid):
                recent.append(0)
                continue
            match = api_call(watcher.match.by_id, regional, mid)
            if not match:
                continue
            wait_disk()   # предохранитель: не забиваем диск до отказа
            # Разбор+запись матча — под локом: пишем из нескольких потоков-регионов.
            with DB_LOCK:
                if process_match(con, match, bucket, tier) and _live:
                    _live['count'] += 1
                con.commit()
            collected += 1
            recent.append(1)
            if collected % 10 == 0:
                print(f'    +{collected} (всего в базе: {live_total()})', flush=True)
            # WAL при непрерывной записи растёт, пока его не сбросят в базу; у нас
            # он доходил до 1.7 ГБ и съедал диск. Периодически сбрасываем и УСЕКАЕМ
            # файл. Если базу в этот момент кто-то читает (экспорт/публикация),
            # SQLite откажет — не страшно, получится в следующий раз.
            if collected % CHECKPOINT_EVERY == 0:
                with DB_LOCK:
                    try:
                        con.execute('PRAGMA wal_checkpoint(TRUNCATE)')
                    except Exception:
                        pass
            if cap and session_total + collected >= cap:
                print(f'  Достигнут общий лимит {cap}.', flush=True)
                return collected, True

        # Просадка частоты: окно заполнено, а новых почти нет → бакет вычерпан.
        if len(recent) == recent.maxlen and sum(recent) < SAT_MIN_NEW:
            print(f'  Частота сбора низкая ({sum(recent)}/{recent.maxlen} новых) — '
                  f'бакет {bucket} вычерпан, переключаюсь.', flush=True)
            return collected, True

        # Норму круга проверяем между игроками, а не посреди матчлиста: игрок
        # уже отмечен прочитанным, и недобранные его матчи ждали бы три дня.
        if quota and collected >= quota:
            print(f'  Норма круга {quota} набрана — к следующему бакету.', flush=True)
            return collected, False

    # Генератор иссяк — игроки бакета кончились.
    print(f'  Игроки бакета {bucket} закончились.', flush=True)
    return collected, True


# ---------- Автономный сбор: бакеты × регионы ----------

def run_continuous(api_key: str, db_path: str, regions: list, buckets: list,
                   days: int, cap: int):
    global COMPLETED_ITEMS, _db_file, _live, _stop
    COMPLETED_ITEMS = load_completed_items()  # без него предметы не собираем
    _db_file = db_path                        # для check_disk

    watcher = LolWatcher(api_key, timeout=REQUEST_TIMEOUT)
    con     = init_db(db_path)
    # Окно matchlist: days дней, а пока новейший патч не готов — с его начала.
    window  = patch_focus.Window(con, days, DB_LOCK)

    # Единственный COUNT(*) за круг (второй — в конце): дальше счёт в памяти.
    with DB_LOCK:
        _live = {'count': con.execute('SELECT COUNT(*) FROM processed_matches').fetchone()[0],
                 'pruned': _pruned(con)}
    # Точка отсчёта по базе: session_total прибавляется только на ЗАВЕРШЁННЫХ
    # бакетах, а при истечении ключа они прерываются исключением — собранное в
    # них терялось для отчёта. Прирост базы это учитывает.
    start_total = live_total()

    print(f'Старт. В базе сейчас: {start_total} матчей.')
    print(f'Регионы: {", ".join(regions)} | Бакеты: {", ".join(buckets)}')
    print(f'Фильтр: последние {days} дней (пока новый патч не готов — только он) | '
          f'пауза {RATE_DELAY}s (~{int(60/RATE_DELAY)} req/min)')
    print(f'Лимит за сессию: {"без лимита" if not cap else cap}. Ctrl+C — остановка с сохранением.\n')

    session_total = 0
    # Ключ протух или кончился диск — пробросим ПОСЛЕ штатного сохранения базы.
    expired: KeyExpired | DiskLow | None = None
    total_lock = threading.Lock()
    stop = _stop = threading.Event()          # _stop — чтобы пауза (wait_disk) его видела

    def run_region(region: str) -> int:
        """Один регион: бакеты сверху вниз кругами, по норме ROUND_QUOTA за круг
        (без нормы — до вычерпания), пока не вычерпаны все. Регионы идут
        параллельно — у каждого хоста свой лимит Riot, так что они не мешают
        друг другу."""
        nonlocal session_total
        regional = PLATFORM_TO_REGIONAL[region]
        got_region = 0
        done: set[str] = set()   # вычерпанные за этот проход
        while len(done) < len(buckets) and not stop.is_set():
            for bucket in buckets:
                if bucket in done:
                    continue
                if stop.is_set():
                    break
                quota = ROUND_QUOTA.get(bucket, 0)
                print(f'\n==== [{region}] бакет {bucket} -> {regional} | '
                      f'норма {quota or "до вычерпания"} | в базе: {live_total()} ====',
                      flush=True)
                with total_lock:
                    so_far = session_total
                got, finished = collect_bucket(watcher, con, region, regional, bucket,
                                               window, cap, so_far, quota)
                if finished:
                    done.add(bucket)
                with total_lock:
                    session_total += got
                    reached = cap and session_total >= cap
                got_region += got
                print(f'---- [{region}] {bucket}: +{got} | в базе: {live_total()} | '
                      f'за сессию: {session_total} ----', flush=True)
                if reached:
                    stop.set()
                    break
        return got_region

    try:
        # Поток на регион. Лимит Riot считается на пару (ключ, хост), поэтому
        # euw1/na1/kr жмутся одновременно и дают кратный прирост; регионы с общим
        # хостом MATCH-V5 (euw1+eun1 → europe) сами встанут в очередь в лимитере.
        with ThreadPoolExecutor(max_workers=len(regions),
                                thread_name_prefix='region') as pool:
            futures = [pool.submit(run_region, r) for r in regions]
            try:
                # as_completed, а не порядок списка: упавший регион должен дойти
                # до нас сразу. Иначе мы висели на futures[0] до его конца, а
                # выход из `with` досиживал и остальные потоки — stop ставится
                # ниже, в обработчике, и до него они успевали добить диск.
                for f in as_completed(futures):
                    f.result()   # пробрасываем исключения потоков
            except BaseException:
                stop.set()       # гасим соседей ДО того, как пул начнёт их ждать
                raise
        if stop.is_set():
            print(f'\nДостигнут общий лимит {cap}.', flush=True)
        else:
            print('\nВсе бакеты и регионы пройдены за этот проход.')
    except KeyboardInterrupt:
        stop.set()
        print('\nОстановка по Ctrl+C — сохраняю собранное…', flush=True)
    except KeyExpired as e:
        # Ключ протух посреди прогона — не теряем собранное: гасим потоки,
        # штатно закрываем базу ниже и пробрасываем уже после сохранения.
        stop.set()
        expired = e
        print(f'\n[{e.code}] Ключ истёк — сохраняю собранное…', flush=True)
    except DiskLow as e:
        # Диск на пределе: тормозим ДО того, как забьём его совсем — иначе не
        # останется места даже опубликовать собранное (публикация копирует базу).
        stop.set()
        expired = e
        print(f'\n[диск] {e} — останавливаюсь и сохраняю собранное…', flush=True)

    # Сбрасываем WAL в основной файл — иначе C# в ReadOnly не увидит данные.
    # TRUNCATE (а не FULL): помимо сброса ещё и обнуляет файл WAL, освобождая диск.
    con.execute('PRAGMA wal_checkpoint(TRUNCATE)')
    _live = None            # круг кончился — статус снова считает сам
    final = db_total(con)
    con.close()

    # Прирост берём ПО БАЗЕ: session_total растёт только на полностью
    # завершённых бакетах, а при истечении ключа они прерываются исключением —
    # и всё собранное в них терялось для отчёта («собрал 200k, в уведомлении 20k»).
    added = max(session_total, final - start_total)

    print(f'\nГотово. За сессию собрано: {session_total}. Всего в базе: {final}. База: {db_path}')

    if expired:
        expired.collected = added  # сервису — для уведомления «+N за ключ»
        raise expired   # база сохранена — теперь пусть решает вызывающий
    return added


def _parse_list(value: str, valid, name: str) -> list:
    """'all' → все ключи; иначе список через запятую с проверкой."""
    if value.strip().lower() == 'all':
        return list(valid)
    items = [v.strip() for v in value.split(',') if v.strip()]
    bad = [v for v in items if v not in valid]
    if bad:
        sys.exit(f'Неизвестные значения {name}: {", ".join(bad)}. Доступно: {", ".join(valid)}')
    return items


# ---------- CLI ----------

def verify_parse(api_key: str):
    """Самопроверка на ОДНОМ настоящем матче: печатает, что удалось разобрать
    (руны, предметы, спеллы). Стоит 3 запроса к API. Запуск: --verify."""
    global COMPLETED_ITEMS
    COMPLETED_ITEMS = load_completed_items()

    watcher = LolWatcher(api_key, timeout=REQUEST_TIMEOUT)
    league = api_call(watcher.league.challenger_by_queue, 'euw1', 'RANKED_SOLO_5x5')
    entry = (league or {}).get('entries', [{}])[0]
    puuid = entry.get('puuid')
    if not puuid:
        sys.exit('не удалось получить puuid игрока для проверки')

    ids = api_call(watcher.match.matchlist_by_puuid, 'europe', puuid, queue=QUEUE_RANKED, count=1)
    if not ids:
        sys.exit('нет матчей для проверки')
    match = api_call(watcher.match.by_id, 'europe', ids[0])
    if not match:
        sys.exit('матч не загрузился')

    info = match['info']
    print(f"\nМатч {ids[0]} · патч {patch_of(info.get('gameVersion', '0.0'))}\n")
    ok = 0
    for p in info['participants'][:3]:  # хватит трёх игроков
        pos = POSITION_MAP.get(p.get('teamPosition', ''), '?')
        print(f"чемпион {p['championId']} ({pos}), победа: {p['win']}")

        runes = parse_perks(p)
        if runes:
            ks, ps, ss, perks, shards = runes
            print(f"  руны:     кейстоун={ks} дерево={ps}/{ss}")
            print(f"            перки={perks}  осколки={shards}")
            ok += 1
        else:
            print("  руны:     НЕ РАЗОБРАНЫ ← ошибка парсинга")

        items = parse_items(p)
        print(f"  предметы: {items}")
        print(f"  спеллы:   {p.get('summoner1Id')},{p.get('summoner2Id')}\n")

    print('ИТОГ: руны разобраны у', ok, 'из 3 игроков',
          '— парсинг рабочий' if ok == 3 else '— ЕСТЬ ПРОБЛЕМА')


def _ask_key() -> str:
    """Интерактивный запрос API-ключа (когда --key не передан)."""
    while True:
        try:
            key = input('Riot API key (RGAPI-…): ').strip().strip('"\'')
        except (EOFError, KeyboardInterrupt):
            sys.exit('\nКлюч не введён — выходим.')
        if key.startswith('RGAPI-') and len(key) > 10:
            return key
        print('Не похоже на ключ (должен начинаться с RGAPI-). Ещё раз.')


if __name__ == '__main__':
    p = argparse.ArgumentParser(description='Counterplay — автономный сбор матч-статистики')
    p.add_argument('--key', default=None,
                   help='Riot API key (RGAPI-…). Не указан — спросим при старте.')
    p.add_argument('--tier', default='all',
                   help='Бакеты через запятую или all (по умолчанию: all, порядок '
                        f'{" > ".join(BUCKET_PRIORITY)}). Доступно: {", ".join(TIER_BUCKETS)}')
    p.add_argument('--region', default='all',
                   help='Платформы через запятую или all (по умолчанию: all, приоритет '
                        'euw1 > na1 > kr > остальные). '
                        f'Доступно: {", ".join(PLATFORM_TO_REGIONAL)}')
    p.add_argument('--games', type=int, default=0,
                   help='Лимит новых матчей за сессию (0 = без лимита, по умолчанию)')
    p.add_argument('--db', default=str(Path(__file__).with_name('data.db')),
                   help='Путь к SQLite-базе (по умолчанию: data.db рядом со скриптом)')
    p.add_argument('--days', type=int, default=30,
                   help='Брать матчи только за последние N дней (по умолчанию: 30)')
    p.add_argument('--delay', type=float, default=RATE_DELAY,
                   help=f'Пауза между запросами, с (по умолчанию: {RATE_DELAY}). '
                        'Минимум ~1.2 при dev-ключе, ниже — пойдут 429.')
    p.add_argument('--verify', action='store_true',
                   help='Самопроверка парсинга рун/предметов на одном настоящем матче и выход.')
    args = p.parse_args()

    if args.delay < 1.2:
        print(f'ВНИМАНИЕ: пауза {args.delay}s ниже лимита dev-ключа (1.2s) — '
              'ожидаются 429 и простои на Retry-After.')
    RATE_DELAY = args.delay  # глобал, который читает api_call

    # 'all' разворачивается в приоритетном порядке; ручной список — как задан.
    buckets = _parse_list(args.tier,   BUCKET_PRIORITY, '--tier')
    regions = _parse_list(args.region, REGION_PRIORITY, '--region')

    key = args.key or _ask_key()

    if args.verify:
        verify_parse(key)
        sys.exit(0)

    try:
        added = run_continuous(key, args.db, regions, buckets, args.days, args.games)
    except KeyExpired as e:
        sys.exit(f'\n[{e.code}] {KeyExpired.HINT}')
    # Подсказка только для ручного запуска: на сервере базу после каждого круга
    # публикует демон коллектора сам.
    if added:
        print('Выложить эту базу для программы и бота:')
        print(f'  python pipeline/publish_data.py --db {args.db}')
        print('  (нужен GITHUB_TOKEN, для своего хранилища ещё R2_DATA_*)')
