// patchWatch — раз в час сверяет официальный патч (Data Dragon) и готовность
// нашей базы, и постит в #announcements ключевые переходы:
//   • вышел новый патч LoL → «собираем данные, тир-лист держим на старом»;
//   • следом — патчноут Riot: по карточке с иконкой на каждого чемпиона и
//     предмет Ущелья (lib/patchNotes.js); пока Riot его не выложил — ждём до
//     суток, потом показываем сводку из данных игры (lib/patchDiff.js);
//   • по новому патчу набралось достаточно данных → «готово, переходим».
// Руками ничего делать не нужно: после каждой публикации базы коллектор сам
// обновляет и программу (data.db), и сайт (тир-лист, контрпики, руны).
// Первый прогон инициализируется молча (не спамим стартовым состоянием).
const { COLORS, embed } = require('../lib/embeds');
const { kvGet, kvSet } = require('../db/botDb');
const freshness = require('../lib/freshness');
const patchDiff = require('../lib/patchDiff');
const patchContext = require('../lib/patchContext');
const patchNotes = require('../lib/patchNotes');
const logger = require('../lib/logger');
const {displayPatch: dp} = require('../lib/patch');

const KV_OFFICIAL = 'patchwatch_last_official';
const KV_READY = 'patchwatch_last_ready';
// Отметка о посте изменений (патчноут или сводка) ведётся отдельно от отметки
// о самом патче: номер версии появляется на CDN раньше её файлов, а патчноут
// Riot — когда как, и тогда пост надо переспросить через час, а сообщение о
// выходе патча повторять не надо.
const KV_DIFF = 'patchwatch_last_diff';

// Разом сводку не шлём: у Discord есть предел на длину сообщения, а на крупном
// патче правок бывает под сотню.
const DIFF_PAGES = 4;

// Патчноут Riot обычно выходит раньше, чем версия появляется в Data Dragon, но
// бывает и позже. Сутки ждём его, а не выкладываем сводку сразу: сводка из
// данных видит лишь часть правок, и второй пост про тот же патч был бы лишним.
const KV_NOTES_WAIT = 'patchwatch_notes_wait';
const NOTES_WAIT_MS = 24 * 3600 * 1000;

async function run(ctx, { force = false } = {}) {
  const s = await freshness.status();
  if (!s.official) {
    logger.warn('patchWatch: no official patch (Data Dragon unreachable)');
    return;
  }
  const primary = s.db && s.db.primary;
  const lastOfficial = kvGet(KV_OFFICIAL);
  const lastReady = kvGet(KV_READY);

  // Первый прогон: запомнить состояние без поста.
  if (!lastOfficial && !force) {
    kvSet(KV_OFFICIAL, s.official);
    kvSet(KV_DIFF, s.official);
    if (primary) kvSet(KV_READY, primary);
    logger.info(`patchWatch: initialized (live ${s.official}, ready ${primary || '—'})`);
    return;
  }

  const msgs = [];
  if (s.official !== lastOfficial) {
    msgs.push(
      `🌐 **New LoL patch ${dp(s.official)}** detected. Collecting matches — the tier list and guides stay on **${dp(primary || lastReady || '—')}** until the new patch has enough data.`
    );
    kvSet(KV_OFFICIAL, s.official);
  }
  if (primary && primary !== lastReady && (!lastReady || freshness.cmpPatch(primary, lastReady) > 0)) {
    msgs.push(
      `📊 **Patch ${dp(primary)} data is ready.** The tier list, counter guides and the app move to **${dp(primary)}** with the next database update — no action needed.`
    );
    kvSet(KV_READY, primary);
  }

  if (!msgs.length && force)
    msgs.push(
      `Live **${dp(s.official)}** · our DB **${dp(s.db && s.db.newest)}** (${s.db && s.db.ready ? 'ready' : 'filling'}) · site ${dp(s.published.site)} · program ${dp(s.published.program)} · runes ${dp(s.published.runes)}.`
    );

  const chId = ctx.config.channels.announcements;
  if (!chId) {
    if (msgs.length) logger.info(`patchWatch: ${msgs.join(' | ')}`);
    return;
  }

  if (msgs.length) {
    const channel = await ctx.client.channels.fetch(chId);
    await channel.send({
      embeds: [embed(COLORS.blue).setTitle('🩺 Patch watch').setDescription(msgs.join('\n\n'))]
    });
    logger.info(`patchWatch: posted (${msgs.length} note(s))`);
  }

  // Сводка идёт следом за сообщением о патче и со своей отметкой, поэтому
  // попытку видно даже в час, когда никаких переходов не случилось.
  await announceChanges(ctx, chId, s.official, lastOfficial, force);
}

/**
 * Что Riot изменил в этом патче — отдельным постом.
 *
 * Первым делом — официальный патчноут, разобранный без модели: каждое число в
 * нём напечатал сам Riot. Нет патчноута сутки — сводка сравнением данных игры
 * и пересказ, как раньше. Пересказ при патчноуте не нужен: слово разработчиков
 * и так стоит в каждой карточке.
 */
async function announceChanges(ctx, chId, official, lastOfficial, force) {
  const done = kvGet(KV_DIFF);
  if (done === official && !force) return;

  let from = done || lastOfficial;
  if (!from || freshness.cmpPatch(from, official) >= 0) {
    if (!force) {
      // Сравнивать не с чем — первый прогон с этой функцией. Запоминаем патч
      // молча, сводка уйдёт со следующим.
      kvSet(KV_DIFF, official);
      return;
    }
    // Показ по требованию: сравниваем с предыдущим патчем, его подберёт сам
    // patchDiff. Иначе проверить сводку можно было бы только дождавшись патча.
    from = undefined;
  }

  const channel = await ctx.client.channels.fetch(chId);
  const officialResult = await postOfficialNotes(channel, official);
  if (officialResult === 'posted') {
    kvSet(KV_DIFF, official);
    return;
  }
  if (officialResult === 'missing' && !force && waitForNotes(official)) return;

  let report;
  try {
    report = await patchDiff.diff({ from, to: official });
  } catch (e) {
    // Файлы нового патча ещё не выложены — отметку не ставим, попробуем на
    // следующем часу.
    logger.warn(`patchWatch: patch diff ${from} → ${official} failed — ${e.message}`);
    return;
  }

  // Сравниваемую пару называем всегда: бот мог простоять и пропустить патч, и
  // тогда сводка охватывает два шага сразу — это должно быть видно.
  const lines = [
    `Comparing **${dp(report.from)} → ${dp(report.to)}**, straight from the game data — ` +
      'prices, stats and ability numbers. Win rates come later, once enough matches are in.',
    '',
    ...patchDiff.render(report)
  ];
  const pages = patchDiff.paginate(lines);
  const shown = pages.slice(0, DIFF_PAGES);
  if (pages.length > shown.length)
    shown[shown.length - 1] += `\n\n…and ${pages.length - shown.length} more part(s) of the list.`;

  for (let i = 0; i < shown.length; i++) {
    const e = embed(COLORS.blue).setDescription(shown[i]);
    if (i === 0) e.setTitle(`🧾 What changed in patch ${dp(report.to)}`);
    await channel.send({ embeds: [e] });
  }

  kvSet(KV_DIFF, official);
  logger.info(
    `patchWatch: changes ${report.from} → ${report.to} posted (${report.total} change(s), ${shown.length} message(s))`
  );

  // Пояснения из патчноута — отдельным сообщением и уже после цифр: это
  // пересказ, и стоять рядом с измерениями он не должен. Не вышло — молчим,
  // сводка и без них полная.
  await postNotes(ctx, channel, report);
}

/**
 * Официальный патчноут в канал: 'posted', 'missing' (Riot ещё не выложил или
 * правок Ущелья не нашлось) или 'failed' (Discord не принял первое сообщение —
 * тогда сразу сводка из данных, ждать тут нечего).
 *
 * Если оборвалось посередине, пост считается вышедшим: повтор через час
 * продублировал бы уже отправленные карточки, и так каждый час.
 */
async function postOfficialNotes(channel, official) {
  const patch = dp(official);
  const notes = await patchNotes.forPatch(patch);
  const posts = notes && patchNotes.posts(notes, patch);
  if (!posts) {
    logger.info(`patchWatch: official notes for ${patch} — ${notes ? 'no Summoner’s Rift sections found' : 'not published yet'}`);
    return 'missing';
  }
  let sent = 0;
  try {
    for (const p of posts) {
      await channel.send(p);
      sent++;
    }
  } catch (e) {
    logger.error(`patchWatch: official notes ${patch} — message ${sent + 1}/${posts.length} failed: ${e.message}`);
    if (!sent) return 'failed';
  }
  const cards = posts.reduce((n, p) => n + p.embeds.length, 0) - 1;
  logger.info(`patchWatch: official notes ${patch} posted (${cards} card(s), ${sent}/${posts.length} message(s))`);
  return 'posted';
}

/** Ждать ли ещё патчноута: true — первые сутки после того, как его не нашли. */
function waitForNotes(official) {
  const now = Date.now();
  let since = null;
  try {
    const v = JSON.parse(kvGet(KV_NOTES_WAIT) || 'null');
    if (v && v.patch === official) since = v.since;
  } catch {
    /* испорченная отметка — начнём отсчёт заново */
  }
  if (since == null) {
    since = now;
    kvSet(KV_NOTES_WAIT, JSON.stringify({ patch: official, since }));
  }
  if (now - since < NOTES_WAIT_MS) return true;
  logger.warn(`patchWatch: no official notes for ${dp(official)} after a day — posting the game-data list instead`);
  return false;
}

/** Что сравнение сочло изменённым — подсказка модели, куда смотреть. */
function focusOf(report) {
  return [
    ...report.items.changed.map((e) => e.name),
    ...report.items.added.map((e) => e.name),
    ...report.champions.added.map((e) => e.name),
    // Чемпионы, у которых тронуты умения: правка одной базовой характеристики
    // редко стоит объяснения, переработка — всегда.
    ...report.champions.changed.filter((e) => e.spells.length || e.text.length).map((e) => e.name)
  ];
}

async function postNotes(ctx, channel, report) {
  const patch = dp(report.to);
  const notes = await patchContext.forPatch(ctx, { patch, focus: focusOf(report) });
  if (!notes) return;

  const e = embed(COLORS.gold)
    .setTitle(`📰 Patch ${patch} in Riot’s own words`)
    .setDescription(notes.lines.map((l) => `• ${l}`).join('\n'))
    // Свою подпись здесь ставить нельзя: этот блок пришёл не из нашей базы, и
    // выдавать его за наши данные — ровно то, чего мы не делаем.
    .setFooter({ text: 'Retold from the official patch notes — not measured like the list above.' });
  if (notes.sources.length) e.setURL(notes.sources[0].url);

  await channel.send({ embeds: [e] });
  logger.info(`patchWatch: patch notes context posted (${notes.lines.length} line(s))`);
}

module.exports = { run };
