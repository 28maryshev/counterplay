#!/bin/bash
# Серверная половина выкладки коллектора. Руками не запускается: её привозит и
# запускает ops/deploy-collector.sh, уже отвязанной от ssh (setsid + nohup). Всё,
# что нельзя бросить на полпути, — здесь, поэтому обрыв связи или отключение ПК
# после запуска ничего не ломает.
#
# Рядом с собой (каталог ~/collector-deploy/<метка>/) ждёт:
#   files/     новые файлы
#   manifest   их sha256 (формат sha256sum)
# Аргументы: <метка> <force 0|1> <rebuild 0|1>.
# Оставляет: log (вывод) и result (код выхода; пишется последним).
set -uo pipefail

STAMP="$1" FORCE="$2" REBUILD="$3"
STAGE=$(cd "$(dirname "$0")" && pwd)
APP="$HOME/counterplay-collector"
CONTAINER="counterplay-collector"
LOCK="$HOME/.collector-deploy.lock"

trap 'rc=$?; echo "$rc" > "$STAGE/result.tmp" && mv -f "$STAGE/result.tmp" "$STAGE/result"' EXIT
stop() { echo "$*"; exit 1; }

# Две выкладки сразу перемешали бы файлы. Замок ядро снимает само, даже после kill.
exec 9> "$LOCK"
flock -n 9 || stop "уже идёт другая выкладка — на сервере ничего не менял"

# ── всё ли доехало ──
(cd "$STAGE/files" && sha256sum --quiet -c ../manifest) \
  || stop "файлы доехали не целиком — на сервере ничего не менял"
mapfile -t files < <(cd "$STAGE/files" && find . -type f | sed 's#^\./##' | sort)
[ ${#files[@]} -gt 0 ] || stop "выкладывать нечего"
cd "$APP" || exit 1

# ── фаза демона ──
state=$(tr -d '\n' < control/status | sed -n 's/.*"state": *"\([a-z_]*\)".*/\1/p')
[ -n "$state" ] || stop "не прочитал статус демона — на сервере ничего не менял"
echo "── демон сейчас: $state"
if [ "$REBUILD" -eq 1 ]; then
  case "$state" in
    publishing|pruning|key_expired)
      [ "$FORCE" -eq 1 ] || stop "демон в фазе «$state» — перезапуск оборвёт публикацию. Подожди конца или --force"
      echo "внимание: перезапуск посреди «$state» (--force)" ;;
  esac
  busy=$(ls -A data/publtmp 2>/dev/null | head -3)
  [ -z "$busy" ] || echo "внимание: в data/publtmp что-то лежит (фоновая заливка или остатки): $busy"
fi

# ── копии прежних версий, потом замена ──
# Сначала готовим всё рядом: кончится место — ни один рабочий файл не тронут.
for f in "${files[@]}"; do
  if [ -f "$f" ]; then
    cp -p "$f" "$f.bak-$STAMP" || stop "не сделал копию $f — рабочие файлы не тронуты"
    echo "  копия: $f.bak-$STAMP"
  fi
  if ! { mkdir -p "$(dirname "$f")" && cp "$STAGE/files/$f" "$f.new-$STAMP" \
         && { [ ! -f "$f" ] || chmod --reference="$f" "$f.new-$STAMP"; }; }; then
    for n in "${files[@]}"; do rm -f "$n.new-$STAMP"; done
    stop "не подготовил $f — рабочие файлы не тронуты"
  fi
done
for f in "${files[@]}"; do
  mv -f "$f.new-$STAMP" "$f" || stop "не заменил $f — часть файлов новая, контейнер старый; копии *.bak-$STAMP"
  echo "  заменён: $f"
done

# ── пересборка ──
if [ "$REBUILD" -eq 1 ]; then
  echo "── пересборка образа и перезапуск"
  started=$(date -u +%Y-%m-%dT%H:%M:%SZ)
  { docker compose build -q collector && docker compose up -d collector; } 2>&1 | tail -5
  [ "${PIPESTATUS[0]}" -eq 0 ] \
    || stop "пересборка не прошла — на сервере новые файлы, старый контейнер; копии *.bak-$STAMP"
else
  echo "── только скрипты хоста — контейнер не трогаю"
fi

# ── сверка ──
# Скрипты хоста в контейнере не работают, но лежат и там; смотрим, где исполняются.
fail=0
for f in "${files[@]}"; do
  want=$(sha256sum < "$STAGE/files/$f" | cut -d' ' -f1)
  if grep -qxF -- "$f" "$STAGE/host-only"; then
    got=$(sha256sum < "$f" | cut -d' ' -f1); where="на хосте"
  else
    got=$(docker exec "$CONTAINER" sha256sum "/app/$f" | cut -d' ' -f1); where="в контейнере"
  fi
  if [ "$want" = "$got" ]; then echo "  [ ok ] $f $where совпадает с выложенным"
  else echo "  [FAIL] $f $where отличается от выложенного"; fail=1; fi
done

if [ "$REBUILD" -eq 1 ]; then
  ok=0
  for _ in $(seq 1 12); do
    st=$(docker inspect -f '{{.State.Status}}' "$CONTAINER" 2>/dev/null)
    # Не grep -q в конвейере: под pipefail оборванный docker logs дал бы ложный отказ.
    log=$(docker logs --since "$started" "$CONTAINER" 2>&1 | grep -m1 'Коллектор запущен')
    if [ "$st" = running ] && [ -n "$log" ]; then ok=1; break; fi
    sleep 5
  done
  if [ $ok -eq 1 ]; then echo "  [ ok ] контейнер работает, демон стартовал"
  else echo "  [FAIL] за минуту демон не стартовал (состояние: ${st:-?}) — смотреть docker logs $CONTAINER"; fail=1; fi
  docker logs --since "$started" "$CONTAINER" 2>&1 | tail -4 | sed 's/^/  │ /'
fi

[ $fail -eq 0 ] || stop "Выложено, но сверка не сошлась — см. выше. Откат: копии *.bak-$STAMP"
echo "Выложено."
