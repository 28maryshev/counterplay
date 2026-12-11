// Отложенные посты: текст лежит файлом control/scheduled-posts.json, бот
// публикует его в назначенную минуту (cron/scheduledPosts.js).
//
// Зачем: объявления, которые надо выпустить в точное время, когда владелец
// может быть не у компьютера (первый случай — запуск на Product Hunt 14.12.2026
// в 00:01 по тихоокеанскому). Файл кладётся на сервер руками (`scp`), в
// репозиторий не попадает: id каналов и тексты объявлений — не для публичного
// git. Что уже опубликовано, бот помнит в своей базе (kv), а не в файле —
// файл можно перезаписывать целиком, повторов не будет.
//
// Модуль чистый — без discord.js: проверка test/scheduledposts.js гоняет его
// офлайн.
//
// Формат файла — массив постов:
//   { "id": "ph-launch",               уникальный, по нему бот помнит отправку
//     "at": "2026-12-14T08:10:00Z",    когда (ISO, лучше в UTC)
//     "channel": "1525904453717463040", id текстового канала
//     "content": "…",                  обычный текст, до 2000 знаков
//     "everyone": true,                @everyone звенит (иначе упоминания глушатся)
//     "lateHours": 12 }                сколько часов после «at» ещё публиковать
//                                      (бот лежал, нет прав) — по умолчанию 12
const fs = require('fs');
const path = require('path');

const CONTENT_MAX = 2000; // предел Discord для текста сообщения
const LATE_HOURS = 12;
// Заглушка вместо ссылки или текста: «<ссылка на страницу запуска>», «<link>»,
// TODO. Такой пост не уходит, владельцу приходит предупреждение.
const PLACEHOLDER = /<[^<>\n]*(ссылк|link|url)[^<>\n]*>|\bTODO\b|\{\{/i;

function postsPath() {
  if (process.env.SCHEDULED_POSTS_PATH) return process.env.SCHEDULED_POSTS_PATH;
  return path.join(process.env.CONTROL_DIR || '/control', 'scheduled-posts.json');
}

// Нет файла — пустой список (обычное состояние). Битый — ошибка, а не падение:
// задача скажет о ней в лог.
function load(file = postsPath()) {
  let text;
  try {
    text = fs.readFileSync(file, 'utf8');
  } catch {
    return { posts: [], error: null };
  }
  try {
    const data = JSON.parse(text);
    if (!Array.isArray(data)) return { posts: [], error: 'в файле не массив' };
    return { posts: data, error: null };
  } catch (e) {
    return { posts: [], error: `битый JSON: ${e.message}` };
  }
}

// Что мешает посту уйти. Пустой список — можно публиковать.
function problems(p) {
  const out = [];
  if (!p || typeof p !== 'object') return ['не объект'];
  if (typeof p.id !== 'string' || !p.id.trim()) out.push('нет id');
  if (!Number.isFinite(Date.parse(p.at))) out.push('нет времени «at» или оно не читается');
  if (!/^\d{15,}$/.test(String(p.channel || ''))) out.push('нет id канала');
  const c = typeof p.content === 'string' ? p.content : '';
  if (!c.trim()) out.push('пустой текст');
  if (c.length > CONTENT_MAX) out.push(`текст длиннее ${CONTENT_MAX} знаков (${c.length})`);
  const ph = PLACEHOLDER.exec(c);
  if (ph) out.push(`в тексте заглушка «${ph[0]}»`);
  return out;
}

// Посты, которым пора: время наступило, окно опоздания не вышло, ещё не
// отправлены. isPosted(id) — из kv бота.
function due(posts, nowMs, isPosted) {
  return posts.filter((p) => {
    if (!p || typeof p.id !== 'string' || isPosted(p.id)) return false;
    const at = Date.parse(p.at);
    if (!Number.isFinite(at) || at > nowMs) return false;
    const late = (Number.isFinite(p.lateHours) ? p.lateHours : LATE_HOURS) * 3600e3;
    return nowMs - at <= late;
  });
}

// Окно вышло, а пост так и не ушёл — сказать об этом один раз.
function missed(posts, nowMs, isPosted) {
  return posts.filter((p) => {
    if (!p || typeof p.id !== 'string' || isPosted(p.id)) return false;
    const at = Date.parse(p.at);
    const late = (Number.isFinite(p.lateHours) ? p.lateHours : LATE_HOURS) * 3600e3;
    return Number.isFinite(at) && nowMs - at > late;
  });
}

// Что разрешено упоминать: без everyone Discord не звенит ни @everyone, ни ролями.
function allowedMentions(p) {
  return { parse: p.everyone ? ['everyone'] : [] };
}

module.exports = { postsPath, load, problems, due, missed, allowedMentions, CONTENT_MAX, LATE_HOURS };
