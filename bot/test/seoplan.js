// Проверка письма SEO-плана (lib/seoPlan.js) без Discord и без сети.
//
//   node test/seoplan.js                  — правила на встроенном примере
//   node test/seoplan.js ../seo/plan.json — то же на настоящем плане + текст письма
//
// Что держит: письмо влезает в пределы Discord (поле ≤ 1024, всё ≤ 6000),
// наступившая проверка поднимается наверх «⏰ Пора проверить», в «от вас»
// попадают только дела владельца, сделанное туда не попадает, битый файл не
// роняет письмо. Выход 1 — если хоть одно правило нарушено.
const fs = require('fs');
const os = require('os');
const path = require('path');
const seoPlan = require('../lib/seoPlan');

let failed = 0;
function check(ok, what) {
  console.log(`  ${ok ? 'ok  ' : 'FAIL'} ${what}`);
  if (!ok) failed++;
}

function size(r) {
  return r.title.length + r.description.length + r.footer.length +
    r.fields.reduce((s, f) => s + f.name.length + f.value.length, 0);
}

function limits(r, label) {
  check(r.title.length <= 256, `${label}: заголовок ≤ 256 (${r.title.length})`);
  check(r.fields.length <= 25, `${label}: полей ≤ 25 (${r.fields.length})`);
  check(r.fields.every((f) => f.value.length <= seoPlan.FIELD_MAX && f.name.length <= 256),
    `${label}: каждое поле ≤ 1024`);
  check(size(r) <= seoPlan.TOTAL_MAX, `${label}: всё письмо ≤ 6000 (${size(r)})`);
}

const sample = {
  updated: '2026-12-02',
  goal: 'Цель.',
  howToRefresh: 'Скажите «проверь SEO по плану».',
  steps: [
    { id: '0', title: 'Готово', status: 'done', items: [{ name: 'Старое дело', who: 'вы', status: 'done', you: 'x' }] },
    {
      id: '1', title: 'Каталоги', status: 'doing', criterion: '4–6 сайтов', when: 'декабрь',
      items: [
        { name: 'Product Hunt', who: 'Claude, вы', status: 'todo', me: 'картинки', you: 'запуск' },
        { name: 'Только моё', who: 'Claude', status: 'todo', me: 'манифест' },
        { name: 'Сделанное', who: 'вы', status: 'done', you: 'не показывать' },
        { name: 'Ждёт решения', who: 'вы', status: 'blocked', you: 'решить' }
      ]
    },
    { id: '2', title: 'Дальше', status: 'todo', items: [{ name: 'Будущее', who: 'вы', status: 'todo', you: 'потом' }] }
  ],
  checks: [
    { date: '2026-12-10', what: 'Прошедшая проверка' },
    { date: '2027-01-15', what: 'Будущая проверка' }
  ],
  metrics: [
    { name: 'Без изменений', baseline: { date: '2026-12-02', value: '0' }, latest: { date: '2026-12-02', value: '0' }, goal: '10' },
    { name: 'Сдвинулась', baseline: { date: '2026-12-02', value: '12 из 20' }, latest: { date: '2027-01-15', value: '15 из 20' } }
  ],
  log: [{ date: '2026-12-02', what: 'Начали' }]
};

console.log('встроенный пример, сегодня 2026-12-14:');
const r = seoPlan.render(sample, '2026-12-14');
limits(r, 'пример');
check(r.title.includes('шаг 1') && r.title.includes('Каталоги'), 'текущий шаг — первый «doing»');
check(r.fields[0].name.startsWith('⏰') && r.fields[0].value.includes('Прошедшая'), 'наступившая проверка — первым полем');
check(!r.fields[0].value.includes('Будущая'), 'будущая проверка не в «пора проверить»');
const you = r.fields.find((f) => f.name.startsWith('Что нужно от вас')).value;
check(you.includes('Product Hunt') && you.includes('Ждёт решения'), '«от вас»: открытые дела владельца текущего шага');
check(!you.includes('Только моё') && !you.includes('Сделанное') && !you.includes('Будущее'),
  '«от вас»: без чужих, сделанных и дел будущих шагов');
check(you.includes('ждёт решения'), 'заблокированное помечено');
const mine = r.fields.find((f) => f.name.startsWith('Готовлю я'));
check(mine && mine.name.includes('делай шаг 1') && mine.value.includes('манифест'), '«готовлю я» с командой для сессии');
const nums = r.fields.find((f) => f.name === 'Цифры').value;
check(nums.includes('**0** (02.12)') && nums.includes('→ **15 из 20** (15.01)'), 'цифры: «было» и «было → стало»');

console.log('устаревший план (через 30 дней):');
check(seoPlan.render(sample, '2027-01-01').description.includes('не обновлялся'), 'предупреждение об устаревших цифрах');

console.log('длинный план:');
const big = JSON.parse(JSON.stringify(sample));
big.steps[1].items = Array.from({ length: 80 }, (_, i) => ({
  name: `Дело ${i} с длинным названием, чтобы забить поле`, who: 'Claude, вы', status: 'todo',
  me: 'очень длинное описание того, что готовлю я', you: 'очень длинное описание того, что делаете вы'
}));
big.metrics = Array.from({ length: 60 }, (_, i) => ({ name: `Метрика ${i} с длинным именем`, baseline: { date: '2026-12-02', value: '123456' }, goal: 'расти и расти' }));
const rb = seoPlan.render(big, '2026-12-14');
limits(rb, 'длинный');
check(rb.fields.some((f) => /…и ещё \d+/.test(f.value)), 'обрезка честно пишет «…и ещё N»');

console.log('битый файл:');
const tmp = path.join(os.tmpdir(), `seoplan-${process.pid}.json`);
fs.writeFileSync(tmp, '{ не json');
check(seoPlan.loadPlan(tmp) === null, 'битый JSON → null, а не исключение');
fs.unlinkSync(tmp);
check(seoPlan.loadPlan(tmp) === null, 'нет файла → null');
limits(seoPlan.missing(), 'письмо «плана нет»');

const real = process.argv[2];
if (real) {
  console.log(`\nнастоящий план ${real}:`);
  const plan = seoPlan.loadPlan(real);
  check(plan !== null, 'читается');
  if (plan) {
    const today = new Date().toISOString().slice(0, 10);
    const rr = seoPlan.render(plan, today);
    limits(rr, 'план');
    console.log(`\n## ${rr.title}\n\n${rr.description}`);
    for (const f of rr.fields) console.log(`\n### ${f.name}\n${f.value}`);
    console.log(`\n— ${rr.footer}`);
  }
}

console.log(failed ? `\nпровалов: ${failed}` : '\nвсё сходится');
process.exit(failed ? 1 : 0);
