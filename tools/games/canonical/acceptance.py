#!/usr/bin/env python3
"""Run the committed canonical-codec acceptance driver on a disposable project."""
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import zlib

WT = Path(__file__).resolve().parents[3]
CLI = WT / 'tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll'
ENV = dict(os.environ, DOTNET_ROOT=os.path.expanduser('~/.dotnet10'),
           PATH=os.path.expanduser('~/.dotnet10') + ':' + os.environ.get('PATH', ''))
BASE = Path('/tmp/opencode/games-canonical-run')
ROOT = BASE / 'Orbit Foundry'


def run(*args, expect=0):
    argv = ['dotnet', str(CLI), *map(str, args)]
    print('$', ' '.join(a if ' ' not in a else repr(a) for a in map(str, args)))
    done = subprocess.run(argv, env=ENV, text=True, capture_output=True)
    print(done.stdout.rstrip())
    if done.stderr.strip():
        print(done.stderr.rstrip())
    if done.returncode != expect:
        raise SystemExit(f'expected exit {expect}, got {done.returncode}')
    return done.stdout


def png(path):
    def chunk(name, data):
        return struct.pack('>I', len(data)) + name + data + struct.pack('>I', zlib.crc32(name + data))
    raw = b''.join(b'\x00' + bytes((40, 140, 220, 255)) * 2 for _ in range(2))
    path.write_bytes(b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', 2, 2, 8, 6, 0, 0, 0))
                      + chunk(b'IDAT', zlib.compress(raw)) + chunk(b'IEND', b''))


if BASE.exists():
    shutil.rmtree(BASE)
BASE.mkdir(parents=True)

run('create', BASE, 'Orbit Foundry', '3d')
project = json.loads((ROOT / 'project.9to1game').read_text())
scene_path = project['scenes'][0]['path']
scene = json.loads((ROOT / scene_path).read_text())
root_entity = next(e['id'] for e in scene['entities'] if e.get('parent') is None)
print('projectId', project['id'], 'mainScene', project['mainScene'], 'rootEntity', root_entity)

run('add-scene', ROOT, 'Hangar', '2d')
run('add-entity', ROOT, scene_path, 'Player', root_entity)
scene = json.loads((ROOT / scene_path).read_text())
player = next(e for e in scene['entities'] if e['name'] == 'Player')
print('playerEntity', player['id'])

run('attach-csharp', ROOT, scene_path, player['id'], 'Spinner', 'scripts/Spinner.cs',
    'RotationSpeedDegreesPerSecond=180', 'Label="Orbit"', 'Enabled=true')
scene = json.loads((ROOT / scene_path).read_text())
player = next(e for e in scene['entities'] if e['id'] == player['id'])
component = player['components'][0]
print('spinnerComponent', component['id'], 'properties', component['properties'])

run('set-property', ROOT, scene_path, player['id'], component['id'], 'RotationSpeedDegreesPerSecond', '225')
scene = json.loads((ROOT / scene_path).read_text())
component = next(e for e in scene['entities'] if e['id'] == player['id'])['components'][0]
print('propertyAfterSet', component['properties']['RotationSpeedDegreesPerSecond'])
assert component['properties']['RotationSpeedDegreesPerSecond'] == 225

tex = BASE / 'star.png'
png(tex)
run('import-asset', ROOT, tex, 'Star Texture', 'texture')
run('show', ROOT)
run('stage', ROOT)
staging = ROOT / '.9to1/staging/ue6'
first_stage = (staging / 'stage.json').read_bytes()
first_mapping = (staging / 'mapping.json').read_bytes()
first = json.loads(first_stage)
print('firstDigest', first['canonicalDigest'], 'map', len(first['map']))
assert all(entry['materialized'] is False for entry in first['map'])
print('--- remove derived staging directory only ---')
shutil.rmtree(staging)
run('stage', ROOT)
second_stage = (staging / 'stage.json').read_bytes()
second_mapping = (staging / 'mapping.json').read_bytes()
second = json.loads(second_stage)
print('secondDigest', second['canonicalDigest'])
assert first['canonicalDigest'] == second['canonicalDigest']
assert first_stage == second_stage
assert first_mapping == second_mapping
print('regenerationByteIdentical', True)
run('verify', ROOT)

print('\n=== canonical files ===')
for path in sorted(ROOT.rglob('*')):
    if path.is_file():
        print(path.relative_to(ROOT), path.stat().st_size, 'bytes')
print('\n=== scripts/Spinner.cs ===')
print((ROOT / 'scripts/Spinner.cs').read_text())
print('=== project.9to1game ===')
print((ROOT / 'project.9to1game').read_text())
print('=== result ===')
print('ACCEPTANCE=PASS project=Orbit Foundry scenes=2 entities=2 components=1 assets=1 digest=' + second['canonicalDigest'])
