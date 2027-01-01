#!/bin/bash
# Снять с коллектора выборку матчей целиком (pipeline/match_sample.py) — проверить
# на ней правила предметов и «руны по длине игры» Counterplay AI.
#
#   bash ops/pull-sample.sh                 все патчи, что есть в таблице
#   bash ops/pull-sample.sh 16.24           только эти патчи
#
# Кладёт ./match-sample.db (*.db в .gitignore), ~370 байт на матч, и больше ничего
# не делает. Базу сбора только читает (WAL — сбор не стоит). Дальше:
#   CP_SAMPLE=match-sample.db CP_SWEEP=<папка файлов связок> AiRunes.exe
set -euo pipefail

HOST="${COLLECTOR_SSH:-collector}"
CONTAINER="${COLLECTOR_CONTAINER:-counterplay-collector}"
OUT="${OUT:-match-sample.db}"
for p in "$@"; do [[ "$p" =~ ^[0-9]+\.[0-9]+$ ]] || { echo "не патч: $p"; exit 1; }; done

ssh "$HOST" "docker exec -i $CONTAINER python3 - $*" <<'PY'
import os, sqlite3, sys
OUT = '/app/data/publtmp/match-sample.db'
os.makedirs(os.path.dirname(OUT), exist_ok=True)
if os.path.exists(OUT): os.remove(OUT)
src = sqlite3.connect('file:/app/data/data.db?mode=ro', uri=True)
src.execute('ATTACH DATABASE ? AS out', (OUT,))
ps = sys.argv[1:]
where = f"WHERE patch IN ({','.join('?' * len(ps))})" if ps else ''
src.execute(f'CREATE TABLE out.match_sample AS SELECT * FROM main.match_sample {where}', ps)
src.commit()
for p, n in src.execute('SELECT patch, COUNT(*) FROM out.match_sample GROUP BY patch'):
    print(f'  {p}: {n:,} матчей'.replace(',', ' '), flush=True)
PY
ssh "$HOST" "gzip -c ~/counterplay-collector/data/publtmp/match-sample.db" > "$OUT.gz"
gzip -df "$OUT.gz"
# Место на сервере нужно сбору.
ssh "$HOST" "docker exec $CONTAINER rm -f /app/data/publtmp/match-sample.db"
echo "готово: $OUT ($(du -h "$OUT" | cut -f1))"
