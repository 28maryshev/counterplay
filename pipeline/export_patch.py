# -*- coding: utf-8 -*-
"""
export_patch.py — данные страниц патча на сайте: кто стал сильнее и слабее.

Для каждой пары соседних патчей базы — игры и победы всех заметных связок
«чемпион + роль» на обоих патчах. Что считать сдвигом, решает сайт
(lib/patch-math.ts): здесь только сырые числа.

Файл на патч — patch-16.24.json (номер Data Dragon):
    patch, prev   — сам патч и тот, с которым сравниваем;
    updated       — дата выгрузки;
    matches       — [матчей на прошлом, матчей на этом] в бакете;
    totals[role]  — [все игры роли на прошлом, на этом] — знаменатель пикрейта;
    rows          — [[чемпион, роль, игры0, победы0, игры1, победы1], ...];
    next          — только у самого свежего файла: {patch, coverage} — новый
                    патч, который ещё набирает матчи (доля от порога «готов»),
                    или null.

Файлы отдельные, а не один общий, намеренно: база держит несколько последних
патчей, и старые из неё уходят, а страница, на которую сослались, должна
остаться. Выкладка кладёт новые файлы поверх, прежние на сайте не трогает.

Патч берётся, только когда он ГОТОВ (freshness.pick_patches) — как в тир-листе,
программе и боте: на первых матчах винрейты пляшут.

    py -3.12 pipeline/export_patch.py --db data.db --out C:/Indexcounterplay/data/draft
"""
import argparse
import io
import json
import os
import sqlite3
from datetime import date

from freshness import MAIN_BUCKET, READY_FRACTION, all_patches, coverage, pick_patches

ROLES = ('top', 'jungle', 'mid', 'adc', 'support')
# Как «сейсмограф» бота (bot/cron/metaRadar.js, significantPairs): меньше игр
# или роль не своя — винрейт скачет сам по себе. Менять вместе.
MIN_GAMES = 3000
MIN_ROLE_SHARE = 0.15


def load(con, patch):
    """(чемпион, роль) → (игры, победы) и матчей всего в основном бакете."""
    out, total = {}, 0
    for cid, role, g, w in con.execute(
            """SELECT champion_id, role, SUM(games), SUM(wins) FROM base_wr
               WHERE patch=? AND tier_bucket=? GROUP BY champion_id, role""",
            (patch, MAIN_BUCKET)):
        total += g
        if role in ROLES:
            out[(cid, role)] = (g, w)
    return out, round(total / 10)


def significant(cells):
    """Связки, о которых есть что сказать: игр хватает и роль у чемпиона своя."""
    per_champ = {}
    for (cid, _role), (g, _w) in cells.items():
        per_champ[cid] = per_champ.get(cid, 0) + g
    return {k for k, (g, _w) in cells.items()
            if g >= MIN_GAMES and g / per_champ[k[0]] >= MIN_ROLE_SHARE}


def compare(con, patch, prev, updated):
    now, m1 = load(con, patch)
    was, m0 = load(con, prev)
    keys = sorted(significant(now) & significant(was))
    totals = {r: [sum(g for (_c, x), (g, _w) in cells.items() if x == r)
                  for cells in (was, now)] for r in ROLES}
    return {'patch': patch, 'prev': prev, 'updated': updated, 'matches': [m0, m1],
            'totals': totals,
            'rows': [[c, r, *was[(c, r)], *now[(c, r)]] for c, r in keys],
            'next': None}


def collecting(con, newest_ready):
    """Патч новее готового: сколько он уже набрал, 1.0 — порог «готов»."""
    newer = all_patches(con)[0]
    if newer == newest_ready:
        return None
    cov = coverage(con, newer) / max(1, coverage(con, newest_ready))
    return {'patch': newer, 'coverage': round(min(1.0, cov / READY_FRACTION), 2)}


def main():
    ap = argparse.ArgumentParser(description='Данные страниц патча для сайта')
    ap.add_argument('--db', default='pipeline/data.db')
    ap.add_argument('--out', default='C:/Indexcounterplay/data/draft')
    args = ap.parse_args()

    con = sqlite3.connect(args.db)
    updated = date.today().isoformat()
    patches = pick_patches(con, 99)
    if len(patches) < 2:
        print('сравнивать не с чем: готовых патчей', len(patches))
        return
    for i, (patch, prev) in enumerate(zip(patches, patches[1:])):
        data = compare(con, patch, prev, updated)
        if not data['rows']:
            # Прошлый патч собран не полностью — страница вышла бы пустой.
            print(f'{patch} против {prev}: ни одной связки с выборкой — пропускаю')
            continue
        if i == 0:
            data['next'] = collecting(con, patch)
        with io.open(os.path.join(args.out, f'patch-{patch}.json'), 'w', encoding='utf-8') as f:
            json.dump(data, f, separators=(',', ':'))
        print(f"patch-{patch}.json: против {prev}, связок {len(data['rows'])}, "
              f"матчей {data['matches']}, набирается {data['next']}")


if __name__ == '__main__':
    main()
