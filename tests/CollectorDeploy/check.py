# -*- coding: utf-8 -*-
"""
CollectorDeploy — выкладка коллектора доходит до конца на сервере, даже если
связь с ПК оборвалась.

Повод: 31.12.2026 сессия оборвалась посреди выкладки, а все шаги вёл ПК: обрыв
между заливкой и пересборкой оставил бы новые файлы при старом контейнере.

ops/deploy-collector.sh и его серверная половина гоняются по-настоящему, в Git
Bash; ssh, scp, docker, flock и setsid подменены, «сервер» — временная папка.
Настоящий сервер не участвует: что процесс переживает обрыв ssh, здесь не
проверяется. Случаи независимы и идут одновременно.

    python tests/CollectorDeploy/check.py        # 0 — всё хорошо, 1 — нет
"""
import os
import shutil
import subprocess
import sys
import tempfile
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

sys.stdout.reconfigure(encoding='utf-8')
ROOT = Path(__file__).resolve().parents[2]
TMP = Path(tempfile.mkdtemp(prefix='cp-collectordeploy-'))
GIT = shutil.which('git')
# Просто 'bash' на Windows — это WSL; берём тот, что приехал с git.
BASH = next((str(p / 'bin/bash.exe') for p in Path(GIT).parents if (p / 'bin/bash.exe').exists()
             and (p / 'usr/bin').exists()), 'bash')

STUBS = {
    # Связь есть, пока нет файла down; cut-after-start роняет её сразу после запуска.
    'ssh': '''while [ "$1" = -o ]; do shift 2; done; shift
[ -f "$W/down" ] && exit 255
case "$*" in *"nohup bash run.sh"*) [ -f "$W/cut-after-start" ] && touch "$W/down";; esac
export HOME="$W/home"; cd "$HOME"; exec bash -c "$*"''',
    'scp': '''a=(); while [ $# -gt 0 ]; do case "$1" in -o) shift 2;; -*) shift;; *) a+=("$1"); shift;; esac; done
n=$((${#a[@]}-1)); to="$W/home/${a[$n]#*:}"; unset "a[$n]"
[ -f "$W/scp-cut" ] && { cp -r "${a[0]}" "$to"; exit 1; }
cp -r "${a[@]}" "$to"
[ -f "$W/scp-corrupt" ] && echo junk >> "$to/files/collect.py"; true''',
    'setsid': 'exec "$@"',
    'flock': '[ ! -f "$W/locked" ]',
    # «Образ» — копия папки в момент сборки, «контейнер» — образ в момент up.
    'docker': '''echo "$*" >> "$W/docker.log"
case "$1 $2" in
"compose build") sleep 1; [ -f "$W/build-fails" ] && { echo boom; exit 1; }
  [ -f "$W/stale-image" ] || { rm -rf "$W/image"; mkdir "$W/image"; cp *.py "$W/image/"; };;
"compose up") rm -rf "$W/app"; cp -r "$W/image" "$W/app";;
"exec counterplay-collector") sha256sum "$W$4";;
"inspect -f") echo running;;
"logs --since") echo "Коллектор запущен";;
esac''',
}
results = []


def case(name, flags=(), args=('collect.py',), state='collecting', dirty=False):
    """Прогнать выкладку в своей песочнице; вернуть всё, что можно проверить."""
    w = TMP / name
    app = w / 'home/counterplay-collector'
    for d in (app / 'control', w / 'image', w / 'app', w / 'bin', w / 'pc/ops', w / 'pc/pipeline'):
        d.mkdir(parents=True)
    for n, body in STUBS.items():
        (w / 'bin' / n).write_text('#!/bin/bash\n' + body + '\n', encoding='utf-8', newline='\n')
        os.chmod(w / 'bin' / n, 0o755)
    for n in ('deploy-collector.sh', 'deploy-collector-remote.sh'):
        shutil.copy(ROOT / 'ops' / n, w / 'pc/ops' / n)
    for f in ('collect.py', 'export.py'):
        (w / 'pc/pipeline' / f).write_text('new\n')
        for d in (app, w / 'image', w / 'app'):
            (d / f).write_text('old\n')
    (app / 'control/status').write_text('{"state": "%s"}' % state)
    for c in (['init', '-q'], ['add', '-A'],
              ['-c', 'user.name=t', '-c', 'user.email=t@t', 'commit', '-qm', 't']):
        subprocess.run([GIT, *c], cwd=w / 'pc', check=True, capture_output=True)
    if dirty:
        (w / 'pc/pipeline/collect.py').write_text('draft\n')
    for f in flags:
        (w / f).touch()
    r = {'w': w, 'app': app}
    r['rc'], r['out'] = run(w, *args)
    return r


def run(w, *args):
    env = dict(os.environ, W=w.as_posix(), DEPLOY_POLL='0.2', COLLECTOR_SSH='fake')
    # PATH ставим внутри bash: Git Bash дописывает свои папки вперёд наших.
    cmd = 'W=$(cd "$W" && pwd); export W PATH="$W/bin:$PATH"; exec bash "$W/pc/ops/deploy-collector.sh" "$@"'
    p = subprocess.run([BASH, '-c', cmd, 'x', *args], env=env, capture_output=True, timeout=90)
    return p.returncode, (p.stdout + p.stderr).decode('utf-8', 'replace')


def text(p):
    return p.read_text().strip() if p.exists() else None


def untouched(r):
    return (text(r['app'] / 'collect.py') == 'old' and text(r['w'] / 'app/collect.py') == 'old'
            and not list(r['app'].glob('*.bak-*')) and not list(r['app'].glob('*.new-*'))
            and not (r['w'] / 'docker.log').exists())


def deployed(r):
    baks = list(r['app'].glob('collect.py.bak-*'))
    return (text(r['app'] / 'collect.py') == 'new' and text(r['w'] / 'app/collect.py') == 'new'
            and len(baks) == 1 and text(baks[0]) == 'old' and not list(r['app'].glob('*.new-*')))


def normal():
    r = case('normal')
    yield r['rc'] == 0 and deployed(r), 'обычная выкладка: файл и контейнер новые, копия есть', r
    yield 'Выложено.' in r['out'], 'лог сервера показан целиком', r


def cut():
    r = case('cut', ['cut-after-start'])
    yield r['rc'] == 2 and 'дойдёт до конца сама' in r['out'], 'связь пропала после запуска: код 2, а не «выложено»', r
    for _ in range(150):
        if list(r['w'].glob('home/collector-deploy/*/result')):
            break
        time.sleep(0.2)
    yield deployed(r), 'связь пропала после запуска: сервер всё доделал сам', r
    (r['w'] / 'down').unlink()
    _, r['out'] = run(r['w'])
    yield 'закончена, код 0' in r['out'], 'запуск без аргументов показывает итог', r


def scp_cut():
    r = case('scp-cut-case', ['scp-cut'])
    yield r['rc'] == 1 and untouched(r), 'обрыв на заливке: рабочие файлы и контейнер не тронуты', r
    _, r['out'] = run(r['w'])
    yield 'оборвалась до запуска' in r['out'], 'обрыв на заливке виден при запуске без аргументов', r


def corrupt():
    r = case('corrupt', ['scp-corrupt'])
    yield r['rc'] == 1 and untouched(r), 'файл доехал испорченным: ничего не тронуто', r


def locked():
    r = case('locked-case', ['locked'])
    yield r['rc'] == 1 and untouched(r), 'идёт другая выкладка: ничего не тронуто', r


def phases():
    for s in ('publishing', 'pruning', 'key_expired', ''):
        r = case('state-' + (s or 'none'), state=s)
        yield r['rc'] == 1 and untouched(r), f'фаза «{s or "не прочиталась"}»: ничего не тронуто', r


def force():
    r = case('force', args=('--force', 'collect.py'), state='publishing')
    yield r['rc'] == 0 and deployed(r), '--force выкладывает и посреди публикации', r


def build_fails():
    r = case('build', ['build-fails'])
    yield r['rc'] == 1 and 'пересборка не прошла' in r['out'], 'сборка упала: код 1 и сказано, что на сервере', r
    yield text(r['w'] / 'app/collect.py') == 'old', 'сборка упала: старый контейнер не тронут', r


def stale():
    r = case('stale', ['stale-image'])
    yield r['rc'] == 1 and 'сверка не сошлась' in r['out'], 'в контейнере старый файл: сверка это ловит', r


def host_only():
    r = case('host', args=('pipeline/export.py',), state='publishing')
    yield (r['rc'] == 0 and text(r['app'] / 'export.py') == 'new'
           and not (r['w'] / 'docker.log').exists()), 'скрипт хоста: заменён без пересборки, фаза не мешает', r


def draft():
    r = case('draft', dirty=True)
    yield r['rc'] == 1 and untouched(r), 'незакоммиченный файл не едет', r


try:
    cases = [normal, cut, scp_cut, corrupt, locked, phases, force, build_fails, stale, host_only, draft]
    with ThreadPoolExecutor(4) as pool:
        for got in pool.map(lambda c: list(c()), cases):
            for ok, msg, r in got:
                print(('  ok  ' if ok else '  FAIL ') + msg)
                if not ok:
                    print('      код', r['rc'], '\n' + r['out'])
                results.append(ok)
finally:
    shutil.rmtree(TMP, ignore_errors=True)
print(f'\n{sum(results)} из {len(results)}')
sys.exit(0 if all(results) else 1)
