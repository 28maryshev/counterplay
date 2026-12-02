#!/usr/bin/env python3
"""Умения чемпионов для страниц контрпиков сайта — из свежего Data Dragon.

Сайт показывает на странице чемпиона его пассивку и четыре умения: название и
описание на языке страницы. До 02.12 они жили в `data/abilities.json`, снятом
руками один раз в июле (16.13.1), и к патчу 16.23 отстали на десять патчей.
Программа берёт Data Dragon самой свежей версии при каждом запуске; теперь и
сайт: этот скрипт идёт в `publish_site.sh` вместе с прочими выгрузками, файл
уезжает в `data/draft/` сервера сайта и вшивается в сборку.

Языки — те же, что у программы (`src/Ui/Loc.cs`): у украинского своей локали в
Data Dragon нет, он берёт английскую.

Скачивается `championFull.json` на 14 локалей (~430 КБ сжатого на каждую),
поэтому результат кладётся в кэш по номеру версии: внутри одного патча повторная
выкладка сайта Data Dragon не трогает.

Запуск:
    python3 export_abilities.py --out DIR [--cache DIR] [--version 16.23.1]

Выход — DIR/abilities.json:
    {"version": "16.23.1",
     "abilities": {"Yasuo": [{"slot": "P", "icon": "p",
                              "name": {"en": …, "ru": …, …},
                              "desc": {"en": …, …}}, …]}}
Ключ — идентификатор Data Dragon (`ddKey` в гайдах сайта), слоты P Q W E R,
`icon` — имя иконки умения в Community Dragon.

Только стандартная библиотека: скрипт работает на хосте коллектора, как и
остальные выгрузки сайта.
"""
import argparse
import glob
import gzip
import html
import json
import os
import re
import shutil
import sys
import urllib.request

DD = "https://ddragon.leagueoflegends.com"

# Язык сайта → локаль Data Dragon. Один в один с src/Ui/Loc.cs программы.
LOCALES = {
    "en": "en_US", "es": "es_ES", "pt": "pt_BR", "de": "de_DE", "fr": "fr_FR",
    "it": "it_IT", "pl": "pl_PL", "ru": "ru_RU", "uk": "en_US", "tr": "tr_TR",
    "vi": "vi_VN", "th": "th_TH", "ja": "ja_JP", "ko": "ko_KR", "zh": "zh_CN",
}
SLOTS = ["Q", "W", "E", "R"]


def fetch_json(url: str):
    req = urllib.request.Request(url, headers={
        "Accept-Encoding": "gzip", "User-Agent": "counterplay-collector"})
    with urllib.request.urlopen(req, timeout=60) as r:
        body = r.read()
        if r.headers.get("Content-Encoding") == "gzip":
            body = gzip.decompress(body)
    return json.loads(body.decode("utf-8"))


def clean(text: str) -> str:
    """Описание из Data Dragon — с разметкой клиента. Перенос строки — пробел
    (в июльском снимке слова склеивались: «in a line.On hit»), остальные теги
    долой, сущности раскрываем. После китайской и японской точки пробел не
    нужен — там его не ставят."""
    s = re.sub(r"<br\s*/?>", " ", text or "", flags=re.I)
    s = re.sub(r"<[^>]+>", "", s)
    s = html.unescape(s).replace(" ", " ")
    s = re.sub(r"\s+", " ", s).strip()
    s = re.sub(r"(?<=[。！？])\s+", "", s)
    return s


def build(version: str) -> dict:
    per_locale = {}
    for dd_loc in sorted(set(LOCALES.values())):
        data = fetch_json(f"{DD}/cdn/{version}/data/{dd_loc}/championFull.json")["data"]
        per_locale[dd_loc] = data
        print(f"  {dd_loc}: {len(data)} чемпионов", file=sys.stderr)

    base = per_locale["en_US"]
    out = {}
    for key in sorted(base):
        champ_slots = []
        for i, slot in enumerate(["P"] + SLOTS):
            names, descs = {}, {}
            for site_loc, dd_loc in LOCALES.items():
                c = per_locale[dd_loc].get(key) or base[key]
                part = c["passive"] if slot == "P" else c["spells"][i - 1]
                names[site_loc] = clean(part["name"])
                descs[site_loc] = clean(part["description"])
            champ_slots.append({"slot": slot, "icon": slot.lower(), "name": names, "desc": descs})
        out[key] = champ_slots
    return {"version": version, "abilities": out}


def main():
    # На машине разработки консоль в cp1251 — без этого отчёт превращается в «���».
    sys.stderr.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser(description="Умения чемпионов для сайта из Data Dragon")
    ap.add_argument("--out", required=True, help="папка, куда положить abilities.json")
    ap.add_argument("--cache", help="папка кэша по версиям (без неё — всегда качать)")
    ap.add_argument("--version", help="версия Data Dragon (по умолчанию — свежая)")
    args = ap.parse_args()

    version = args.version or fetch_json(f"{DD}/api/versions.json")[0]
    os.makedirs(args.out, exist_ok=True)
    target = os.path.join(args.out, "abilities.json")

    cached = os.path.join(args.cache, f"abilities-{version}.json") if args.cache else None
    if cached and os.path.exists(cached):
        shutil.copyfile(cached, target)
        print(f"умения {version}: из кэша", file=sys.stderr)
        return

    doc = build(version)
    # Предохранитель: пустой или куцый ответ Data Dragon не должен затереть на
    # сайте рабочий файл. Чемпионов сейчас 170+.
    if len(doc["abilities"]) < 150:
        sys.exit(f"умения {version}: всего {len(doc['abilities'])} чемпионов — не выкладываю")

    tmp = target + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(doc, f, ensure_ascii=False, separators=(",", ":"))
    os.replace(tmp, target)

    if args.cache:
        os.makedirs(args.cache, exist_ok=True)
        shutil.copyfile(target, cached)
        # Держим две последние версии — больше незачем.
        old = sorted(glob.glob(os.path.join(args.cache, "abilities-*.json")),
                     key=os.path.getmtime)[:-2]
        for p in old:
            os.remove(p)
    print(f"умения {version}: {len(doc['abilities'])} чемпионов", file=sys.stderr)


if __name__ == "__main__":
    main()
