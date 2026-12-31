#!/bin/bash
# Выкладка коллектора одной командой:  bash ops/deploy-collector.sh <файлы>
#
#   bash ops/deploy-collector.sh                         — ничего не меняет:
#        показывает, какие файлы pipeline/ из git отличаются от серверных;
#   bash ops/deploy-collector.sh collector_service.py    — выкладывает названные
#        файлы (имена — внутри pipeline/, можно и с префиксом pipeline/);
#   --force — выложить, даже если демон публикует базу или файл не закоммичен.
#
# Работа разделена надвое, чтобы обрыв связи или отключение ПК не бросили её на
# полпути (31.12.2026 сессия оборвалась посреди выкладки):
#   здесь, на ПК — файл закоммичен (едет то, что в git, а не черновик), заливка в
#     отдельный каталог ~/collector-deploy/<метка>. Оборвётся — рабочие файлы и
#     контейнер не тронуты, просто запусти ещё раз;
#   на сервере — ops/deploy-collector-remote.sh, отвязанный от ssh: сверка
#     доехавшего, фаза демона (публикацию и уборку перезапуском не рвём), копии
#     <файл>.bak-<метка>, замена, пересборка образа (код запечён в образ, простой
#     restart поднимает СТАРЫЙ код, 2026-09-20), сверка sha256 и свежего старта.
#     Скрипты хоста (publish_site.sh, site_watch.sh, export*.py) — без пересборки.
# ПК после запуска только показывает лог. Связь пропала — итог последней выкладки
# покажет запуск без аргументов.
#
# Коды выхода: 0 — выложено и сверено (или нечего сравнивать), 1 — остановился,
# 2 — связь пропала после запуска: чем кончилось, отсюда не видно.
set -uo pipefail

COLLECTOR="${COLLECTOR_SSH:-collector}"
REMOTE_DIR="counterplay-collector"
STAGES="collector-deploy"          # каталоги выкладок, в домашнем каталоге сервера
POLL="${DEPLOY_POLL:-3}"            # секунд между запросами лога
DIR=$(cd "$(dirname "$0")/.." && pwd)
SSH="ssh -o BatchMode=yes -o ConnectTimeout=15 -o ServerAliveInterval=10 $COLLECTOR"
HOST_ONLY='^(publish_site\.sh|site_watch\.sh|export(_[a-z]+)?\.py)$'

force=0
files=()
for a in "$@"; do
  case "$a" in
    --force) force=1 ;;
    *) files+=("${a#pipeline/}") ;;
  esac
done

cd "$DIR" || exit 1

# ── без аргументов: только показать расхождения ──
if [ ${#files[@]} -eq 0 ]; then
  echo "── сравниваю pipeline/ (файлы из git) с сервером"
  # Сравниваем без \r: рабочая копия на Windows бывает с CRLF, и прежние выкладки
  # увезли файлы то так, то так — по содержимому они одинаковые.
  names=$(git ls-files pipeline | sed 's#^pipeline/##' | tr '\n' ' ')
  remote=$($SSH "cd $REMOTE_DIR && for f in $names; do [ -f \"\$f\" ] && echo \"\$(tr -d '\r' < \"\$f\" | sha256sum | cut -d' ' -f1) \$f\"; done; true") \
    || { echo "не достучался до $COLLECTOR"; exit 1; }
  diff=0
  for f in $names; do
    l=$(tr -d '\r' < "pipeline/$f" | sha256sum | cut -d' ' -f1)
    r=$(printf '%s\n' "$remote" | awk -v f="$f" '$2==f {print $1}')
    if [ -z "$r" ]; then echo "  нет на сервере: $f"; diff=1
    elif [ "$l" != "$r" ]; then echo "  отличается:     $f"; diff=1; fi
  done
  [ $diff -eq 0 ] && echo "  всё совпадает"
  $SSH "d=\$(ls -d $STAGES/*/ 2>/dev/null | tail -1); [ -n \"\$d\" ] || exit 0
    echo \"── последняя выкладка: \$(basename \$d)\"
    if [ -f \$d/result ]; then echo \"  закончена, код \$(cat \$d/result)\"; tail -3 \$d/log | sed 's/^/  │ /'
    elif [ ! -f \$d/log ]; then echo '  оборвалась до запуска: рабочие файлы не тронуты'
    elif flock -n .collector-deploy.lock true; then echo '  ОБОРВАЛАСЬ на сервере, итога нет:'; tail -5 \$d/log | sed 's/^/  │ /'
    else echo '  ещё идёт:'; tail -3 \$d/log | sed 's/^/  │ /'; fi" \
    || echo "  итог последней выкладки не прочитал"
  echo "Выложить: bash ops/deploy-collector.sh <файл> [<файл> …]"
  exit 0
fi

# ── 1. файлы есть и закоммичены ──
rebuild=0
for f in "${files[@]}"; do
  # Имя попадает в команду на сервере — только простые, внутри pipeline/.
  [[ "$f" =~ ^[A-Za-z0-9_][A-Za-z0-9_./-]*$ && "$f" != *..* ]] || { echo "странное имя файла: $f"; exit 1; }
  [ -f "pipeline/$f" ] || { echo "нет такого файла: pipeline/$f"; exit 1; }
  if ! git diff --quiet HEAD -- "pipeline/$f" 2>/dev/null; then
    if [ $force -eq 1 ]; then echo "внимание: pipeline/$f не закоммичен — выкладываю (--force)"
    else echo "pipeline/$f не закоммичен — сначала коммит (или --force)"; exit 1; fi
  fi
  [[ "$f" =~ $HOST_ONLY ]] || rebuild=1
done

# ── 2. заливка в сторону: рабочих файлов не касается ──
stamp=$(date -u +%Y%m%d-%H%M%S)
stage="$STAGES/$stamp"
tmp=$(mktemp -d) || exit 1
trap 'rm -rf "$tmp"' EXIT
mkdir "$tmp/files"
: > "$tmp/host-only"
for f in "${files[@]}"; do
  mkdir -p "$tmp/files/$(dirname "$f")" && cp "pipeline/$f" "$tmp/files/$f" || exit 1
  [[ "$f" =~ $HOST_ONLY ]] && echo "$f" >> "$tmp/host-only"
done
(cd "$tmp/files" && find . -type f -exec sha256sum {} +) > "$tmp/manifest" || exit 1
cp ops/deploy-collector-remote.sh "$tmp/run.sh" || exit 1

$SSH "mkdir -p $STAGES && mkdir $stage" || { echo "не достучался до $COLLECTOR — ничего не менял"; exit 1; }
scp -q -r -o BatchMode=yes -o ConnectTimeout=15 "$tmp/files" "$tmp/manifest" "$tmp/host-only" "$tmp/run.sh" \
  "$COLLECTOR:$stage/" || { echo "заливка не прошла — рабочие файлы на сервере не тронуты"; exit 1; }
echo "  залито: $stage"

# ── 3. запуск на сервере: дальше ПК не нужен ──
$SSH "cd $stage && { setsid nohup bash run.sh $stamp $force $rebuild > log 2>&1 < /dev/null & }"
rc=$?
if [ $rc -eq 255 ]; then echo "связь оборвалась на запуске — началась ли выкладка, спрошу у сервера"
elif [ $rc -ne 0 ]; then echo "запустить не вышло — рабочие файлы на сервере не тронуты"; exit 1
else echo "── запущено на сервере, дальше ПК и связь не нужны"; fi

# ── 4. показываем лог, пока не появится итог ──
shown=0 lost=0
for _ in $(seq 1 400); do
  # Итог спрашиваем ДО лога: иначе последние строки могли бы не попасть в вывод.
  if out=$($SSH "cd $stage && { cat result 2>/dev/null || echo wait; } && { tail -n +$((shown + 1)) log 2>/dev/null || true; }"); then
    lost=0
    result=${out%%$'\n'*}
    if [ "$out" != "$result" ]; then
      text=${out#*$'\n'}
      printf '%s\n' "$text"
      shown=$((shown + $(printf '%s\n' "$text" | wc -l)))
    fi
    [ "$result" = wait ] || { [ "$result" = 0 ] && exit 0; exit 1; }
  else
    lost=$((lost + 1))
    [ $lost -lt 5 ] || break
  fi
  sleep "$POLL"
done
echo "Итога не дождался: нет связи или сервер занят. Начатая выкладка дойдёт до конца сама."
echo "Чем кончилось: bash ops/deploy-collector.sh   (лог на сервере: ~/$stage/log)"
exit 2
