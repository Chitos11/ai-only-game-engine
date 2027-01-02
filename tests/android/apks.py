"""Build actual generated projects. All edits are confined to disposable game copies."""
import json
import os
import re
from pathlib import Path
import shutil
import subprocess
import sys
import zipfile
from generator import ROOT, TEMPLATES, android, generate

sys.path.insert(0, str(ROOT/'experiments/android'))
from build import min_load_alignment, zip_alignment

WORK = ROOT/'artifacts/android'
RENDER = {'relay': 267, 'skyway': 190}


def sdk_tool(name):
    return sorted((Path(os.environ['ANDROID_HOME'])/'build-tools').glob('*/'+name))[-1]


def package(game, cpu='x64', release=False, label=None):
    args = ['dotnet', 'build', 'android', '-v:q']
    if cpu != 'arm64':
        args.append('-p:GameAbi='+cpu)
    if release:
        args.extend(['-c', 'Release'])
    subprocess.run(args, cwd=game, check=True)
    apk = WORK/((label or game.name)+'-'+cpu+'.apk')
    shutil.copyfile(game/f'android/out/{game.name}-{cpu}.apk', apk)
    abi = 'arm64-v8a' if cpu == 'arm64' else 'x86_64'
    with zipfile.ZipFile(apk) as archive, apk.open('rb') as stream:
        paths = archive.namelist()
        assert 'assets/data.zip' in paths and any(p.endswith('FreeType-FTL.TXT') for p in paths)
        for library in ['SDL3', 'SDL3_ttf']:
            assert paths.count(f'lib/{abi}/lib{library}.so') == 1
        assert not any('windows/' in p.lower() or 'engine.windows' in p.lower() for p in paths)
        libraries = [p for p in paths if p.endswith('.so')]
        for path in libraries:
            assert path.startswith('lib/'+abi+'/'), path
            load = min_load_alignment(archive.read(path))
            alignment = zip_alignment(stream, archive.getinfo(path))
            assert load >= 0x4000 and (alignment is None or alignment >= 0x4000), (path, load, alignment)
    subprocess.run([sdk_tool('zipalign'), '-c', '-P', '16', '4', apk], check=True)
    badging = subprocess.check_output([sdk_tool('aapt'), 'dump', 'badging', apk], text=True)
    assert ('application-debuggable' in badging) == (not release)
    assert 'GameActivity' in badging
    # aapt need not infer a hardware feature from a sensor orientation.
    manifest = subprocess.check_output([sdk_tool('aapt'), 'dump', 'xmltree', apk, 'AndroidManifest.xml'], text=True)
    assert re.search(r'android:screenOrientation.*\)0x0*6\b', manifest), 'expected sensorLandscape'
    if release:
        assert 'android.permission.INTERNET' not in badging
    print(apk.name, apk.stat().st_size, 'bytes, aligned libraries', len(libraries),
          'release' if release else 'debug')


def edit(path, before, after):
    source = path.read_text()
    assert source.count(before) == 1, before
    path.write_text(source.replace(before, after))


def observe_relay(game):
    # Observe actual game coordinates, game tick and audio at the session boundary.
    program = game/'Program.cs'
    edit(program, '            game.Step(move);', '''            game.Step(move);
            if (game.Tick <= 90 || game.Tick % 30 == 0)
                File.AppendAllText("steps", $"{game.Tick} {X()}\\n");''')
    edit(program, '            Levels = levels,', '''            Levels = levels,
            Suspending = () => Watch("pause", 0),
            Resumed = (duration, reason) => Watch(reason.ToString(), duration.TotalMilliseconds),''')
    edit(program, '        bool started = false;', '''        float X() => game.Actors.Single(e => e.Id == "player").Get<Engine.TwoD.CircleBody2D>().Position.X;
        File.WriteAllText("steps", $"0 {X()}\\n");
        File.WriteAllText("activity", "");
        void Watch(string why, double ms)
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance;
            var host = play.Target!;
            var audio = host.GetType().GetProperty("Audio", flags)!.GetValue(host)!;
            var mixer = audio.GetType().GetProperty("Mixer", flags)!.GetValue(audio)!;
            bool paused = (bool)mixer.GetType().GetProperty("Paused", flags)!.GetValue(mixer)!;
            bool connected = (bool)audio.GetType().GetProperty("Connected")!.GetValue(audio)!;
            if (why == "pause")
            {
                var buffer = Enumerable.Repeat(1f, 128).ToArray();
                audio.GetType().GetMethod("Mix", flags)!.CreateDelegate<Action<Span<float>>>(audio)(buffer);
                if (!paused || !connected || buffer.Any(x => x != 0)) throw new Exception("audio still playing");
            }
            File.AppendAllText("activity", $"{why} {game.Tick} {(long)ms} {paused}\\n");
        }
        bool started = false;''')


def observe_dewpost(game):
    # Keep the real save path and payment logic. Log the committed record and
    # the exact input at the first live tick after each kind of absence.
    edit(game/'Desk.cs', '        openedAt = Now();', '''        openedAt = Now();
        long resumedMs = 0;
        var slot = new SaveSlot<Mail>(store.PathName, 2);
        void Checkpoint()
        {
            var save = slot.Read();
            var p = save.Progress;
            File.AppendAllText("payments", $"saved {save.SavedAt} {p.Coins} {p.Gift} {p.Carry}\\n");
        }''')
    edit(game/'Desk.cs', 'Resumed = Resume,',
         'Resumed = (time, reason) => { resumedMs = (long)time.TotalMilliseconds; Resume(time, reason); },')
    edit(game/'Desk.cs', 'Suspending = () => Flush(Console.Error),',
         'Suspending = () => { Flush(Console.Error); Checkpoint(); },')
    edit(game/'Desk.cs', '            Advance(order, Now());', '''            var input = Advance(game.Tick == 1 ? new Order("collect") : order, Now());
            if (input.Away > 0)
            {
                long measured = game.Tick == 1 ? openedAt!.Value : resumedMs;
                File.AppendAllText("payments", $"paid {measured} {slot.Read().SavedAt} {input.Away} {input.Ticket} {game.Book.Coins} {game.Book.Gift}\\n");
            }
            if (game.Tick == 1) File.WriteAllText("opened", (input.Load?.Lifetime ?? 0).ToString());
            if (game.Tick == 2) File.WriteAllText("earned", game.Book.Lifetime.ToString());''')


def render_args(name):
    return ['render', '--replay', 'data/win.json', '--ticks', str(RENDER[name]),
            '--size', '1280x720', '--out', 'frame.png']


def desktop(game):
    subprocess.run(['dotnet', 'build', '-v:q'], check=True, cwd=game)
    def run(*args):
        return json.loads(subprocess.check_output(['dotnet', f'bin/Debug/net10.0/{game.name}.dll', *args],
                                                  cwd=game, env=dict(os.environ, SDL_VIDEO_DRIVER='offscreen')))
    expected = run('verify', '--cases', 'data/cases.json')
    assert expected['ok']
    (game/'expected.json').write_text(json.dumps(expected))
    if game.name in RENDER:
        assert run(*render_args(game.name))['ok']


def build_all():
    WORK.mkdir(parents=True)
    for template in TEMPLATES:
        game = WORK/template
        generate(game, template, template)
        android(game)
        if template == 'starter':
            cases = [dict(name='long'+str(i), replay='data/win.json', observe=list(range(20)))
                     for i in range(80)]
            cases[0]['checks'] = [{'tick': 1, 'expect': {'x': -12345}}]
            (game/'data/negative.json').write_text(json.dumps(cases))
        package(game)
        desktop(game)
        if template == 'skyway':
            package(game, 'arm64')
        if template == 'relay':
            package(game, release=True, label='release')
            observe_relay(game)
            package(game, label='keys')
    for name, template in [('Wickwharf', 'skyway'), ('Dewpost', 'starter')]:
        game = WORK/name
        generate(game, name, template)
        shutil.copytree(ROOT/'games'/name, game, dirs_exist_ok=True)
        android(game)
        if name == 'Wickwharf':
            package(game, 'arm64')
        else:
            observe_dewpost(game)
            package(game)
            edit(game/'Desk.cs', 'Suspending = () => { Flush(Console.Error); Checkpoint(); },', '')
            package(game, label='control')


if __name__ == '__main__':
    build_all()
