// Еженедельное письмо владельцу: SEO-план — шаг, что сделано, цифры, что от
// него нужно (решение владельца 02.12.2026; до того здесь было голое «пора
// посмотреть позиции» со списком цифр из сентября).
//
// Приходит в личные сообщения, а не в канал: канал установок на сервере не
// настроен (CH_INSTALLS пуст), да и письмо это личное. Адресаты — ADMIN_USER_IDS.
//
// Цифры бот не считает и не должен: ключи Search Console и Bing лежат ТОЛЬКО
// на машине владельца. Их пишет в план сессия Claude, план приезжает в
// control/ с `bash ops/journal-push.sh`, письмо собирает lib/seoPlan.js.
const { COLORS, embed } = require('../lib/embeds');
const logger = require('../lib/logger');
const seoPlan = require('../lib/seoPlan');

async function run(ctx) {
  const { client, config } = ctx;
  if (!config.adminIds.length) {
    logger.warn('seoReminder: некому писать — ADMIN_USER_IDS пуст');
    return;
  }

  const plan = seoPlan.loadPlan();
  if (!plan) logger.warn(`seoReminder: плана нет или он битый — ${seoPlan.planPath()}`);
  const today = new Date().toISOString().slice(0, 10);
  const r = plan ? seoPlan.render(plan, today) : seoPlan.missing();

  const e = embed(plan ? COLORS.blue : COLORS.red).setTitle(r.title).setDescription(r.description);
  if (r.fields.length) e.addFields(...r.fields);
  if (r.footer) e.setFooter({ text: r.footer });

  let sent = 0;
  for (const id of config.adminIds) {
    try {
      const user = await client.users.fetch(id);
      await user.send({ embeds: [e] });
      sent++;
    } catch (err) {
      // Закрытые личные сообщения — не повод ронять задачу остальным адресатам.
      logger.warn(`seoReminder: не доставлено ${id}: ${err.message}`);
    }
  }
  logger.info(`seoReminder: отправлено ${sent} из ${config.adminIds.length}`);
}

module.exports = { run };
