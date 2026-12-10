// Проверка команды /patch на выдуманном состоянии: ни сети, ни Discord, ни базы.
// Запуск: node test/patchcmd.js
//
// С 20.08 по 10.12.2026 команда падала на каждом вызове: звала dp(...), не
// подключив lib/patch.js, — а заметить это можно было только вызвав её в
// Discord. Здесь она вызывается на подставном interaction.
process.env.DISCORD_TOKEN = process.env.DISCORD_TOKEN || 'offline';
process.env.CLIENT_ID = process.env.CLIENT_ID || 'offline';
process.env.GUILD_ID = process.env.GUILD_ID || 'offline';
process.env.BOT_DB_PATH =
  process.env.BOT_DB_PATH || require('path').join(require('os').tmpdir(), 'counterplay-test-bot.db');

const assert = require('assert');
const freshness = require('../lib/freshness');
const patch = require('../commands/patch');

let passed = 0;
async function check(name, fn) {
  try {
    await fn();
    passed++;
    console.log(`  ok  ${name}`);
  } catch (e) {
    console.error(`  FAIL ${name}: ${e.message}`);
    process.exitCode = 1;
  }
}

/** Ответ команды на подставном interaction: то, что ушло бы в editReply. */
async function run(state) {
  freshness.status = async () => state;
  let reply = null;
  await patch.execute({ deferReply: async () => {}, editReply: async (p) => (reply = p) });
  assert.ok(reply, 'ответа нет');
  return JSON.stringify(reply.embeds.map((e) => (e.toJSON ? e.toJSON() : e)));
}

(async () => {
  console.log('\n/patch');

  await check('база готова: игровые номера патчей, всё на одном патче', async () => {
    const out = await run({
      official: '16.24',
      db: { patches: ['16.24'], newest: '16.24', primary: '16.24', ready: true, fraction: 1 },
      published: { site: '16.24', program: '16.24', runes: '16.24' }
    });
    assert.ok(out.includes('26.24'), out);
    assert.ok(!out.includes('16.24'), 'наружу ушёл номер из данных');
    assert.ok(out.includes('Everything is on'));
  });

  await check('база набирается, сайт отстал: процент и «Behind: site»', async () => {
    const out = await run({
      official: '16.24',
      db: { patches: ['16.23', '16.24'], newest: '16.24', primary: '16.23', ready: false, fraction: 0.42 },
      published: { site: '16.22', program: '16.23', runes: '16.23' }
    });
    assert.ok(out.includes('42%'), out);
    assert.ok(out.includes('Behind: **site**'), out);
  });

  // Так выглядит каждая первая неделя патча: база программы уже несёт матчи
  // нового патча, а основной держится на прошлом. Раньше это было «Behind:
  // program — needs an update» — неправда, программа впереди и выберет патч сама.
  await check('программа впереди основного патча — не «отстала»', async () => {
    const out = await run({
      official: '16.24',
      db: { patches: ['16.23', '16.24'], newest: '16.24', primary: '16.23', ready: false, fraction: 0.28 },
      published: { site: '16.23', program: '16.24', runes: '16.23' }
    });
    assert.ok(!out.includes('Behind'), out);
    assert.ok(!out.includes('⚠️'), out);
    assert.ok(out.includes('Everything is on'), out);
  });

  await check('нет ни базы, ни Data Dragon — ответ всё равно есть', async () => {
    const out = await run({ official: null, db: null, published: {} });
    assert.ok(out.includes('no data'), out);
  });

  console.log(`\n${passed} проверок пройдено${process.exitCode ? ', есть падения' : ''}`);
})();
