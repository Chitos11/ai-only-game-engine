"""Run on Linux without an Android SDK. Optionally compare against a previous engine.dll."""
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2]
TOOL = ROOT / 'src/Engine.Tool/bin/Release/net10.0/engine.dll'
TEMPLATES = ('starter', 'relay', 'sunpost', 'skyway')


def inventory(root):
    return {str(p.relative_to(root)): hashlib.sha256(p.read_bytes()).digest() if p.is_file() else None
            for p in root.rglob('*')}


def generate(directory, name, template, tool=TOOL):
    subprocess.run(['dotnet', tool, 'new', '--name', name, '--template', template, '--out', directory],
                   check=True, stdout=subprocess.DEVNULL)


def android(directory, *args, reject=None):
    before = inventory(directory)
    result = subprocess.run(['dotnet', TOOL, 'android', '--project', directory, *args],
                            capture_output=True, text=True)
    after = inventory(directory)
    if reject:
        assert after == before, 'partial output after error'
        assert result.returncode == 2 and reject in json.loads(result.stderr)['error'], result.stderr
        return
    assert result.returncode == 0 and len(result.stdout.splitlines()) == 1, result.stderr
    response = json.loads(result.stdout)
    assert response['ok'] and response['build'].startswith('dotnet build ') and response['warning']
    assert {str(Path(path)) for path in response['files']} == {
        path for path in after.keys() - before.keys() if after[path]}
    assert before == {k: v for k, v in after.items() if Path(k).parts[0] != 'android'}
    return response['id']


def compare(folder, game, template, old):
    baseline = folder/'before'
    generate(baseline, 'Red-Box_2', template, old)
    def stable(root):
        return {k: v for k, v in inventory(root).items() if not k.startswith('docs/')
                and not (k.startswith('lib/') and Path(k).match('Engine.*.dll'))
                and k != 'AGENTS.md'}
    assert stable(game) == stable(baseline)
    assert (game/'AGENTS.md').read_text().splitlines()[:-1] == (baseline/'AGENTS.md').read_text().splitlines()
    shutil.rmtree(baseline)


def test(folder, old):
    game = folder/'with space'
    android(folder, reject='project')
    for template in TEMPLATES:
        generate(game, 'Red-Box_2', template)
        if old:
            compare(folder, game, template, old)
        if template == 'starter':
            for app in ['x', 'test.a-b', 'dev.0', 'dev..game', 'dev.foo\n', 'dev.class', 'foo.$(Test)']:
                android(game, '--id', app, reject='ID')
            gpu = game/'lib/Engine.Gpu.dll'
            original = gpu.read_bytes()
            gpu.write_bytes(original + b'!')
            android(game, reject='Engine.Gpu.dll')
            gpu.write_bytes(original)
            (game/'android').write_text('preserve')
            android(game, reject='exists')
            (game/'android').unlink()
            assert android(game, '--id', 'dev.test.Game_2', '--title', '별 & 달') == 'dev.test.Game_2'
            assert ET.parse(game/'android/Android.csproj').findtext('.//ApplicationTitle') == '별 & 달'
        else:
            assert android(game) == 'dev.game.redbox_2'
        android(game, reject='exists')
        # A paused activity can still be visible in split screen.
        host = (game/'android/.host/GameActivity.cs').read_text()
        stop = host.split('override void OnStop()', 1)
        assert len(stop) == 2 and 'SetAndroidVisible(false)' in stop[1].split('base.OnStop()')[0]
        assert host.count('SetAndroidVisible(false)') == 1
        project = ET.parse(game/'android/Android.csproj')
        packages = {item.get('Include'): item.get('Version') for item in project.iter('PackageReference')}
        assert packages.get('SDL3-CS') == packages['SDL3-CS.Android'] == '[3.4.20]'
        assert project.find('.//Reference').get('Exclude') == '../lib/SDL3-CS.dll'
        # Nested SDK output and the Activity must not participate in the default desktop glob.
        invalid = game/'android/.build/obj/generated.cs'
        invalid.parent.mkdir(parents=True)
        invalid.write_text('#error android file in desktop build')
        subprocess.run(['dotnet', 'build', game, '-v:q'], check=True)
        subprocess.run(['dotnet', 'build', game/'android/.host/Game.csproj', '-v:q'], check=True)
        if template == 'relay':
            # Android resolves referenced executables a second time for its own RID.
            for cpu in ('x64', 'arm64'):
                subprocess.run(['dotnet', 'build', game/'android/.host/Game.csproj', '-v:q',
                                '-r', 'android-' + cpu, '--no-restore'], check=True)
        print(template, 'generator, isolation and game sources OK')
        shutil.rmtree(game)


if __name__ == '__main__':
    with tempfile.TemporaryDirectory() as tmp:
        test(Path(tmp), Path(sys.argv[1]) if len(sys.argv) > 1 else None)
