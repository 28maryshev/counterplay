// SEO-план владельца → текст еженедельного письма (seoReminder).
//
// Раньше по понедельникам приходило голое «пора посмотреть позиции» со списком
// цифр, застывших в сентябре. Владелец попросил вместо этого сам план: на каком
// он шаге, что сделано, какие цифры уже есть и что нужно от него сейчас.
//
// План лежит на машине разработки (seo/plan.json, в git не уходит —
// репозиторий публичный) и приезжает в общую папку control/ с каждым
// `bash ops/journal-push.sh`. Цифры в нём обновляет сессия Claude: ключей
// Search Console и Bing у бота нет и не будет.
//
// Модуль чистый — без discord.js: проверка test/seoplan.js гоняет его офлайн.
const fs = require('fs');
const path = require('path');

// Пределы Discord для embed: поле — 1024 знака, всё письмо — 6000.
const FIELD_MAX = 1024;
const TOTAL_MAX = 6000;
// План старше этого — предупредить, что цифры могли устареть.
const STALE_DAYS = 21;

function planPath() {
  if (process.env.SEO_PLAN_PATH) return process.env.SEO_PLAN_PATH;
  return path.join(process.env.CONTROL_DIR || '/control', 'seo-plan.json');
}

// Битый или отсутствующий файл — null: письмо скажет, что плана нет, а не упадёт.
function loadPlan(file = planPath()) {
  try {
    return JSON.parse(fs.readFileSync(file, 'utf8'));
  } catch {
    return null;
  }
}

// '2026-12-02' → '02.12'
function dm(iso) {
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(iso || '');
  return m ? `${m[3]}.${m[2]}` : iso || '?';
}

function daysBetween(a, b) {
  return Math.round((Date.parse(b) - Date.parse(a)) / 86400000);
}

const hasYou = (it) => /вы/i.test(it.who || '');
const hasMe = (it) => /claude/i.test(it.who || '');
const open = (it) => it.status !== 'done';

// Строки в одно поле: не влезает — обрезаем по строке и честно пишем, сколько
// осталось, а не режем посреди слова.
function fieldValue(lines) {
  const out = [];
  let len = 0;
  for (let i = 0; i < lines.length; i++) {
    const add = lines[i].length + (out.length ? 1 : 0);
    if (len + add > FIELD_MAX - 20) {
      out.push(`…и ещё ${lines.length - i}`);
      break;
    }
    out.push(lines[i]);
    len += add;
  }
  return out.join('\n') || '—';
}

function activeStep(plan) {
  const steps = plan.steps || [];
  return steps.find((s) => s.status === 'doing') || steps.find((s) => s.status === 'todo') || null;
}

/**
 * План → {title, description, fields[], footer}. today — 'YYYY-MM-DD' (UTC).
 * Порядок полей — по важности для владельца: что пора проверить, что нужно от
 * него, что можно поручить сессии, цифры, что сделано, что впереди.
 */
function render(plan, today) {
  const step = activeStep(plan);
  const steps = plan.steps || [];
  const fields = [];

  const title = step
    ? `SEO-план: шаг ${step.id} — ${step.title}`.slice(0, 256)
    : 'SEO-план: все шаги пройдены';

  const desc = [];
  if (plan.goal) desc.push(plan.goal);
  if (step && step.criterion) desc.push(`**Цель шага:** ${step.criterion}${step.when ? ` (${step.when})` : ''}.`);
  desc.push(
    steps
      .map((s) => `${s.status === 'done' ? '✅' : s === step ? '▶️' : '▫️'} ${s.id}. ${s.title}`)
      .join('  ·  ')
  );
  const age = plan.updated ? daysBetween(plan.updated, today) : null;
  desc.push(
    age !== null && age > STALE_DAYS
      ? `⚠️ План не обновлялся ${age} дн. — цифры могли устареть.`
      : `План обновлён ${dm(plan.updated)}.`
  );

  const checks = (plan.checks || []).slice().sort((a, b) => a.date.localeCompare(b.date));
  const due = checks.filter((c) => c.date <= today && !c.done);
  if (due.length) {
    fields.push({
      name: '⏰ Пора проверить',
      value: fieldValue(due.map((c) => `• ${dm(c.date)} — ${c.what}`).concat('Скажите в сессии: «проверь SEO по плану».'))
    });
  }

  // Что нужно от владельца: открытое в текущем шаге плюс начатое в других.
  const mine = steps.flatMap((s) =>
    (s.items || [])
      .filter((it) => open(it) && hasYou(it) && (s === step || it.status === 'doing'))
      .map((it) => `• **${it.name}** — ${it.you || 'ваш ход'}${it.status === 'blocked' ? ' _(ждёт решения)_' : ''}`)
  );
  fields.push({ name: 'Что нужно от вас сейчас', value: fieldValue(mine.length ? mine : ['Ничего — ждём цифр.']) });

  if (step) {
    const prep = (step.items || [])
      .filter((it) => open(it) && hasMe(it))
      .map((it) => `• ${it.name}${it.me ? ` — ${it.me}` : ''}`);
    if (prep.length) {
      fields.push({
        name: `Готовлю я — скажите в сессии «делай шаг ${step.id}»`,
        value: fieldValue(prep)
      });
    }
  }

  const metrics = (plan.metrics || []).map((m) => {
    const b = m.baseline || {};
    const l = m.latest || {};
    const now =
      l.value !== undefined && (l.date !== b.date || l.value !== b.value)
        ? `${b.value} (${dm(b.date)}) → **${l.value}** (${dm(l.date)})`
        : `**${b.value}** (${dm(b.date)})`;
    return `• ${m.name}: ${now}${m.goal ? ` · цель: ${m.goal}` : ''}`;
  });
  if (metrics.length) fields.push({ name: 'Цифры', value: fieldValue(metrics) });

  const log = (plan.log || []).slice(-4).reverse().map((e) => `• ${dm(e.date)} — ${e.what}`);
  if (log.length) fields.push({ name: 'Сделано недавно', value: fieldValue(log) });

  const next = checks.filter((c) => c.date > today && !c.done).slice(0, 3);
  if (next.length) {
    fields.push({ name: 'Ближайшие проверки', value: fieldValue(next.map((c) => `• ${dm(c.date)} — ${c.what}`)) });
  }

  const footer = (plan.howToRefresh || '').slice(0, 2048);
  return fit({ title, description: desc.join('\n\n').slice(0, 4096), fields, footer });
}

// Всё письмо больше 6000 знаков Discord не примет: снимаем поля с конца.
function fit(r) {
  const size = () =>
    r.title.length + r.description.length + r.footer.length +
    r.fields.reduce((s, f) => s + f.name.length + f.value.length, 0);
  while (size() > TOTAL_MAX && r.fields.length > 1) r.fields.pop();
  return r;
}

function missing() {
  return {
    title: 'SEO-план не найден',
    description:
      'Файл `control/seo-plan.json` не пришёл или не читается. На машине разработки: ' +
      '```\nbash ops/journal-push.sh\n```он отправляет план боту.',
    fields: [],
    footer: ''
  };
}

module.exports = { loadPlan, planPath, render, missing, FIELD_MAX, TOTAL_MAX };
