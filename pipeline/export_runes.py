# -*- coding: utf-8 -*-
"""
export_runes.py — готовит статику рун/билдов для сервера.

Ответ по паре «чемпион+роль» одинаков для всех пользователей и меняется раз в
патч, поэтому это не API к базе, а НАБОР ГОТОВЫХ JSON: сервер их просто отдаёт,
Cloudflare кэширует на краю сети (мгновенно в любой точке мира), базы на сервере
не нужно вовсе.

    py -3.12 pipeline\\export_runes.py                 # в pipeline\\dist\\stats
    py -3.12 pipeline\\export_runes.py --out C:\\tmp\\stats

Фичи включаются САМИ по мере накопления данных: связка чемпион+роль попадает в
выгрузку только когда набралось MIN_GAMES игр. Чего нет в манифесте — того нет и
в интерфейсе программы.
"""

import argparse
import json
import os
import sqlite3
import tempfile
import time
from collections import defaultdict
from pathlib import Path

# Связки считаются по выжимке, а не по рабочей базе: та на коллекторе
# читается с диска вразброс (export_snapshot.py).
from export_snapshot import snapshot
from export_spells import SpellVs
# Тролл-пики считаются по той же выжимке, сразу после связок.
import export_troll

# ── Пороги: ниже них данные — шум, и мы их не публикуем ────────────────────
MIN_GAMES        = 200   # игр на чемпиона+роль, чтобы вообще показывать руны
MIN_KEYSTONE     = 30    # игр на кейстоун, чтобы он попал в варианты
# И доля: варианты в программе идут по винрейту, и кейстоун, который на этой
# роли почти никто не берёт, выходил первым, если ему повезло. У Эш стрелком так
# стояла Хватка нежити — 117 игр из 268 тысяч (0,04%); всего так было у 103
# связок из 724 (журнал 2026-11-19).
MIN_KEYSTONE_SHARE = 2.0 # % игр связки с этим кейстоуном
# Доли мелких рун — по ним подбор рун в программе берёт только то, что на этом
# чемпионе играют. Реже этого не пишем: файл не раздувается.
MIN_SHARE_OUT    = 1.0   # %
MIN_PAGE         = 40    # игр на конкретную страницу рун (абсолютный минимум)
# Доля страницы внутри кейстоуна. Абсолютного порога мало: у ходового кейстоуна
# десятки тысяч игр, и «лучшая» страница на 65 играх (0.09 %) — это экзотика,
# попавшая наверх по случайности. Требуем, чтобы страницу реально играли.
MIN_PAGE_SHARE   = 0.04  # 4 % игр кейстоуна
MIN_VS_GAMES     = 40    # игр в матчапе, чтобы показывать поправку на оппонента
# Мелкие руны против соперников по линии (perkVs): реже этого руну не пишем —
# подбор рун в программе такие и не ставит (RuneAdvisor.MinShare).
MIN_PERK_VS_SHARE = 3.0  # % игр связки
MIN_BUILD        = 25    # игр на итоговый билд
MIN_ITEM         = 40    # игр на отдельный предмет
K                = 50.0  # сглаживание Лапласа (как в движке пиков)

# ── Сборки: три правила против одной подмены ───────────────────────────────
# Винрейт сборки почти целиком определяется тем, СКОЛЬКО предметов успели
# достроить, а не тем, какие. У Бель'Вет набор из одного предмета даёт 25% побед,
# из шести — 71%: проигрывающий сдаётся на двадцатой минуте, не дособрав. Пока
# кандидаты сортировались по сырому винрейту, наверх поднималась не лучшая
# сборка, а самая поздняя — и панель показывала Ли Сину 64% там, где сам он
# выигрывает 49%.
MIN_BUILD_ROW    = 3     # наборы с одной-двумя играми в разбор не берём
MIN_BUILD_ITEMS  = 4     # набор короче — это обрывок игры, а не сборка
MIN_BUILD_SHARE  = 1.0   # % сборок чемпиона; иначе советуем экзотику на 400 игр
K_DELTA          = 800.0 # ужатие разницы по объёму: 10 пунктов на 400 играх — случайность
PATCH_WINDOW     = 2     # сколько последних патчей агрегируем

# ── Вторая сборка: только если она правда другая и правда выигрывает ──────
# Раньше вторым и третьим вариантом шло всё, что отличалось двумя предметами,
# — и в файлах лежали «вторые» сборки на 4 тыс. игр с разницей −3 пункта или
# те же три предмета в другом порядке. Владелец (02.11): вторую показывать,
# только если она реально есть — высокий винрейт на большом числе игр.
ALT_MIN_GAMES    = 1000  # игр со второй сборкой
ALT_MIN_DELTA    = 0.5   # лучше обычной игры той же длины (после ужатия)
ALT_MAX_GAP      = 3.0   # и не сильно хуже основной: иначе зачем её брать
ALT_MAX_SHARED   = 1     # из первых трёх легендарных общих с основной — не больше
ALT_SEEDS        = 12    # от скольких ходовых предметов растим ядро второй сборки

ROLES = ['top', 'jungle', 'mid', 'adc', 'support']


def load_boots() -> set[int]:
    """Идентификаторы обуви — по метке Boots в данных Riot.

    Запасной список нужен на случай, когда сети нет: без него добивка снова
    начнёт ставить в сборку две пары сапог, а это заметнее любой неточности.
    """
    fallback = {1001, 3006, 3009, 3020, 3047, 3111, 3117, 3158, 2422, 3013}
    try:
        import urllib.request
        ver = json.load(urllib.request.urlopen(
            'https://ddragon.leagueoflegends.com/api/versions.json', timeout=15))[0]
        data = json.load(urllib.request.urlopen(
            f'https://ddragon.leagueoflegends.com/cdn/{ver}/data/en_US/item.json',
            timeout=20))['data']
        ids = {int(k) for k, v in data.items() if 'Boots' in v.get('tags', [])}
        return ids or fallback
    except Exception as e:
        print(f'обувь: список не загрузился ({e}) — беру запасной', flush=True)
        return fallback


BOOTS = load_boots()


def wr(games: int, wins: int) -> float:
    """Сглаженный винрейт в процентах: мало игр → ближе к 50%."""
    return 100.0 * (wins + K / 2) / (games + K)


def wr_lower(games: int, wins: int, z: float = 1.96) -> float:
    """Нижняя граница Уилсона — «винрейт, в котором мы уверены».

    Лучшую страницу нельзя выбирать по обычному винрейту: вариантов перков
    десятки, и максимум из них почти всегда достаётся редкой комбинации,
    которой просто повезло (22 игры и 57% при 50% у самого кейстоуна). Нижняя
    граница штрафует малые выборки, поэтому наверх выходит то, что реально
    работает, а не то, что удачно выпало."""
    if games <= 0:
        return 0.0
    p = wins / games
    d = 1 + z * z / games
    centre = p + z * z / (2 * games)
    margin = z * ((p * (1 - p) / games + z * z / (4 * games * games)) ** 0.5)
    return 100.0 * (centre - margin) / d


def patches(con: sqlite3.Connection) -> list[str]:
    """Последние содержательные патчи (мусорные, <5% объёма, отбрасываем).
    patch — TEXT, поэтому сортируем ЧИСЛЕННО: «16.9» < «16.13»."""
    rows = [(p, g) for p, g in con.execute(
        "SELECT patch, SUM(games) FROM base_wr GROUP BY patch") if p and p[0].isdigit()]
    if not rows:
        return []
    top = max(g for _, g in rows)
    good = [p for p, g in rows if g >= top * 0.05]
    good.sort(key=lambda s: tuple(int(x) for x in s.split('.')))
    return good[-PATCH_WINDOW:]


def q(con, sql, params):
    return con.execute(sql, params).fetchall()


def grow_core(raw_builds, popular: list[int], seed: int | None = None) -> set[int]:
    """Ядро, которое покупают вместе, — растёт по одному предмету.

    Каждый раз берётся тот, что чаще всего докупали к уже набранному: считаются
    все игры, где набранное куплено целиком, хоть бы и с чем-то сверху. Так
    игры не дробятся по точным наборам. Растёт до четырёх предметов, пока за
    ядром не меньше MIN_BUILD игр. Обувь в ядре одна. seed — с какого предмета
    начать (так ищется вторая сборка от другого первого предмета)."""
    rank = {i: n for n, i in enumerate(popular)}
    core: set[int] = {seed} if seed is not None else set()
    has_boots = seed in BOOTS
    while len(core) < 4:
        cnt = defaultdict(int)
        for ids, g, _ in raw_builds:
            s = set(ids)
            if core <= s:
                for i in s - core:
                    if not (has_boots and i in BOOTS):
                        cnt[i] += g
        if not cnt:
            break
        # При равенстве — ходовой предмет: выбор не зависит от порядка строк.
        best = max(cnt, key=lambda i: (cnt[i], -rank.get(i, len(rank))))
        if cnt[best] < MIN_BUILD:
            break
        core.add(best)
        has_boots = has_boots or best in BOOTS
    return core


def core_games(core: set[int], raw_builds, strata: dict):
    """Игры, где ядро куплено целиком: (игры, победы, ожидаемый винрейт).

    Винрейт сравнивается с ожидаемым для длины тех же игр — как у предметов:
    игры с ядром бывают разной длины, и сравнивать их с одной нельзя."""
    g = w = 0
    exp = 0.0
    for ids, rg, rw in raw_builds:
        if core <= set(ids):
            g += rg
            w += rw
            exp += rg * strata.get(len(ids), 50.0)
    return g, w, (exp / g if g else 50.0)


def greedy_core(raw_builds, strata: dict, popular: list[int]):
    """Запасная сборка, когда ни один точный набор не прошёл пороги.

    Ядро — grow_core от пустого; меньше трёх предметов — это не сборка, отдаём
    None. Возвращает (ядро, игры, победы, ожидаемый винрейт).
    """
    core = grow_core(raw_builds, popular)
    if len(core) < 3:
        return None
    return (core, *core_games(core, raw_builds, strata))


def purchase_order(items: list[int], raw_builds, popular: list[int]) -> list[int]:
    """Предметы сборки в порядке покупки.

    Порядка покупки в MATCH-V5 нет (он только в Timeline API), в базе лежит
    итоговый набор. Но игра, кончившаяся на части сборки, — это её начало:
    кто сдался с одним предметом из набора, купил его первым. Поэтому для
    каждого предмета считаются игры, где ВСЁ купленное входит в эту сборку и
    этот предмет среди купленного: первый предмет есть во всех таких играх,
    шестой — только в полных. Чем больше игр, тем раньше предмет.

    Первым всегда идёт легендарный предмет: ботинки дешевле и часто готовы
    раньше него, но «первый предмет» для игрока — это тот, ради которого
    копят (у Шена — Сердце стали), а ботинки докупают по дороге.
    """
    whole = set(items)
    seen = defaultdict(int)
    for ids, g, _ in raw_builds:
        s = set(ids)
        if s <= whole:
            for i in s:
                seen[i] += g
    rank = {i: n for n, i in enumerate(popular)}
    order = sorted(items, key=lambda i: (-seen[i], rank.get(i, len(rank))))
    if order and order[0] in BOOTS:
        first = next((n for n, i in enumerate(order) if i not in BOOTS), None)
        if first:
            order.insert(0, order.pop(first))
    return order


def main_items(items: list[int]) -> set[int]:
    """Основа сборки — первые три легендарных предмета (ботинки не в счёт)."""
    return set([i for i in items if i not in BOOTS][:3])


def fill_to_six(core: set, popular: list[int]) -> list[int]:
    """Сборка, добитая до шести слотов ходовыми предметами чемпиона.

    Группировка идёт по ТОЧНОМУ набору предметов, а полные шестислотовые
    сборки редки и разнообразны — самыми частыми наборами оказываются короткие
    (люди заканчивают игру, не дособрав). В панели и в игровом магазине должен
    быть полный список, а не три иконки."""
    # Обувь в сборке одна. Добивка шла по популярности и спокойно ставила
    # рядом вторую пару — в панели это выглядело как совет купить двое сапог.
    ids = sorted(core)
    has_boots = any(i in BOOTS for i in ids)
    for extra in popular:
        if len(ids) >= 6:
            break
        if extra in ids:
            continue
        if extra in BOOTS:
            if has_boots:
                continue
            has_boots = True
        ids.append(extra)
    return ids


def pick_builds(raw_builds, strata: dict, builds_total: int, items: list[dict],
                it_g: dict, champ_wr: float) -> list[dict]:
    """Основная сборка и, если она правда есть, вторая (с меткой alt)."""
    popular = [i['id'] for i in items]   # уже отсортированы по числу игр

    # Кандидаты: только то, что действительно собирают, и оценка — насколько
    # сборка лучше обычной игры ТОЙ ЖЕ длины, ужатая по объёму.
    cands = []
    for ids, g, w in raw_builds:
        if g < MIN_BUILD or len(ids) < MIN_BUILD_ITEMS:
            continue
        if not builds_total or 100.0 * g / builds_total < MIN_BUILD_SHARE:
            continue
        if len(ids) not in strata:
            continue
        delta = (wr(g, w) - strata[len(ids)]) * (g / (g + K_DELTA))
        cands.append((set(ids), g, w, delta))
    cands.sort(key=lambda c: c[3], reverse=True)

    def build(core: set, g: int, delta: float) -> dict:
        return {
            # В порядке покупки: так их и показывает панель, и так они едут
            # в магазин игры. Раньше шли по номеру предмета.
            'items': purchase_order(fill_to_six(core, popular), raw_builds, popular),
            'core': sorted(core),   # что реально играли вместе (у него и винрейт)
            'games': g,
            # wr остаётся абсолютным процентом: его читают и уже выпущенные
            # версии программы, им нельзя подсунуть разницу вместо винрейта.
            # Но считается он теперь от винрейта самого чемпиона — «с этой
            # сборкой он играет вот так», а не «в этих играх побед было столько».
            'wr': round(champ_wr + delta, 1),
            # Разница отдельным полем: именно её честно показывать в панели.
            'delta': round(delta, 1),
        }

    # Основная — лучший точный набор. Если ни один не прошёл пороги, ядро
    # собираем сами: у чемпионов с разнообразными сборками игры дробятся по
    # точным наборам (у Шена в поддержке самый частый набор из четырёх набирал
    # 0.87% игр, у Пантеона на миде 0.89%), и панель стояла без сборки вовсе —
    # так было у 156 связок из 710.
    builds = []
    if cands:
        core, g, _, delta = cands[0]
        builds.append(build(core, g, delta))
    else:
        fb = greedy_core(raw_builds, strata, popular)
        if fb:
            core, g, w, exp = fb
            builds.append(build(core, g, (wr(g, w) - exp) * (g / (g + K_DELTA))))

    # Вторая — только настоящая: другая основа и хороший винрейт на большом
    # числе игр. Кандидаты — прочие точные наборы и ядра, выращенные от другого
    # первого предмета: по точным наборам другой путь сборки дробится так же,
    # как у Шена основной.
    if builds:
        main = builds[0]
        base = main_items(main['items'])
        alts = [(c, g, d) for c, g, _, d in cands[1:]]
        for seed in popular[:ALT_SEEDS]:
            # Ядро не наберёт игр больше, чем у его первого предмета.
            if seed in BOOTS or seed in base or it_g[seed] < ALT_MIN_GAMES:
                continue
            core = grow_core(raw_builds, popular, seed)
            if len(core) < MIN_BUILD_ITEMS:
                continue
            g, w, exp = core_games(core, raw_builds, strata)
            alts.append((core, g, (wr(g, w) - exp) * (g / (g + K_DELTA))))
        alts.sort(key=lambda a: a[2], reverse=True)
        for core, g, delta in alts:
            # Сначала дешёвые пороги, порядок покупки — только для прошедших.
            if g < ALT_MIN_GAMES or delta < ALT_MIN_DELTA or delta < main['delta'] - ALT_MAX_GAP:
                continue
            alt = build(core, g, delta)
            # Непохожесть — по ОСНОВЕ в порядке покупки: точные наборы,
            # различавшиеся двумя предметами, на деле бывали теми же тремя
            # первыми предметами в другом порядке плюс другие ботинки.
            if len(main_items(alt['items']) & base) > ALT_MAX_SHARED:
                continue
            alt['alt'] = True       # программа показывает вторую строку только с меткой
            builds.append(alt)
            # Выращенное ядро бывает лучше лучшего точного набора (у Квинн в
            # лесу — и по играм, и по винрейту): первой строкой идёт лучшая.
            if alt['delta'] > main['delta']:
                del alt['alt']
                main['alt'] = True
                builds.reverse()
            break
    return builds


def rune_shares(pages) -> tuple[dict, dict, dict]:
    """Как часто берут каждую мелкую руну при этом кейстоуне, в %.

    Основное дерево задано кейстоуном, поэтому его руны — от всех игр
    кейстоуна. Вторичное у страниц разное, и его руны — от игр с тем же
    вторичным деревом: Костяная броня у половины тех, кто взял Решимость, —
    ходовая, даже если Решимость берёт каждый пятый. Реже MIN_SHARE_OUT не пишем.

    Нужны подбору рун в программе: менять руну под состав можно только на ту,
    что на этом чемпионе правда играют, — иначе совет видно как машинный.

    Осколков здесь нет намеренно: осколок стойкости — обычный ситуативный выбор
    для любого чемпиона, и его малая доля (у половины связок меньше 3%) значит
    «редко играют против такого контроля», а не «на этом чемпионе так не играют»."""
    total = 0
    prim = defaultdict(int)
    sub_total = defaultdict(int)
    sub = defaultdict(lambda: defaultdict(int))
    for _, sub_style, perks, _, g, _ in pages:
        main, secondary = perks.split('|')
        total += g
        for p in main.split(',')[1:]:
            prim[int(p)] += g
        sub_total[sub_style] += g
        for p in secondary.split(','):
            sub[sub_style][int(p)] += g

    def pct(counts: dict, of: int) -> dict:
        out = {}
        for k, c in sorted(counts.items(), key=lambda kv: -kv[1]):
            v = round(100.0 * c / of, 1) if of else 0.0
            if v >= MIN_SHARE_OUT:
                out[str(k)] = v
        return out

    # Сами вторичные деревья — от игр кейстоуна: подбор меняет дерево только на
    # то, которое с этим кейстоуном играют (Решимость ради Костяной брони).
    return (pct(prim, total),
            {str(s): pct(m, sub_total[s]) for s, m in sub.items() if pct(m, sub_total[s])},
            pct(sub_total, total))


def keystone_deltas(rows, base_wr_by_ks: dict) -> dict:
    """Поправки кейстоунов против каждого соперника из строк (соперник,
    кейстоун, игры, победы): насколько кейстоун против него лучше или хуже
    обычного, ужатые по объёму. Соперник с малой выборкой — не пишем."""
    by_opp = defaultdict(list)
    for opp, ks, g, w in rows:
        by_opp[opp].append((ks, g, w))

    vs = {}
    for opp, rows in by_opp.items():
        opp_games = sum(g for _, g, _ in rows)
        if opp_games < MIN_VS_GAMES:
            continue
        deltas = []
        for ks, g, w in rows:
            if ks not in base_wr_by_ks or g < 5:
                continue
            temper = g / (g + K)                      # мало игр → доверия мало
            delta = (wr(g, w) - base_wr_by_ks[ks]) * temper
            deltas.append({'id': ks, 'games': g, 'delta': round(delta, 1)})
        if deltas:
            vs[str(opp)] = {'games': opp_games, 'keystones': deltas}
    return vs


def perk_vs(con, champ: int, role: str, ps: list[str]) -> dict:
    """Как связка выигрывает с каждой мелкой руной против каждого соперника по
    линии: {соперник: {g, w, p: {руна: [игры, победы]}}}.

    Владелец (20.11): правила «против наскока — Костяная броня» перевешивают
    руны с лучшим винрейтом — а вдруг те в этом случае сильнее? По этим цифрам
    подбор рун сверяет правило: игры против соперников того же склада с
    предлагаемой руной и с той, что стоит на странице. Склад (наскок / поук)
    знает программа (ChampionTraits), поэтому здесь — по каждому сопернику, а
    складывает она.

    Леса нет: правил по линии у него нет. Кейстоуны (в rune_matchup с 20.11)
    не берём — у них свои поправки. g, w — игры против соперника: мелких рун в
    странице ровно пять, так что это сумма по рунам, делённая на пять."""
    if role == 'jungle':
        return {}
    ph = ','.join('?' * len(ps))
    rows = q(con, f"""SELECT vs_champion_id, perk, SUM(games), SUM(wins) FROM rune_matchup
                      WHERE champion_id=? AND role=? AND patch IN ({ph})
                        AND perk NOT IN (SELECT keystone FROM keystone_wr
                                         WHERE champion_id=? AND role=?)
                      GROUP BY vs_champion_id, perk""", [champ, role, *ps, champ, role])
    by_foe = defaultdict(dict)
    perk_games = defaultdict(int)
    for foe, perk, g, w in rows:
        by_foe[foe][perk] = (g, w)
        perk_games[perk] += g
    total = sum(perk_games.values()) / 5
    keep = {p for p, g in perk_games.items() if total and 100.0 * g / total >= MIN_PERK_VS_SHARE}
    out = {}
    for foe in sorted(by_foe):
        perks = by_foe[foe]
        g = round(sum(x[0] for x in perks.values()) / 5)
        if g < MIN_VS_GAMES:
            continue
        out[str(foe)] = {
            'g': g,
            'w': round(sum(x[1] for x in perks.values()) / 5),
            'p': {str(p): [pg, pw] for p, (pg, pw) in sorted(perks.items()) if p in keep},
        }
    return out


def build_champ_role(con, champ: int, role: str, ps: list[str]) -> dict | None:
    """JSON одной связки чемпион+роль. None — данных мало, не публикуем."""
    ph = ','.join('?' * len(ps))

    total = q(con, f"""SELECT SUM(games), SUM(wins) FROM base_wr
                       WHERE champion_id=? AND role=? AND patch IN ({ph})""",
              [champ, role, *ps])[0]
    games, wins = total[0] or 0, total[1] or 0
    if games < MIN_GAMES:
        return None

    # ── Кейстоуны: основа выбора (самая плотная выборка) ──────────────────
    ks_rows = q(con, f"""SELECT keystone, SUM(games) g, SUM(wins) w FROM keystone_wr
                         WHERE champion_id=? AND role=? AND patch IN ({ph})
                         GROUP BY keystone HAVING g >= ?""",
                [champ, role, *ps, MIN_KEYSTONE])
    if not ks_rows:
        return None

    # «Берут в N%» — от всех игр связки, а не от прошедших порог доли.
    ks_games = sum(g for _, g, _ in ks_rows)
    keystones = []
    for ks, g, w in sorted(ks_rows, key=lambda r: -r[1]):
        if 100.0 * g / ks_games < MIN_KEYSTONE_SHARE:
            continue
        # Все страницы кейстоуна: из всех — доли мелких рун, из ходовых — лучшая.
        all_pages = q(con, f"""SELECT primary_style, sub_style, perks, shards,
                                      SUM(games) g, SUM(wins) w
                               FROM rune_page
                               WHERE champion_id=? AND role=? AND keystone=? AND patch IN ({ph})
                               GROUP BY primary_style, sub_style, perks, shards""",
                      [champ, role, ks, *ps])
        share, sub_share, sub_pick = rune_shares(all_pages)
        # Лучшая страница внутри этого кейстоуна: по сглаженному винрейту,
        # но только среди достаточно ходовых (иначе всплывёт случайная).
        pages = [r for r in all_pages if r[4] >= MIN_PAGE]
        # Отсекаем экзотику: страница должна занимать заметную долю игр кейстоуна.
        # Если после фильтра не осталось ничего (редкий кейстоун) — берём как есть.
        popular = [r for r in pages if r[4] >= g * MIN_PAGE_SHARE]
        pages = popular or pages
        if not pages:
            continue
        best = max(pages, key=lambda r: wr_lower(r[4], r[5]))
        prim, sub, perks, shards, pg, pw = best
        main, secondary = perks.split('|')

        keystones.append({
            'id': ks,
            'games': g,
            'wr': round(wr(g, w), 1),
            'pick': round(100.0 * g / ks_games, 1),
            'page': {
                'primary': prim,
                'sub': sub,
                'perks': [int(x) for x in main.split(',')],
                'secondary': [int(x) for x in secondary.split(',')],
                'shards': [int(x) for x in shards.split(',')],
                'games': pg,
                'wr': round(wr(pg, pw), 1),
            },
            'share': share,
            'subShare': sub_share,
            'subPick': sub_pick,
        })
    if not keystones:
        return None

    # ── Поправка на оппонента ─────────────────────────────────────────────
    # Пары матчапов тонкие (медиана ~60 игр на патч), поэтому НЕ заменяем базу,
    # а даём дельту: насколько кейстоун лучше/хуже обычного против этого врага.
    # Темпер по объёму: мало игр → дельта стремится к нулю.
    vs_raw = q(con, f"""SELECT vs_champion_id, keystone, SUM(games) g, SUM(wins) w
                        FROM keystone_matchup
                        WHERE champion_id=? AND role=? AND patch IN ({ph})
                        GROUP BY vs_champion_id, keystone""",
               [champ, role, *ps])
    base_wr_by_ks = {k['id']: wr(k['games'], round(k['games'] * k['wr'] / 100)) for k in keystones}
    vs = keystone_deltas(vs_raw, base_wr_by_ks)

    # ── Поправка на второго бот-лейнера ───────────────────────────────────
    # Линия на боте два на два, а keystone_matchup — только против оппонента
    # той же роли. Против второго (у стрелка — саппорт, у саппорта — стрелок)
    # кейстоун пишется в rune_matchup (с 20.11). Владелец: «руны на боте
    # должны учитывать пики двух врагов».
    duo_role = {'adc': 'support', 'support': 'adc'}.get(role)
    vs_duo = {}
    if duo_role:
        vs_duo = keystone_deltas(q(con, f"""
            SELECT vs_champion_id, perk, SUM(games) g, SUM(wins) w FROM rune_matchup
            WHERE champion_id=? AND role=? AND vs_role=? AND patch IN ({ph})
              AND perk IN (SELECT keystone FROM keystone_wr WHERE champion_id=? AND role=?)
            GROUP BY vs_champion_id, perk""", [champ, role, duo_role, *ps, champ, role]),
            base_wr_by_ks)

    # ── Предметы и сборки ─────────────────────────────────────────────────
    # Всё считается из одних и тех же строк: и «обычный» винрейт для каждой
    # длины набора, и ожидаемый уровень каждого предмета.
    # Базы по длине считает сама СУБД: перебирать ради них сотни тысяч строк в
    # Python незачем, длина набора выводится из числа запятых.
    strata, builds_total = {}, 0
    for n, g, w in q(con, f"""SELECT (LENGTH(items) - LENGTH(REPLACE(items, ',', '')) + 1) n,
                                     SUM(games) g, SUM(wins) w
                              FROM item_build
                              WHERE champion_id=? AND role=? AND patch IN ({ph})
                              GROUP BY n""", [champ, role, *ps]):
        strata[n] = wr(g, w)
        builds_total += g

    # Наборы, встретившиеся единожды, дальше не нужны: их три четверти по числу
    # строк, но меньше пяти процентов игр. Без них разбор идёт вчетверо быстрее,
    # а числа не двигаются — проверено на выгрузке.
    raw_builds = []
    for b, g, w in q(con, f"""SELECT items, SUM(games) g, SUM(wins) w FROM item_build
                              WHERE champion_id=? AND role=? AND patch IN ({ph})
                              GROUP BY items HAVING g >= ?""",
                     [champ, role, *ps, MIN_BUILD_ROW]):
        ids = [int(x) for x in b.split(',') if x]
        if ids:
            raw_builds.append((ids, g, w))

    champ_wr = wr(games, wins)

    # Ожидаемый винрейт предмета — средний уровень тех сборок, в которых он
    # встречается. Без этого поздний предмет всегда выглядел лучше раннего:
    # до четвёртого предмета доживают в основном выигранные игры, и подбор под
    # врагов честно выбирал «то, что покупают победители последним».
    it_g, it_w, it_exp = defaultdict(int), defaultdict(int), defaultdict(float)
    for ids, g, w in raw_builds:
        level = strata.get(len(ids), 50.0)
        for i in ids:
            it_g[i] += g
            it_w[i] += w
            it_exp[i] += g * level

    items = []
    for i in sorted(it_g, key=lambda x: -it_g[x]):
        g, w = it_g[i], it_w[i]
        if g < MIN_ITEM:
            continue
        delta = (wr(g, w) - it_exp[i] / g) * (g / (g + K_DELTA))
        items.append({
            'id': i, 'games': g,
            # Центрируем на 50, а не на винрейте чемпиона: движок отбирает
            # предметы порогом около пятидесяти, и у чемпиона с 48% иначе
            # отсеивались бы вообще все.
            'wr': round(50.0 + delta, 1),
            'delta': round(delta, 1),
        })
        if len(items) >= 20:
            break
    builds = pick_builds(raw_builds, strata, builds_total, items, it_g, champ_wr)

    pv = perk_vs(con, champ, role, ps)

    spells = [
        {'spells': [int(x) for x in s.split(',')], 'games': g, 'wr': round(wr(g, w), 1)}
        for s, g, w in q(con, f"""SELECT spells, SUM(games) g, SUM(wins) w FROM spell_wr
                                  WHERE champion_id=? AND role=? AND patch IN ({ph})
                                  GROUP BY spells HAVING g >= ?
                                  ORDER BY g DESC LIMIT 3""",
                         [champ, role, *ps, MIN_BUILD])
    ]

    return {
        'champion': champ,
        'role': role,
        'patches': ps,
        'games': games,
        'wr': round(wr(games, wins), 1),
        'keystones': keystones,
        'vs': vs,
        # Только у стрелка и саппорта и только когда есть что сказать: в
        # остальных файлах поля нет вовсе.
        **({'vsDuo': vs_duo} if vs_duo else {}),
        **({'perkVs': pv} if pv else {}),
        'items': items,
        'builds': builds,
        'spells': spells,
    }


def main():
    ap = argparse.ArgumentParser(description='Экспорт рун/билдов в статику для сервера')
    ap.add_argument('--db',  default=str(Path(__file__).with_name('data.db')))
    ap.add_argument('--out', default=str(Path(__file__).parent / 'dist' / 'stats'))
    # Где держать прежний troll.json (export_troll.run): на коллекторе —
    # cache/troll, чтобы тяжёлая выжимка всех патчей шла раз в сутки, а не на
    # каждой публикации. Без него — считать каждый раз (проверки, разработка).
    ap.add_argument('--troll-cache', default=None)
    args = ap.parse_args()

    src = sqlite3.connect(f'file:{args.db}?mode=ro', uri=True)
    ps = patches(src)
    if not ps:
        raise SystemExit('в базе нет патчей')
    patch = ps[-1]
    print(f'патчи в выгрузке: {", ".join(ps)}', flush=True)
    champs = [r[0] for r in src.execute(
        'SELECT DISTINCT champion_id FROM base_wr ORDER BY champion_id')]
    src.close()

    out = Path(args.out) / 'v1' / patch
    out.mkdir(parents=True, exist_ok=True)

    manifest_entries = []
    role_games = {}   # champ → {role: games} — для выбора основной роли
    written = 0
    # Выжимка — во временной папке, не в --out: тот целиком уезжает на сайт.
    with tempfile.TemporaryDirectory(prefix='cp-runes-') as tmp:
        t0 = time.monotonic()
        con = snapshot(args.db, ps, Path(tmp) / 'snap.db',
                       log=lambda s: print(s, flush=True))
        size = (Path(tmp) / 'snap.db').stat().st_size / 1e6
        print(f'выжимка готова: {time.monotonic() - t0:.0f} с, {size:.0f} МБ', flush=True)
        # Заклинания против врагов — своей выжимкой по всей базе. Упала — руны
        # всё равно уезжают: без раздела программа пару просто не показывает.
        t0, spells = time.monotonic(), None
        try:
            spells = SpellVs(args.db, ps, Path(tmp))
            print(f'заклинания против врагов: {time.monotonic() - t0:.0f} с', flush=True)
        except Exception as e:
            print(f'заклинания против врагов НЕ посчитаны: {e!r}', flush=True)
        t0 = time.monotonic()
        try:
            for champ in champs:
                for role in ROLES:
                    data = build_champ_role(con, champ, role, ps)
                    if not data:
                        continue
                    if spells and (vs := spells.of(champ, role)):
                        data['spellVs'] = vs
                    (out / f'{champ}-{role}.json').write_text(
                        json.dumps(data, separators=(',', ':')), encoding='utf-8')
                    manifest_entries.append(f'{champ}-{role}')
                    role_games.setdefault(champ, {})[role] = data['games']
                    written += 1
            print(f'связки посчитаны: {time.monotonic() - t0:.0f} с', flush=True)
        finally:
            con.close()
            if spells:
                spells.close()

    # Тролл-пики (режим программы для нормалов) — своей выжимкой по ВСЕМ
    # патчам базы, не по окну рун (export_troll.run). Упали — руны всё равно
    # уезжают: режим без файла просто молчит.
    try:
        export_troll.run(args.db, Path(args.out) / 'v1',
                         Path(args.troll_cache) if args.troll_cache else None,
                         log=lambda m: print(m, flush=True))
    except Exception as e:
        print(f'тролл-пики НЕ выгружены: {e!r}', flush=True)

    # Основная роль каждого чемпиона (где больше игр). Нужна там, где клиент не
    # раскрывает позицию: custom games, блайнд — руны всё равно показываем.
    main_role = {str(c): max(rg, key=rg.get) for c, rg in role_games.items()}

    manifest = {
        'version': 1,
        'patch': patch,
        'patches': ps,
        'available': manifest_entries,   # чего тут нет — того нет и в интерфейсе
        'mainRole': main_role,           # champ → роль с наибольшей выборкой
        'thresholds': {'minGames': MIN_GAMES, 'minVsGames': MIN_VS_GAMES},
    }
    (Path(args.out) / 'v1' / 'manifest.json').write_text(
        json.dumps(manifest, separators=(',', ':')), encoding='utf-8')

    size = sum(f.stat().st_size for f in out.glob('*.json')) / 1e6
    print(f'выгружено связок чемпион+роль: {written} ({size:.1f} МБ)')
    print(f'манифест: {Path(args.out) / "v1" / "manifest.json"}')
    if written == 0:
        print('\n[!] Пусто: данных о рунах ещё нет. Запусти сбор (collect.py) —')
        print('    фичи включатся сами, как только наберётся выборка.')


if __name__ == '__main__':
    main()
