# 9to1 Games Editor Bridge — UE6 plugin

**Status: source written, not loaded, compiled or executed in any Unreal Engine 6 editor.** No UE6
editor binary exists on this machine (see `docs/development/v10.1/games/UE6-ENGINE-QUALIFICATION.md`).
This plugin is the P1 seam that can be compiled/loaded once a UE6 editor build is available. Do not
claim UE6 editor, Play, selection, transaction, Scene Graph or C# integration from this source alone.

## What it is

A content-only Unreal Editor plugin (`GamesEditorBridge.uplugin`) that uses the engine's
`PythonScriptPlugin` and `EditorScriptingUtilities`. `Content/Python/init_unreal.py` starts a local
authenticated JSON-lines server (`ninetoone_ue6_bridge/server.py`) and marshals commands onto the
editor game thread through `register_slate_post_tick_callback`. The real editor adapter
(`editor_adapter.py`) calls the UE6 `ULevelEditorSubsystem` methods:

- `status` — real engine version, project/content directories and PIE/pause state;
- `play` — `editor_request_begin_play()`;
- `stop` — `editor_request_end_play()`;
- `pause` / `resume` — `set_play_session_paused(...)`;
- `save` — `save_all_dirty_levels()`.

The protocol is in `PROTOCOL.md`. The 9to1 C# client is
`9to1 Workspace/shared/src/Haven.Infrastructure/Games/Unreal/Ue6EditorBridgeClient.cs`.

## Not implemented in this version

- Embedding the real `SLevelViewport` in a CUI/9UI surface (no viewport handle, no native surface host).
- Editor selection (`UTypedElementSelectionSet`) and Inspector projection.
- Engine transactions/undo (`FScopedTransaction`, `GEditor->Trans`).
- Scene Graph entity/component authoring through the UE6 editor.
- A C# gameplay host on UE6 and Verse transactional interop (TIB-01..06 remain fail-closed).
- Project/scene opening, asset import into the editor, or packaging.
- Any Windows, macOS or ARM64 qualification.

`status` reports `sceneGraphAuthoring`, `csharpHosting` and `viewportEmbedding` as `false`, and the
server refuses any command outside its advertised capability list. Nothing here is a fake success.

## Enabling it in a disposable UE6 project (once an editor exists)

1. Copy this folder to `<DisposableProject>/Plugins/GamesEditorBridge` (as a real directory; keep
   `Content/Python` intact).
2. In the disposable project's `.uproject` enable `GamesEditorBridge` (and its plugin dependencies are
   already listed in the `.uplugin`):

   ```json
   "Plugins": [
     { "Name": "GamesEditorBridge", "Enabled": true }
   ]
   ```

   A dedicated editor build, not the shared installation, is required. Do not add the plugin to Toy
   Store Troubles or another unrelated project.
3. Launch the UE6 editor normally on the disposable project. The bridge writes
   `<DisposableProject>/Saved/9to1/editor-bridge.json` with mode `0600` and logs
   `9to1 editor bridge: listening on 127.0.0.1:<port>`.
4. From the 9to1 checkout:

   ```bash
   export DOTNET_ROOT=$HOME/.dotnet10 PATH=$HOME/.dotnet10:$PATH
   dotnet tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll \
     bridge "<DisposableProject>/Saved/9to1/editor-bridge.json" status
   ```

   Then `play`, `status` (observe the real state change), `pause`, `resume`, `save`, `stop` and
   `status` again. The request commands return at once; status is the observed engine state.

5. If a call fails, read the structured error (`authentication_failed`, `connection_failed`,
   `unsupported_command`, `editor_busy`, `editor_failed` or `not_playing`). Do not treat any refusal as
   a successful editor action.

## Verification performed

- Python syntax: `python3 -m py_compile` on `init_unreal.py` and all package modules — passed.
- Plugin descriptor JSON parses; friendly name `9to1 Games Editor Bridge`.
- Protocol contract: `tools/games/ue6-bridge/acceptance.py` starts the real Python server and drives the
  real C# client on a disposable handshake file. It passes (see
  `docs/development/v10.1/games/evidence/ue6-bridge-protocol-acceptance.txt`).

**Not performed:** loading the plugin in UE6, any editor call or any UE6 Play/Stop. The adapter's
method names come from the pinned UE6 source headers (`LevelEditorSubsystem.h`), not from a running
editor.
