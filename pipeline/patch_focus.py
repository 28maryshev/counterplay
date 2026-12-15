# -*- coding: utf-8 -*-
"""
patch_focus.py — окно сбора: пока новый патч не готов, только его игры.

Сбор берёт у игрока до 30 последних ранкед-игр за окно (COLLECT_DAYS, 30 дней).
В первые дни патча это в основном игры прошлых патчей: с выхода 16.24
(8.12.2026) по 15.12 из ~530 тыс. собранных матчей нового патча было около
160 тыс., и он неделю не дотягивал до порога готовности (freshness.py: 70%
связок «чемпион + роль» прошлого патча в emerald). Узкое место коллектора —
запись матча на диск, а не лимит Riot, так что каждый матч старого патча
занимал место матча нового.

Поэтому, пока новейший патч базы не готов по тому же правилу, по которому его
держат сайт, программа и бот (`freshness.is_ready`), окно начинается с начала
этого патча. Готов — снова COLLECT_DAYS.

Начало патча берётся из самих игр: таблица patch_start хранит самое раннее
gameCreation каждого патча среди разобранных матчей (`record` из
process_match). Data Dragon не годится: файлы патча выходят то раньше, то
позже самой игры, а дат в них нет. Окно открывается на MARGIN раньше самой
ранней известной игры: первая увиденная игра патча — не обязательно самая
ранняя, а игр раньше начала окна сбор уже не увидит. С запасом каждый пересчёт
заглядывает ещё на MARGIN назад, и начало сползает к настоящему; игр прошлого
патча в окне при этом — не больше чем на MARGIN.

Пока начало патча неизвестно (новый патч только что появился, или таблицы
ещё не было — первый запуск после выкладки), окно обычное: первые же игры
нового патча запишут начало, и следующий пересчёт сузит окно.
"""

import threading
import time

import freshness

MARGIN = 12 * 3600   # окно открывается на столько раньше самой ранней игры патча
REFRESH = 600        # пересчёт не чаще раза в 10 минут: is_ready читает base_wr

SCHEMA = """CREATE TABLE IF NOT EXISTS patch_start (
    patch      TEXT PRIMARY KEY,
    first_game INTEGER          -- самая ранняя игра патча, unix-секунды
)"""


def record(con, patch: str, created_ms) -> None:
    """Запомнить игру патча: начало патча — самая ранняя из виденных.
    Зовётся из process_match, под его замком и в его транзакции."""
    if not created_ms:
        return
    con.execute(
        """INSERT INTO patch_start (patch, first_game) VALUES (?, ?)
           ON CONFLICT(patch) DO UPDATE SET first_game = MIN(first_game, excluded.first_game)""",
        (patch, int(created_ms) // 1000))


def focus(con):
    """(патч, начало окна): новейший патч базы, если он ещё не готов, и с какой
    секунды брать игры. Патч готов или он единственный — (None, None); начало
    ещё неизвестно — (патч, None)."""
    ps = freshness.all_patches(con)
    if len(ps) < 2 or freshness.is_ready(con, ps[0], ps[1]):
        return None, None
    row = con.execute('SELECT first_game FROM patch_start WHERE patch = ?',
                      (ps[0],)).fetchone()
    if not row or row[0] is None:
        return ps[0], None
    return ps[0], row[0] - MARGIN


def _utc(ts: int) -> str:
    return time.strftime('%d.%m %H:%M UTC', time.gmtime(ts))


class Window:
    """Начало окна для matchlist (startTime). Одно на круг сбора, общее для
    потоков регионов. focus пересчитывается не чаще раза в REFRESH: новый патч
    может стать готовым посреди круга, а круг идёт сутки, пока жив ключ."""

    def __init__(self, con, days: int, lock, clock=time.time, log=print):
        self.con, self.days, self.lock = con, days, lock
        self.clock, self.log = clock, log
        self.patch = None          # патч, на котором сейчас окно, или None
        self._start = None         # начало окна по патчу (до пола в days)
        self._at = None            # когда пересчитывали
        self._mu = threading.Lock()

    def start(self) -> int:
        now = self.clock()
        floor = int(now - self.days * 86400)
        with self._mu:
            if self._at is None or now - self._at >= REFRESH:
                self._at = now
                with self.lock:            # соединение общее, пишут потоки регионов
                    patch, start = focus(self.con)
                if (patch, start) != (self.patch, self._start):
                    self._say(patch, start, floor)
                self.patch, self._start = patch, start
            start = self._start
        return max(floor, start) if start is not None else floor

    def _say(self, patch, start, floor):
        if patch and start is not None and start > floor:
            self.log(f'[окно] патч {patch} ещё не готов — беру только его игры, '
                     f'с {_utc(start)}', flush=True)
        elif patch:
            why = 'начало его ещё неизвестно' if start is None else 'начало старше окна'
            self.log(f'[окно] патч {patch} ещё не готов, но {why} — '
                     f'окно {self.days} дней', flush=True)
        elif self.patch:
            self.log(f'[окно] патч {self.patch} готов — снова {self.days} дней', flush=True)
