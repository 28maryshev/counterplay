# -*- coding: utf-8 -*-
"""
export_troll.py — тролл-пики для режима «Тролл-пики» в программе (нормалы).

Владелец (09.12.2026): «в настройках можно переключиться, и твой драфт меняется
на троллинг-пики… выбирать из матчей супер редкие пики и сборки для этих
чемпионов: Эш саппорт, Джин лес, Тимо саппорт, Джин топ, Кеннен АДК… и эти
пики всё равно должны немного подходить для драфта».

Тролл-пик здесь двух видов, оба — из наших же матчей:

- **role** — чемпион не на своей роли: на ней меньше ROLE_MAX_CHAMP_SHARE его
  игр, и сама роль его почти не видит (меньше ROLE_MAX_ROLE_SHARE её игр — это
  ниже порога, с которым движок вообще считает чемпиона кандидатом роли). Игр
  хватает на руны и сборку, побеждают не совсем безнадёжно. Сборка — та, что
  на этой роли и собирают (у Тимо саппорта — Злоба и Мучения Лиандри): файл
  связки и так лежит на сайте, в troll.json — только ссылка. Нет файла (игр
  мало, страницы рун дробятся — AP-Рэйкан на миде) — свой файл по порогам
  RELAXED прямо в troll.json.
- **build** — чемпион на своей роли, но со сборкой не своего класса (AP-Твич,
  летальный Дариус, крит-Кейл): класс предметов, который у него на роли
  меньше BUILD_MAX_CLASS_SHARE, а игр с такой сборкой не меньше
  BUILD_MIN_GAMES. Файл связки с этой сборкой вместо ходовой — прямо в
  troll.json.

Движок программы берёт тролл-пики своей роли кандидатами и ставит их по
тому же счёту, что обычные (матчапы, синергия, дыры состава), — так они
«немного подходят драфту».

Зовётся из export_runes.main по той же выжимке (export_snapshot): второй
проход по рабочей базе на коллекторе стоил бы ещё минуты чтения с диска.
Файл — <out>/v1/troll.json, рядом с manifest.json; сайт отдаёт его тем же
маршрутом /api/stats/v1/…
"""
import json
import math
from pathlib import Path
from collections import defaultdict

# ── Пороги. Числа на глаз по выжимке 16.22–16.23 (3,5 млн матчей), журнал
# 2026-12-09-troll-picks: ~70 пиков вида role и ~40 вида build на роль-другую.
ROLE_MIN_GAMES = 300          # игр связки за окно патчей: на меньшем руны и сборка — шум
ROLE_MAX_CHAMP_SHARE = 0.15   # доля игр чемпиона на этой роли: выше — это его роль
ROLE_MAX_ROLE_SHARE = 0.003   # доля игр роли: выше — пик уже просто непопулярный, не тролль
# Классика тролля из сообщества — разрешено чуть чаще (до CLASSIC_MAX_ROLE_SHARE):
# Эш и Тимо саппорты, Тимо в лесу, Мальфит на миде и саппорте берут
# в 0,35–0,55% игр роли, а для игроков это и есть «тролл-пик» (Эш и Тимо
# саппортов владелец назвал первыми).
CLASSIC = {
    (22, 'support'),   # Эш
    (17, 'support'),   # Тимо
    (17, 'jungle'),
    (54, 'support'),   # Мальфит
    (54, 'mid'),
    (45, 'support'),   # Вейгар
    (35, 'support'),   # Шако
    (517, 'support'),  # Сайлас
    (202, 'jungle'),   # Джин — владелец назвал первым; по 4 патчам 39,8% побед
}
CLASSIC_MAX_ROLE_SHARE = 0.008

# В режиме — только пики с необычной сборкой (novel от TROLL_MIN_NOVEL) и
# известные сборки сообщества (meme). Владелец (09.12, дважды): «очень много
# персонажей на саппортах просто Диана в AP, Зиггс в AP» — офф-роль с обычной
# для роли сборкой (маг-саппорт) не тролль, надбавка за необычность лишь
# опускала её вниз списка. На выжимке четырёх патчей при 0,5 остаётся 26–47
# пиков на роль (саппорт 34, лес 27, АДК 26). Исключение — OWNER_PICKS: пики
# из первого сообщения владельца, по правилу выпали бы Тимо-саппорт (обычный
# AP) и Джин в лесу (обычный крит).
TROLL_MIN_NOVEL = 0.5
OWNER_PICKS = {(22, 'support'), (17, 'support'), (202, 'jungle'), (202, 'top'), (85, 'adc')}


def keep_pick(p: dict) -> bool:
    """Идёт ли пик в troll.json: со сборкой и сборка необычна (или известна,
    или пик назван владельцем)."""
    return bool(p.get('build')) and (p.get('novel', 0) >= TROLL_MIN_NOVEL or bool(p.get('meme'))
                                     or (p['c'], p['r']) in OWNER_PICKS)
MIN_WR = 41.5                 # % побед: тролль, но не подарок врагу
MIN_WR_CLASSIC = 39.0         # классике — ниже: Джин в лесу по всем 4 патчам 39,8% (16.20 — 38%, 16.23 — 43%)
SMITE = 11                    # Кара: в лесу без неё — не лес, а разметка Riot ошиблась
JUNGLE_MIN_SMITE = 0.9
LANE_MAX_SMITE = 0.1

BUILD_MIN_ROLE_GAMES = 3000   # своя роль: игр столько, что «необычная сборка» отличима от шума
BUILD_MAX_CLASS_SHARE = 0.08  # класс предметов, который чемпион на роли почти не собирает
BUILD_MIN_GAMES = 150         # игр со сборкой этого класса
BUILD_CLASS_MAJORITY = 0.66   # сборка «этого класса» — две трети её легендарных предметов
BUILD_MIN_ITEMS = 3           # и их не меньше трёх (короче — обрывок игры)

# Класс предмета — по характеристикам из Data Dragon. «Чародей» — лечение и
# щиты союзникам. Предметы поддержки всей команды (Медальон, Клятва рыцаря,
# Зик, Бандл-трубы) не в счёт ни одному классу: их берут саппорты любого
# склада, и у Лулу с Нами они выходили «необычной танк-сборкой».
CLASS_NAMES = ('ap', 'ad', 'mk', 'tank', 'ench')
TEAM_UTILITY = {3050, 3109, 3190, 2524}


def item_classes(items: dict) -> dict[int, str]:
    """id → класс для завершённых легендарных предметов Ущелья.

    items — раздел data из item.json Data Dragon. ap — сила умений, ad —
    атака (брузеры и летальность вместе), mk — стрелок (крит и скорость
    атаки), tank — здоровье и защита, ench — лечение и щиты. hybrid (атака
    и сила умений сразу: Гинсу, Штык) и util (поддержка команды) классом
    сборки не считаются."""
    out = {}
    for k, v in items.items():
        if not v.get('maps', {}).get('11') or v.get('into'):
            continue
        gold = v.get('gold', {})
        if not gold.get('purchasable') or gold.get('total', 0) < 2000:
            continue
        tags = set(v.get('tags', []))
        if 'Boots' in tags:
            continue
        s = v.get('stats', {})
        ap = s.get('FlatMagicDamageMod', 0)
        ad = s.get('FlatPhysicalDamageMod', 0)
        crit = s.get('FlatCritChanceMod', 0)
        asp = s.get('PercentAttackSpeedMod', 0)
        hp = s.get('FlatHPPoolMod', 0) + s.get('FlatArmorMod', 0) + s.get('FlatSpellBlockMod', 0)
        base = int(k) % 10000    # 32xxxx — те же предметы с другим номером
        if base in TEAM_UTILITY:
            c = 'util'
        elif 'Damage' in tags and ap and ad:
            c = 'hybrid'
        elif crit:
            c = 'mk'
        elif ap >= 40 or ('SpellDamage' in tags and ap and 'ManaRegen' not in tags):
            c = 'ap'
        elif 'ManaRegen' in tags or base == 3222:   # Благословение Микаэля — без маны
            c = 'ench'
        elif ad or 'Damage' in tags:
            c = 'mk' if asp >= 0.3 else 'ad'
        elif asp >= 0.3:
            c = 'mk'
        elif hp:
            c = 'tank'
        else:
            continue
        out[int(k)] = c
    return out


def load_items() -> dict:
    """Раздел data item.json свежего Data Dragon. Нет сети — пусто: тогда
    тролл-сборок в выгрузке нет, тролл-роли остаются, старые предметы не
    отсеиваются."""
    try:
        import urllib.request
        ver = json.load(urllib.request.urlopen(
            'https://ddragon.leagueoflegends.com/api/versions.json', timeout=15))[0]
        return json.load(urllib.request.urlopen(
            f'https://ddragon.leagueoflegends.com/cdn/{ver}/data/en_US/item.json',
            timeout=20))['data']
    except Exception as e:
        print(f'тролл-пики: справочник предметов не загрузился ({e}) — без тролл-сборок', flush=True)
        return {}


def load_item_classes() -> dict[int, str]:
    """Классы предметов свежего Data Dragon (load_items)."""
    return item_classes(load_items())


def wr(games: int, wins: int) -> float:
    return 100.0 * wins / games if games else 50.0


def build_class(ids: list[int], cls: dict[int, str]) -> str | None:
    """Класс сборки: тот, что у двух третей её легендарных предметов."""
    cs = [cls[i] for i in ids if cls.get(i) in CLASS_NAMES]
    if len(cs) < BUILD_MIN_ITEMS:
        return None
    top = max(set(cs), key=cs.count)
    return top if cs.count(top) / len(cs) >= BUILD_CLASS_MAJORITY else None


# Пороги export_runes для связки, у которой обычного файла нет (own_stats):
# игр мало, и страницы рун дробятся — у Рэйкана на миде 565 игр с
# Электрокутом, а ни одна страница не набирала MIN_PAGE = 40, и связка с
# чистым AP-Рэйканом выпадала из тролл-пиков (владелец спросил о нём 09.12;
# так выпадали 6 из 402: ещё Удир на миде, Тарик и Релл на топе, Ког'Мао в
# лесу, Рэйкан на топе). Для тролля лучшая страница из редких лучше никакой.
RELAXED = {
    'MIN_GAMES': ROLE_MIN_GAMES,
    'MIN_KEYSTONE': 15,
    'MIN_PAGE': 8,
    'MIN_PAGE_SHARE': 0.0,
    'MIN_BUILD': 10,
    'MIN_ITEM': 15,
}


def slim(stats: dict) -> dict:
    """Файл связки без того, что программе в тролл-режиме не нужно: подбора
    рун и сборки под состав у тролля нет — значит, не нужны ни поправки
    против соперников, ни доли мелких рун, ни ходовые предметы. Два
    кейстоуна, сборки, спеллы — около полукилобайта на пик вместо десятков."""
    stats = dict(stats)
    for heavy in ('vs', 'vsDuo', 'perkVs'):
        stats.pop(heavy, None)
    stats['vs'] = {}
    stats['items'] = []
    stats['keystones'] = [{k: v for k, v in ks.items() if k not in ('share', 'subShare', 'subPick')}
                          for ks in stats.get('keystones', [])[:2]]
    return stats


class relaxed:
    """Пороги export_runes — мягкие (RELAXED, поверх — extra) на время блока
    и обратно в любом случае: следом по тем же функциям считаются обычные
    связки."""
    def __init__(self, **extra):
        self.values = {**RELAXED, **extra}

    def __enter__(self):
        import export_runes as er
        self.er, self.old = er, {k: getattr(er, k) for k in self.values}
        for k, v in self.values.items():
            setattr(er, k, v)
        return er

    def __exit__(self, *exc):
        for k, v in self.old.items():
            setattr(self.er, k, v)
        return False


def relaxed_stats(con, champ: int, role: str, ps: list[str]) -> dict | None:
    """Файл связки по порогам RELAXED — для офф-роли, у которой обычного
    файла нет."""
    with relaxed() as er:
        data = er.build_champ_role(con, champ, role, ps)
    return slim(data) if data and data.get('builds') else None


def role_picks(con, ps: list[str], available: set[str], own_stats=None) -> list[dict]:
    """Чемпионы не на своей роли (вид role). available — связки, чьи файлы
    уже выгружены: сборку и руны программа берёт из них. Связке без файла
    own_stats(champ, role) собирает свой (relaxed_stats) — он едет в
    troll.json полем stats; не собрал или own_stats нет — связки в списке нет."""
    ph = ','.join('?' * len(ps))
    rows = con.execute(f"""SELECT champion_id, role, SUM(games), SUM(wins) FROM base_wr
                           WHERE patch IN ({ph}) GROUP BY champion_id, role""", ps).fetchall()
    champ_total, role_total, main_role = defaultdict(int), defaultdict(int), {}
    for c, r, g, _ in rows:
        champ_total[c] += g
        role_total[r] += g
        if g > main_role.get(c, ('', -1))[1]:
            main_role[c] = (r, g)
    smite = defaultdict(lambda: [0, 0])
    for c, r, sp, g in con.execute(f"""SELECT champion_id, role, spells, SUM(games) FROM spell_wr
                                        WHERE patch IN ({ph}) GROUP BY champion_id, role, spells""", ps):
        s = smite[(c, r)]
        s[1] += g
        if str(SMITE) in sp.split(','):
            s[0] += g

    out = []
    for c, r, g, w in rows:
        if g < ROLE_MIN_GAMES or main_role[c][0] == r:
            continue
        share, role_share = g / champ_total[c], g / role_total[r]
        cap = CLASSIC_MAX_ROLE_SHARE if (c, r) in CLASSIC else ROLE_MAX_ROLE_SHARE
        floor = MIN_WR_CLASSIC if (c, r) in CLASSIC else MIN_WR
        if share > ROLE_MAX_CHAMP_SHARE or role_share > cap or wr(g, w) < floor:
            continue
        sm, st = smite[(c, r)]
        sm = sm / st if st else 0.0
        if sm < JUNGLE_MIN_SMITE if r == 'jungle' else sm > LANE_MAX_SMITE:
            continue
        own = None
        if f'{c}-{r}' not in available:
            own = own_stats(c, r) if own_stats else None
            if own is None:
                continue
        out.append({
            'c': c, 'r': r, 'kind': 'role',
            'games': g, 'wr': round(wr(g, w), 1),
            'share': round(100 * share, 2),          # % игр чемпиона
            'roleShare': round(100 * role_share, 3), # % игр роли
            # Насколько редко, 0…1: 1 — один из десяти тысяч на роли, 0 — у
            # потолка доли. Движок чуть поднимает редких (TROLL_RARE).
            'rare': round(min(1.0, max(0.0, math.log(CLASSIC_MAX_ROLE_SHARE / role_share)
                                         / math.log(CLASSIC_MAX_ROLE_SHARE / 0.0001))), 2),
            **({'stats': own} if own else {}),
        })
    return out


def combo_builds(con, c: int, r: str, ps: list[str], cls: dict[int, str], min_row: int | None = None):
    """Сборки связки, разложенные по классам: (strata — винрейт по длине
    набора, share — доли классов по предметам, by_cls — класс → строки
    сборок этого класса (ids, игры, победы), всего игр сборок). min_row —
    наборы реже этого не берутся (по умолчанию MIN_BUILD_ROW export_runes;
    сборкам сообщества — 1: редкая сборка почти вся из уникальных наборов)."""
    from export_runes import MIN_BUILD_ROW
    if min_row is None:
        min_row = MIN_BUILD_ROW
    ph = ','.join('?' * len(ps))
    raw, strata_g, strata_w, total_g = [], defaultdict(int), defaultdict(int), 0
    for b, g, w in con.execute(f"""SELECT items, SUM(games), SUM(wins) FROM item_build
                                   WHERE champion_id=? AND role=? AND patch IN ({ph})
                                   GROUP BY items""", [c, r, *ps]):
        ids = [int(x) for x in b.split(',') if x]
        strata_g[len(ids)] += g
        strata_w[len(ids)] += w
        total_g += g
        if ids and g >= min_row:
            raw.append((ids, g, w))
    strata = {n: wr(strata_g[n], strata_w[n]) for n in strata_g}
    # Доли классов на роли — по предметам всех сборок, взвешенно играми.
    share, by_cls = defaultdict(float), defaultdict(list)
    for ids, g, w in raw:
        cs = [cls[i] for i in ids if cls.get(i) in CLASS_NAMES]
        for x in cs:
            share[x] += g / len(cs)
        k = build_class(ids, cls)
        if k:
            by_cls[k].append((ids, g, w))
    return strata, share, by_cls, total_g


def with_class_build(stats: dict, rows, strata: dict, k: str, cls: dict[int, str]) -> dict | None:
    """Файл связки, где ходовая сборка заменена сборкой класса k — она
    строится как ходовая у export_runes (ядро, которое покупают вместе,
    добитое до шести ходовыми предметами ТЕХ ЖЕ сборок, в порядке покупки).
    Ядро меньше BUILD_MIN_ITEMS — None."""
    from export_runes import purchase_order, fill_to_six, grow_core, core_games
    it = defaultdict(int)
    for ids, rg, _ in rows:
        for i in ids:
            it[i] += rg
    popular = sorted(it, key=lambda i: -it[i])
    core = grow_core(rows, popular)
    if len(core) < BUILD_MIN_ITEMS:
        return None
    cg, cw, exp = core_games(core, rows, strata)
    delta = (100.0 * cw / cg - exp) * (cg / (cg + 800.0)) if cg else 0.0
    stats = dict(stats)
    stats['builds'] = [{
        'items': purchase_order(fill_to_six(core, popular), rows, popular),
        'core': sorted(core),
        'games': cg,
        'wr': round(stats['wr'] + delta, 1),
        'delta': round(delta, 1),
    }]
    # Ходовые предметы чемпиона (для подбора под врагов) троллю не нужны —
    # они утянули бы сборку к обычной; slim их и убирает.
    return slim(stats)


def build_picks(con, ps: list[str], cls: dict[int, str], stats_of) -> list[dict]:
    """Своя роль, чужой класс сборки (вид build). stats_of(champ, role) —
    файл связки из export_runes.build_champ_role; в нём ходовая сборка
    заменяется необычной."""
    if not cls:
        return []
    ph = ','.join('?' * len(ps))
    big = [(c, r, g) for c, r, g in con.execute(
        f"""SELECT champion_id, role, SUM(games) g FROM base_wr WHERE patch IN ({ph})
            GROUP BY champion_id, role HAVING g >= ?""", [*ps, BUILD_MIN_ROLE_GAMES])]
    out = []
    for c, r, _ in big:
        strata, share, by_cls, _ = combo_builds(con, c, r, ps, cls)
        total = sum(share.values())
        if not total:
            continue
        best = None
        for k, rows in by_cls.items():
            g = sum(x[1] for x in rows)
            if share[k] / total >= BUILD_MAX_CLASS_SHARE or g < BUILD_MIN_GAMES:
                continue
            if best is None or g > best[1]:
                best = (k, g, rows)
        if best is None:
            continue
        k, g, rows = best
        stats = stats_of(c, r)
        stats = stats and with_class_build(stats, rows, strata, k, cls)
        if not stats:
            continue
        out.append({
            'c': c, 'r': r, 'kind': 'build', 'cls': k,
            'games': g, 'wr': round(wr(g, sum(x[2] for x in rows)), 1),
            'clsShare': round(100 * share[k] / total, 1),
            'rare': round(min(1.0, max(0.0, 1 - share[k] / total / BUILD_MAX_CLASS_SHARE)), 2),
            'stats': stats,
        })
    return out


# ── Сборки сообщества ─────────────────────────────────────────────────────
# Известные тролль-сборки из гайдов и подборок сообщества (владелец, 09.12:
# «посмотри гайды на сайтах со сборками… необычные пики, которые там собрали
# популярность; можно добавлять заскриптованные пики+сборки»). Список —
# каталог в 224 сборки патчей 26.05–26.24, сверенный с нашими матчами
# (журнал 2026-12-09-troll-picks): оставлены только те, что для чемпиона на
# этой роли правда необычны (меньше 15% его сборок там) и у которых у нас от
# COMMUNITY_MIN_GAMES игр. Сама сборка, руны и спеллы — из наших матчей.
# Четвёртое число — оценка гайда (0 — Iron … 5 — Diamond): у связки с
# несколькими известными сборками главной идёт лучшая.
COMMUNITY = [
    (51, 'adc', 'ad', 5),                     # Кейтлин: 1569 игр сборки, 0.2% сборок чемпиона на роли
    (51, 'mid', 'ad', 5),                     # Кейтлин: 276 игр сборки, 3.4% сборок чемпиона на роли
    (107, 'jungle', 'mk', 5),                 # Ренгар: 8076 игр сборки, 4.7% сборок чемпиона на роли
    (14, 'mid', 'ap', 5),                     # Сион: 48 игр сборки, 0.1% сборок чемпиона на роли
    (14, 'top', 'ap', 5),                     # Сион: 74 игр сборки, 0.0% сборок чемпиона на роли
    (2, 'mid', 'mk', 4),                      # Олаф: 171 игр сборки, 7.5% сборок чемпиона на роли
    (2, 'top', 'mk', 4),                      # Олаф: 3052 игр сборки, 2.7% сборок чемпиона на роли
    (80, 'jungle', 'mk', 4),                  # Пантеон: 282 игр сборки, 0.5% сборок чемпиона на роли
    (80, 'mid', 'mk', 4),                     # Пантеон: 398 игр сборки, 0.8% сборок чемпиона на роли
    (80, 'top', 'mk', 4),                     # Пантеон: 630 игр сборки, 0.4% сборок чемпиона на роли
    (157, 'mid', 'tank', 4),                  # Ясуо: 125 игр сборки, 0.0% сборок чемпиона на роли
    (84, 'top', 'ad', 3),                     # Акали: 186 игр сборки, 0.3% сборок чемпиона на роли
    (39, 'mid', 'ap', 3),                     # Ирелия: 1795 игр сборки, 1.4% сборок чемпиона на роли
    (39, 'top', 'ap', 3),                     # Ирелия: 563 игр сборки, 0.3% сборок чемпиона на роли
    (127, 'support', 'tank', 3),              # Лиссандра: 65 игр сборки, 1.4% сборок чемпиона на роли
    (82, 'top', 'mk', 3),                     # Мордекайзер: 21 игр сборки, 0.0% сборок чемпиона на роли
    (75, 'jungle', 'mk', 3),                  # Насус: 1240 игр сборки, 12.9% сборок чемпиона на роли
    (75, 'top', 'mk', 3),                     # Насус: 11690 игр сборки, 6.5% сборок чемпиона на роли
    (518, 'support', 'tank', 3),              # Нико: 754 игр сборки, 1.6% сборок чемпиона на роли
    (518, 'top', 'tank', 3),                  # Нико: 20 игр сборки, 0.6% сборок чемпиона на роли
    (48, 'top', 'mk', 3),                     # Трандл: 1769 игр сборки, 2.8% сборок чемпиона на роли
    (23, 'top', 'ap', 3),                     # Триндамир: 64 игр сборки, 0.1% сборок чемпиона на роли
    (83, 'top', 'ap', 3),                     # Йорик: 1912 игр сборки, 1.7% сборок чемпиона на роли
    (266, 'jungle', 'mk', 2),                 # Атрокс: 77 игр сборки, 0.2% сборок чемпиона на роли
    (266, 'support', 'tank', 2),              # Атрокс: 25 игр сборки, 1.8% сборок чемпиона на роли
    (266, 'top', 'mk', 2),                    # Атрокс: 126 игр сборки, 0.0% сборок чемпиона на роли
    (266, 'top', 'tank', 2),                  # Атрокс: 272 игр сборки, 0.1% сборок чемпиона на роли
    (166, 'mid', 'ap', 2),                    # Акшан: 40 игр сборки, 0.0% сборок чемпиона на роли
    (32, 'jungle', 'ap', 2),                  # Амуму: 8762 игр сборки, 6.5% сборок чемпиона на роли
    (1, 'support', 'ench', 2),                # Энни: 50 игр сборки, 0.6% сборок чемпиона на роли
    (53, 'mid', 'mk', 2),                     # Блицкранк: 21 игр сборки, 4.6% сборок чемпиона на роли
    (122, 'jungle', 'mk', 2),                 # Дариус: 883 игр сборки, 2.1% сборок чемпиона на роли
    (122, 'top', 'mk', 2),                    # Дариус: 3817 игр сборки, 1.5% сборок чемпиона на роли
    (119, 'adc', 'ad', 2),                    # Дрейвен: 7752 игр сборки, 3.8% сборок чемпиона на роли
    (119, 'mid', 'ad', 2),                    # Дрейвен: 296 игр сборки, 10.9% сборок чемпиона на роли
    (9, 'jungle', 'tank', 2),                 # Фиддлстикс: 236 игр сборки, 0.2% сборок чемпиона на роли
    (9, 'top', 'tank', 2),                    # Фиддлстикс: 924 игр сборки, 10.0% сборок чемпиона на роли
    (114, 'top', 'mk', 2),                    # Фиора: 343 игр сборки, 0.2% сборок чемпиона на роли
    (105, 'top', 'ad', 2),                    # Физз: 33 игр сборки, 0.5% сборок чемпиона на роли
    (41, 'mid', 'ap', 2),                     # Гангпланк: 773 игр сборки, 3.1% сборок чемпиона на роли
    (41, 'top', 'ap', 2),                     # Гангпланк: 1790 игр сборки, 0.7% сборок чемпиона на роли
    (150, 'top', 'ap', 2),                    # Гнар: 94 игр сборки, 0.2% сборок чемпиона на роли
    (104, 'support', 'ap', 2),                # Грейвз: 43 игр сборки, 14.2% сборок чемпиона на роли
    (120, 'jungle', 'ap', 2),                 # Гекарим: 35 игр сборки, 0.0% сборок чемпиона на роли
    (24, 'jungle', 'tank', 2),                # Джакс: 283 игр сборки, 0.8% сборок чемпиона на роли
    (24, 'top', 'tank', 2),                   # Джакс: 752 игр сборки, 0.7% сборок чемпиона на роли
    (126, 'adc', 'mk', 2),                    # Джейс: 209 игр сборки, 10.6% сборок чемпиона на роли
    (126, 'mid', 'mk', 2),                    # Джейс: 306 игр сборки, 1.2% сборок чемпиона на роли
    (202, 'adc', 'ap', 2),                    # Джин: 44 игр сборки, 0.0% сборок чемпиона на роли
    (222, 'adc', 'ad', 2),                    # Джинкс: 276 игр сборки, 0.0% сборок чемпиона на роли
    (222, 'mid', 'ad', 2),                    # Джинкс: 72 игр сборки, 3.8% сборок чемпиона на роли
    (85, 'top', 'mk', 2),                     # Кеннен: 802 игр сборки, 1.3% сборок чемпиона на роли
    (11, 'jungle', 'ap', 2),                  # Мастер Йи: 38 игр сборки, 0.0% сборок чемпиона на роли
    (518, 'top', 'mk', 2),                    # Нико: 285 игр сборки, 9.2% сборок чемпиона на роли
    (516, 'top', 'ap', 2),                    # Орн: 27 игр сборки, 0.0% сборок чемпиона на роли
    (92, 'top', 'mk', 2),                     # Ривен: 216 игр сборки, 0.2% сборок чемпиона на роли
    (113, 'top', 'ap', 2),                    # Седжуани: 768 игр сборки, 9.6% сборок чемпиона на роли
    (875, 'top', 'tank', 2),                  # Сетт: 2531 игр сборки, 0.8% сборок чемпиона на роли
    (98, 'top', 'ap', 2),                     # Шен: 372 игр сборки, 0.7% сборок чемпиона на роли
    (72, 'jungle', 'ad', 2),                  # Скарнер: 1628 игр сборки, 3.3% сборок чемпиона на роли
    (72, 'top', 'ap', 2),                     # Скарнер: 42 игр сборки, 1.4% сборок чемпиона на роли
    (37, 'support', 'ap', 2),                 # Сона: 5006 игр сборки, 13.5% сборок чемпиона на роли
    (16, 'adc', 'mk', 2),                     # Сорака: 21 игр сборки, 8.9% сборок чемпиона на роли
    (17, 'adc', 'mk', 2),                     # Тимо: 128 игр сборки, 2.1% сборок чемпиона на роли
    (412, 'support', 'ap', 2),                # Треш: 460 игр сборки, 3.6% сборок чемпиона на роли
    (48, 'jungle', 'mk', 2),                  # Трандл: 1454 игр сборки, 6.0% сборок чемпиона на роли
    (23, 'top', 'tank', 2),                   # Триндамир: 92 игр сборки, 0.1% сборок чемпиона на роли
    (161, 'support', 'tank', 2),              # Вел'Коз: 28 игр сборки, 0.0% сборок чемпиона на роли
    (254, 'jungle', 'tank', 2),               # Вай: 584 игр сборки, 0.3% сборок чемпиона на роли
    (234, 'jungle', 'tank', 2),               # Виего: 30 игр сборки, 0.0% сборок чемпиона на роли
    (19, 'mid', 'ap', 2),                     # Варвик: 31 игр сборки, 2.4% сборок чемпиона на роли
    (5, 'jungle', 'mk', 2),                   # Ксин Жао: 3940 игр сборки, 3.4% сборок чемпиона на роли
    (157, 'mid', 'ap', 2),                    # Ясуо: 113 игр сборки, 0.0% сборок чемпиона на роли
    (777, 'mid', 'ap', 2),                    # Ёнэ: 30 игр сборки, 0.0% сборок чемпиона на роли
    (777, 'top', 'tank', 2),                  # Ёнэ: 37 игр сборки, 0.0% сборок чемпиона на роли
    (804, 'adc', 'ap', 2),                    # Юнара: 343 игр сборки, 0.1% сборок чемпиона на роли
    (804, 'mid', 'ap', 2),                    # Юнара: 189 игр сборки, 13.9% сборок чемпиона на роли
    (904, 'jungle', 'mk', 2),                 # Заахен: 295 игр сборки, 1.1% сборок чемпиона на роли
    (904, 'top', 'mk', 2),                    # Заахен: 1062 игр сборки, 1.1% сборок чемпиона на роли
    (221, 'adc', 'ap', 2),                    # Зери: 120 игр сборки, 0.1% сборок чемпиона на роли
    (221, 'mid', 'ap', 2),                    # Зери: 401 игр сборки, 13.3% сборок чемпиона на роли
    (84, 'mid', 'mk', 1),                     # Акали: 21 игр сборки, 0.0% сборок чемпиона на роли
    (799, 'top', 'mk', 1),                    # Амбесса: 34 игр сборки, 0.0% сборок чемпиона на роли
    (22, 'mid', 'ad', 1),                     # Эш: 552 игр сборки, 12.9% сборок чемпиона на роли
    (53, 'support', 'mk', 1),                 # Блицкранк: 180 игр сборки, 1.0% сборок чемпиона на роли
    (233, 'jungle', 'ap', 1),                 # Брайер: 115 игр сборки, 0.1% сборок чемпиона на роли
    (59, 'jungle', 'tank', 1),                # Джарван IV: 2886 игр сборки, 0.8% сборок чемпиона на роли
    (240, 'mid', 'mk', 1),                    # Клед: 249 игр сборки, 5.1% сборок чемпиона на роли
    (240, 'top', 'mk', 1),                    # Клед: 1190 игр сборки, 1.8% сборок чемпиона на роли
    (64, 'support', 'ench', 1),               # Ли Син: 27 игр сборки, 0.3% сборок чемпиона на роли
    (75, 'mid', 'ap', 1),                     # Насус: 341 игр сборки, 1.2% сборок чемпиона на роли
    (75, 'top', 'ap', 1),                     # Насус: 671 игр сборки, 0.4% сборок чемпиона на роли
    (107, 'jungle', 'ap', 1),                 # Ренгар: 84 игр сборки, 0.0% сборок чемпиона на роли
    (107, 'top', 'ap', 1),                    # Ренгар: 135 игр сборки, 1.6% сборок чемпиона на роли
    (4, 'mid', 'tank', 1),                    # Твистед Фэйт: 186 игр сборки, 0.1% сборок чемпиона на роли
    (4, 'support', 'tank', 1),                # Твистед Фэйт: 154 игр сборки, 3.2% сборок чемпиона на роли
    (6, 'top', 'mk', 1),                      # Ургот: 25 игр сборки, 0.0% сборок чемпиона на роли
    (45, 'mid', 'tank', 1),                   # Вейгар: 573 игр сборки, 0.3% сборок чемпиона на роли
]
COMMUNITY_MIN_GAMES = 20   # игр со сборкой этого класса у нас: меньше — не из чего собрать

# Сборки прямо из гайда — для известных тролль-сборок, которые по нашим играм
# не собираются: их 35–44 игры разные по предметам, и общего ядра нет. Владелец
# (09.12): «подставь сборку из гайда». Предметы — как в гайде (в порядке
# покупки, ботинки вторыми), убранные из игры выбрасываются; руны и спеллы —
# наши для этой связки, кейстоун гайда — первым, если он у нас встречается.
# (чемпион, роль) → (класс, предметы, кейстоун).
SCRIPTED = {
    (11, 'jungle'): ('ap', [3087, 3124, 3006, 3115, 4633, 3100], 8008),    # AP Мастер Йи: Статикк, Гинсу, Нашор
    (120, 'jungle'): ('ap', [3118, 3152, 3020, 4646, 4645, 3100], 8112),   # AP Гекарим: Пагубность, Ремень, Шторм
    (202, 'adc'): ('ap', [6655, 4645, 3020, 3089, 3157, 3100], 8229),      # AP Джин: Люден, Сумрачное пламя, Шляпа
}


def scripted_stats(stats: dict, items: list[int], keystone: int, rows, strata: dict) -> dict:
    """Файл связки со сборкой из гайда (SCRIPTED): игры под ней — наших сборок
    того же класса у этого чемпиона на роли; винрейт — как у прочих сборок:
    чемпиона плюс разница с играми той же длины, ужатая по объёму (сырой
    винрейт поздних сборок завышен: у AP-Йи 73,7% на 38 играх)."""
    games = sum(x[1] for x in rows)
    exp = sum(x[1] * strata.get(len(x[0]), 50.0) for x in rows) / games if games else 50.0
    delta = (wr(games, sum(x[2] for x in rows)) - exp) * (games / (games + 800.0)) if games else 0.0
    stats = dict(stats)
    stats['builds'] = [{'items': items, 'core': sorted(items[:3]), 'games': games,
                        'wr': round(stats['wr'] + delta, 1), 'delta': round(delta, 1), 'guide': True}]
    ks = stats.get('keystones') or []
    stats['keystones'] = sorted(ks, key=lambda k: k['id'] != keystone)
    return slim(stats)
# Ядро известной сборки растёт предмет за предметом, пока вместе их купили
# хотя бы в стольких играх (export_runes.grow_core, обычно MIN_BUILD = 25):
# у AP-Йи в лесу 38 игр, и при 10 ядро из трёх предметов не набиралось.
COMMUNITY_CORE_GAMES = 5
MEME_NOVEL = 0.6           # известной сборке необычность не ниже: её и ищут в тролль-режиме


def apply_community(con, ps: list[str], cls: dict[int, str], picks: list[dict], stats_of,
                    alive: set[int] | None = None) -> list[dict]:
    """Сборки сообщества (COMMUNITY) — в тролль-список. Связка уже тролль —
    известная сборка становится главной (если класс другой), прежняя —
    второй строкой (alt); связки нет — новый тролль: своя роль чемпиона —
    вид build, чужая — role. Помечаются meme: программа пишет в подсказке,
    что это известная тролль-сборка."""
    ph = ','.join('?' * len(ps))
    rows = con.execute(f"""SELECT champion_id, role, SUM(games), SUM(wins) FROM base_wr
                           WHERE patch IN ({ph}) GROUP BY champion_id, role""", ps).fetchall()
    champ_total, role_total, main_role, base = defaultdict(int), defaultdict(int), {}, {}
    for c, r, g, w in rows:
        champ_total[c] += g
        role_total[r] += g
        base[(c, r)] = (g, w)
        if g > main_role.get(c, ('', -1))[1]:
            main_role[c] = (r, g)
    by_key = {(p['c'], p['r']): p for p in picks}
    done = set()
    for c, r, k, q in sorted(COMMUNITY, key=lambda x: -x[3]):
        if (c, r) in done or (c, r) not in base:
            continue
        strata, _, by_cls, _ = combo_builds(con, c, r, ps, cls, min_row=1)
        crows = by_cls.get(k, [])
        cg = sum(x[1] for x in crows)
        stats = stats_of(c, r)
        if not stats:
            continue
        built = None
        if cg >= COMMUNITY_MIN_GAMES:
            with relaxed(MIN_BUILD=COMMUNITY_CORE_GAMES):
                built = with_class_build(stats, crows, strata, k, cls)
        # Не собралась по нашим играм — сборка из гайда, если она есть.
        if not built and (c, r) in SCRIPTED and SCRIPTED[(c, r)][0] == k:
            _, ids, ks = SCRIPTED[(c, r)]
            ids = [i for i in ids if alive is None or i in alive]
            if len(ids) >= BUILD_MIN_ITEMS:
                built = scripted_stats(stats, ids, ks, crows, strata)
        if not built:
            continue
        p = by_key.get((c, r))
        if p is not None:
            prev = (p.get('stats') or stats).get('builds') or []
            same = p.get('cls') == k or (prev and dominant_class(prev[0]['items'], cls) == k)
            if not same and prev:
                built['builds'] = built['builds'] + [dict(prev[0], alt=True)]
            if not same:
                p['stats'], p['cls'] = built, k
        else:
            g, w = base[(c, r)]
            kind = 'build' if main_role[c][0] == r else 'role'
            role_share = g / role_total[r]
            p = {'c': c, 'r': r, 'kind': kind, 'cls': k, 'stats': built,
                 'games': cg if kind == 'build' else g,
                 'wr': round(wr(cg, sum(x[2] for x in crows)) if kind == 'build' else wr(g, w), 1)}
            if kind == 'role':
                p.update({'share': round(100 * g / champ_total[c], 2),
                          'roleShare': round(100 * role_share, 3),
                          'rare': round(min(1.0, max(0.0, math.log(CLASSIC_MAX_ROLE_SHARE / max(role_share, 1e-6))
                                                       / math.log(CLASSIC_MAX_ROLE_SHARE / 0.0001))), 2)})
            else:
                p.update({'clsShare': 0.0, 'rare': 0.0})
            picks.append(p)
            by_key[(c, r)] = p
        p['meme'] = True
        done.add((c, r))
    return picks


def dominant_class(ids: list[int], cls: dict[int, str]) -> str | None:
    """Класс, которого в сборке больше всего (у ничьей — тот, чей предмет
    куплен раньше). Нет ни одного предмета с классом — None."""
    cs = [cls[i] for i in ids if cls.get(i) in CLASS_NAMES]
    if not cs:
        return None
    return max(dict.fromkeys(cs), key=lambda k: (cs.count(k), -cs.index(k)))


def class_shares(con, ps: list[str], cls: dict[int, str]):
    """Доли классов предметов в сборках — по роли у всех чемпионов и у
    каждой связки «чемпион + роль»; взвешено играми, каждая сборка делит
    свой вес поровну между своими классовыми предметами."""
    ph = ','.join('?' * len(ps))
    by_role, by_combo = defaultdict(lambda: defaultdict(float)), defaultdict(lambda: defaultdict(float))
    for c, r, items, g in con.execute(f"""SELECT champion_id, role, items, SUM(games) FROM item_build
                                          WHERE patch IN ({ph}) GROUP BY champion_id, role, items""", ps):
        cs = [cls[int(x)] for x in items.split(',') if x and cls.get(int(x)) in CLASS_NAMES]
        for k in cs:
            by_role[r][k] += g / len(cs)
            by_combo[(c, r)][k] += g / len(cs)
    return by_role, by_combo


# Класс, который собирают в такой доле сборок (роли или чемпиона) и чаще, —
# обычный, необычность 0. Сначала мерили от самого ходового класса, и второй
# класс роли выходил «необычным»: AD-Каин на миде — 0,73, хотя ассасины на
# миде — норма (12% сборок роли).
NOVEL_COMMON = 0.15

# Сборка офф-роли необычнее ходовой (describe): от стольких игр и от такой доли
# сборок связки, и необычнее ходовой хотя бы на столько. Меньше — это пара
# случайных партий, а не то, что на роли правда играют.
ALT_MIN_GAMES = 40
ALT_MIN_SHARE = 0.05
ALT_MIN_GAIN = 0.3


def unusual(shares: dict, k: str) -> float:
    """Насколько класс k необычен для этих долей: 0 — его собирают в
    NOVEL_COMMON сборок и чаще, 1 — не собирают вовсе."""
    total = sum(shares.values())
    if not total:
        return 0.0
    return max(0.0, 1.0 - shares.get(k, 0.0) / total / NOVEL_COMMON)


def describe(con, ps: list[str], cls: dict[int, str], picks: list[dict], stats_of):
    """Сборка каждого тролля — чтобы программа показала её прямо на карточке
    (владелец, 09.12: «эти сборки хотелось бы видеть на этапе пиков»), — и
    насколько она необычна (novel, 0…1).

    Офф-роль сама по себе ещё не делает пик интересным: AP-Диана саппортом —
    обычный маг-саппорт (владелец: «просто какие-то бурстящие саппорты и
    всё»). Интересно, когда сборка не та, что роль обычно собирает (AP на
    стрелке, крит на саппорте), или не та, что собирает сам чемпион на своей
    роли (крит-ТФ, AP-Ког'Мао). novel — большее из двух; движок программы
    поднимает необычные (W_TROLL_NOVEL)."""
    by_role, by_combo = class_shares(con, ps, cls)
    ph = ','.join('?' * len(ps))
    main = {}
    for c, r, g in con.execute(f"""SELECT champion_id, role, SUM(games) FROM base_wr
                                   WHERE patch IN ({ph}) GROUP BY champion_id, role""", ps):
        if g > main.get(c, ('', -1))[1]:
            main[c] = (r, g)
    def novel(c, r, k):
        if not k:
            return 0.0
        return max(unusual(by_role.get(r, {}), k),
                   unusual(by_combo.get((c, main.get(c, (r, 0))[0]), {}), k))

    for p in picks:
        c, r = p['c'], p['r']
        stats = p.get('stats') or stats_of(c, r)
        b = (stats or {}).get('builds') or []
        if not b:
            continue
        # Офф-роль: если на ней заметно играют сборку необычнее ходовой
        # (крит-Катарина или лекарь-Орианна саппортами, танк-Сингед на миде),
        # тролль — с ней (ALT_*). Таких 35 из 388 на 16.22–16.23; у прочих
        # другой сборки нет вовсе (AP-Диану саппортом играют только так).
        if p['kind'] == 'role' and stats and not p.get('meme'):
            strata, _, by_cls, total_g = combo_builds(con, c, r, ps, cls)
            base = novel(c, r, dominant_class(b[0]['items'], cls))
            best = None
            for k, rows in by_cls.items():
                g = sum(x[1] for x in rows)
                if g < ALT_MIN_GAMES or g < ALT_MIN_SHARE * total_g:
                    continue
                n = novel(c, r, k)
                if n >= base + ALT_MIN_GAIN and (best is None or n > best[0]):
                    best = (n, k, rows)
            if best and (alt := with_class_build(stats, best[2], strata, best[1], cls)):
                stats = p['stats'] = alt
                p['cls'] = best[1]
                b = alt['builds']
        items = b[0]['items']
        p['build'] = items
        # На теге карточки — три предмета, ради которых сборка и собирается:
        # первые легендарные без обуви (ботинки в порядке покупки вторые).
        from export_runes import BOOTS
        p['key'] = [i for i in items if i not in BOOTS][:3]
        if stats.get('keystones'):
            p['ks'] = stats['keystones'][0]['id']
        k = p.get('cls') or dominant_class(items, cls)
        if not k:
            continue
        role_p = by_role.get(r, {})
        champ_p = by_combo.get((c, main.get(c, (r, 0))[0]), {})
        p['bcls'] = k
        p['roleCls'] = round(100 * role_p.get(k, 0) / (sum(role_p.values()) or 1), 1)
        p['champCls'] = round(100 * champ_p.get(k, 0) / (sum(champ_p.values()) or 1), 1)
        p['novel'] = round(max(novel(c, r, k), MEME_NOVEL if p.get('meme') else 0.0), 2)


def drop_removed_items(con, items: dict, log=print):
    """Сборки с предметами, которых в игре больше нет, — вон из выжимки.
    Окно тролль-пиков — все патчи базы (сила в патче тут ни при чём), и
    предметы, убранные или заменённые за эти патчи, иначе попали бы в
    сборку на карточке. Справочника нет — ничего не трогаем."""
    if not items:
        return
    alive = {int(k) for k in items}
    dead = [rid for rid, ids in con.execute('SELECT rowid, items FROM item_build')
            if any(x and int(x) not in alive for x in ids.split(','))]
    con.executemany('DELETE FROM item_build WHERE rowid = ?', [(r,) for r in dead])
    con.commit()
    log(f'тролл-пики: сборок с убранными предметами — {len(dead)}, выброшены')


def export(con, ps: list[str], items: dict | None = None) -> dict:
    """Всё для troll.json. con — выжимка всех патчей (export_snapshot, run);
    items — справочник предметов (load_items), по умолчанию качается.

    У каждого пика — свой файл связки по тем же патчам (stats): руны и
    сборка тролля считаются по всем матчам, а не по двум патчам обычных
    файлов. Связка не набирает обычных порогов — мягкие (relaxed_stats)."""
    import export_runes as er
    items = load_items() if items is None else items
    cls = item_classes(items)
    cache: dict = {}

    def stats_of(c, r):
        if (c, r) not in cache:
            d = er.build_champ_role(con, c, r, ps)
            cache[(c, r)] = slim(d) if d and d.get('builds') else relaxed_stats(con, c, r, ps)
        return cache[(c, r)]

    roles = role_picks(con, ps, set(), stats_of)
    builds = build_picks(con, ps, cls, stats_of)
    # Одна связка — один тролль: чемпион не на своей роли важнее.
    seen = {(p['c'], p['r']) for p in roles}
    picks = roles + [p for p in builds if (p['c'], p['r']) not in seen]
    if cls:
        picks = apply_community(con, ps, cls, picks, stats_of, alive={int(i) for i in items})
        describe(con, ps, cls, picks, stats_of)
        # Тролль без сборки неинтересен: показывать на карточке нечего, и в
        # панели после пика пусто (13 из 441 на 16.22–16.23). С обычной для
        # роли сборкой — тоже не тролль (keep_pick).
        picks = [p for p in picks if keep_pick(p)]
    return {'version': 1, 'patches': ps, 'picks': picks}


# ── Запуск из export_runes ─────────────────────────────────────────────────
# Окно — все патчи, что есть (владелец, 09.12: «лучше из всех матчей,
# тролль-сборки — это не про силу в патче»): содержательные патчи рабочей
# базы и сводки старых из архива рядом с ней (archive/troll-<патч>.db — их
# пишет уборка prune_db перед удалением патча из базы; «копи больше данных»).
# Выжимка рабочей базы — минуты чтения диска рядом со сбором, поэтому файл
# пересчитывается не чаще раза в TROLL_MAX_AGE_H часов или когда сменился
# набор патчей; между ними export_runes кладёт прежний из кэша.
TROLL_TABLES = {'base_wr', 'keystone_wr', 'rune_page', 'item_build', 'spell_wr'}
TROLL_MAX_AGE_H = 20


def all_patches(con) -> list[str]:
    """Все содержательные патчи базы (меньше 5% объёма — мусор начала патча),
    по возрастанию. patch — TEXT: сортировка численная."""
    rows = [(p, g) for p, g in con.execute('SELECT patch, SUM(games) FROM base_wr GROUP BY patch')
            if p and p[0].isdigit()]
    if not rows:
        return []
    top = max(g for _, g in rows)
    good = [p for p, g in rows if g >= top * 0.05]
    return sorted(good, key=lambda s: tuple(int(x) for x in s.split('.')))


def archived_patches(db: str) -> dict[str, Path]:
    """Сводки тролль-пиков в архиве рядом с базой: патч → файл."""
    arc = Path(db).with_name('archive')
    if not arc.exists():
        return {}
    return {f.stem[len('troll-'):]: f for f in arc.glob('troll-*.db')}


def merge_archive(con, files: dict[str, Path], log=print):
    """Строки сводок архива — в выжимку (те же таблицы и колонки)."""
    for p, f in sorted(files.items(), key=lambda x: tuple(int(v) for v in x[0].split('.'))):
        con.execute('ATTACH DATABASE ? AS arc', (f'file:{f}?mode=ro',))
        try:
            for t in TROLL_TABLES:
                con.execute(f'INSERT INTO main.{t} SELECT * FROM arc.{t}')
            con.commit()
        finally:
            con.execute('DETACH DATABASE arc')
        log(f'  из архива: {p}')


def run(db: str, out_v1: Path, cache_dir: Path | None = None, log=print) -> dict | None:
    """troll.json в out_v1 по всем патчам: рабочей базы db и архива рядом с
    ней. cache_dir — прежний файл: свежий (TROLL_MAX_AGE_H) и тех же патчей —
    берётся он, без выжимки. None — патчей нет."""
    import sqlite3
    import tempfile
    import time
    from export_snapshot import snapshot
    src = sqlite3.connect(f'file:{db}?mode=ro', uri=True)
    current = all_patches(src)
    src.close()
    if not current:
        return None
    archive = {p: f for p, f in archived_patches(db).items() if p not in current}
    ps = sorted(current + list(archive), key=lambda s: tuple(int(x) for x in s.split('.')))
    if not ps:
        return None
    out = out_v1 / 'troll.json'
    cached = cache_dir / 'troll.json' if cache_dir else None
    if cached and cached.exists() and time.time() - cached.stat().st_mtime < TROLL_MAX_AGE_H * 3600:
        text = cached.read_text(encoding='utf-8')
        data = json.loads(text)
        if data.get('patches') == ps:
            out.write_text(text, encoding='utf-8')
            log(f'тролл-пики: из кэша ({len(data["picks"])}, патчи {", ".join(ps)})')
            return data
    t0 = time.monotonic()
    with tempfile.TemporaryDirectory(prefix='cp-troll-') as tmp:
        con = snapshot(db, current, Path(tmp) / 'snap.db', log=log, only=TROLL_TABLES)
        try:
            merge_archive(con, archive, log)
            items = load_items()
            drop_removed_items(con, items, log)
            data = export(con, ps, items)
        finally:
            con.close()
    data['patch'] = ps[-1]
    text = json.dumps(data, separators=(',', ':'), ensure_ascii=False)
    out.write_text(text, encoding='utf-8')
    if cached:
        cached.parent.mkdir(parents=True, exist_ok=True)
        cached.write_text(text, encoding='utf-8')
    log(f'тролл-пики: {len(data["picks"])} по патчам {", ".join(ps)}, {time.monotonic() - t0:.0f} с, '
        f'{len(text) // 1024} КБ')
    return data
