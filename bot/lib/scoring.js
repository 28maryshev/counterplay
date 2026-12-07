// Оценка кандидата для драфт-дуэлей — ядро оценки движка программы
// (RecommendationEngine.Recommend в src/Engine): те же слагаемые, веса и
// сглаживание. Чего здесь нет: личных факторов игрока (наигранность, личный
// винрейт, пулы, напарник — у бота их нет), драфт-фич на ручных тегах и
// предметах, приора по всем дивизионам. И одно отличие по данным: бот
// складывает все эло вместе, программа считает по эло игрока.
//
// Поменяли формулу в программе — поменяйте и здесь (копия на сайте убрана 28.10
// вместе с драфт-инструментом).
const dl = require('../db/dataLayer');

const K = 50; // сглаживание базового винрейта
const K_PAIR = 20; // сглаживание парных таблиц (матчапы, синергия)
const BASE_CONF = 250; // доверие к базе по объёму
const MATCHUP_CONF = 50; // доверие к паре синергии по объёму (не мерено)
const PAIR_CONF = 1000; // доверие к матчапу по объёму — по исходам 05.11.2026, как в программе
const CONF_GAMES = 60; // доверие к синергии по объёму

const W_BASE = 1.0;
const W_OTHER = 0.6; // прочие враги по таблице своей роли (запасной путь)
const W_SYNERGY = 1.2; // громкость синергии, когда все пятеро врагов известны…
const W_SYN_MAX = 1.5; // …и когда не известен ни один (в счёт — их отношение)
const BOTLANE_MIN_GAMES = 20000; // меньше кросс-данных — слагаемое бота молчит
// Вес контры на линии = очки за настоящий пункт контры × доля правды в цифре
// контры этой роли. Доли — замер по исходам матчей (pipeline/calibrate.py,
// 05.11.2026, изумруд 16.21, доверие пары 1000): топ 1,39, мид 1,24, лес 0,91,
// АДК 0,81, бот 2 на 2 — 0,88; саппорт — 0,90 (перемер 27.11.2026, 16.22; было
// 1,00). Как в программе (RecommendationEngine.Weights).
const W_COUNTER_PP = 3.7;
const LANE_TRUST = { top: 1.39, jungle: 0.91, mid: 1.24, adc: 0.81, support: 0.9 };
const W_DIRECT = Object.fromEntries(Object.entries(LANE_TRUST).map(([r, t]) => [r, W_COUNTER_PP * t]));
const BOT_DUO_TRUST = 0.88;
const W_BOTLANE = W_COUNTER_PP * BOT_DUO_TRUST; // бот 2 на 2: против вражеского дуо-партнёра
// Прочие враги — каждый своим слагаемым с долей правды своей пары ролей
// (замер 05.11.2026), и они складываются. Ключ — роли по алфавиту.
const CROSS_TRUST = {
  'adc|jungle': 0.62,
  'adc|mid': 0.61,
  'adc|support': BOT_DUO_TRUST,
  'adc|top': 0.61,
  'jungle|mid': 0.88,
  'jungle|support': 0.8,
  'jungle|top': 0.59,
  'mid|support': 0.54,
  'mid|top': 0.43,
  'support|top': 0.35
};
const crossWeight = (a, b) => W_COUNTER_PP * (CROSS_TRUST[[a, b].sort().join('|')] ?? 0);
// Синергия — тоже по парам ролей (замер по исходам 07.12.2026, изумруд 16.23,
// pipeline/calibrate.py --synergy): пп победы на пункт чистой синергии пары
// (совместный винрейт минус базы обоих). Напарник по линии (адк+саппорт)
// весит вчетверо больше прочих. Меньше двух погрешностей — половина,
// отрицательная — 0. Как в программе (RecommendationEngine.Weights, SynTrust).
const SYN_TRUST = {
  'adc|support': 0.52,
  'adc|jungle': 0.24,
  'jungle|mid': 0.2,
  'adc|mid': 0.17,
  'jungle|top': 0.1,
  'mid|support': 0.1,
  'mid|top': 0.07,
  'jungle|support': 0.025,
  'adc|top': 0.015,
  'support|top': 0
};
const SYN_TRUST_OTHER = 0.11; // роль союзника неизвестна — прочие пары вместе
const synWeight = (a, b) => W_COUNTER_PP * (SYN_TRUST[[a, b].sort().join('|')] ?? SYN_TRUST_OTHER);

/** Сглаженная дельта от 50% в процентных пунктах. */
const delta = (g, w, k = K) => (g > 0 ? ((w + k / 2) / (g + k) - 0.5) * 100 : 0);

/** Сглаженный винрейт в процентах (для показа в текстах). */
const adjPct = (g, w, k = K) => ((w + k / 2) / (g + k)) * 100;

/**
 * Ожидаемый винрейт пары по шансам из баз обоих (дельты к 50%, пп) — как
 * BlindMath.ExpectedWr программы; ответ — дельта к 50%, пп. Соперник средний —
 * ровно своя база.
 */
const expectedPp = (myPp, oppPp) => {
  const odds = (p) => {
    const q = Math.min(Math.max(p, 1e-6), 1 - 1e-6);
    return q / (1 - q);
  };
  const o = odds(0.5 + myPp / 100) / odds(0.5 + oppPp / 100);
  return (o / (1 + o) - 0.5) * 100;
};

/**
 * Оценка кандидата.
 * @param candId champion_id кандидата
 * @param role роль кандидата ('top'|...)
 * @param enemies {role: championId} — известные враги по ролям (вместе с оппонентом по линии)
 * @param allies {role: championId} — известные союзники по ролям (без слота игрока)
 * @returns {score, parts, detail} или null, если у кандидата нет базовой строки
 */
function score(candId, role, enemies, allies) {
  const baseRow = dl.wChampionStat(candId, role);
  if (!baseRow) return null;

  const rawBase = delta(baseRow.g, baseRow.w); // сила без поправки на объём
  const base = rawBase * (baseRow.g / (baseRow.g + BASE_CONF));

  // ЧИСТАЯ контра: винрейт пары минус ОЖИДАНИЕ пары по шансам из силы
  // кандидата и силы соперника, с поправкой на объём пары — иначе сильные
  // чемпионы патча выглядели бы «контрпиками всех», а сила соперника
  // усаживалась бы к нулю вместе с контрой (редкая пара против сильного —
  // «безопаснее» частой). Как в программе с 07.12.2026.
  const oppBase = new Map();
  const expect = (oppId, oppRole) => {
    const key = `${oppId}|${oppRole}`;
    if (!oppBase.has(key)) {
      const r = dl.wChampionStat(oppId, oppRole);
      oppBase.set(key, r ? delta(r.g, r.w) : 0);
    }
    return expectedPp(rawBase, oppBase.get(key));
  };
  const pureVs = (g, w, e) => (g > 0 ? (delta(g, w, K_PAIR) - e) * (g / (g + PAIR_CONF)) : 0);
  // Синергия пары: минус своя база — для объяснения; в счёт — минус базы обоих
  // (allyBase), как в замере весов пар.
  const synVs = (g, w, allyBase = 0) =>
    g > 0 ? (delta(g, w, K_PAIR) - rawBase - allyBase) * (g / (g + MATCHUP_CONF)) : 0;

  // Оппонент по линии.
  const directId = enemies[role] || 0;
  let direct = 0;
  let directDetail = null;
  if (directId) {
    const m = dl.wMatchup(candId, directId, role);
    if (m) {
      direct = pureVs(m.g, m.w, expect(directId, role));
      directDetail = { vsId: directId, adjWr: adjPct(m.g, m.w), games: Math.round(m.rawG) };
    }
  }

  // Бот — это 2 на 2: адк и саппорт контрят ещё и вражеского дуо-партнёра.
  const duoRole = role === 'adc' ? 'support' : role === 'support' ? 'adc' : null;
  const duoId = duoRole ? enemies[duoRole] || 0 : 0;

  // Прочие враги (кроме оппонента и дуо-партнёра): сперва кросс-ролевой матчап
  // «моя роль против его роли», нет такой пары — таблица своей роли. Каждый путь
  // копит игры и победы отдельно и сглаживается один раз; ожидание пула —
  // среднее ожиданий его пар по играм.
  let xg = 0, xw = 0, xe = 0, og = 0, ow = 0, oe = 0, crossScore = 0;
  for (const [eRole, eId] of Object.entries(enemies)) {
    if (!eId || eId === directId || (duoRole && eId === duoId)) continue;
    const x = dl.wCross(candId, role, eId, eRole);
    if (x) {
      const e = expect(eId, eRole);
      xg += x.g;
      xw += x.w;
      xe += x.g * e;
      crossScore += crossWeight(role, eRole) * pureVs(x.g, x.w, e);
    } else {
      const m = dl.wMatchup(candId, eId, role);
      if (m) {
        og += m.g;
        ow += m.w;
        oe += m.g * expect(eId, role);
      }
    }
  }
  const cross = pureVs(xg, xw, xg > 0 ? xe / xg : 0);
  const others = pureVs(og, ow, og > 0 ? oe / og : 0);

  // Синергия: в счёт — каждая пара своим весом пары ролей (synPts); пул со
  // всеми союзниками (syn) — для показа, как полоска в программе.
  let sg = 0, sw = 0, synPts = 0;
  let bestSyn = null;
  for (const [aRole, aId] of Object.entries(allies)) {
    if (!aId) continue;
    const s = dl.wSynergy(candId, role, aId, aRole);
    if (!s) continue;
    sg += s.g;
    sw += s.w;
    const a = dl.wChampionStat(aId, aRole);
    synPts += synWeight(role, aRole) * synVs(s.g, s.w, a ? delta(a.g, a.w) : 0);
    const d = synVs(s.g, s.w); // только для объяснения: кто из союзников лучшая пара
    if (!bestSyn || d > bestSyn.d) {
      bestSyn = { d, allyId: aId, adjWr: adjPct(s.g, s.w), games: Math.round(s.rawG) };
    }
  }
  const syn = sg > 0 ? (delta(sg, sw, K_PAIR) - rawBase) * (sg / (sg + CONF_GAMES)) : 0;

  // Синергия весит больше, пока врагов мало: в начале драфта сочетание со своими —
  // единственное, что известно.
  const known = Object.values(enemies).filter(Boolean).length;
  const wSynergy = W_SYNERGY + (W_SYN_MAX - W_SYNERGY) * Math.max(0, 1 - known / 5);

  let botlane = 0;
  if (duoRole && duoId && dl.crossGames() >= BOTLANE_MIN_GAMES) {
    const b = dl.wCross(candId, role, duoId, duoRole);
    if (b) botlane = pureVs(b.g, b.w, expect(duoId, duoRole));
  }

  const total =
    W_BASE * base +
    (W_DIRECT[role] ?? W_COUNTER_PP * 0.57) * direct +
    W_OTHER * others +
    (wSynergy / W_SYNERGY) * synPts +
    W_BOTLANE * botlane +
    crossScore;

  return {
    score: total,
    parts: { base, direct, others, cross, syn, synPts, botlane },
    detail: {
      baseAdjWr: adjPct(baseRow.g, baseRow.w),
      baseGames: Math.round(baseRow.rawG),
      direct: directDetail,
      bestSyn
    }
  };
}

module.exports = { score, delta, adjPct, K, W_DIRECT, CROSS_TRUST, SYN_TRUST };
