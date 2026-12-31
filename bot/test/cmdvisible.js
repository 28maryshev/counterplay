// Кому Discord показывает команды: /admin и /collect — только администраторам
// сервера, остальные — всем. Сеть не нужна. Запуск: node test/cmdvisible.js
const fs = require('node:fs');
const path = require('node:path');
const { PermissionFlagsBits } = require('discord.js');

const HIDDEN = ['admin', 'collect'];
const dir = path.join(__dirname, '..', 'commands');
let failed = 0;
const check = (ok, msg) => {
  console.log(`${ok ? '  ok  ' : '  FAIL '}${msg}`);
  if (!ok) failed++;
};

(async () => {
  for (const file of fs.readdirSync(dir).filter((f) => f.endsWith('.js'))) {
    const cmd = require(path.join(dir, file));
    const { name, default_member_permissions: perm } = cmd.data.toJSON();
    const hidden = HIDDEN.includes(name);
    const want = hidden ? String(PermissionFlagsBits.Administrator) : undefined;
    check((perm ?? undefined) === want, `/${name}: ${hidden ? 'только администраторам' : 'видна всем'}`);
    if (!hidden) continue;
    // Видимость — не защита: владелец сервера может открыть команду в настройках.
    let reply = '';
    await cmd.execute(
      { user: { id: '2' }, reply: async (r) => { reply = r.content; } },
      { config: { adminIds: ['1'] } }
    );
    check(reply === 'No access.', `/${name}: чужому по-прежнему отказ`);
  }
  process.exit(failed ? 1 : 0);
})();
