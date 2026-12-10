// Официальный патчноут Riot целиком: разбор страницы и посты для Discord.
//
// Раньше в Discord уходила только сводка сравнения Data Dragon
// (lib/patchDiff.js). Она точна, но видит лишь то, что Riot успел внести в файлы
// данных — по 26.24 семь правок из восемнадцати, — а правки текста показывает
// обрывками («…300 Health 50 Armor **15 → 20** Ability Haste…»). Сам патчноут —
// это разметка с понятными блоками: иконка, имя, слово разработчиков, умения и
// «было ⇒ стало». Его разбираем без модели, поэтому каждое число — ровно то,
// что напечатал Riot: правило «пересказ не врёт числами» соблюдено тем, что
// пересказа нет.
//
// В посты идёт только Ущелье призывателей: режимы, скины и клиент — не про
// драфт. Полный текст — по ссылке в шапке.
const html = require('./html');
const { COLORS } = require('./embeds');
const logger = require('./logger');

const UA = 'Mozilla/5.0 (compatible; counterplay-bot)';
const TIMEOUT_MS = 30000;

/** Адреса патчноута по игровому номеру («26.18»). Riot менял схему, поэтому их два. */
function noteUrls(patch) {
  const slug = String(patch).replace('.', '-');
  return [
    `https://www.leagueoflegends.com/en-us/news/game-updates/league-of-legends-patch-${slug}-notes/`,
    `https://www.leagueoflegends.com/en-us/news/game-updates/patch-${slug}-notes/`
  ];
}

// Разделы, которые относятся к ранкеду на Ущелье, — по заголовку, а не по
// порядку: Riot переставляет разделы, а режимы (ARAM, Arena, Classic) стоят
// рядом и свёрстаны точно так же. Цвета нейтральные: зелёный и красный в
// Discord читались бы как «бафф» и «нерф», а этого мы не знаем.
const OTHER = 0x8a7fd4;
const RIFT = new Map([
  ['champions', { one: 'champion', many: 'champions', color: COLORS.blue }],
  ['items', { one: 'item', many: 'items', color: COLORS.gold }],
  ['runes', { one: 'rune', many: 'runes', color: OTHER }],
  ['summoner spells', { one: 'summoner spell', many: 'summoner spells', color: OTHER }],
  ['systems', { one: 'system change', many: 'system changes', color: OTHER }],
  ['jungle', { one: 'jungle change', many: 'jungle changes', color: OTHER }]
]);
const riftOf = (section) => RIFT.get(section.title.toLowerCase().trim()) || null;

// ─── страница → строки ──────────────────────────────────────────────────────

const clean = (s) =>
  String(s)
    .replace(/ /g, ' ')
    .replace(/[ \t]+/g, ' ')
    .replace(/ ?\n ?/g, '\n')
    .trim();

/** Текст в Discord как есть: звёздочка или подчёркивание в имени не должны стать разметкой. */
const escapeMd = (s) => String(s).replace(/([\\*_~`|])/g, '\\$1');

/** «** x **» Discord жирным не покажет: пробелы по краям выносим за метку. */
function wrap(s, mark) {
  const m = /^(\s*)([\s\S]*?)(\s*)$/.exec(s);
  return m[2] ? `${m[1]}${mark}${m[2]}${mark}${m[3]}` : s;
}

/**
 * Строка разметки → Markdown Discord. Плашки «NEW» и «REMOVED» Riot рисует
 * цветным фоном — у нас это `NEW`, иначе пометка потерялась бы.
 */
function inline(n) {
  if (n.tag === '#text') return escapeMd(n.text.replace(/\s+/g, ' '));
  if (n.tag === 'br') return '\n';
  if (['img', 'ul', 'ol', 'script', 'style'].includes(n.tag)) return '';
  if (n.tag === 'span' && /background-color/i.test(n.attrs.style || '')) {
    const t = html.textOf(n);
    return t ? `\`${t}\`` : '';
  }
  const inner = (n.children || []).map(inline).join('');
  if (n.tag === 'strong' || n.tag === 'b') return wrap(inner, '**');
  if (n.tag === 'i' || n.tag === 'em') return wrap(inner, '*');
  return inner;
}

/** Курсив по абзацам: одна метка через перевод строки Discord может не подхватить. */
const italic = (t) =>
  t
    .split(/\n+/)
    .filter(Boolean)
    .map((p) => `*${escapeMd(p)}*`)
    .join('\n');

// Две жирные части подряд («**A****B**») Discord ломает — склеиваем в одну.
const inlineLine = (n) => clean(inline(n)).replace(/\*\*\*\*/g, '');

/** Список → строки с маркером; вложенный список — с отступом. */
function listLines(list, depth = 0) {
  const out = [];
  for (const li of (list.children || []).filter((c) => c.tag === 'li')) {
    const own = clean(
      li.children
        .filter((c) => c.tag !== 'ul' && c.tag !== 'ol')
        .map(inline)
        .join('')
    ).replace(/\*\*\*\*/g, '');
    if (own) out.push(depth ? `${' '.repeat(depth)}◦ ${own}` : `• ${own}`);
    for (const sub of li.children.filter((c) => c.tag === 'ul' || c.tag === 'ol')) out.push(...listLines(sub, depth + 1));
  }
  return out;
}

/**
 * Иконки чемпионов Riot отдаёт через свой прокси (…/image?f=<адрес Data
 * Dragon>) — берём сам адрес Data Dragon. Картинки CMS уменьшаем параметром
 * w: инфографика патча весит мегабайты, а Discord всё равно ужмёт её.
 */
function imageUrl(src, width) {
  if (!src || src.startsWith('data:')) return null;
  let u;
  try {
    u = new URL(src);
  } catch {
    return null;
  }
  const inner = u.searchParams.get('f');
  if (inner && /^https:\/\//.test(inner)) return inner;
  if (width && /(^|\.)rgpub\.io$/.test(u.hostname)) u.searchParams.set('w', String(width));
  return u.toString();
}

/**
 * Блок патчноута → записи { name, anchor, icon, context[], lines[], groups[{title, icon, lines[]}] }.
 * Обычно блок — один чемпион или предмет, но Riot верстает и несколько
 * предметов в одном блоке (26.22: Doran's Bow и Overlord's Bloodmail), поэтому
 * каждое новое имя h3 и каждая новая иконка-ссылка после имени начинают
 * следующую запись. Группа — подзаголовок h4: умение, «Base Stats», часть
 * системы.
 */
function parseBlock(block) {
  const entries = [];
  let e;
  let group;
  const start = () => {
    e = { name: null, anchor: null, icon: null, context: [], lines: [], groups: [] };
    group = null;
    entries.push(e);
  };
  start();
  const add = (line) => (group ? group.lines : e.lines).push(line);
  const newGroup = (node) => {
    const img = html.find(node, (x) => x.tag === 'img');
    group = { title: clean(html.textOf(node)), icon: img ? imageUrl(img.attrs.src) : null, lines: [] };
    e.groups.push(group);
  };

  (function visit(n) {
    for (const c of n.children || []) {
      if (c.tag === '#text') {
        const t = clean(c.text);
        if (t) add(escapeMd(t));
      } else if (c.tag === 'hr') {
        continue;
      } else if (c.tag === 'h3' && html.hasClass(c, 'change-title')) {
        if (e.name) start();
        e.name = clean(html.textOf(c));
        e.anchor = c.attrs.id || null;
      } else if (/^h[2-6]$/.test(c.tag)) {
        newGroup(c);
      } else if (c.tag === 'blockquote') {
        // Слово разработчиков в начале записи — «зачем»; цитата посреди неё
        // (бывает у переработок) остаётся на своём месте курсивом.
        const t = clean(html.textOf(c));
        if (!t) continue;
        if (!group && !e.lines.length) e.context.push(t);
        else add(italic(t));
      } else if (c.tag === 'ul' || c.tag === 'ol') {
        listLines(c).forEach(add);
      } else if (c.tag === 'p' && !clean(html.textOf(c))) {
        // Картинка без текста: иконка чемпиона или предмета (ссылка
        // reference-link) либо обложка раздела.
        const img = html.find(c, (x) => x.tag === 'img');
        if (!img) continue;
        if (e.name && html.find(c, (x) => html.hasClass(x, 'reference-link'))) start();
        if (!e.icon) e.icon = imageUrl(img.attrs.src, 256);
      } else if (c.tag === 'p') {
        // Правку «было ⇒ стало» Riot иногда верстает абзацем после списка —
        // маркер, чтобы она не выпадала из ряда.
        const line = inlineLine(c);
        if (line) add(line.includes('⇒') ? `• ${line}` : line);
      } else if (c.tag === 'img') {
        if (!e.icon) e.icon = imageUrl(c.attrs.src, 256);
      } else {
        visit(c); // div, ссылки и прочие обёртки
      }
    }
  })(block);

  for (const x of entries) x.groups = x.groups.filter((g) => g.lines.length);
  return entries.filter((x) => !isEmpty(x));
}

// Блок из одной картинки — не пустой: так Riot верстает обложку «Patch Highlights».
const isEmpty = (e) => !e.name && !e.icon && !e.context.length && !e.lines.length && !e.groups.length;

/**
 * Страница патчноута → { url, title, tagline, highlight, sections[{id, title, entries[]}] }.
 * null — если на странице нет блока патчноута (не та страница или Riot сменил вёрстку).
 */
function parse(source, url) {
  const root = html.parse(source);
  const container = html.find(root, (n) => n.attrs && n.attrs.id === 'patch-notes-container');
  if (!container) return null;
  const h1 = html.find(root, (n) => n.tag === 'h1');
  const tagline = html.find(root, (n) => n.attrs && n.attrs['data-testid'] === 'tagline');

  const sections = [];
  let cur = null;
  (function visit(n) {
    for (const c of n.children || []) {
      if (c.tag === 'header' && html.hasClass(c, 'header-primary')) {
        const h2 = html.find(c, (x) => x.tag === 'h2');
        cur = { id: ((h2 && h2.attrs.id) || '').replace(/^patch-/, ''), title: html.textOf(c), entries: [] };
        sections.push(cur);
      } else if (html.hasClass(c, 'white-stone')) {
        // patch-change-block — тоже white-stone: блок чемпиона и безымянный
        // блок раздела разбираются одинаково.
        if (cur) cur.entries.push(...parseBlock(c));
      } else {
        visit(c);
      }
    }
  })(container);

  // Первая картинка «Patch Highlights» — инфографика патча: кого ослабили,
  // кого усилили, что нового. Лучшей обложки для поста нет.
  const hl = sections.find((s) => /highlights/i.test(s.title));
  const hlEntry = hl && hl.entries.find((e) => e.icon);
  const highlight = hlEntry ? imageUrl(hlEntry.icon, 1200) : null;

  return {
    url,
    title: h1 ? html.textOf(h1) : '',
    tagline: tagline ? html.textOf(tagline) : '',
    highlight,
    sections
  };
}

/** Разделы Ущелья: [{ section, meta }], пустые отброшены. */
function riftSections(notes) {
  return notes.sections.map((s) => ({ section: s, meta: riftOf(s) })).filter((x) => x.meta && x.section.entries.length);
}

// ─── строки → сообщения Discord ─────────────────────────────────────────────

// Пределы Discord: 10 эмбедов и 6000 знаков на сообщение, 4096 на описание,
// 1024 на значение поля, 25 полей. Запас на случай, если Discord считает знаки
// не так, как .length.
const MESSAGE_BUDGET = 5800;
const DESC_LIMIT = 4000;
const FIELD_LIMIT = 1000;
const MAX_FIELDS = 25;
const MAX_EMBEDS = 10;

const cut = (s, n) => (s.length <= n ? s : s.slice(0, n - 1).replace(/\s+\S*$/, '') + '…');

/** Строки кусками не длиннее limit; строку пополам не режем, сверхдлинную — укорачиваем. */
function chunks(lines, limit) {
  const out = [];
  let cur = '';
  for (const raw of lines) {
    const line = cut(raw, limit);
    if (cur && cur.length + 1 + line.length > limit) {
      out.push(cur);
      cur = '';
    }
    cur = cur ? `${cur}\n${line}` : line;
  }
  if (cur) out.push(cur);
  return out;
}

function embedSize(e) {
  return (
    (e.title || '').length +
    (e.description || '').length +
    (e.footer ? e.footer.text.length : 0) +
    (e.fields || []).reduce((n, f) => n + f.name.length + f.value.length, 0)
  );
}

/**
 * Блок патчноута → один эмбед (или несколько, если переработка не влезла):
 * имя со ссылкой на место в патчноуте, иконка справа, слово разработчиков
 * курсивом, по полю на умение.
 */
function entryEmbeds(e, section, meta, notes) {
  const title = cut(e.name || section.title, 240);
  const url = e.anchor ? `${notes.url}#${e.anchor}` : notes.url;

  const desc = e.context.map(italic);
  if (e.lines.length) desc.push(...(desc.length ? [''] : []), ...e.lines);

  const fields = [];
  for (const g of e.groups)
    chunks(g.lines, FIELD_LIMIT).forEach((value, i) =>
      fields.push({ name: cut(i ? `${g.title} (cont.)` : g.title || '​', 250), value })
    );

  const out = [];
  let cur;
  const open = () => {
    cur = { color: meta.color, title: out.length ? cut(`${title} (cont.)`, 256) : title, url, fields: [] };
    if (!out.length && e.icon) cur.thumbnail = { url: e.icon };
    out.push(cur);
  };
  open();
  chunks(desc, DESC_LIMIT).forEach((d, i) => {
    if (i) open();
    cur.description = d;
  });
  for (const f of fields) {
    if (cur.fields.length >= MAX_FIELDS || embedSize(cur) + f.name.length + f.value.length > MESSAGE_BUDGET) open();
    cur.fields.push(f);
  }
  for (const x of out) if (!x.fields.length) delete x.fields;
  return out;
}

function headerEmbed(notes, patch, rift) {
  const counts = rift.map(({ section, meta }) => {
    const n = section.entries.length;
    return `**${n}** ${n === 1 ? meta.one : meta.many}`;
  });
  const lines = [];
  if (notes.tagline) lines.push(`*${escapeMd(notes.tagline)}*`, '');
  lines.push(`Summoner’s Rift changes: ${counts.join(' · ')}.`);
  lines.push(`Modes, skins and bugfixes are in the [full patch notes](${notes.url}).`);
  const e = {
    color: COLORS.blue,
    title: `📜 Patch ${patch} notes`,
    url: notes.url,
    description: lines.join('\n'),
    // Подпись бота («From the Counterplay database») здесь была бы неправдой:
    // текст ниже — Riot, а не наши данные.
    footer: { text: 'From Riot’s official patch notes' }
  };
  if (notes.highlight) e.image = { url: notes.highlight };
  return e;
}

/** Эмбеды → сообщения: не больше 10 штук и 6000 знаков на сообщение. */
function pack(embeds) {
  const out = [];
  let cur = null;
  let size = 0;
  for (const e of embeds) {
    const n = embedSize(e);
    if (!cur || cur.embeds.length >= MAX_EMBEDS || size + n > MESSAGE_BUDGET) {
      cur = { embeds: [] };
      out.push(cur);
      size = 0;
    }
    cur.embeds.push(e);
    size += n;
  }
  return out;
}

/**
 * Готовые сообщения для Discord: шапка с инфографикой, затем по карточке на
 * чемпиона, предмет, руну. null — если правок Ущелья на странице не нашлось:
 * тогда либо патч без них, либо Riot сменил вёрстку, и честнее показать
 * сводку из данных игры, чем пустой пост.
 */
function posts(notes, patch) {
  const rift = riftSections(notes);
  if (!rift.length) return null;
  const embeds = [headerEmbed(notes, patch, rift)];
  for (const { section, meta } of rift) for (const e of section.entries) embeds.push(...entryEmbeds(e, section, meta, notes));
  return pack(embeds);
}

// ─── загрузка ───────────────────────────────────────────────────────────────

/**
 * Патчноут по игровому номеру («26.24») или null, если его ещё нет. Страница
 * должна называть именно этот патч: несуществующий адрес Riot может
 * перенаправить на список новостей.
 */
/** Называет ли заголовок именно этот патч: «26.2» не должен совпасть с «26.24». */
const namesPatch = (title, patch) => new RegExp(`(^|[^\\d.])${String(patch).replace('.', '\\.')}(?![\\d])`).test(title);

async function forPatch(patch, { timeoutMs = TIMEOUT_MS } = {}) {
  for (const url of noteUrls(patch)) {
    let res;
    try {
      res = await fetch(url, {
        headers: { 'User-Agent': UA, Accept: 'text/html' },
        redirect: 'follow',
        signal: AbortSignal.timeout(timeoutMs)
      });
    } catch (e) {
      logger.warn(`patchNotes ${patch}: ${url} — ${e.message}`);
      continue;
    }
    if (!res.ok) continue;
    const notes = parse(await res.text(), url);
    if (notes && namesPatch(notes.title, patch)) return notes;
  }
  return null;
}

module.exports = { noteUrls, forPatch, parse, posts, riftSections, _internal: { parseBlock, entryEmbeds, pack, chunks, imageUrl, embedSize, namesPatch } };

// Запуск руками: node lib/patchNotes.js 26.24 [--json] — что ушло бы в Discord.
if (require.main === module) {
  const [patch, flag] = process.argv.slice(2);
  forPatch(patch)
    .then((notes) => {
      if (!notes) {
        console.log(`No notes for ${patch}`);
        return;
      }
      const msgs = posts(notes, patch);
      if (flag === '--json') {
        console.log(JSON.stringify(msgs, null, 2));
        return;
      }
      if (!msgs) {
        console.log(`${notes.title}: no Summoner’s Rift sections`);
        return;
      }
      msgs.forEach((m, i) => {
        console.log(`\n===== message ${i + 1}/${msgs.length} (${m.embeds.length} embeds, ${m.embeds.reduce((n, e) => n + embedSize(e), 0)} chars)`);
        for (const e of m.embeds) {
          console.log(`\n## ${e.title}${e.thumbnail ? `  [${e.thumbnail.url}]` : ''}${e.image ? `  [image ${e.image.url}]` : ''}`);
          if (e.description) console.log(e.description);
          for (const f of e.fields || []) console.log(`-- ${f.name}\n${f.value}`);
        }
      });
    })
    .catch((e) => {
      console.error('patchNotes:', e.message);
      process.exitCode = 1;
    });
}
