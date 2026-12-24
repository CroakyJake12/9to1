#!/usr/bin/env python3
"""Contract-level acceptance for the 9to1 <-> UE6 editor-bridge protocol.

This runs the real Python protocol server from the plugin and the real C# client
from the 9to1 build against a protocol fixture command handler. It proves the
framing, authentication, correlation, refusals and lifecycle. It is NOT UE6
editor verification: no Unreal Engine process, editor API or viewport runs here.
"""
from __future__ import annotations

import json
import os
from pathlib import Path
import shutil
import stat
import subprocess
import sys
import tempfile
import threading

WT = Path(__file__).resolve().parents[3]
PY_CONTENT = WT / '9to1 Workspace/Games/Source/Unreal/GamesEditorBridge/Content/Python'
CLI = WT / 'tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll'
sys.path.insert(0, str(PY_CONTENT))

from ninetoone_ue6_bridge.protocol import CommandError  # noqa: E402
from ninetoone_ue6_bridge.server import EditorBridgeServer  # noqa: E402

DOTNET_ENV = dict(os.environ, DOTNET_ROOT=os.path.expanduser('~/.dotnet10'),
                  PATH=os.path.expanduser('~/.dotnet10') + ':' + os.environ.get('PATH', ''))


class FixtureEditor:
    """A protocol fixture adapter, not an Unreal editor and not a shipping fallback."""

    def __init__(self):
        self.playing = False
        self.paused = False
        self.saved = 0
        self.lock = threading.Lock()

    def dispatch(self, command, args, timeout):
        with self.lock:
            if command == 'status':
                return {'engine': 'Unreal Engine 6 (protocol fixture)', 'isPlaying': self.playing,
                        'isPaused': self.paused, 'capabilities': ['status', 'play', 'stop', 'pause', 'resume', 'save']}
            if command == 'play':
                self.playing = True
                self.paused = False
                return {'requested': 'play'}
            if command == 'stop':
                self.playing = False
                self.paused = False
                return {'requested': 'stop'}
            if command == 'pause':
                if not self.playing:
                    raise CommandError('not_playing', 'Start Play before pausing.')
                self.paused = True
                return {'paused': True}
            if command == 'resume':
                if not self.playing:
                    raise CommandError('not_playing', 'Start Play before resuming.')
                self.paused = False
                return {'paused': False}
            if command == 'save':
                self.saved += 1
                return {'saved': True, 'count': self.saved}
        raise CommandError('unsupported_command', f"The editor bridge does not implement '{command}'.")


def cli(*args):
    done = subprocess.run(['dotnet', str(CLI), 'bridge', *map(str, args)], env=DOTNET_ENV,
                          text=True, capture_output=True)
    print('$ bridge', ' '.join(str(arg) for arg in args))
    if done.stdout.strip():
        print('  ' + done.stdout.strip().replace('\n', '\n  '))
    if done.stderr.strip():
        print('  ' + done.stderr.strip().replace('\n', '\n  '))
    return done


def main():
    base = Path(tempfile.mkdtemp(prefix='games-ue6-bridge-', dir='/tmp/opencode'))
    handshake = base / 'Saved' / '9to1' / 'editor-bridge.json'
    fixture = FixtureEditor()
    server = EditorBridgeServer(
        handshake_path=handshake, token=None, dispatch=fixture.dispatch,
        engine_name='Unreal Engine 6 (protocol fixture)', engine_version='6.0.0-fixture',
        project_name='BridgeFixtures', project_dir=str(base), capabilities=['status', 'play', 'stop', 'pause', 'resume', 'save'],
        log=lambda message: print('  server:', message))
    try:
        server.start()
        assert server._server is not None
        assert server._server.server_address[0] == '127.0.0.1', server._server.server_address
        assert server.port > 0
        meta = json.loads(handshake.read_text())
        mode = stat.S_IMODE(handshake.stat().st_mode)
        assert mode == 0o600, oct(mode)
        assert meta['protocol'] == 1 and meta['port'] == server.port and meta['pid'] == os.getpid()
        assert len(meta['token']) == 64
        print(f'handshake loopback=127.0.0.1 port={server.port} mode={oct(mode)} protocol={meta["protocol"]} capabilities={meta["capabilities"]}')

        done = cli(handshake, 'status')
        assert done.returncode == 0 and 'welcome engine=Unreal Engine 6 (protocol fixture)' in done.stdout
        assert '"isPlaying": false' in done.stdout
        done = cli(handshake, 'play')
        assert done.returncode == 0 and '"requested": "play"' in done.stdout
        done = cli(handshake, 'status')
        assert done.returncode == 0 and '"isPlaying": true' in done.stdout
        done = cli(handshake, 'pause')
        assert done.returncode == 0 and '"paused": true' in done.stdout
        done = cli(handshake, 'status')
        assert done.returncode == 0 and '"isPaused": true' in done.stdout
        done = cli(handshake, 'resume')
        assert done.returncode == 0 and '"paused": false' in done.stdout
        done = cli(handshake, 'save')
        assert done.returncode == 0 and '"count": 1' in done.stdout
        done = cli(handshake, 'stop')
        assert done.returncode == 0 and '"requested": "stop"' in done.stdout
        done = cli(handshake, 'status')
        assert done.returncode == 0 and '"isPlaying": false' in done.stdout

        # A wrong token must be refused and must not kill the server or the valid session.
        bad = json.loads(handshake.read_text())
        bad['token'] = '0' * 64
        bad_path = base / 'bad-handshake.json'
        bad_path.write_text(json.dumps(bad))
        done = cli(bad_path, 'status')
        assert done.returncode == 1 and 'ERROR[authentication_failed]' in done.stderr
        done = cli(handshake, 'status')
        assert done.returncode == 0 and '"isPlaying": false' in done.stdout

        # The client filters by its capability list; the server's own unsupported path is tested
        # by a second server instance that advertises an extra command without a fixture handler.
        server.stop()
        assert not handshake.exists(), 'handshake should be removed on stop'
        server2 = EditorBridgeServer(
            handshake_path=handshake, token=None, dispatch=fixture.dispatch,
            engine_name='Unreal Engine 6 (protocol fixture)', engine_version='6.0.0-fixture',
            project_name='BridgeFixtures', project_dir=str(base),
            capabilities=['status', 'selection'], log=lambda message: None)
        try:
            server2.start()
            done = cli(handshake, 'selection')
            assert done.returncode == 1 and 'ERROR[unsupported_command]' in done.stderr
            done = cli(handshake, 'status')
            assert done.returncode == 0
        finally:
            server2.stop()
        print('BRIDGE_ACCEPTANCE=PASS framing=bounded authentication=token correlation=id '
              'commands=status/play/pause/resume/save/stop unsupported=refused engine=fixture-not-ue6')
    finally:
        try:
            server.stop()
        except Exception:
            pass
        shutil.rmtree(base, ignore_errors=True)


if __name__ == '__main__':
    main()
