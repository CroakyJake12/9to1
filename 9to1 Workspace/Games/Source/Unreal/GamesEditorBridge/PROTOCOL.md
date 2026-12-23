# 9to1 Games ↔ UE6 editor bridge — protocol 1

This is the first concrete editor-session protocol between 9to1 and the Unreal Engine 6 editor.
It is deliberately narrow and truthful: this version exposes Play/Pause/Resume/Stop and dirty-level
save through the real UE6 `ULevelEditorSubsystem`, and nothing else. It is not a viewport, selection,
transaction, Scene Graph, C# or packaging protocol yet.

## Discovery and authentication

- The plugin starts only inside the Unreal Editor process with `9to1GamesEditorBridge` enabled. It
  skips commandlets and logs a startup error instead of crashing when it cannot start.
- The server binds **127.0.0.1 only** on an ephemeral port (`0`). It never listens on a LAN address or
  a fixed service port.
- On startup it writes a per-launch token and port to
  `Saved/9to1/editor-bridge.json` with owner-only permissions (`0600`) through a temporary file and
  atomic replace. The token is 32 random bytes (64 hex characters) and is regenerated on every launch.
- A client reads the handshake file (bounded to 16 KiB, regular file only, no link) and opens one TCP
  connection to `127.0.0.1:<port>`. The file is not permission or capability evidence by itself.

```json
{"protocol":1,"port":37661,"token":"<64 hex>","pid":1137455,"engine":"Unreal Engine 6","engineVersion":"6.0.0","project":"MyGame","capabilities":["pause","play","resume","save","status","stop"]}
```

The first client line must be:

```json
{"type":"hello","protocol":1,"token":"<64 hex>","client":"9to1 Games"}
```

The server replies with `welcome`, or with an uncorrelated `error` and closes the connection:

```json
{"type":"welcome","protocol":1,"engine":"Unreal Engine 6","engineVersion":"6.0.0","pid":1137455,"project":"MyGame","capabilities":["pause","play","resume","save","status","stop"]}
```

A wrong token, wrong protocol, non-hello first message, malformed JSON or oversized frame is refused.
A wrong-token connection does not terminate a valid existing connection or the server.

## Framing

- UTF-8 JSON objects, one per LF-delimited line. CRLF is not sent by this implementation.
- Maximum encoded JSON is **1,048,576 bytes**; maximum nesting depth is **8**; duplicate keys and
  `NaN`/`Infinity` are rejected. Non-UTF-8 and non-object JSON are rejected.
- The server appends no protocol version to each command; protocol 1 is fixed by the handshake.

## Commands

After `welcome`, each request carries a positive integer `id` chosen by the client, a `command` name
from the server's `capabilities` list and a JSON-object `args`:

```json
{"id":1,"command":"status","args":{}}
```

The server sends exactly one correlated reply:

```json
{"id":1,"type":"result","ok":true,"result":{"engine":"Unreal Engine 6","engineVersion":"6.0.0","projectDir":"/…/MyGame/","contentDir":"/…/MyGame/Content/","isPlaying":false,"isPaused":false,"capabilities":["pause","play","resume","save","status","stop"],"sceneGraphAuthoring":false,"csharpHosting":false,"viewportEmbedding":false}}
```

or a correlated refusal:

```json
{"id":1,"type":"result","ok":false,"error":{"code":"unsupported_command","message":"The editor bridge does not implement 'selection' in this version."}}
```

A reply with a later id or an uncorrelated top-level error never becomes a success. A lost connection
or timeout is reported as a failure, not as Play or save success.

| Command | Editor operation in this version | Truthful result |
| --- | --- | --- |
| `status` | Reads the real editor version, project dirs, `is_in_play_in_editor()` and, only while playing, `is_play_session_paused()`. | Current observed state; no synthetic Play state. |
| `play` | Calls `ULevelEditorSubsystem::EditorRequestBeginPlay()`. | `{"requested":"play"}` — a request only; read `status` for the real state. |
| `stop` | Calls `ULevelEditorSubsystem::EditorRequestEndPlay()`. | `{"requested":"stop"}` — a request only. |
| `pause` | Calls `SetPlaySessionPaused(true)`. | `{"paused":true}`; a script error becomes `not_playing`. |
| `resume` | Calls `SetPlaySessionPaused(false)`. | `{"paused":false}`; a script error becomes `not_playing`. |
| `save` | Calls `SaveAllDirtyLevels()`. | `{"saved":true|false}` from the real call. |

The adapter does **not** expose viewport embedding, selection sync, undo/transactions, Scene Graph
entity/component authoring, C# component hosting, asset import, open project/scene or packaging.
Requests for those names are refused with `unsupported_command`; capability discovery does not advertise
them. Unknown adapter failures are reported as `editor_failed`, never as success.

## Editor-thread boundary

Socket worker threads never call the Unreal Python API directly. `EditorDispatch.submit` queues a
request and waits; `EditorDispatch.pump` runs from `unreal.register_slate_post_tick_callback` on the
editor game thread and executes the adapter there. If the game thread does not drain a request within
the timeout (default 8 s) the client gets `editor_busy`. The plugin never runs a second editor, a
second tick loop or a headless substitute for the Unreal editor.

## Contract verification (not engine verification)

`tools/games/ue6-bridge/acceptance.py` runs the real Python server and the real C# client
(`Ue6EditorBridgeClient`) against a fixture command handler. It verifies handshake file mode `0600`,
loopback bind, token refusal, correlated id handling and the command lifecycle. It does **not** prove
the Unreal adapter works; that needs the real UE6 editor build and the plugin enabled in a disposable
project.
