# -*- coding: utf-8 -*-
"""
export_spells.py — какие заклинания призывателя берут против каких врагов:
раздел "spellVs" в файлах связок (зовёт export_runes, читает программа).

Владелец (31.12.2026): заклинания берут «не по последним патчам, не по
винрейтам, а в целом по всей базе игр»; «какие чаще берут против определённых
чемпионов»; подбор пусть появится, «только когда наберётся нужная база».
Поэтому всё считается по ВСЕМ патчам рабочей базы, а не по окну рун.

Что кладётся связке «чемпион + роль»:
  base — ходовые пары: доля игр по всей базе и винрейт в патчах окна;
  foes — враг → во сколько раз чаще обычного берут каждую пару из base.

«Чаще обычного» — против ожидания: если бы каждый чемпион роли брал свои пары
как всегда. Без этого против врага, под которого берут Эзреаля, «чаще» выходило
бы Изнурение самого Эзреаля. Сперва по всей роли (игр много), потом поправка
самого чемпиона; обе прижаты к обычному, пока игр мало (K_ROLE, K_OWN).

Порог: у роли против врага не меньше MIN_FOE игр — иначе врага в файле нет, а
без любого из пяти программа пару не показывает. 3000, а не 1000: проверка на
23 тыс. матчей (31.12) — на 1000 игр случайна каждая третья замена ходовой
пары, на 3000 — четвёртая. Набирается за один-два дня сбора.
"""
import sqlite3
from collections import defaultdict
from pathlib import Path

MIN_FOE = 3000     # игр роли против врага
MIN_PAIR = 200     # игр чемпиона с парой за всю базу
MIN_SHARE = 0.02   # и доля его игр
MAX_PAIRS = 5
K_ROLE = 50        # ожидаемых игр, на которых поправка роли верит себе наполовину
K_OWN = 100        # то же для поправки самого чемпиона


class SpellVs:
    """Считает разделы. tmp — папка под выжимку (её убирает зовущий)."""

    def __init__(self, db: str, recent: list[str], tmp: Path):
        con = self.con = sqlite3.connect(str(Path(tmp) / 'spells.db'), uri=True)
        con.execute('PRAGMA journal_mode=OFF')
        con.execute('PRAGMA synchronous=OFF')
        con.execute('PRAGMA cache_size=-65536')
        con.execute('ATTACH DATABASE ? AS src', (f'file:{db}?mode=ro',))
        con.execute('CREATE TABLE main.vs (champ, role, foe, spells, g, '
                    'PRIMARY KEY (champ, role, foe, spells)) WITHOUT ROWID')
        # Таблица собирается с 31.12.2026: в базе старше её нет.
        if con.execute("SELECT 1 FROM src.sqlite_master WHERE name='spell_matchup'").fetchone():
            con.execute('INSERT INTO main.vs SELECT champion_id, role, vs_champion_id, spells, SUM(games) '
                        'FROM src.spell_matchup NOT INDEXED GROUP BY 1, 2, 3, 4 ORDER BY 1, 2, 3, 4')
        con.commit()

        # Как часто чемпион берёт пару обычно — по тем же играм, что и «против».
        usual, total = defaultdict(int), defaultdict(int)
        for c, r, s, g in con.execute('SELECT champ, role, spells, SUM(g) FROM vs GROUP BY 1, 2, 3'):
            usual[c, r, s] = g
            total[c, r] += g
        self.usual = {k: g / total[k[0], k[1]] for k, g in usual.items()}
        pairs = defaultdict(list)
        for (c, r, s), share in self.usual.items():
            pairs[c, r].append((s, share))

        # Роль против врага: сколько раз пару взяли и сколько ждали.
        self.games, seen, wait = defaultdict(int), defaultdict(int), defaultdict(float)
        for r, foe, s, g in con.execute('SELECT role, foe, spells, SUM(g) FROM vs GROUP BY 1, 2, 3'):
            seen[r, foe, s] = g
            self.games[r, foe] += g
        for c, r, foe, g in con.execute('SELECT champ, role, foe, SUM(g) FROM vs GROUP BY 1, 2, 3'):
            for s, share in pairs[c, r]:
                wait[r, foe, s] += g * share
        self.role = {k: (seen[k] + K_ROLE) / (w + K_ROLE) for k, w in wait.items()}

        # Ходовые пары: доля — по всей базе, винрейт — по патчам окна.
        ph = ','.join('?' * len(recent))
        self.base = defaultdict(list)
        for c, r, s, g, rg, rw in con.execute(
                f'SELECT champion_id, role, spells, SUM(games), '
                f'SUM(CASE WHEN patch IN ({ph}) THEN games END), SUM(CASE WHEN patch IN ({ph}) THEN wins END) '
                'FROM src.spell_wr NOT INDEXED GROUP BY 1, 2, 3', [*recent, *recent]):
            self.base[c, r].append((s, g, rg or 0, rw or 0))
        con.commit()
        con.execute('DETACH DATABASE src')

    def close(self):
        self.con.close()

    def of(self, champ: int, role: str) -> dict | None:
        """Раздел связки. None — ни против одного врага игр ещё не хватает."""
        rows = self.base.get((champ, role), [])
        n = sum(g for _, g, _, _ in rows)
        top = sorted((x for x in rows if x[1] >= MIN_PAIR and x[1] >= n * MIN_SHARE),
                     key=lambda x: -x[1])[:MAX_PAIRS]
        if not top:
            return None
        rg, rw = sum(x[2] for x in rows), sum(x[3] for x in rows)
        mean = 100 * rw / rg if rg else 50.0

        own, own_n = defaultdict(int), defaultdict(int)
        for foe, s, g in self.con.execute('SELECT foe, spells, g FROM vs WHERE champ = ? AND role = ?', (champ, role)):
            own[foe, s] = g
            own_n[foe] += g

        foes = {}
        for (r, foe), g in self.games.items():
            if r != role or g < MIN_FOE:
                continue
            lifts = []
            for s, *_ in top:
                lift = self.role.get((role, foe, s), 1.0)
                wait = own_n[foe] * self.usual.get((champ, role, s), 0) * lift
                lifts.append(round(lift * (own[foe, s] + K_OWN) / (wait + K_OWN), 2))
            foes[str(foe)] = lifts
        if not foes:
            return None
        return {
            'base': [{'spells': [int(x) for x in s.split(',')], 'share': round(g / n, 4),
                      # Мало свежих игр — винрейт чемпиона: он пару не двигает.
                      'wr': round(100 * w / k if k >= MIN_PAIR else mean, 1)} for s, g, k, w in top],
            'foes': foes,
        }
