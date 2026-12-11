// Проверка отложенных постов (lib/scheduledPosts.js) без Discord и без сети.
//
//   node test/scheduledposts.js                   — правила на встроенных примерах
//   node test/scheduledposts.js <файл постов>     — то же плюс разбор настоящего файла
//
// Что держит: пост уходит не раньше своего времени и не позже окна, второй раз
// не уходит, заглушка в тексте его держит, @everyone звенит только по флагу,
// битый файл не роняет задачу. Выход 1 — если хоть одно правило нарушено.
const fs = require('fs');
const os = require('os');
const path = require('path');
const sp = require('../lib/scheduledPosts');

let failed = 0;
function check(ok, what) {
  console.log(`  ${ok ? 'ok  ' : 'FAIL'} ${what}`);
  if (!ok) failed++;
}

const CH = '1525904453717463040';
const at = '2026-12-14T08:10:00Z';
const T = Date.parse(at);
const post = { id: 'launch', at, channel: CH, content: 'Hi @everyone https://example.com', everyone: true };
const none = () => false;

console.log('время:');
check(sp.due([post], T - 60e3, none).length === 0, 'за минуту до времени — не уходит');
check(sp.due([post], T, none).length === 1, 'в свою минуту — уходит');
check(sp.due([post], T + 11 * 3600e3, none).length === 1, 'через 11 ч (бот лежал) — ещё уходит');
check(sp.due([post], T + 13 * 3600e3, none).length === 0, 'через 13 ч — окно вышло, не уходит');
check(sp.missed([post], T + 13 * 3600e3, none).length === 1, '…и попадает в «не опубликован»');
check(sp.due([{ ...post, lateHours: 1 }], T + 2 * 3600e3, none).length === 0, 'своё окно lateHours работает');
check(sp.due([post], T + 60e3, (id) => id === 'launch').length === 0, 'отправленный второй раз не уходит');
check(sp.missed([post], T + 13 * 3600e3, (id) => id === 'launch').length === 0, 'отправленный не числится пропущенным');

console.log('содержимое:');
check(sp.problems(post).length === 0, 'нормальный пост — без замечаний');
check(sp.problems({ ...post, content: 'go <ссылка на страницу запуска>' }).some((s) => s.includes('заглушка')),
  'заглушка «<ссылка …>» держит пост');
check(sp.problems({ ...post, content: 'see <link>' }).some((s) => s.includes('заглушка')), 'заглушка «<link>» тоже');
check(sp.problems({ ...post, content: 'x'.repeat(2001) }).some((s) => s.includes('2000')), 'длиннее 2000 — держит');
check(sp.problems({ ...post, channel: 'general' }).some((s) => s.includes('канала')), 'имя вместо id канала — держит');
check(sp.problems({ ...post, at: 'завтра' }).some((s) => s.includes('at')), 'нечитаемое время — держит');
check(sp.problems({ ...post, content: 'Hi <@123456789012345678>' }).length === 0, 'упоминание человека — не заглушка');
check(JSON.stringify(sp.allowedMentions(post)) === '{"parse":["everyone"]}', 'everyone: true — @everyone звенит');
check(JSON.stringify(sp.allowedMentions({ ...post, everyone: false })) === '{"parse":[]}', 'без флага — упоминания глушатся');

console.log('файл:');
const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'sched-'));
const f = (name, text) => {
  const p = path.join(dir, name);
  fs.writeFileSync(p, text);
  return p;
};
check(sp.load(path.join(dir, 'нет.json')).posts.length === 0 && !sp.load(path.join(dir, 'нет.json')).error,
  'нет файла — пустой список без ошибки');
check(!!sp.load(f('bad.json', '[{')).error, 'битый JSON — ошибка, не исключение');
check(!!sp.load(f('obj.json', '{}')).error, 'не массив — ошибка');
check(sp.load(f('ok.json', JSON.stringify([post]))).posts.length === 1, 'нормальный файл читается');
fs.rmSync(dir, { recursive: true, force: true });

const real = process.argv[2];
if (real) {
  console.log(`\nнастоящий файл ${real}:`);
  const { posts, error } = sp.load(real);
  check(!error, `читается${error ? ` (${error})` : ''}`);
  for (const p of posts) {
    const bad = sp.problems(p);
    console.log(`  • ${p.id} — ${p.at} → канал ${p.channel}${p.everyone ? ', @everyone' : ''}, ${String(p.content || '').length} знаков`);
    console.log(bad.length ? `    ждёт: ${bad.join('; ')}` : '    готов к публикации');
  }
}

console.log(failed ? `\nНЕ СХОДИТСЯ: ${failed}` : '\nвсё сходится');
process.exit(failed ? 1 : 0);
