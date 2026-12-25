#!/usr/bin/env python3
"""Operational acceptance for the shared Scene Graph foundation and UE6 canonical
resource creation. Every command runs the real CLI against a disposable project; no
engine, mock or fixture preview is used. The separate GUI evidence is recorded in the
Games handoff."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys

WT = Path(__file__).resolve().parents[3]
CLI = WT / 'tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll'
ENV = dict(os.environ, DOTNET_ROOT=os.path.expanduser('~/.dotnet10'),
           PATH=os.path.expanduser('~/.dotnet10') + ':' + os.environ.get('PATH', ''))
BASE = Path('/tmp/opencode/games-sg-acceptance')
ROOT = BASE / 'Scene Graph Acceptance'


def run(*args, expect=0, show=False):
    argv = ['dotnet', str(CLI), *map(str, args)]
    done = subprocess.run(argv, env=ENV, text=True, capture_output=True)
    if done.returncode != expect:
        print(done.stdout[-3000:], done.stderr[-3000:])
        raise SystemExit(f'command {args[:2]} expected exit {expect}, got {done.returncode}')
    if show:
        print(done.stdout.rstrip()[-1200:])
    return done.stdout


def check(condition, label):
    if not condition:
        raise SystemExit('FAIL ' + label)
    print('ok ' + label)


if BASE.exists():
    shutil.rmtree(BASE)
BASE.mkdir(parents=True)

run('scene-graph-foundation', 'check', show=True)
run('scene-graph-foundation', 'runtime', show=True)
run('create', BASE, 'Scene Graph Acceptance', '3d')
project = json.loads((ROOT / 'project.9to1game').read_text())
scene_path = project['scenes'][0]['path']

visible_templates = [
    'main.blank', 'main.object', 'main.player', 'main.user-interface',
    'systems.npc', 'systems.creature', 'systems.physics-object', 'systems.vehicle',
    'inventory.system', 'inventory.item', 'inventory.ranged-hitscan', 'inventory.ranged-projectile',
    'inventory.ranged-pellet', 'inventory.melee-weapon', 'utilities.object-spawner',
    'utilities.trigger-zone', 'utilities.audio-player', 'utilities.sequence-player', 'utilities.barrier']
for template in visible_templates:
    name = template.replace('.', '_').replace('-', '_')
    out = run('apply-template', ROOT, scene_path, template, name)
    check(out.startswith('entity '), 'apply template ' + template)
run('apply-template', ROOT, scene_path, 'systems.fort-character', 'Fort', expect=1)

prefab = run('create-prefab', ROOT, 'inventory.ranged-hitscan', 'Rifle Prefab')
prefab_path = ROOT / next(line.split('path=')[1].split()[0] for line in prefab.splitlines() if line.startswith('prefab '))
check(prefab_path.exists() and prefab_path.suffix == '.prefab', 'prefab asset exists')
prefab_json = json.loads(prefab_path.read_text())
check(prefab_json['schema'] == '9to1.scene-graph-prefab' and len(prefab_json['entities'][0]['components']) == 12,
      'prefab asset is a serialised shared Scene Graph prefab')

script_languages = ['9#', 'Verse', 'C++', 'Rust', 'Python', 'Visual', 'csharp']
for index, language in enumerate(script_languages):
    out = run('create-script', ROOT, 'Script' + str(index), language)
    path = Path(next(line.split('path=')[1].split()[0] for line in out.splitlines() if line.startswith('script ')))
    check((ROOT / path).exists(), 'script resource ' + language)
visual_path = ROOT / next(line.split('path=')[1].split()[0] for line in run('create-script', ROOT, 'Flow', 'Visual').splitlines() if line.startswith('script '))
check(json.loads(visual_path.read_text()).get('version') == 1, 'visual script uses shared Automations Graph format')

for tile in ['material.base', 'material.object', 'sound.effect', 'sound.looping', 'sound.pgc', 'vfx.niagara',
             'mesh.modelled', 'animation.skeletal', 'animation.object', 'animation.graph', 'animation.sequence',
             'data.table', 'texture.2d', 'other.data-asset', 'other.physical-material']:
    out = run('create-asset', ROOT, tile, 'Asset ' + tile.replace('.', ' '))
    check(out.startswith('asset '), 'asset tile ' + tile)
source_obj = BASE / 'source.obj'
source_obj.write_text('v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n')
run('create-asset', ROOT, 'mesh.imported', 'Imported Mesh', source_obj)
video = BASE / 'clip.mp4'; video.write_bytes(b'\x00\x00\x00\x18ftypmp42')
run('create-asset', ROOT, 'other.video', 'Clip', video)
font = BASE / 'font.ttf'; font.write_bytes(b'\x00\x01\x00\x00')
run('create-asset', ROOT, 'other.font', 'Display Font', font)

root_id = next(entity['id'] for entity in json.loads((ROOT / scene_path).read_text())['entities'] if entity['name'] == 'Root')
health = run('attach-builtin', ROOT, scene_path, root_id, '9to1.combat.health', 'Health', 'MaxHealth=150')
health_id = health.splitlines()[0].split()[1]
input_component = run('attach-builtin', ROOT, scene_path, root_id, '9to1.input.action', 'FireInput', 'ActionName=Fire')
input_id = input_component.splitlines()[0].split()[1]
run('set-property', ROOT, scene_path, root_id, health_id, 'MaxHealth', '175')
run('set-property', ROOT, scene_path, root_id, health_id, 'CurrentHealth', '1', expect=1)
binding = run('bind-event', ROOT, scene_path, root_id, input_id, 'OnPressed', health_id, 'Restore')
check('OnPressed -> Restore' in binding, 'typed binding added')
visual_graph_out = run('create-visual-graph', ROOT, scene_path, root_id, 'RootFlow')
visual_graph_path = ROOT / next(line.split('path=')[1].split()[0] for line in visual_graph_out.splitlines() if line.startswith('script '))
visual_graph = json.loads(visual_graph_path.read_text())
check(visual_graph.get('version') == 1 and len(visual_graph.get('nodes', [])) == 2 and len(visual_graph.get('edges', [])) == 1,
      'typed binding projected into a shared Automations Graph visual script')
check(any(node.get('category') == 'scene-graph.event' and node.get('actionKey') == 'event:9to1.input.action.OnPressed' for node in visual_graph['nodes']) and
      any(node.get('category') == 'scene-graph.method' and node.get('actionKey') == 'method:9to1.combat.health.Restore' for node in visual_graph['nodes']),
      'visual graph nodes carry shared Scene Graph definition metadata')
run('enable-capability', ROOT, '9to1.feature.metasound')
run('disable-capability', ROOT, '9to1.feature.metasound')
run('disable-capability', ROOT, '9to1.feature.core', expect=1)

custom_prefab_out = run('create-prefab-from-entity', ROOT, scene_path, root_id, 'Custom Root Prefab')
custom_prefab_path = ROOT / next(line.split('path=')[1].split()[0] for line in custom_prefab_out.splitlines() if line.startswith('prefab '))
custom_prefab = json.loads(custom_prefab_path.read_text())
check(custom_prefab.get('templateId') == 'custom.entity' and len(custom_prefab.get('entities', [])) >= 1 and
      any(component.get('definitionId') == '9to1.combat.health' and component.get('properties', {}).get('MaxHealth') == 175
          for component in custom_prefab['entities'][0].get('components', [])),
      'customised entity tree saved as a reusable prefab')
check(any(binding.get('sourceEvent') == 'OnPressed' and binding.get('targetMethod') == 'Restore'
          for component in custom_prefab['entities'][0].get('components', []) for binding in (component.get('bindings') or [])),
      'custom entity prefab preserves typed event bindings with remapped ids')
scene = json.loads((ROOT / scene_path).read_text())
check(len(scene['entities']) == 1 + len(visible_templates), 'every visible template and direct entity persisted')
rifle = next(entity for entity in scene['entities'] if entity['name'] == 'inventory_ranged_hitscan')
check(len(rifle['components']) == 12 and sum(len(c.get('eventBindings') or []) for c in rifle['components']) == 17,
      'hitscan template persisted components and typed bindings')
root = next(entity for entity in scene['entities'] if entity['id'] == root_id)
check(any(component.get('definition') == '9to1.combat.health' and component['properties']['MaxHealth'] == 175 for component in root['components']),
      'built-in component reference and property persist without copied source')
check(not any(path.suffix == '.cs' for path in (ROOT / 'scripts').glob('*.cs') if path.stem in ('Health', 'FireInput')),
      'built-in components do not copy generated C# source into the project')
verify = run('verify', ROOT)
check('verify=ok' in verify, 'canonical project reopens and verifies after all creation operations')
print('SCENE_GRAPH_ACCEPTANCE=PASS scenes=1 entities=%d assets=%d' % (len(scene['entities']), len(json.loads((ROOT / 'project.9to1game').read_text())['assets'])))
