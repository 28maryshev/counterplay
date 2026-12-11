// Отложенные посты из control/scheduled-posts.json (формат — lib/scheduledPosts.js).
// Будится каждую минуту: файл маленький, а время публикации должно быть точным.
//
// Пост не уходит молча кривым. Заглушка в тексте, нет права звать @everyone
// в канале, окно опоздания вышло — владельцу в личку (ADMIN_USER_IDS) приходит
// одно предупреждение на причину, а пост ждёт следующей минуты: поправили файл
// или права — уйдёт сам, пока не вышло окно. Без права @everyone пост не
// публикуется вовсе: упоминание пришло бы простым текстом и никого не позвало.
const { PermissionFlagsBits } = require('discord.js');
const logger = require('../lib/logger');
const sp = require('../lib/scheduledPosts');
const { kvGet, kvSet } = require('../db/botDb');

const postedKey = (id) => `sched_posted_${id}`;
const isPosted = (id) => !!kvGet(postedKey(id));

async function tellAdmins(ctx, text) {
  for (const id of ctx.config.adminIds) {
    try {
      const user = await ctx.client.users.fetch(id);
      await user.send(text.slice(0, 2000));
    } catch (e) {
      logger.warn(`scheduledPosts: личка ${id} не доставлена: ${e.message}`);
    }
  }
}

// Одно предупреждение на причину: каждую минуту одно и то же — спам. Причина
// поменялась (поправили одно, сломалось другое) — новое предупреждение.
async function warnOnce(ctx, key, text) {
  if (kvGet(key) === text) return;
  kvSet(key, text);
  logger.warn(`scheduledPosts: ${text}`);
  await tellAdmins(ctx, `⚠️ Отложенный пост: ${text}`);
}

async function run(ctx) {
  const { posts, error } = sp.load();
  if (error) {
    await warnOnce(ctx, 'sched_file_error', `${sp.postsPath()} — ${error}`);
    return;
  }
  if (!posts.length) return;
  const now = Date.now();

  for (const p of sp.missed(posts, now, isPosted)) {
    await warnOnce(ctx, `sched_missed_${p.id}`, `«${p.id}» не опубликован: окно после ${p.at} вышло`);
  }

  for (const p of sp.due(posts, now, isPosted)) {
    const bad = sp.problems(p);
    if (bad.length) {
      await warnOnce(ctx, `sched_warn_${p.id}`, `«${p.id}» ждёт: ${bad.join('; ')}`);
      continue;
    }

    let channel;
    try {
      channel = await ctx.client.channels.fetch(p.channel);
    } catch (e) {
      await warnOnce(ctx, `sched_warn_${p.id}`, `«${p.id}» ждёт: канал ${p.channel} не открывается (${e.message})`);
      continue;
    }
    const perms = channel.permissionsFor?.(ctx.client.user);
    if (!perms || !perms.has(PermissionFlagsBits.SendMessages)) {
      await warnOnce(ctx, `sched_warn_${p.id}`, `«${p.id}» ждёт: боту нельзя писать в #${channel.name}`);
      continue;
    }
    if (p.everyone && !perms.has(PermissionFlagsBits.MentionEveryone)) {
      await warnOnce(
        ctx,
        `sched_warn_${p.id}`,
        `«${p.id}» ждёт: в #${channel.name} у бота нет права «Упоминать @everyone» — ` +
          'без него упоминание никого не позовёт. Дайте право роли бота, пост уйдёт в ту же минуту.'
      );
      continue;
    }

    const msg = await channel.send({ content: p.content, allowedMentions: sp.allowedMentions(p) });
    kvSet(postedKey(p.id), `${msg.id} ${new Date().toISOString()}`);
    logger.info(`scheduledPosts: «${p.id}» опубликован в #${channel.name} (${msg.id})`);
    await tellAdmins(ctx, `✅ Отложенный пост «${p.id}» опубликован: ${msg.url}`);
  }
}

module.exports = { run };
