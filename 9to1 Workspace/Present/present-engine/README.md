# Impress engine integration for Present

Present’s document and UI remain under 9to1 ownership. The engine worker provides bounded LibreOffice Impress operations, including the documented slide API and typed worker events. Keep worker protocol identity separate from a native slide or document ID.

Verify the worker and its libraries on the actual target platform. Check opening, edit application, output, errors, handle cleanup and retry behavior. Run the native editor route separately to show that its selection and document state survive the engine interaction.

The following protocol and build details identify the supported foundation. Their historical execution evidence stays limited to the recorded baseline.

## Semantic slide API

HUI and generative UI code should use CakeOS operations, not LibreOffice command strings. The current semantic layer exposes:

- `addSlideAfter(slideIndex)`;
- `duplicateSlide(slideIndex)`;
- `deleteSlide(slideIndex)`;
- `undo()`;
- `redo()`.

The legacy/donor Present model contains a broader semantic vocabulary for title, text, image, shape, media, notes, and element removal. Those operations should only be added here once each one has a stable LibreOffice object-selection/identity strategy and an end-to-end runtime test.

## Worker protocol v1

`cakeos-present-worker` communicates over stdin/stdout. Each frame is:

```text
uint32 little-endian JSON byte length
uint32 little-endian binary payload byte length
UTF-8 JSON metadata
optional binary payload
```

Limits:

- JSON metadata: 1 MiB maximum;
- binary payload: 64 MiB maximum;
- render width/height: 1..4096 pixels;
- render pixel budget: 16 Mi pixels;
- request-side binary payloads: not supported in v1.

Every request carries an `id` and `op`. Responses repeat the request `id`, include `ok`, and include `protocolVersion`. Render responses carry raw RGBA or BGRA bytes after the metadata frame.

Current protocol operations:

- `hello`
- `open`
- `close`
- `listSlides`
- `slideExtent`
- `renderSlide`
- `addSlideAfter`
- `duplicateSlide`
- `deleteSlide`
- `undo`
- `redo`
- `saveAs`
- `quit`

There is intentionally no arbitrary UNO-command operation in the HUI protocol.

## Typed worker events

Protocol v1 exposes only this CakeOS-owned event vocabulary:

- `canvasInvalidated`
- `documentChanged`
- `slideChanged`
- `editingContextChanged`
- `engineError`

Semantic mutations always emit `documentChanged` plus a conservative full-slide `canvasInvalidated` event. Selected LibreOffice callbacks are additionally translated into typed events, including rectangle tile invalidations where available. Raw LibreOffice callback IDs, theme payloads, command-state strings, and UNO result payloads are not exposed.

The event queue is bounded to 256 entries. If upstream event volume exceeds the bound, the worker drops excess detail and emits a full repaint invalidation rather than allowing unbounded memory growth.

Responses and events share the framed stdout stream, so clients must demultiplex frames by request `id` versus `event`.

## Linux dependencies

Runtime:

- `libreoffice-impress-nogui` and its Draw/core/UNO dependencies.

Build/test:

- `libreofficekit-dev`;
- `nlohmann-json3-dev` for the worker's protocol JSON handling;
- CMake and a C++20 compiler.

No GTK embedding is used.

## Build

```sh
cmake -S apps/present-engine -B build/present-engine -DCMAKE_BUILD_TYPE=Release
cmake --build build/present-engine --parallel
ctest --test-dir build/present-engine --output-on-failure
```

The CI build enables `-Wall -Wextra -Wpedantic -Werror` for the engine, worker, and smoke-test executables.

## Version strategy

Present rendering requires a maintained LibreOffice release containing the upstream
tdf#168910 fix ("drawinglayer: Disable CairoSDPR by default", gerrit change 212059):
**26.2.7.2 or newer on the 26.2 branch**, or **26.8.2.2 or newer on the 26.8 branch**.
The earlier 26.2.6.3 reproduction and older packages are not accepted for Present
rendering, preview/export or adjacent engine regression tests; use a compatible
maintained upstream release rather than a local fork.

```sh
python3 "9to1 Workspace/Present/present-engine/tests/check_libreoffice_engine.py" \
  --program-dir /usr/lib/libreoffice/program \
  --soffice /usr/lib/libreoffice/program/soffice --json /tmp/present-engine-version.json
python3 "9to1 Workspace/Present/present-engine/tests/make_visual_regression_fixture.py" /tmp/cakeos-present-visual-source.odp
python3 "9to1 Workspace/Present/present-engine/tests/visual_regression.py" \
  build/present-engine/cakeos-present-worker /tmp/cakeos-present-normalized/cakeos-present-visual-source.odp /tmp/present-visual
```

`visual_regression.py` renders the gradient/transparent/clipped fixture at
320x180, 640x360, 1280x720 and 1920x1080, verifies pixel regions and render
timings, and checks PDF and ODP export persistence. CI runs the engine version
gate before the runtime proofs; the compile-compatibility job remains header/ABI only.

Tiled LibreOfficeKit APIs require `LOK_USE_UNSTABLE_API`. That dependency stops at the worker/engine boundary; HUI must never consume the LOK ABI directly. Newer slideshow-layer APIs should likewise be added behind this boundary and version-gated rather than raising HUI's dependency on LibreOffice internals.

The next UI-facing integration should consume the worker protocol, not instantiate `PresentEngine` inside HUI.

[Public interface](include) · [Engine checks](tests) · [Present host](../README.md)
