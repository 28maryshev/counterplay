# -*- coding: utf-8 -*-
"""
prune_db.py — гигиена серверной базы. Держим только то, что ещё может
понадобиться, чтобы база не росла бесконечно.

Что чистим:
  • таблицы с колонкой patch → последние KEEP_PATCHES патчей; старый патч —
    только когда он уже в архиве archive/ рядом с базой (archive_patch), а
    архив держится в пороге по объёму и свободному диску (enforce_archive_quota);
  • drafts и match_sample (сырые матчи, для калибровки и проверки правил) →
    последние DRAFT_PATCHES патчей, в архив не идут;
  • seen_players → недавние: сбор смотрит окно в 3 дня, остальное мёртвый груз;
  • processed_matches → защита от повторного счёта матча. Сбор берёт матчи не
    старше COLLECT_DAYS (30), поэтому запись старше MATCH_KEEP_DAYS уже никогда
    не сработает.

НЕ трогаем «длинный хвост» (пары с 1–2 играми): на живой базе они ещё набирают
игры со следующими матчами. Хвост режется только в ПУБЛИКУЕМОЙ копии (publish_data).

Удаляем МАЛЕНЬКИМИ ПОРЦИЯМИ с коммитом после каждой. В режиме WAL писатель у
базы ровно один, и одна большая транзакция DELETE держит его столько, сколько
идёт сама, — сбор в это время не может записать ни строки и падает с «database
is locked». Окнами по WINDOW строк каждая транзакция живёт доли секунды, и
сбор спокойно вклинивается между ними.

VACUUM по умолчанию не делаем: он берёт эксклюзивную блокировку, а коллектор
пишет почти всегда. Но без него файл не отдаёт место обратно — удалённые
страницы лишь переиспользуются под новые вставки. Поэтому публикация зовёт нас
с PRUNE_VACUUM=1 в тот момент, когда сбор стоит: только там сжатие безопасно и
только там оно и нужно — публикация копирует базу целиком и требует свободного
места в полтора её размера.

Запуск:  DB_PATH=data/data.db python3 prune_db.py
         DB_PATH=data/data.db PRUNE_VACUUM=1 python3 prune_db.py   # со сжатием
"""
import os
import sqlite3
import time
from pathlib import Path

DB = os.environ.get('DB_PATH', str(Path(__file__).with_name('data.db')))
KEEP_PATCHES = 4      # публикация везёт 3 (движку хватает 2 + один на «удержание»)
# Сырьё, а не суммы: матчи построчно. В архив не идёт и живёт DRAFT_PATCHES патчей.
RAW_TABLES = ('drafts', 'match_sample')
DRAFT_PATCHES = 2     # для drafts — плотнее (она самая тяжёлая)
PLAYER_KEEP_DAYS = 7  # сбор смотрит 3 дня (collect.RECENT_PLAYER_DAYS)
MATCH_KEEP_DAYS = 90  # тройной запас к окну сбора COLLECT_DAYS=30
VACUUM = os.environ.get('PRUNE_VACUUM') == '1'
# Чистка processed_matches требует колонки ts, а её появление ЛОМАЕТ старый код
# сбора: он вставляет строку без имён колонок («VALUES (?)»), и лишняя колонка
# делает такую вставку недопустимой. Поэтому и миграция, и сама чистка включаются
# только флагом — его ставит collector_service, который обновляется вместе с
# collect.py. Cron на хосте флага не ставит и остаётся безопасным при любой
# версии контейнера.
MATCH_PRUNE = os.environ.get('PRUNE_MATCHES') == '1'
WINDOW = 50000        # сколько rowid просматриваем за одну транзакцию
PAUSE = 0.02          # пауза между порциями — окно для записи коллектора
RETRIES = 5           # попыток на окно, если база занята сбором
BUDGET_S = 1800       # дольше получаса не работаем: остаток дочистится в следующий раз
# Сколько ждать, пока базу перестанут читать, чтобы свернуть журнал после сжатия.
# Ночной бэкап целиком идёт около 14 минут; демон даёт уборке час на всё.
WAL_WAIT_S = int(os.environ.get('PRUNE_WAL_WAIT', '1200'))


# ── Архив старых патчей ──────────────────────────────────────────────────
# Владелец (09.12): «храни больше данных, использовать будешь последние в
# обычном драфте и всё — в тролль-пиках; на будущее пригодится; сделай
# очистку при пороге, чтобы старые удалялись, а новые пополнялись, как в
# хранилище сборок на Cloudflare». Рабочая база держит KEEP_PATCHES (сбор,
# публикация и выгрузки читают её целиком — растить её нельзя), а патч перед
# удалением уезжает в архив рядом с базой — по файлу на патч, чтобы удалить
# старый значило удалить файл, без долгого VACUUM:
#   archive/<патч>.db        — все таблицы с patch как есть, с эло (на будущее);
#   archive/troll-<патч>.db  — сводка для тролль-пиков (export_troll): пять
#                              таблиц, сложенных по эло, строки как в выжимке.
# Из рабочей базы патч уходит, только когда сводка записана, а полный архив
# записан или пропущен из-за места. Порог (enforce_archive_quota) — как у
# копий в R2 (ops/backup-collector.sh): объём архива и свободный диск.
ARCHIVE_DIR = Path(DB).with_name('archive')
TROLL_ARCHIVE_TABLES = ('base_wr', 'keystone_wr', 'rune_page', 'item_build', 'spell_wr')
ARCHIVE_LIMIT_MB = int(os.environ.get('ARCHIVE_LIMIT_MB', '12288'))   # весь архив
ARCHIVE_SOFT_PCT = 90             # выше этой доли — срезаем самые старые
DISK_MIN_FREE_MB = int(os.environ.get('ARCHIVE_MIN_FREE_MB', '12288'))  # публикации нужно ~1,5 базы
MIN_TROLL_PATCHES = 6             # сводок тролль-пиков меньше не оставляем никогда


def write_archive(con, p: str, path: Path, troll: bool):
    """Файл архива патча p: через временный и переименование — есть файл,
    значит он целый. troll — сводка (сумма по эло, ключ как в выжимке), иначе
    все таблицы с patch как есть (без индексов: читать их — редкость)."""
    from export_snapshot import SNAPSHOT, SNAPSHOT_INDEX
    tmp = path.with_suffix('.tmp')
    tmp.unlink(missing_ok=True)
    con.execute('ATTACH DATABASE ? AS arc', (str(tmp),))
    try:
        if troll:
            tables = TROLL_ARCHIVE_TABLES
        else:
            tables = [t for (t,) in con.execute("SELECT name FROM main.sqlite_master WHERE type='table'")
                      if t not in RAW_TABLES and 'patch' in [c[1] for c in con.execute(f'PRAGMA main.table_info({t})')]]
        for t in tables:
            if troll:
                cols = ', '.join(SNAPSHOT[t])
                con.execute(f'CREATE TABLE arc.{t} ({cols}, patch, games, wins)')
                # NOT INDEXED: проход по таблице подряд, а не вразброс по ключу
                # (export_snapshot, журнал 2026-11-20).
                con.execute(f'INSERT INTO arc.{t} SELECT {cols}, patch, SUM(games), SUM(wins) '
                            f'FROM main.{t} NOT INDEXED WHERE patch = ? GROUP BY {cols}', (p,))
                con.execute(f'CREATE INDEX arc.ix_{t} ON {t} ({", ".join(SNAPSHOT[t][:SNAPSHOT_INDEX.get(t, 2)])})')
            else:
                con.execute(f'CREATE TABLE arc.{t} AS SELECT * FROM main.{t} WHERE 0')
                con.execute(f'INSERT INTO arc.{t} SELECT * FROM main.{t} NOT INDEXED WHERE patch = ?', (p,))
            con.commit()
    finally:
        con.execute('DETACH DATABASE arc')
    os.replace(tmp, path)


def archive_patch(con, p: str, n_patches: int, deadline) -> bool:
    """Перенести патч p в архив. True — из рабочей базы его можно удалять:
    сводка тролль-пиков есть, а полный архив есть или пропущен — на диске
    нет места (DISK_MIN_FREE_MB после него). False — не успели или ошибка:
    патч остаётся в базе до следующего прохода."""
    import shutil
    ARCHIVE_DIR.mkdir(exist_ok=True)
    troll, full = ARCHIVE_DIR / f'troll-{p}.db', ARCHIVE_DIR / f'{p}.db'
    try:
        if not troll.exists():
            if time.time() > deadline:
                return False
            t0 = time.time()
            write_archive(con, p, troll, troll=True)
            print(f'  архив: сводка тролль-пиков {p} — {troll.stat().st_size // 1048576} МБ, '
                  f'{time.time() - t0:.0f} с', flush=True)
        if not full.exists():
            # Полный архив — примерно доля патча в базе; места нет — пропускаем.
            need_mb = size_mb() / max(1, n_patches) * 1.2
            free_mb = shutil.disk_usage(ARCHIVE_DIR).free / 1048576
            if free_mb - need_mb < DISK_MIN_FREE_MB:
                print(f'  архив: на полный {p} нет места (свободно {free_mb:,.0f} МБ, нужно ~{need_mb:,.0f}) — '
                      f'остаётся только сводка тролль-пиков', flush=True)
                return True
            if time.time() > deadline:
                return False
            t0 = time.time()
            write_archive(con, p, full, troll=False)
            print(f'  архив: полный {p} — {full.stat().st_size // 1048576} МБ, {time.time() - t0:.0f} с', flush=True)
        return True
    except Exception as e:
        print(f'  архив: {p} не перенесён ({e}) — в этот раз его не чистим', flush=True)
        for f in (troll, full):
            f.with_suffix('.tmp').unlink(missing_ok=True)
        return False


def enforce_archive_quota():
    """Порог архива — как у копий в R2: выше ARCHIVE_SOFT_PCT от
    ARCHIVE_LIMIT_MB или меньше DISK_MIN_FREE_MB свободного диска — удаляем
    самые старые файлы: сначала полные архивы (они тяжёлые и «на будущее»),
    потом сводки тролль-пиков, но последние MIN_TROLL_PATCHES сводок — никогда."""
    import shutil
    if not ARCHIVE_DIR.exists():
        return
    def files():
        full = sorted((f for f in ARCHIVE_DIR.glob('*.db') if not f.name.startswith('troll-')),
                      key=lambda f: pk(f.stem))
        troll = sorted(ARCHIVE_DIR.glob('troll-*.db'), key=lambda f: pk(f.stem[len('troll-'):]))
        return full, troll
    soft = ARCHIVE_LIMIT_MB * ARCHIVE_SOFT_PCT / 100
    while True:
        full, troll = files()
        used = sum(f.stat().st_size for f in full + troll) / 1048576
        free = shutil.disk_usage(ARCHIVE_DIR).free / 1048576
        if used <= soft and free >= DISK_MIN_FREE_MB:
            break
        if full:
            victim = full[0]
        elif len(troll) > MIN_TROLL_PATCHES:
            victim = troll[0]
        else:
            print(f'  архив: {used:,.0f} МБ, свободно {free:,.0f} МБ, а резать больше нечего — '
                  f'последние {MIN_TROLL_PATCHES} сводок тролль-пиков', flush=True)
            break
        victim.unlink()
        print(f'  архив: тесно ({used:,.0f} МБ, свободно {free:,.0f} МБ) — удалил {victim.name}', flush=True)


def pk(p):
    try:
        return tuple(int(x) for x in p.split('.'))
    except Exception:
        return (0,)


def size_mb() -> float:
    try:
        return os.path.getsize(DB) / 1048576
    except OSError:
        return 0.0


def ensure_schema(con):
    """Отметка времени у processed_matches и счётчик удалённых.

    Колонки ts у таблицы изначально не было — записи со старых сборов остаются
    с NULL. Их не удаляем (возраст неизвестен), а проставляем текущим временем:
    хуже, чем есть, не будет, а со следующего прохода они начнут стареть штатно.
    """
    if not MATCH_PRUNE:
        return
    cols = [c[1] for c in con.execute('PRAGMA table_info(processed_matches)')]
    if 'ts' not in cols:
        con.execute('ALTER TABLE processed_matches ADD COLUMN ts INTEGER')
        con.execute('CREATE INDEX IF NOT EXISTS idx_pm_ts ON processed_matches(ts)')
    con.execute("""CREATE TABLE IF NOT EXISTS prune_meta (
                     key TEXT PRIMARY KEY, value INTEGER NOT NULL DEFAULT 0)""")
    now = int(time.time())
    con.execute('UPDATE processed_matches SET ts=? WHERE ts IS NULL', (now,))


def delete_batched(con, table, where, params, deadline) -> int:
    """Удаляет порциями, отпуская базу между ними. Возвращает число строк.

    Идём ОКНАМИ ПО rowid, а не «первые N подходящих». Разница принципиальная:
    patch стоит последним в первичном ключе, поиск по нему индексом не
    поддержан, и запрос «дай 2000 строк со старым патчем» каждый раз сканирует
    таблицу с начала — а по мере удаления начало пустеет, и каждая следующая
    порция дороже предыдущей. Окно по rowid ограничивает работу заранее: один
    проход по таблице кусками предсказуемого размера.

    В WAL-режиме писатель у базы один, поэтому держать длинную транзакцию
    нельзя — сбор в это время не сможет записать ни строки и упадёт с
    «database is locked». Отсюда и коммит после каждого окна, и пауза.
    """
    top = con.execute(f'SELECT max(rowid) FROM {table}').fetchone()[0] or 0
    total, lo = 0, 0
    while lo <= top:
        if time.time() > deadline:
            print(f'  {table}: остановился по времени, удалено {total:,}', flush=True)
            return total
        hi = lo + WINDOW - 1
        # Коллектор пишет почти непрерывно, и окно записи иногда не достаётся с
        # первого раза. Это нормальная очередь, а не ошибка: ждём и пробуем
        # снова. Падать здесь нельзя — уборка бросила бы работу на середине, а
        # база продолжила бы расти.
        for attempt in range(RETRIES):
            try:
                cur = con.execute(
                    f'DELETE FROM {table} WHERE rowid BETWEEN ? AND ? AND {where}',
                    (lo, hi, *params))
                con.commit()
                break
            except sqlite3.OperationalError as e:
                if 'locked' not in str(e).lower():
                    raise
                time.sleep(2 * (attempt + 1))
        else:
            print(f'  {table}: база занята, отложил остаток до следующего раза '
                  f'(удалено {total:,})', flush=True)
            return total
        total += cur.rowcount
        lo = hi + 1
        time.sleep(PAUSE)
    return total


def bump(con, key, n):
    """Копим число удалённых матчей: счётчик собранного показывается людям и
    не должен пойти назад из-за уборки (см. collect.db_total)."""
    if n:
        con.execute("""INSERT INTO prune_meta (key, value) VALUES (?, ?)
                       ON CONFLICT(key) DO UPDATE SET value = value + ?""", (key, n, n))


def main():
    before = size_mb()
    deadline = time.time() + BUDGET_S
    con = sqlite3.connect(DB, timeout=120)
    # Ждём базу недолго: наша работа не срочная, а сбор ждать не должен.
    con.execute('PRAGMA busy_timeout=15000')
    ensure_schema(con)

    total = 0
    patches = sorted({r[0] for r in con.execute('SELECT DISTINCT patch FROM base_wr') if r[0]},
                     key=pk, reverse=True)
    # Список патчей берём из base_wr — она маленькая, и в ней патч появляется
    # первым. А вот РЕШЕНИЕ «чистить или нет» по ней принимать нельзя: прошлый
    # проход мог оборваться (нехватка времени, занятая база, перезапуск), успев
    # вычистить base_wr и не дойдя до больших таблиц. Тогда база выглядит
    # чистой, хотя гигабайты старых патчей лежат в matchup и synergy — и ни один
    # следующий проход к ним уже не вернётся. Поэтому проходим по КАЖДОЙ таблице
    # всегда: где чистить нечего, DELETE отработает вхолостую и ничего не стоит.
    keep = patches[:KEEP_PATCHES]
    draft_keep = patches[:DRAFT_PATCHES]
    print(f'патчи: {patches} | держим {keep} | drafts {draft_keep}', flush=True)
    # Старый патч уходит из базы, только когда он в архиве (archive_patch);
    # не успели — остаётся до следующего прохода во всех таблицах.
    drop = [p for p in patches if p not in keep]
    held = [p for p in drop if not archive_patch(con, p, len(patches), deadline)]
    if held:
        print(f'  в архив не успели: {held} — в базе до следующего прохода', flush=True)
    keep = keep + held
    enforce_archive_quota()
    if keep:
        for (t,) in con.execute("SELECT name FROM sqlite_master WHERE type='table'").fetchall():
            cols = [c[1] for c in con.execute(f'PRAGMA table_info({t})')]
            if 'patch' not in cols:
                continue
            kp = draft_keep if t in RAW_TABLES else keep
            ph = ','.join('?' * len(kp))
            n = delete_batched(con, t, f'patch NOT IN ({ph})', kp, deadline)
            if n:
                print(f'  {t}: -{n:,}', flush=True)
                total += n

    now = int(time.time())
    n = delete_batched(con, 'seen_players', 'ts < ?',
                       (now - PLAYER_KEEP_DAYS * 86400,), deadline)
    if n:
        print(f'  seen_players: -{n:,}', flush=True)
        total += n

    if MATCH_PRUNE:
        n = delete_batched(con, 'processed_matches', 'ts < ?',
                           (now - MATCH_KEEP_DAYS * 86400,), deadline)
        if n:
            print(f'  processed_matches: -{n:,}', flush=True)
            bump(con, 'matches_pruned', n)
            total += n

    con.commit()
    # Свернуть WAL обратно в базу: после множества удалений он разрастается на
    # сотни МБ. TRUNCATE (обрезать файл журнала) требует, чтобы больше никто не
    # читал базу, поэтому его зовём только вместе со сжатием — там сбор стоит.
    # В обычном проходе достаточно PASSIVE: он не мешает никому.
    con.execute(f"PRAGMA wal_checkpoint({'TRUNCATE' if VACUUM else 'PASSIVE'})")

    if VACUUM:
        print('сжимаю файл (VACUUM)…', flush=True)
        t0 = time.time()
        con.execute('VACUUM')
        print(f'  пересобрал за {time.time() - t0:.0f} с', flush=True)
        # И ОБЯЗАТЕЛЬНО свернуть журнал ПОСЛЕ сжатия.
        #
        # В режиме WAL VACUUM пишет пересобранную базу не в сам файл, а в журнал.
        # Без этого шага место не возвращается вообще: файл остаётся прежним, а
        # рядом вырастает журнал размером со всю базу — однажды он добрался до
        # 4,8 ГБ при базе в 5,5 ГБ, то есть занял вдвое больше, чем должен был
        # освободить.
        #
        # Свернуть можно, только когда базу никто не читает, а читатели здесь
        # временные: бэкап, ручная выжимка, такт статуса демона. Одной попытки
        # с ожиданием в 15 секунд мало — 12 октября журнал на 3,5 ГБ пролежал
        # так до утра, и каждый, кто открывал базу, перечитывал его целиком
        # (пять минут на диске сервера): бэкап и старт сбора упали с «database
        # is locked». Поэтому пробуем снова, пока не выйдет WAL_WAIT_S.
        t0 = time.time()
        tries = 0
        while True:
            tries += 1
            r = con.execute('PRAGMA wal_checkpoint(TRUNCATE)').fetchone()
            busy = r and r[0] != 0
            if not busy or time.time() - t0 > WAL_WAIT_S:
                break
            time.sleep(10)
        print(f'  журнал свёрнут за {time.time() - t0:.0f} с'
              + (f', попыток {tries}' if tries > 1 else '')
              + (' — НЕ ПОЛНОСТЬЮ: базу кто-то читает, место вернётся позже' if busy else ''),
              flush=True)
    con.close()

    after = size_mb()
    freed = before - after
    print(f'удалено строк: {total:,} · файл {before:,.0f} → {after:,.0f} МБ '
          f'({"освободилось " + format(freed, ",.0f") + " МБ" if freed > 1 else "без сжатия"})')


if __name__ == '__main__':
    main()
