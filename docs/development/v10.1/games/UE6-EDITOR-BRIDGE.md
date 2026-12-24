# UE6 editor bridge — first P1 source slice

**Recorded:** 2026-12-23  
**Owner:** Principal Games & Unreal Engine Engineer (`games-unreal`)  
**Status:** protocol, 9to1 C# client and UE6 plugin adapter **source written**; contract-level
verification passed. **Not loaded or run inside an Unreal Engine 6 editor** because no UE6 editor binary
exists in this environment.

The engine exists only as the pinned UE6 source checkout
(`/home/jacob/Documents/GitHub/9to1-games-unreal`, branch `9to1/games-ue6`, commit
`8c550612d0b46732436a612bab768486ff220838`). See `UE6-ENGINE-QUALIFICATION.md` for the build
blockers. This slice is the P1 seam that can be loaded once an editor exists.

## Files

| File | Layer | Purpose |
| --- | --- | --- |
| `9to1 Workspace/Games/Source/Unreal/GamesEditorBridge/GamesEditorBridge.uplugin` | UE6 plugin | Content-only editor plugin; enables `PythonScriptPlugin` and `EditorScriptingUtilities`. |
| `…/Content/Python/init_unreal.py` | UE6 plugin | Starts the bridge on editor startup, skips commandlets, registers the Slate game-thread tick and shutdown cleanup. |
| `…/Content/Python/ninetoone_ue6_bridge/protocol.py` | UE6 plugin / transport | Bounded JSON-lines framing (1 MiB, depth 8), strict UTF-8, duplicate-key and non-finite rejection. |
| `…/Content/Python/ninetoone_ue6_bridge/server.py` | UE6 plugin / transport | Loopback-only ephemeral TCP server, 0600 atomic handshake file, token auth, correlated id replies, capability gating. |
| `…/Content/Python/ninetoone_ue6_bridge/editor_adapter.py` | UE6 plugin | Real editor adapter using `ULevelEditorSubsystem`: status, play, stop, pause, resume, save. |
| `…/PROTOCOL.md` | Protocol | Wire contract for protocol 1. |
| `…/README.md` | Operator notes | Enabling in a disposable UE6 project, expected results, limitations. |
| `Haven.Infrastructure/Games/Unreal/Ue6EditorBridgeClient.cs` | 9to1 client | Reads the handshake, authenticates over 127.0.0.1, sends correlated commands, refuses errors. |
| `tools/games/canonical/Program.cs` (`bridge` command) | Acceptance driver | Runs the real C# client against the real Python server / fixture handler. |
| `tools/games/ue6-bridge/acceptance.py` | Acceptance driver | Starts the real Python server with a **protocol fixture** handler and drives the real C# client. |

## What the adapter can truthfully do in this version

All six commands use real `ULevelEditorSubsystem` methods present in the pinned UE6 source:

- `status`: engine version, project/content directories, `is_in_play_in_editor()`, and
  `is_play_session_paused()` only while playing.
- `play`: `EditorRequestBeginPlay()`; returns a request acknowledgement, not immediate Play state.
- `stop`: `EditorRequestEndPlay()`.
- `pause` / `resume`: `SetPlaySessionPaused(...)`; a script error becomes `not_playing`.
- `save`: `SaveAllDirtyLevels()`.

`status` explicitly reports `sceneGraphAuthoring:false`, `csharpHosting:false`,
`viewportEmbedding:false`. The capability list contains only the six commands above; a request outside
the list is refused with `unsupported_command`.

## Not implemented (and not claimed)

- Embedding the real `SLevelViewport` in a 9UI/CUI surface.
- Selection (`UTypedElementSelectionSet`), Inspector projection and selection synchronisation.
- Engine transactions/undo (`FScopedTransaction`, `GEditor->Trans`).
- Scene Graph entity/component authoring through the UE6 editor.
- A first-class C# host on UE6; Verse transaction interop TIB-01..06 stays fail-closed.
- Canonical project/scene opening in the editor, asset import or packaging.
- Windows, macOS and ARM64; none is qualified.

This adapter is therefore a truthful first editor-session seam, not the complete vertical slice.

## Contract verification (real C# client ↔ real Python server; fixture handler)

`save` only saves dirty levels already open in the editor; it does not save a project/scene for the
first time or claim project opening.

```bash
export DOTNET_ROOT=$HOME/.dotnet10 PATH=$HOME/.dotnet10:$PATH
python3 tools/games/ue6-bridge/acceptance.py
```

Observed (`evidence/ue6-bridge-protocol-acceptance.txt`):

```text
handshake loopback=127.0.0.1 port=37661 mode=0o600 protocol=1 capabilities=['pause', 'play', 'resume', 'save', 'status', 'stop']
welcome engine=Unreal Engine 6 (protocol fixture) version=6.0.0-fixture pid=1137455 ...
status -> "isPlaying": false
play -> {"requested": "play"}; status -> "isPlaying": true
pause -> {"paused": true}; status -> "isPaused": true
resume -> {"paused": false}
save -> {"saved": true, "count": 1}
stop -> {"requested": "stop"}; status -> "isPlaying": false
wrong token -> ERROR[authentication_failed]; next valid status still succeeds
selection (advertised, no handler) -> ERROR[unsupported_command]; server stays alive
BRIDGE_ACCEPTANCE=PASS framing=bounded authentication=token correlation=id commands=status/play/pause/resume/save/stop unsupported=refused engine=fixture-not-ue6
```

The server bound `127.0.0.1` only on an ephemeral port; the handshake file was mode `0600`; the
wrong-token connection was refused; the server stayed alive for a subsequent valid connection; and an
unsupported command was refused. Python files passed `python3 -m py_compile`.

**This is not UE6 verification.** The fixture handler is not an Unreal editor and is not a shipping
fallback. Real editor verification requires a built UE6 editor, the plugin enabled in a disposable
project, and actual `play` → `status` → `pause` → `resume` → `save` → `stop` observations on the real
`ULevelEditorSubsystem`. That remains blocked by the build environment.

## 24 December — property names and verified real-editor authoring

Live UE6 verification on the sandbox editor confirmed `property.get`/`property.set` now accept the
descriptor logical names shown by `scene.describe` (for example `radius`, `enabled`) and resolve them to
the reflected Verse UPROPERTY names (for example `__verse_0x..._Radius`). Editing `capsule_mesh_component`
`radius` 34 → 60 and toggling `enabled` round-tripped through the real editor. Scene Graph entity
create/transform (with Quat→Euler conversion)/selection/component add-remove/undo-redo, level save/reopen
and PIE play/pause/resume/stop were re-verified against the same real UE6 editor session. The editor was
restarted only at its own PID; the app's bridge handshake remained `Saved/9to1/editor-bridge.json`.
