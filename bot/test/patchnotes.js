// Проверка разбора официального патчноута на маленькой выдуманной странице в
// вёрстке Riot: ни сети, ни базы. Запуск: node test/patchnotes.js
//
// Случаи взяты из настоящих страниц 26.22–26.24: два предмета в одном блоке,
// обложка «Patch Highlights» без абзаца, плашки NEW/REMOVED цветным фоном,
// «||» в тексте (у Discord это спойлер), правка абзацем после списка. И пределы
// Discord: сообщение, которое он не примет, не уйдёт вовсе.
process.env.DISCORD_TOKEN = process.env.DISCORD_TOKEN || 'offline';
process.env.CLIENT_ID = process.env.CLIENT_ID || 'offline';
process.env.GUILD_ID = process.env.GUILD_ID || 'offline';
process.env.BOT_DB_PATH =
  process.env.BOT_DB_PATH || require('path').join(require('os').tmpdir(), 'counterplay-test-bot.db');

const assert = require('assert');
const html = require('../lib/html');
const notesLib = require('../lib/patchNotes');
const { parse, posts, _internal: pn } = notesLib;

let passed = 0;
function check(name, fn) {
  try {
    fn();
    passed++;
    console.log(`  ok  ${name}`);
  } catch (e) {
    console.error(`  FAIL ${name}: ${e.message}`);
    process.exitCode = 1;
  }
}
const section = (t) => console.log('\n' + t);

const URL = 'https://www.leagueoflegends.com/en-us/news/game-updates/league-of-legends-patch-26-24-notes/';
const ICON = (id) => `https://am-a.akamaihd.net/image?f=https://ddragon.leagueoflegends.com/cdn/16.23.1/img/champion/${id}.png`;
const CMS = (name) => `https://cmsassets.rgpub.io/sanity/images/dsfx7636/news_live/${name}`;

const champion = (id, name, body) =>
  `<div class="content-border"><div class="patch-change-block white-stone accent-before"><div>` +
  `<p><a class="reference-link" href="#"><img src="${ICON(id)}"></a></p>` +
  `<h3 class="change-title" id="patch-${id.toLowerCase()}"><a href="#">${name}</a></h3>${body}</div></div></div>`;
const header = (id, title) => `<header class="header-primary"><h2 id="patch-${id}">${title}</h2></header>`;

function page(body, title = 'League of Legends Patch 26.24 Notes') {
  return (
    `<!DOCTYPE html><html><head><style>.a > .b { color: red } div<span{}</style>` +
    `<script>if (a < b && "<div class=\\"white-stone\\">") {}</script></head><body>` +
    `<h1 data-testid="title" class="title">${title}</h1>` +
    `<div data-testid="tagline"><div>Welcome to the last patch of 2026!</div></div>` +
    `<div id="patch-notes-container"><h2 id="patch-top">&nbsp;</h2>` +
    `<blockquote class="blockquote context"><p>Intro that is not a section.</p></blockquote>` +
    body +
    `</div></body></html>`
  );
}

const HIGHLIGHTS =
  header('patch-highlights', 'Patch Highlights') +
  `<div class="content-border"><div class="white-stone accent-before"><div>` +
  `<a class="skins cboxElement" href="#"><span class="content-border"><img src="${CMS('hl-1920x1080.png')}"></span></a>` +
  `</div></div></div>`;

const AKSHAN = champion(
  'Akshan',
  'Akshan',
  `<blockquote class="blockquote context"><p>Buffing on-hit.<br><br>Second paragraph.</p></blockquote><hr class="divider">` +
    `<h4 class="change-detail-title ability-title"><img src="https://am-a.akamaihd.net/image?f=https://ddragon.leagueoflegends.com/cdn/16.23.1/img/spell/AkshanE.png">E - Heroic Swing</h4>` +
    `<ul><li><strong>Damage</strong>: 8 / 16 ⇒ <strong>12 / 21</strong></li>` +
    `<li><span style="background-color:#53ad56;"><strong>&nbsp; NEW &nbsp;</strong></span>&nbsp;<strong>Bullets</strong>: apply on-hit` +
    `<ul><li>Nested detail</li></ul></li>` +
    `<li><strong>Ratio</strong>: [9% || 7%] ⇒ <strong>[8% || 6%]</strong></li>` +
    `<li><strong>A</strong><strong>B</strong>: joined</li></ul>`
);

const ITEMS =
  header('items', 'Items') +
  `<div class="content-border"><div class="patch-change-block white-stone accent-before"><div>` +
  `<p><a class="reference-link" href="#"><img src="${CMS('bow-512x512.jpg')}"></a></p>` +
  `<h3 class="change-title" id="patch-Dorans-Bow"><a href="#">Doran&#x27;s Bow</a></h3>` +
  `<blockquote class="blockquote context"><p>Slightly too strong.</p></blockquote>` +
  `<ul><li><strong>Attack Damage</strong>: 8 ⇒ <strong>7</strong></li></ul><hr class="divider">` +
  `<p><a class="reference-link" href="#"><img src="${CMS('mail-512x512.png')}"></a></p>` +
  `<h3 class="change-title" id="patch-Overlords-Bloodmail"><a href="#">Overlord's Bloodmail</a></h3>` +
  `<ul><li><strong>Attack Damage</strong>: 30 ⇒ <strong>40</strong></li></ul>` +
  `<p><strong>Retribution</strong>: 12% ⇒ <strong>10%</strong></p>` +
  `</div></div></div>`;

const MAYHEM =
  header('aram:-mayhem', 'ARAM: Mayhem') +
  `<div class="content-border"><div class="white-stone accent-before"><div>` +
  `<h4 class="change-detail-title">Augments</h4><p><strong>Brass Blast</strong></p>` +
  `<ul><li><span style="background-color:#c12e26;"><strong>&nbsp; REMOVED &nbsp;</strong></span>&nbsp;<strong>Minion Damage</strong>: Removed</li></ul>` +
  `</div></div></div>`;

const SAMPLE = page(HIGHLIGHTS + header('champions', 'Champions') + AKSHAN + ITEMS + MAYHEM);

// ─── разбор HTML ────────────────────────────────────────────────────────────

section('Разбор HTML');

check('сущности: именованные, десятичные, шестнадцатеричные; неверный код остаётся как есть', () => {
  assert.strictEqual(html.decode('Doran&#x27;s &amp; Kai&#39;Sa&nbsp;&rsquo;'), "Doran's & Kai'Sa ’");
  assert.strictEqual(html.decode('&#99999999;'), '&#99999999;');
});

check('содержимое <style> и <script> не становится узлами', () => {
  const root = html.parse(SAMPLE);
  const stones = [...html.walk(root)].filter((n) => html.hasClass(n, 'white-stone'));
  assert.strictEqual(stones.length, 4);
});

check('страница без блока патчноута — null', () => {
  assert.strictEqual(parse('<html><body><h1>News</h1></body></html>', URL), null);
});

check('заголовок называет именно этот патч', () => {
  assert.ok(pn.namesPatch('League of Legends Patch 26.24 Notes', '26.24'));
  assert.ok(!pn.namesPatch('League of Legends Patch 26.24 Notes', '26.2'));
  assert.ok(!pn.namesPatch('Patch 126.24 Notes', '26.24'));
});

// ─── разбор патчноута ───────────────────────────────────────────────────────

section('Патчноут → записи');

const notes = parse(SAMPLE, URL);

check('разделы по заголовкам, вступление не раздел', () => {
  assert.deepStrictEqual(
    notes.sections.map((s) => s.title),
    ['Patch Highlights', 'Champions', 'Items', 'ARAM: Mayhem']
  );
});

check('обложка «Patch Highlights» без абзаца найдена и уменьшена', () => {
  assert.strictEqual(notes.highlight, CMS('hl-1920x1080.png') + '?w=1200');
});

check('иконка чемпиона — сам адрес Data Dragon, без прокси Riot', () => {
  const a = notes.sections[1].entries[0];
  assert.strictEqual(a.icon, 'https://ddragon.leagueoflegends.com/cdn/16.23.1/img/champion/Akshan.png');
  assert.strictEqual(a.anchor, 'patch-akshan');
  assert.strictEqual(a.groups[0].icon, 'https://ddragon.leagueoflegends.com/cdn/16.23.1/img/spell/AkshanE.png');
});

check('слово разработчиков — отдельно, абзацы сохранены', () => {
  assert.deepStrictEqual(notes.sections[1].entries[0].context, ['Buffing on-hit.\n\nSecond paragraph.']);
});

check('строки правок: жирное, плашка NEW, вложенный список, «||» не спойлер, склейка жирного', () => {
  const lines = notes.sections[1].entries[0].groups[0].lines;
  assert.deepStrictEqual(lines, [
    '• **Damage**: 8 / 16 ⇒ **12 / 21**',
    '• `NEW` **Bullets**: apply on-hit',
    ' ◦ Nested detail',
    '• **Ratio**: [9% \\|\\| 7%] ⇒ **[8% \\|\\| 6%]**',
    '• **AB**: joined'
  ]);
});

check('два предмета в одном блоке — две записи, у каждого своя иконка (26.22)', () => {
  const items = notes.sections[2].entries;
  assert.deepStrictEqual(
    items.map((e) => e.name),
    ["Doran's Bow", "Overlord's Bloodmail"]
  );
  assert.ok(items[0].icon.includes('bow-512x512.jpg?w=256'));
  assert.ok(items[1].icon.includes('mail-512x512.png?w=256'));
  assert.deepStrictEqual(items[0].lines, ['• **Attack Damage**: 8 ⇒ **7**']);
});

check('правка абзацем после списка получает маркер', () => {
  assert.deepStrictEqual(notes.sections[2].entries[1].lines, [
    '• **Attack Damage**: 30 ⇒ **40**',
    '• **Retribution**: 12% ⇒ **10%**'
  ]);
});

// ─── посты ──────────────────────────────────────────────────────────────────

section('Записи → сообщения Discord');

const msgs = posts(notes, '26.24');
const all = msgs.flatMap((m) => m.embeds);

check('в посты идёт только Ущелье: режимы отброшены', () => {
  assert.deepStrictEqual(
    all.map((e) => e.title),
    ['📜 Patch 26.24 notes', 'Akshan', "Doran's Bow", "Overlord's Bloodmail"]
  );
  assert.ok(!JSON.stringify(msgs).includes('Brass Blast'));
});

check('шапка: ссылка на патчноут, инфографика, счёт правок, подпись Riot', () => {
  const h = all[0];
  assert.strictEqual(h.url, URL);
  assert.strictEqual(h.image.url, notes.highlight);
  assert.ok(h.description.includes('**1** champion · **2** items'), h.description);
  assert.ok(/official patch notes/i.test(h.footer.text));
  assert.ok(!/Counterplay database/.test(JSON.stringify(msgs)), 'подпись бота на тексте Riot');
});

check('карточка: ссылка на место в патчноуте, иконка, цитата курсивом, поле на умение', () => {
  const a = all[1];
  assert.strictEqual(a.url, URL + '#patch-akshan');
  assert.strictEqual(a.thumbnail.url, notes.sections[1].entries[0].icon);
  assert.strictEqual(a.description, '*Buffing on-hit.*\n*Second paragraph.*');
  assert.strictEqual(a.fields[0].name, 'E - Heroic Swing');
});

check('нет правок Ущелья — постов нет (честнее показать сводку из данных)', () => {
  assert.strictEqual(posts(parse(page(HIGHLIGHTS + MAYHEM), URL), '26.24'), null);
});

// Переработка размером с целого чемпиона: 30 умений по 40 длинных строк.
function hugeChampion() {
  const li = Array.from({ length: 40 }, (_, i) => `<li><strong>Value ${i}</strong>: ${'1 / 2 / 3 / 4 / 5 '.repeat(8)} ⇒ <strong>${'6 / 7 / 8 '.repeat(8)}</strong></li>`).join('');
  const abilities = Array.from({ length: 30 }, (_, i) => `<h4 class="change-detail-title ability-title">Q${i} - Ability</h4><ul>${li}</ul>`).join('');
  const quote = `<blockquote class="blockquote context"><p>${'Long reasoning sentence. '.repeat(300)}</p></blockquote>`;
  const many = Array.from({ length: 25 }, (_, i) => champion(`Champ${i}`, `Champ ${i}`, abilities.slice(0, 600))).join('');
  return page(header('champions', 'Champions') + champion('Mel', 'Mel', quote + abilities) + many);
}

check('пределы Discord соблюдены на огромном патче', () => {
  const big = posts(parse(hugeChampion(), URL), '26.24');
  assert.ok(big.length > 3);
  for (const m of big) {
    assert.ok(m.embeds.length <= 10, `${m.embeds.length} эмбедов в сообщении`);
    const total = m.embeds.reduce((n, e) => n + pn.embedSize(e), 0);
    assert.ok(total <= 6000, `${total} знаков в сообщении`);
    for (const e of m.embeds) {
      assert.ok(e.title.length <= 256);
      assert.ok(!e.description || e.description.length <= 4096, `описание ${e.description && e.description.length}`);
      assert.ok(!e.fields || e.fields.length <= 25, `${e.fields && e.fields.length} полей`);
      for (const f of e.fields || []) {
        assert.ok(f.name.length <= 256 && f.value.length <= 1024, `поле ${f.name.length}/${f.value.length}`);
        assert.ok(f.value.length > 0);
      }
    }
  }
  // Ничего не потерялось: последняя строка последнего умения на месте.
  assert.ok(JSON.stringify(big).includes('Q29 - Ability'));
  assert.ok(JSON.stringify(big).includes('Value 39'));
  // Продолжение карточки — без иконки, с пометкой.
  assert.ok(big.flatMap((m) => m.embeds).some((e) => e.title === 'Mel (cont.)' && !e.thumbnail));
});

console.log(`\n${passed} проверок пройдено${process.exitCode ? ', есть падения' : ''}`);
