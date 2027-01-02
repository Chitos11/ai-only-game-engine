"""Checks on the private, disposable Android CI emulator only."""
import json
import os
import subprocess
import sys
import time
from apks import ROOT, WORK, RENDER, TEMPLATES, render_args
from device import SERIAL, adb, dismiss_fullscreen_tip

sys.path.insert(0, str(ROOT/'tests'))
from check_wickwharf import rgba


def until(check, label, timeout=80):
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        result = check()
        if result:
            return result
        time.sleep(.25)
    raise TimeoutError(label)


def package(name):
    return 'dev.game.'+name.lower()


def install(name, artifact=None):
    result = adb('install', '-r', WORK/f'{artifact or name}-x64.apk')
    assert 'Success' in result, result
    assert 'Success' in adb('shell', 'pm', 'clear', package(name))


def stop(name):
    adb('shell', 'am', 'force-stop', package(name))


def launch(name, cli=False):
    app = package(name)
    response = adb('shell', 'am', 'start', '-W', '-n', app+'/.GameActivity',
                   *(['--ez', 'engineCli', 'true'] if cli else []))
    assert 'Error' not in response, response


def read(name, path):
    run = subprocess.run(['adb', '-s', SERIAL, 'exec-out', 'run-as', package(name), 'cat', 'files/'+path],
                         capture_output=True, timeout=30)
    if run.returncode or run.stdout.startswith((b'cat:', b'run-as:')):
        return b''
    return run.stdout


def command(name, args, expected=0):
    stop(name)
    app = package(name)
    adb('shell', 'run-as', app, 'mkdir', '-p', 'files')
    adb('shell', 'run-as', app, 'rm', '-f', 'files/exitcode')
    payload = json.dumps(args).encode()
    assert subprocess.check_output(['adb', '-s', SERIAL, 'shell', '-T', 'run-as', app, 'tee',
                                    'files/arguments.json'], input=payload, timeout=20) == payload
    start = time.monotonic()
    launch(name, cli=True)
    code = int(until(lambda: read(name, 'exitcode'), f'{name} {args[0]}'))
    out = read(name, 'stdout')
    err = read(name, 'stderr')
    print(name, args[0], 'cold start through result ms', round((time.monotonic()-start)*1000),
          'exit', code, 'stdout bytes', len(out), 'stderr bytes', len(err))
    if code != expected:
        # Report just the error class, not user paths or a log dump.
        raise AssertionError((name, args, code, err.split(b':')[0][:80]))
    return json.loads(out), len(out)


def compare(name):
    result, _ = command(name, ['verify', '--cases', 'data/cases.json'])
    reference = json.loads((WORK/name/'expected.json').read_text())
    assert result == reference, (name, [k for k in result if result[k] != reference.get(k)])
    print(name, 'verify JSON identical', result['count'])
    if name in RENDER:
        frame, _ = command(name, render_args(name))
        assert frame['ok']
        target = WORK/name/'device.png'
        target.write_bytes(read(name, 'game/frame.png'))
        delta = bytes(abs(a-b) for a, b in zip(rgba(target), rgba(WORK/name/'frame.png'), strict=True))
        mean = sum(delta)/len(delta)
        over = sum(max(delta[i:i+4]) > 12 for i in range(0, len(delta), 4))/(1280*720)
        print(name, 'mean RGBA', mean, 'pixels over 12', over)
        assert mean <= 1.5 and over <= .015
    if name == 'starter':
        bad, size = command(name, ['verify', '--cases', 'data/negative.json'], 1)
        assert size > 65536 and bad['count'] == 80 and bad['failed'] == 1
        assert not bad['results'][0]['ok'] and bad['results'][-1]['name'] == 'long79'
        assert command(name, ['run', '--replay', 'data/win.json', '--ticks', '2'])[0]['ok']
        assert command(name, ['perf', '--replay', 'data/win.json'])[0]['ok']
    stop(name)


def focused(name):
    dismiss_fullscreen_tip()
    return any('mCurrentFocus=Window{' in line and ' '+package(name)+'/' in line
               for line in adb('shell', 'dumpsys', 'window').splitlines())


def keyboard():
    name = 'relay'
    install(name, 'keys')
    start = time.monotonic()
    launch(name)
    def steps():
        return read(name, 'game/steps').splitlines()
    until(lambda: steps() and focused(name), 'RELAY start')
    print('RELAY cold start to interactive ms', round((time.monotonic()-start)*1000))
    x = float(steps()[0].split()[1])
    adb('shell', 'input', 'keyevent', '--longpress', 'KEYCODE_D')
    until(lambda: len(steps()) > 3, 'keyboard movement')
    moved = max(float(line.split()[1]) for line in steps())
    assert moved > x
    def events():
        return [row.split() for row in read(name, 'game/activity').decode().splitlines()]
    count = len(events())
    away = time.monotonic()
    adb('shell', 'input', 'keyevent', 'KEYCODE_HOME')
    until(lambda: len(events()) > count, 'pause')
    pause = events()[count]
    assert pause[0] == 'pause' and pause[3] == 'True', pause
    state = steps()
    time.sleep(3)
    assert steps() == state and len(events()) == count+1
    duration = time.monotonic()-away
    launch(name)
    until(lambda: len(events()) > count+1 and steps() != state, 'return')
    time.sleep(.5)
    resume, = events()[count+1:]
    print('RELAY D', x, moved, 'suspended', pause, 'resumed', resume, 'away', duration)
    assert resume[0] == 'Inactive' and resume[1] == pause[1] and resume[3] == 'False'
    assert abs(int(resume[2])/1000 - duration) < 2
    stop(name)


def progress(scenario):
    name = 'Dewpost'
    control = scenario == 'control'
    install(name, 'control' if control else name)
    launch(name)
    earned = int(until(lambda: read(name, 'game/earned'), 'earn'))
    assert earned > 0 and int(read(name, 'game/opened')) == 0

    def record(index, kind):
        def complete():
            raw = read(name, 'game/payments')
            return raw.splitlines() if raw.endswith(b'\n') and len(raw.splitlines()) > index else None
        lines = until(complete, 'Dewpost '+kind)
        label, *fields = lines[index].split()
        assert label.decode() == kind and len(lines) == index+1, lines
        return list(map(int, fields))

    def home():
        adb('shell', 'input', 'keyevent', 'KEYCODE_HOME')
        until(lambda: not focused(name), 'home')

    def payment(index, warm):
        start, coins, gift, carry = record(index, 'saved')
        assert gift == 0 and coins >= earned
        time.sleep(3)
        if not warm:
            stop(name)
            adb('shell', 'run-as', package(name), 'rm', 'files/game/opened')
        launch(name)
        measured, end, away, ticket, paid, received = record(index+1, 'paid')
        # The first input reads the clock at session open, before rendering.
        duration = measured if warm else measured-start
        print('Dewpost payment', scenario, 'resume' if warm else 'reopen',
              'ms', duration, 'SavedAt', start, end, 'Away', away, 'Ticket', ticket,
              'Coins', coins, paid, 'Gift', gift, received, 'carry', carry)
        assert end > start and duration >= 2000 and away == duration//1000
        assert ticket == (1 if warm else 0) and received == away
        # One active tick of base production (one coin per ten ticks).
        assert paid == coins + away + (carry+1)//10
        return end

    home()
    if control:
        time.sleep(1)
        stop(name)
        adb('shell', 'run-as', package(name), 'rm', 'files/game/opened')
        launch(name)
    else:
        if scenario == 'C':
            paid_at = payment(0, True)
            home()
            assert record(2, 'saved')[0] >= paid_at
        payment(2 if scenario == 'C' else 0, False)
    loaded = int(until(lambda: read(name, 'game/opened'), 'reload'))
    print('Dewpost', scenario, 'earned', earned, 'restored', loaded)
    assert (loaded == 0 if control else loaded >= earned)
    stop(name)


def release():
    install('relay', 'release')
    launch('relay', cli=True)
    until(lambda: focused('relay'), 'release start')
    # In Debug this flag with no private argument file exits immediately with code 2.
    time.sleep(6)
    assert focused('relay') and adb('shell', 'pidof', package('relay'))
    assert subprocess.run(['adb', '-s', SERIAL, 'shell', 'run-as', package('relay'), 'id'],
                          capture_output=True).returncode != 0
    print('Release stayed in play and denied run-as')
    stop('relay')


if __name__ == '__main__':
    assert os.environ.get('GITHUB_ACTIONS') == 'true' and adb('shell', 'getprop', 'ro.kernel.qemu') == '1'
    adb('shell', 'input', 'keyevent', 'KEYCODE_HOME')
    adb('shell', 'am', 'wait-for-broadcast-idle')
    time.sleep(15)
    for template in TEMPLATES:
        install(template)
        compare(template)
    keyboard()
    progress('B')
    progress('C')
    progress('control')
    release()
