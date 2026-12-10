// Маленький разбор HTML в дерево — ровно столько, сколько нужно патчноуту Riot.
//
// Своя библиотека, а не пакет: новая зависимость в package.json пересобирает
// node_modules на сервере с 911 МБ памяти, а страница патчноута — готовый
// серверный HTML React, теги в нём закрыты аккуратно. Скрипты и стили
// пропускаются целиком: в них бывают «<» и «>», которые иначе приняли бы за
// теги.

const ENTITIES = { nbsp: ' ', amp: '&', lt: '<', gt: '>', quot: '"', apos: "'", rsquo: '’', lsquo: '‘', rdquo: '”', ldquo: '“', ndash: '–', mdash: '—', hellip: '…' };

/** Сущности HTML в символы: именованные, десятичные (&#39;) и шестнадцатеричные (&#x27;). */
function decode(s) {
  return String(s).replace(/&(#x[0-9a-f]+|#\d+|[a-z]+);/gi, (m, e) => {
    if (e[0] !== '#') return ENTITIES[e.toLowerCase()] ?? m;
    const code = e[1] === 'x' || e[1] === 'X' ? parseInt(e.slice(2), 16) : Number(e.slice(1));
    return code > 0 && code <= 0x10ffff ? String.fromCodePoint(code) : m;
  });
}

const VOID = new Set(['area', 'base', 'br', 'col', 'embed', 'hr', 'img', 'input', 'link', 'meta', 'source', 'track', 'wbr']);
const RAW = new Set(['script', 'style']);

const TAG = /<!--[\s\S]*?-->|<!doctype[^>]*>|<(\/?)([a-zA-Z][a-zA-Z0-9-]*)((?:\s+[^\s"'>/=]+(?:\s*=\s*(?:"[^"]*"|'[^']*'|[^\s"'>]+))?)*)\s*(\/?)>/gi;
const ATTR = /([^\s"'>/=]+)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'>]+)))?/g;

function attrs(raw) {
  const out = {};
  for (const m of raw.matchAll(ATTR)) out[m[1].toLowerCase()] = decode(m[2] ?? m[3] ?? m[4] ?? '');
  return out;
}

/**
 * HTML → дерево узлов { tag, attrs, children, parent }; текст — { tag: '#text', text }.
 * Лишний закрывающий тег пропускается, незакрытые закрываются вместе с
 * родителем: на кривой разметке дерево выйдет неточным, но разбор не упадёт.
 */
function parse(html) {
  const root = { tag: '#root', attrs: {}, children: [], parent: null };
  const stack = [root];
  const text = (t) => {
    if (t) stack[stack.length - 1].children.push({ tag: '#text', text: decode(t), parent: stack[stack.length - 1] });
  };
  let last = 0;
  TAG.lastIndex = 0;
  let m;
  while ((m = TAG.exec(html))) {
    text(html.slice(last, m.index));
    last = TAG.lastIndex;
    if (!m[2]) continue; // комментарий или doctype
    const tag = m[2].toLowerCase();
    if (m[1]) {
      for (let i = stack.length - 1; i > 0; i--)
        if (stack[i].tag === tag) {
          stack.length = i;
          break;
        }
      continue;
    }
    const top = stack[stack.length - 1];
    const node = { tag, attrs: attrs(m[3] || ''), children: [], parent: top };
    top.children.push(node);
    if (RAW.has(tag)) {
      const close = new RegExp(`</${tag}`, 'gi');
      close.lastIndex = last;
      const end = close.exec(html);
      last = TAG.lastIndex = end ? end.index : html.length;
      stack.push(node); // закроется своим </script>
      continue;
    }
    if (!VOID.has(tag) && !m[4]) stack.push(node);
  }
  text(html.slice(last));
  return root;
}

const classes = (n) => (n && n.attrs && n.attrs.class ? n.attrs.class.split(/\s+/) : []);
const hasClass = (n, c) => classes(n).includes(c);

/** Все потомки в порядке документа. */
function* walk(n) {
  for (const c of n.children || []) {
    yield c;
    yield* walk(c);
  }
}

function find(n, pred) {
  for (const c of walk(n)) if (pred(c)) return c;
  return null;
}

/**
 * Текст узла: <br> — перевод строки, пробелы схлопнуты, неразрывные — обычные.
 * Перевод строки в самом исходнике — просто пробел, как его и показывает браузер.
 */
function textOf(n) {
  const raw = (function collect(x) {
    if (x.tag === '#text') return x.text.replace(/\s+/g, ' ');
    if (x.tag === 'br') return '\n';
    if (RAW.has(x.tag)) return '';
    return (x.children || []).map(collect).join('');
  })(n);
  return raw
    .replace(/ /g, ' ')
    .replace(/[ \t\r\f\v]+/g, ' ')
    .replace(/ ?\n ?/g, '\n')
    .trim();
}

module.exports = { decode, parse, walk, find, textOf, classes, hasClass };
