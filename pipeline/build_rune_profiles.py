#!/usr/bin/env python3
"""Профили чемпионов для подбора рун и предметов (Counterplay AI).

Прогоняет всех чемпионов и про каждого выясняет то, на что смотрит сильный
игрок, когда собирает руны под драфт:
  • умения (Data Dragon, описания и перезарядки): рывок, замедление, жёсткий
    контроль, урон со временем, лечение и щиты, расход маны, что делает ульта;
  • сила по длине игры на КАЖДОЙ роли (таблица duration_wr);
  • частые тяжёлые и лёгкие соперники по линии (таблица matchup) и на каком
    складе соперников чемпион проседает — это и есть «чего ему не хватает»;
  • линия: на сколько чаще чемпион её выигрывает, чем проигрывает, — в среднем
    и против частых соперников (lane_* таблицы matchup; программа этих полей не
    получает, поэтому сводка — здесь);
  • осколки, которые на нём правда берут (таблица rune_page, если база с ней
    есть: осколков в файлах связок нет).

Выход — один файл (assets/champ-profiles.json), он вшит в программу. Программа
без профиля чемпиона работает по старым правилам: новый чемпион ничего не ломает.
Второй выход — отчёт: пробелы в данных и где профиль спорит с тем, что берут в
играх. Запускать заново после каждого патча.

    python pipeline/build_rune_profiles.py --db data.db --runes DIR \\
        [--pages rune_pages.db] [--lanes matchup.db] [--out assets/champ-profiles.json] [--report FILE]

--runes — папка с файлами связок (выход export_runes.py), --db — база программы.
Только стандартная библиотека.
"""
import argparse
import collections
import glob
import gzip
import json
import math
import os
import re
import sqlite3
import sys
import urllib.request

DD = "https://ddragon.leagueoflegends.com"
ROLES = ("top", "jungle", "mid", "adc", "support")

# Меньше игр на роли — роли в профиле нет: судить не по чему.
MIN_ROLE_GAMES = 1000
# И роль, на которой играют реже этой доли игр чемпиона, — чужая: пропускаем.
MIN_ROLE_SHARE = 0.05
# Соперник «частый», если он в стольких долях игр роли; пара — от стольких игр.
MIN_FOE_SHARE, MIN_PAIR_GAMES = 0.008, 150
# Отрезок доверяем как программа (RecommendationEngine.Tempo): g / (g + 300).
TEMPO_CONF, TEMPO_MIN = 300, 1000
# Склад соперника считается слабостью или силой от стольких п.п. и сигм.
WEAK_PP, WEAK_SIGMA = 0.7, 3.0
SHARD_MIN_GAMES = 300
# Линия: против соперника пишем, если игр от LANE_PAIR_MIN и итог отличается от
# ожидаемого по двум средним хотя бы на LANE_PAIR_PP; вес «как ожидалось» — LANE_CONF игр.
LANE_PAIR_MIN, LANE_PAIR_PP, LANE_CONF = 300, 3, 300

DASH = re.compile(r"\b(dash(es|ing)?|leaps?|leaping|blinks?|lunges?|lunging|vaults?|tumbles?|"
                  r"jumps?|slides?|somersaults?|charges? (?!of|up|for)|teleports?|propel|"
                  r"(hurls?|pulls?|launch(es)?|flings?) (him|her|it)self)\b", re.I)
DOT = re.compile(r"damage[^.]{0,40}\b(over|per|each|every)\b[^.]{0,30}second|damage over time|"
                 r"\b(burn(s|ing)?|poison(s|ed|ing)?|bleed(s|ing)?|ablaze)\b", re.I)
HARD = re.compile(r"stun|root|knock|airborne|charm|fear|flee|taunt|suppress|sleep|drows|snar|polymorph|pull|immobil|stasis|berserk", re.I)
IMMUNE = re.compile(r"(immun|unstoppable|ignor|cleans|remov|slow resist)[^.]{0,80}", re.I)
HEAL = re.compile(r"<(healing|shield)>", re.I)

# Чего описания не говорят прямо: рывок или телепорт в умении, у которого в
# тексте другие слова, и слова «рывка», за которыми его нет. Сверено глазами по
# всем 173 чемпионам 01.01.2027; новому чемпиону, если надо, — строка сюда.
HAS_DASH = {"Tristana", "XinZhao", "Khazix", "Sejuani", "Gragas", "Hecarim", "Warwick", "RekSai",
            "Shyvana", "Zac", "Rell", "Jax", "Fiora", "Tryndamere", "Corki", "Kassadin", "Ahri", "Kaisa",
            "Renekton", "Nocturne", "Volibear", "Rengar", "Ornn", "Nilah", "Ambessa", "Sion", "Alistar", "Urgot", "Nautilus", "Zeri", "Kalista",
            "Caitlyn", "AurelionSol", "TahmKench", "Smolder", "Yuumi"}
# Контроль и замедление, которых в описании умений не найти: в пассивке, в смене
# формы или оружия.
HAS_CC = {"RekSai", "Mordekaiser", "Aphelios"}
HAS_SLOW = {"Aphelios"}
NO_DASH = {"Lulu", "Draven", "Thresh", "Yunara", "Taliyah", "TwistedFate", "Vladimir", "Ryze", "Heimerdinger",
           "Varus", "Zyra", "Milio", "Udyr", "Taric", "Blitzcrank", "Yorick"}


def fetch_json(url: str):
    req = urllib.request.Request(url, headers={"Accept-Encoding": "gzip", "User-Agent": "profile-builder"})
    with urllib.request.urlopen(req, timeout=60) as r:
        body = r.read()
        if r.headers.get("Content-Encoding") == "gzip":
            body = gzip.decompress(body)
    return json.loads(body.decode("utf-8"))


def plain(s: str) -> str:
    return re.sub(r"\s+", " ", re.sub(r"<[^>]+>", " ", s or ""))


def kit(c: dict) -> dict:
    """Черты набора умений — из описаний Data Dragon."""
    spells = c["spells"]
    text = [s["tooltip"] + " " + s["description"] for s in spells]
    # «Не замедляется», «снимает контроль» — это не то, что умение делает с врагом.
    status = [" ".join(re.findall(r"<status>(.*?)</status>", IMMUNE.sub("", t))) for t in text]
    passive = c["passive"]["description"]
    ult = text[3]
    st = c["stats"]
    mana = c["partype"] == "Mana"
    # Сколько раз хватит стартовой маны на круг базовых умений (пятый уровень
    # прокачки берут редко — считаем по первому).
    combo = sum(s["cost"][0] for s in spells[:3]) if mana else 0
    cds = [s["cooldown"][0] for s in spells[:3] if s["cooldown"][0] > 0]
    ult_dmg = bool(re.search(r"(physical|magic|true)Damage>", ult))
    ult_aoe = bool(re.search(r"nearby enemies|all enem|enemies (in|within|hit|around|it passes|near)|surrounding|to enemies|area", plain(ult), re.I))
    return {
        "melee": st["attackrange"] < 300,
        "range": int(st["attackrange"]),
        "dash": 0 if c["id"] in NO_DASH else max(int(c["id"] in HAS_DASH), sum(bool(DASH.search(plain(t))) for t in text[:3])),
        "ultDash": bool(DASH.search(plain(ult))),
        "slow": c["id"] in HAS_SLOW or any(re.search("slow", s, re.I) for s in status),
        "hardCc": c["id"] in HAS_CC or any(HARD.search(s) for s in status) or bool(HARD.search(passive)),
        "ultCc": bool(HARD.search(status[3])),
        "dot": any(DOT.search(plain(t)) for t in text[:3]) or bool(DOT.search(passive)),
        "sustain": any(HEAL.search(t) for t in text) or bool(re.search(r"\bheal|regenerat", passive, re.I)),
        "mana": mana,
        "manaRounds": round(st["mp"] / combo, 1) if combo else 0,
        "minCd": min(cds) if cds else 0,
        "ult": "heal" if HEAL.search(ult) and not ult_dmg else "aoe" if ult_dmg and ult_aoe else "single" if ult_dmg else "utility",
        "ultCd": spells[3]["cooldown"][0],
        "tank": "Tank" in c["tags"],
        "assassin": "Assassin" in c["tags"],
        "mage": "Mage" in c["tags"],
    }


# Склады соперников, по которым ищем сильные и слабые стороны. «Поздний» и
# «ранний» — по силе на роли; остальное — по умениям.
def foe_groups(k: dict, late: float | None) -> set[str]:
    g = set()
    if k["tank"]:
        g.add("tank")
    if k["assassin"]:
        g.add("assassin")
    if k["melee"] and k["dash"]:
        g.add("diver")
    if not k["melee"] and k["range"] >= 500 and not k["dash"]:
        g.add("poke")
    if k["hardCc"]:
        g.add("cc")
    if k["sustain"]:
        g.add("sustain")
    if late is not None and abs(late) >= 3:
        g.add("late" if late > 0 else "early")
    return g


def tempo_by_role(con) -> dict:
    rows = collections.defaultdict(dict)
    for c, r, b, g, w in con.execute(
            "SELECT champion_id, role, bucket, SUM(games), SUM(wins) FROM duration_wr GROUP BY 1,2,3"):
        rows[(c, r)][b] = (g, w)
    out = {}
    for key, b in rows.items():
        games = sum(g for g, _ in b.values())
        if games < TEMPO_MIN:
            continue
        avg = sum(w for _, w in b.values()) / games

        def part(i):
            g, w = b.get(i, (0, 0))
            return round((w / g - avg) * 100 * g / (g + TEMPO_CONF), 1) if g else 0.0
        out[key] = [part(0), part(1), part(2)]
    return out


def matchups(con, kits, tempo):
    """По ролям: тяжёлые и лёгкие частые соперники и слабые/сильные склады."""
    pair = collections.defaultdict(dict)
    for c, r, v, g, w in con.execute(
            "SELECT champion_id, role, vs_champion_id, SUM(games), SUM(wins) FROM matchup GROUP BY 1,2,3"):
        pair[(c, r)][v] = (g, w)
    base = {k: (sum(w for _, w in v.values()) / max(1, sum(g for g, _ in v.values())), sum(g for g, _ in v.values()))
            for k, v in pair.items()}
    champ_games = collections.Counter()
    for (c, _), (_, g) in base.items():
        champ_games[c] += g
    out = {}
    for (c, r), foes in pair.items():
        mine, total = base[(c, r)]
        if total < max(MIN_ROLE_GAMES, MIN_ROLE_SHARE * champ_games[c]):
            continue
        edges, by = [], collections.defaultdict(lambda: [0.0, 0.0, 0.0, 0.0])
        for v, (g, w) in foes.items():
            if v not in kits or (v, r) not in base:
                continue
            # Поправка к ожидаемому: мой винрейт и общая сила соперника.
            edge = (w / g - mine - (0.5 - base[(v, r)][0])) * 100
            if g >= max(MIN_PAIR_GAMES, total * MIN_FOE_SHARE):
                edges.append((edge * g / (g + 400), v, g))
            groups = foe_groups(kits[v], (tempo.get((v, r)) or [0, 0, 0])[2] - (tempo.get((v, r)) or [0, 0, 0])[0])
            for name in ("tank", "assassin", "diver", "poke", "cc", "sustain", "late", "early"):
                i = 0 if name in groups else 2
                by[name][i] += g
                by[name][i + 1] += g * edge
        weak, strong = {}, {}
        for name, (g1, s1, g0, s0) in by.items():
            if min(g1, g0) < 500:
                continue
            d = s1 / g1 - s0 / g0
            if abs(d) >= max(WEAK_PP, WEAK_SIGMA * 50 * math.sqrt(1 / g1 + 1 / g0)):
                (weak if d < 0 else strong)[name] = round(d, 1)
        edges.sort()
        out[(c, r)] = {"games": total,
                       "hard": [v for e, v, _ in edges[:5] if e <= -0.7],
                       "easy": [v for e, v, _ in reversed(edges[-5:]) if e >= 0.7],
                       "weak": weak, "strong": strong}
    return out


def lanes_by_role(path: str | None) -> dict:
    """(чемпион, роль) → (выиграно минус проиграно линий, % игр; {соперник: поправка})."""
    if not path:
        return {}
    con = sqlite3.connect(f"file:{path}?mode=ro", uri=True)
    pair = collections.defaultdict(dict)
    for c, r, v, g, net in con.execute(
            "SELECT champion_id, role, vs_champion_id, SUM(lane_games), SUM(lane_won) - SUM(lane_lost) "
            "FROM matchup GROUP BY 1,2,3 HAVING SUM(lane_games) > 0"):
        pair[(c, r)][v] = (g, 100.0 * net / g)
    avg = {}
    for key, foes in pair.items():
        games = sum(g for g, _ in foes.values())
        if games >= MIN_ROLE_GAMES:
            avg[key] = sum(g * n for g, n in foes.values()) / games
    out = {}
    for (c, r), mine in avg.items():
        vs = {}
        for v, (g, net) in pair[(c, r)].items():
            if g < LANE_PAIR_MIN or (v, r) not in avg:
                continue
            d = (net - (mine - avg[(v, r)])) * g / (g + LANE_CONF)
            if abs(d) >= LANE_PAIR_PP:
                vs[v] = round(d)
        out[(c, r)] = (round(mine, 1), vs)
    return out


def shards_by_role(path: str | None) -> tuple[dict, dict, str]:
    """Осколки: доли по трём ячейкам и разница побед с самым ходовым осколком ячейки.

    Разница — внутри одного кейстоуна: иначе осколок получал бы заслугу руны, с
    которой его берут."""
    if not path:
        return {}, {}, ""
    con = sqlite3.connect(f"file:{path}?mode=ro", uri=True)
    acc = collections.defaultdict(lambda: collections.defaultdict(lambda: [0, 0]))
    for c, r, ks, sh, g, w in con.execute(
            "SELECT champion_id, role, keystone, shards, SUM(games), SUM(wins) FROM rune_page GROUP BY 1,2,3,4"):
        for row, s in enumerate(sh.split(",")):
            a = acc[(c, r)][(ks, row, int(s))]
            a[0] += g
            a[1] += w
    patches = ",".join(p for (p,) in con.execute("SELECT DISTINCT patch FROM rune_page ORDER BY 1"))
    share, edge = {}, {}
    for key, v in acc.items():
        by = [collections.Counter() for _ in range(3)]
        for (_, row, s), (g, _w) in v.items():
            by[row][s] += g
        total = sum(by[0].values())
        if total < SHARD_MIN_GAMES:
            continue
        share[key] = [{s: round(100 * g / total) for s, g in sorted(b.items()) if g / total >= 0.03} for b in by]
        edge[key] = []
        for row, b in enumerate(by):
            top, out = b.most_common(1)[0][0], {}
            for s in share[key][row]:
                if s == top:
                    continue
                n = d = 0.0
                for ks in {k for k, rw, _ in v if rw == row}:
                    g1, w1 = v.get((ks, row, s), (0, 0))
                    g0, w0 = v.get((ks, row, top), (0, 0))
                    if g1 and g0:
                        h = 2 * g1 * g0 / (g1 + g0)
                        n += h
                        d += h * 100 * (w1 / g1 - w0 / g0)
                if n >= SHARD_MIN_GAMES:
                    out[s] = [round(d / n, 1), int(n)]
            edge[key].append(out)
    return share, edge, patches


def rune_shares(folder: str) -> dict:
    """Что берут: руна → % игр связки (основное дерево и вторичное вместе)."""
    out = {}
    for f in glob.glob(os.path.join(folder, "*-*.json")):
        x = json.load(open(f, encoding="utf-8"))
        if "keystones" not in x:
            continue
        share = collections.Counter()
        for k in x["keystones"]:
            share[k["id"]] += k["pick"]
            for p, s in (k.get("share") or {}).items():
                share[int(p)] += k["pick"] * s / 100
            for tree, t in (k.get("subPick") or {}).items():
                for p, s in ((k.get("subShare") or {}).get(tree) or {}).items():
                    share[int(p)] += k["pick"] * t / 100 * s / 100
        out[(x["champion"], x["role"])] = share
    return out


# Что профиль ждёт и что берут в играх: признак → руна и обратная проверка.
CHECKS = [
    ("мана кончается быстро, а Поток маны и Присутствие духа берут редко",
     lambda k, s: k["mana"] and k["manaRounds"] and k["manaRounds"] < 2 and s[8226] + s[8009] < 15),
    ("рывков нет, а Внезапный удар берут часто", lambda k, s: not k["dash"] and not k["ultDash"] and s[8143] > 25),
    ("контроля и замедлений нет, а Грязный приём берут часто", lambda k, s: not k["slow"] and not k["hardCc"] and s[8126] > 20),
    ("урона со временем нет, а Комету берут чаще Пушинки вдвое",
     lambda k, s: not k["dot"] and s[8229] > 30 and s[8229] > 2 * s[8214]),
]


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--db", required=True)
    ap.add_argument("--runes", required=True)
    ap.add_argument("--pages", help="база с rune_page — ради осколков")
    ap.add_argument("--lanes", help="база, где в matchup есть lane_* — ради силы на линии")
    ap.add_argument("--version")
    ap.add_argument("--out", default="assets/champ-profiles.json")
    ap.add_argument("--report")
    a = ap.parse_args()

    version = a.version or fetch_json(f"{DD}/api/versions.json")[0]
    en = fetch_json(f"{DD}/cdn/{version}/data/en_US/championFull.json")["data"]
    ru = {int(v["key"]): v["name"] for v in fetch_json(f"{DD}/cdn/{version}/data/ru_RU/champion.json")["data"].values()}
    if len(en) < 150:
        sys.exit(f"Data Dragon {version}: всего {len(en)} чемпионов — профили не трогаю")
    kits = {int(c["key"]): kit(c) for c in en.values()}

    con = sqlite3.connect(f"file:{a.db}?mode=ro", uri=True)
    tempo = tempo_by_role(con)
    lanes = matchups(con, kits, tempo)
    shards, shard_edge, shard_patches = shards_by_role(a.pages)
    shares = rune_shares(a.runes)
    leads = lanes_by_role(a.lanes)

    champs = {}
    for cid in sorted(kits):
        k = kits[cid]
        roles = {}
        for r in ROLES:
            lane = lanes.get((cid, r))
            if not lane:
                continue
            row = {n: lane[n] for n in ("hard", "easy", "weak", "strong") if lane[n]}
            if (cid, r) in tempo:
                row["tempo"] = tempo[(cid, r)]
            if (cid, r) in leads:
                row["lane"], row["laneVs"] = leads[(cid, r)]
            if (cid, r) in shards:
                row["shards"] = shards[(cid, r)]
                row["shardWr"] = shard_edge[(cid, r)]
            roles[r] = row
        flags = [f for f in ("melee", "slow", "hardCc", "ultCc", "ultDash", "dot", "sustain", "tank", "assassin", "mage") if k[f]]
        champs[cid] = {"kit": flags, "dash": k["dash"], "ult": k["ult"], "ultCd": k["ultCd"],
                       "mana": k["manaRounds"], "roles": roles}

    doc = {"version": version, "shardPatches": shard_patches, "champions": champs}
    tmp = a.out + ".tmp"
    with open(tmp, "w", encoding="utf-8", newline="\n") as f:
        f.write('{"version":"%s","shardPatches":"%s","champions":{\n' % (version, shard_patches))
        f.write(",\n".join(f'"{c}":{json.dumps(v, separators=(",", ":"))}' for c, v in champs.items()))
        f.write("\n}}\n")
    json.load(open(tmp, encoding="utf-8"))
    os.replace(tmp, a.out)

    # ── Отчёт ────────────────────────────────────────────────────────────
    name = lambda c: ru.get(c, str(c))
    WORD = {"tank": "танки", "assassin": "убийцы", "diver": "ближники с рывком", "poke": "дальнобойные без рывка",
            "cc": "контроль", "sustain": "лечение и щиты", "late": "сильные в поздней", "early": "сильные рано"}
    L = [f"# Прогон всех чемпионов — {version}", ""]
    n_roles = sum(len(c["roles"]) for c in champs.values())
    L += [f"Чемпионов {len(champs)}, связок «чемпион + роль» {n_roles}.", "", "## Пробелы", ""]
    gaps = {
        "нет ни одной роли от %d игр" % MIN_ROLE_GAMES: [name(c) for c, v in champs.items() if not v["roles"]],
        "связка есть, силы по длине игры нет": [f"{name(c)} ({r})" for c, v in champs.items() for r, x in v["roles"].items() if "tempo" not in x],
        "связка есть, силы на линии нет": [f"{name(c)} ({r})" for c, v in champs.items() for r, x in v["roles"].items() if "lane" not in x],
        "связка есть, осколков нет": [f"{name(c)} ({r})" for c, v in champs.items() for r, x in v["roles"].items() if "shards" not in x],
        "связка есть, файла рун нет": [f"{name(c)} ({r})" for c, v in champs.items() for r in v["roles"] if (c, r) not in shares],
    }
    for t, v in gaps.items():
        L.append(f"- {t}: {len(v)}" + (f" — {', '.join(v[:25])}{'…' if len(v) > 25 else ''}" if v else ""))
    L += ["", "## Где профиль спорит с играми", ""]
    for title, f in CHECKS:
        hit = [f"{name(c)} ({r})" for (c, r), s in sorted(shares.items()) if c in kits and r in champs[c]["roles"] and f(kits[c], s)]
        L.append(f"- {title}: {len(hit)}" + (f" — {', '.join(hit)}" if hit else ""))
    L += ["", "## Чемпионы", "", "| чемпион | роль | до 25 / 25–35 / после 35 | проседает против | силён против | тяжёлые соперники | лёгкие |", "|---|---|---|---|---|---|---|"]
    for c, v in sorted(champs.items(), key=lambda kv: name(kv[0])):
        for r, x in v["roles"].items():
            g = lambda d: ", ".join(f"{WORD[n]} {p:+.1f}" for n, p in sorted(d.items(), key=lambda q: -abs(q[1])))
            L.append("| " + " | ".join([name(c), r, " / ".join(f"{t:+.1f}" for t in x.get("tempo", [])) or "—",
                                         g(x.get("weak", {})) or "—", g(x.get("strong", {})) or "—",
                                         ", ".join(name(i) for i in x.get("hard", [])) or "—",
                                         ", ".join(name(i) for i in x.get("easy", [])) or "—"]) + " |")
    if a.report:
        open(a.report, "w", encoding="utf-8", newline="\n").write("\n".join(L) + "\n")
    print("\n".join(L[:L.index("## Чемпионы")]))
    print(f"{a.out}: {os.path.getsize(a.out) // 1024} КБ")


if __name__ == "__main__":
    main()
