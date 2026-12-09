# -*- coding: utf-8 -*-
"""
TrollExport — выгрузка тролл-пиков (pipeline/export_troll.py, с 09.12.2026)
для режима «Тролл-пики» в программе.

  1. классы предметов по Data Dragon: Зуб Нашора — ap, Грань — mk, Шипованный
     доспех — tank, Искупление — ench, Гинсу — hybrid; Медальон и Клятва
     рыцаря (и их номера 32xxxx) — util: их берут саппорты любого склада, и
     у Лулу с Нами они выходили «тролл-танк-сборкой»;
  2. офф-роль попадает в список, когда редка и для чемпиона, и для роли, игр
     хватает и побеждают не безнадёжно; не попадает основная роль, частая на
     роли (не «классика»), слишком проигрышная, лес без Кары, линия с Карой,
     связка без файла (её рун и сборки у программы не будет);
  3. «классике» (Тимо саппорт) разрешена доля роли повыше;
  4. офф-роль без обычного файла связки (страницы рун раздроблены: AP-Рэйкан
     на миде) получает свой файл по мягким порогам, и пороги обычной
     выгрузки после этого возвращаются;
  5. окно — все содержательные патчи, сборки с убранными из игры
     предметами выбрасываются;
  6. сборка сообщества (COMMUNITY) собирается из наших игр даже из
     уникальных наборов, становится главной у пика, прежняя — второй
     строкой; связки нет в наших матчах — ничего не выдумываем;
  7. сборка из гайда (GUIDES) без убранных предметов, кейстоун гайда
     первым; меньше трёх живых предметов — пика нет; обычная для чемпиона
     сборка из гайда не берётся;
  8. в режим идут только необычные сборки (необычность от TROLL_MIN_NOVEL),
     известные и названные владельцем; AP-Диана саппортом — нет.

Своя маленькая база-выжимка во временной папке (таблицы как у
export_snapshot). Сеть не нужна. Рабочих баз не трогает.

    python tests/TrollExport/check.py        # 0 — всё хорошо, 1 — нет
"""
import shutil
import sqlite3
import sys
import tempfile
from pathlib import Path

sys.stdout.reconfigure(encoding='utf-8')

ROOT = Path(__file__).resolve().parents[2]
TMP = Path(tempfile.mkdtemp(prefix='cp-trollexport-'))
sys.path.insert(0, str(ROOT / 'pipeline'))
import export_troll as et            # noqa: E402

failures: list[str] = []
PS = ['16.22', '16.23']


def check(ok: bool, what: str):
    print(f'  {"ok  " if ok else "FAIL"} {what}')
    if not ok:
        failures.append(what)


# ── 1. Классы предметов ────────────────────────────────────────────────────
print('1. классы предметов')


def item(tags, stats, total=3000):
    return {'maps': {'11': True}, 'gold': {'purchasable': True, 'total': total},
            'tags': tags, 'stats': stats}


items = {
    '3115': item(['AttackSpeed', 'SpellDamage', 'OnHit'], {'FlatMagicDamageMod': 80, 'PercentAttackSpeedMod': 0.5}),
    '3031': item(['CriticalStrike', 'Damage'], {'FlatCritChanceMod': 0.25, 'FlatPhysicalDamageMod': 75}),
    '3075': item(['Health', 'Armor'], {'FlatHPPoolMod': 150, 'FlatArmorMod': 75}),
    '3107': item(['SpellDamage', 'ManaRegen'], {'FlatMagicDamageMod': 30}),
    '3124': item(['Damage', 'AttackSpeed', 'SpellDamage'], {'FlatMagicDamageMod': 30, 'FlatPhysicalDamageMod': 30}),
    '3190': item(['Health', 'SpellBlock', 'Armor', 'Aura'], {'FlatHPPoolMod': 200, 'FlatArmorMod': 30}),
    '323109': item(['Health', 'Armor'], {'FlatHPPoolMod': 300, 'FlatArmorMod': 50}),
    '3006': item(['Boots', 'AttackSpeed'], {'PercentAttackSpeedMod': 0.35}, 1100),
    '1036': item(['Damage'], {'FlatPhysicalDamageMod': 10}, 350),
}
cls = et.item_classes(items)
want = {3115: 'ap', 3031: 'mk', 3075: 'tank', 3107: 'ench', 3124: 'hybrid', 3190: 'util', 323109: 'util'}
check(all(cls.get(k) == v for k, v in want.items()), f'классы: {cls}')
check(3006 not in cls and 1036 not in cls, 'обувь и компоненты классов не имеют')
check(et.build_class([3190, 323109, 3107, 3107], cls) is None,
      'сборка из Медальона, Клятвы и двух лекарских — не «танк» (util не в счёт, на класс мало)')
check(et.build_class([3115, 3115, 3115, 3031], cls) == 'ap', 'три AP из четырёх — AP-сборка')

# ── 1б. Необычность сборки ─────────────────────────────────────────────────
print('1б. необычность сборки (для тега и подбора)')
mid = {'ap': 74.0, 'ad': 12.0, 'tank': 2.5, 'mk': 9.0, 'ench': 2.5}
sup = {'ap': 45.0, 'ench': 23.0, 'tank': 20.0, 'ad': 10.0, 'mk': 2.0}
check(et.unusual(sup, 'ap') == 0, 'AP на саппорте — обычное дело (маг-саппорт): 0')
check(et.unusual(mid, 'ad') < 0.3, f'ассасин на миде (12% сборок) — почти обычное: {et.unusual(mid, "ad"):.2f}')
check(et.unusual(mid, 'tank') > 0.8 and et.unusual(sup, 'mk') > 0.8,
      f'танк на миде и крит на саппорте — необычно: {et.unusual(mid, "tank"):.2f}, {et.unusual(sup, "mk"):.2f}')
check(et.dominant_class([3115, 3031, 3115, 3031], cls) == 'ap', 'у ничьей — класс предмета, купленного раньше')
check(et.dominant_class([3190, 3006], cls) is None, 'без классовых предметов — класса нет')

# ── 2–3. Офф-роли ──────────────────────────────────────────────────────────
print('2. офф-роли')
con = sqlite3.connect(str(TMP / 'snap.db'))
con.execute('CREATE TABLE base_wr (champion_id, role, patch, games, wins)')
con.execute('CREATE TABLE spell_wr (champion_id, role, spells, patch, games, wins)')

FLASH_IGNITE, FLASH_SMITE = '4,14', '4,11'


def combo(c, r, games, wr, spells=FLASH_IGNITE):
    con.execute('INSERT INTO base_wr VALUES (?,?,?,?,?)', (c, r, '16.23', games, round(games * wr)))
    con.execute('INSERT INTO spell_wr VALUES (?,?,?,?,?,?)', (c, r, spells, '16.23', games, round(games * wr)))


# Наполнитель: на каждой роли — пять миллионов игр, как в выжимке двух патчей.
for i, r in enumerate(['top', 'jungle', 'mid', 'adc', 'support']):
    combo(900 + i, r, 5_000_000, 0.5, FLASH_SMITE if r == 'jungle' else FLASH_IGNITE)

combo(202, 'adc', 150_000, 0.5)                         # Джин: основная роль
combo(202, 'jungle', 1_800, 0.42, FLASH_SMITE)          # лес с Карой — тролль
combo(202, 'top', 4_600, 0.459)                         # топ — тролль
combo(202, 'mid', 1_000, 0.38)                          # проигрышный — нет
combo(85, 'top', 12_000, 0.5)                           # Кеннен: основная
combo(85, 'adc', 1_000, 0.488)                          # стрелок — тролль
combo(85, 'jungle', 900, 0.47)                          # лес БЕЗ Кары — нет
combo(85, 'support', 500, 0.5, FLASH_SMITE)             # линия С Карой — нет
combo(17, 'top', 230_000, 0.5)                           # Тимо: основная
combo(17, 'support', 25_000, 0.5)                       # 0,5% роли — классика, да
combo(18, 'adc', 250_000, 0.5)                           # Тристана: основная
combo(18, 'mid', 25_000, 0.48)                          # 0,5% роли, не классика — нет
combo(51, 'adc', 60_000, 0.5)                           # Кейтлин
combo(51, 'support', 400, 0.46)                         # файла связки нет — нет
combo(99, 'mid', 2_000, 0.5)                            # Люкс
combo(99, 'adc', 200, 0.5)                              # мало игр — нет
con.commit()

available = {'202-jungle', '202-top', '202-mid', '202-adc', '85-adc', '85-jungle', '85-support',
             '85-top', '17-support', '17-top', '18-mid', '99-adc'}
picks = {(p['c'], p['r']): p for p in et.role_picks(con, PS, available)}
print('   ', sorted(picks))
check((202, 'jungle') in picks and (202, 'top') in picks and (85, 'adc') in picks,
      'Джин в лесу (с Карой) и на топе, Кеннен стрелком — в списке')
check((202, 'adc') not in picks and (85, 'top') not in picks, 'основные роли — нет')
check((202, 'mid') not in picks, 'проигрышная связка (38%) — нет')
check((85, 'jungle') not in picks, 'лес без Кары — нет (ошибка разметки ролей)')
check((85, 'support') not in picks, 'линия с Карой — нет')
check((51, 'support') not in picks, 'связки без файла рун и сборки — нет')
check((99, 'adc') not in picks, 'меньше ROLE_MIN_GAMES игр — нет')
check((18, 'mid') not in picks, '0,5% игр роли и не классика — нет')
print('3. классика')
check((17, 'support') in picks, 'Тимо саппорт на 0,5% роли — классика, есть')
p = picks.get((85, 'adc'))
check(p is not None and p['kind'] == 'role' and 0 < p['rare'] <= 1 and p['share'] > 0 and p['roleShare'] > 0,
      f'у пика вид, доли и редкость: {p}')
check(picks.get((202, 'jungle'), {}).get('rare', 0) > picks.get((17, 'support'), {}).get('rare', 1),
      'Джин в лесу реже Тимо саппорта — и редкость у него выше')
con.close()

# ── 4. Своя сборка, когда обычного файла нет ───────────────────────────────
print('4. офф-роль без обычного файла — свой файл в troll.json')
import collect                       # noqa: E402
import export_runes as er            # noqa: E402
RAKAN, ELECTRO = 497, 8112
work = collect.init_db(str(TMP / 'data.db'))
T, P = 'emerald', '16.23'


def rakan_mid(table, *vals):
    work.execute(f'INSERT INTO {table} VALUES ({",".join("?" * (len(vals) + 4))})',
                 (RAKAN, 'mid', *vals[:-2], T, P, *vals[-2:]))


rakan_mid('base_wr', 700, 355)
rakan_mid('keystone_wr', ELECTRO, 565, 290)
# Как у Рэйкана на миде: игры Электрокута раздроблены по страницам, ни одна
# не набирает MIN_PAGE = 40 — обычная выгрузка связку выбрасывает.
for n in range(20):
    rakan_mid('rune_page', ELECTRO, 8100, 8200, f'8112,8139,8138,{8105 + n % 3}|8226,{8210 + n}',
              '5008,5008,5011', 28, 14 + n % 3)
for items, g in (('3020,4645,4646', 34), ('3020,4645,4646,6653', 26), ('3020,3089,4645,4646', 13),
                 ('3020,3089,4645,4646,3118', 13)):
    rakan_mid('item_build', items, g, g // 2)
rakan_mid('spell_wr', '4,14', 600, 300)
work.commit()

limits = (er.MIN_PAGE, er.MIN_KEYSTONE, er.MIN_GAMES, er.MIN_PAGE_SHARE, er.MIN_BUILD, er.MIN_ITEM)
plain = er.build_champ_role(work, RAKAN, 'mid', [P])
own = et.relaxed_stats(work, RAKAN, 'mid', [P])
check(plain is None, 'обычная выгрузка AP-Рэйкана на миде не берёт (страницы по 28 игр)')
check(own is not None and own['keystones'] and own['keystones'][0]['id'] == ELECTRO and own['builds'],
      f'своя — с Электрокутом и сборкой: {own and [k["id"] for k in own["keystones"]]}, '
      f'{own and own["builds"] and own["builds"][0]["items"]}')
check(own is not None and own.get('vs') == {} and 'perkVs' not in own, 'поправок против соперников в ней нет')
check((er.MIN_PAGE, er.MIN_KEYSTONE, er.MIN_GAMES, er.MIN_PAGE_SHARE, er.MIN_BUILD, er.MIN_ITEM) == limits,
      f'пороги обычной выгрузки после неё на месте: {limits}')

print('6. сборки сообщества')
# Известная тролль-сборка (COMMUNITY) — танк-Рэйкан на миде: 25 игр, и все
# наборы уникальные (по игре) — обычный разбор такие отбрасывает.
TANK = [3075, 3143, 3065, 3068, 3742, 2502]
ccls = {**{i: 'ap' for i in (3020, 4645, 4646, 6653, 3089, 3118)}, **{i: 'tank' for i in TANK}}
import itertools
# Как в жизни: ядро из трёх танк-предметов, к нему разные довески, и почти
# каждый набор — одна-две игры.
extra = [list(t) for k in range(4) for t in itertools.combinations([3068, 3742, 2502, 3020], k)]
for n, more in enumerate(extra):
    rakan_mid('item_build', ','.join(map(str, sorted(TANK[:3] + more))), 2 if n < 9 else 1, n % 2)
work.commit()
et.COMMUNITY = [(RAKAN, 'mid', 'tank', 3)]
prev = {'c': RAKAN, 'r': 'mid', 'kind': 'role', 'cls': 'ap', 'stats': own, 'games': 699, 'wr': 50.6}
picks = et.apply_community(work, [P], ccls, [prev], lambda c, r: own)
b = picks[0]['stats']['builds']
check(len(picks) == 1 and picks[0].get('meme') and picks[0]['cls'] == 'tank',
      f'офф-роль с известной сборкой — тот же пик, помечен и с её классом: {picks[0].get("cls")}')
check(sum(ccls.get(i) == 'tank' for i in b[0]['items']) >= 3 and len(b) == 2 and b[1].get('alt'),
      f'главная сборка — танк из наших игр, прежняя AP — второй строкой: {b[0]["items"]} / {len(b)}')
et.COMMUNITY = [(RAKAN, 'top', 'tank', 3)]
check(et.apply_community(work, [P], ccls, [], lambda c, r: own) == [],
      'связки нет в наших матчах — известную сборку не выдумываем')

print('7. сборки из гайдов (GUIDES)')
# Крит-Рэйкана на миде у нас нет — сборка из гайда; предмета, которого больше
# нет в игре (9999), в ней не остаётся. AP-Рэйкан на миде — его обычная
# сборка (все его сборки там AP) — из гайда не берётся.
et.COMMUNITY = []
ccls.update({3031: 'mk', 3046: 'mk', 3036: 'mk'})
et.GUIDES = [(RAKAN, 'mid', [3031, 3006, 9999, 3046, 3036], ELECTRO)]
picks = et.apply_community(work, [P], ccls, [], lambda c, r: own, alive={3031, 3006, 3046, 3036})
g = picks[0] if picks else {}
check(g.get('meme') and g.get('cls') == 'mk' and g['stats']['builds'][0]['items'] == [3031, 3006, 3046, 3036],
      f'сборка из гайда без убранного предмета: {g and g["stats"]["builds"][0]["items"]}')
check(g and g['stats']['keystones'][0]['id'] == ELECTRO and g['stats']['builds'][0].get('guide'),
      'кейстоун гайда первым, сборка помечена «из гайда»')
et.GUIDES = [(RAKAN, 'mid', [3031, 9999, 9998], ELECTRO)]
check(et.apply_community(work, [P], ccls, [], lambda c, r: own, alive={3031}) == [],
      'меньше трёх живых предметов — пика нет')
et.GUIDES = [(RAKAN, 'mid', [4645, 3020, 4646, 6653], ELECTRO)]
check(et.apply_community(work, [P], ccls, [], lambda c, r: own) == [],
      'обычная для чемпиона сборка (AP-Рэйкан на миде) из гайда не берётся')

print('8. в режиме — только необычные сборки')
check(not et.keep_pick({'c': 131, 'r': 'support', 'build': [1], 'novel': 0.0}),
      'AP-Диана саппортом (обычный маг-саппорт, необычность 0) — нет')
check(et.keep_pick({'c': 22, 'r': 'support', 'build': [1], 'novel': 1.0}), 'AP-Эш саппортом — да')
check(et.keep_pick({'c': 98, 'r': 'mid', 'build': [1], 'novel': 0.1, 'meme': True}), 'известная сборка — да')
check(et.keep_pick({'c': 17, 'r': 'support', 'build': [1], 'novel': 0.0}), 'Тимо-саппорт, названный владельцем, — да')
check(not et.keep_pick({'c': 17, 'r': 'support', 'novel': 1.0}), 'без сборки — нет')

print('5. все патчи и убранные предметы')
check(et.all_patches(work) == [P], f'патчи выгрузки — все содержательные: {et.all_patches(work)}')
rakan_mid('item_build', '3020,9999,4645', 50, 25)          # 9999 — предмета больше нет
work.commit()
before = work.execute('SELECT COUNT(*) FROM item_build').fetchone()[0]
et.drop_removed_items(work, {str(i): {} for i in (3020, 4645, 4646, 6653, 3089, 3118, *TANK)}, log=lambda m: None)
after = work.execute('SELECT COUNT(*) FROM item_build').fetchone()[0]
check(before - after == 1 and not work.execute("SELECT 1 FROM item_build WHERE items LIKE '%9999%'").fetchone(),
      f'сборка с убранным предметом выброшена, прочие на месте: {before} → {after}')
work.close()

shutil.rmtree(TMP, ignore_errors=True)
print()
print('ВСЁ ХОРОШО' if not failures else f'ПРОВАЛЕНО: {len(failures)}')
sys.exit(1 if failures else 0)
