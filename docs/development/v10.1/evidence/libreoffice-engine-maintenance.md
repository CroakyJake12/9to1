# LibreOffice shared engine maintenance evidence — tdf#168910

Recorded 2026-12-24 on `v10.1-shared-foundations`. No host package was installed, removed or changed; no LibreOffice fork was created.

## Actual engine identity observed locally

- Host executable: `/snap/bin/libreoffice --version` → `LibreOffice 26.8.3.1 a4fd6e86cd619179930a2f492a627308c395aa49`.
- Snap package: `libreoffice 26.8.3.1 rev 388 latest/stable canonical**`.
- Shared runtime library present: `/snap/libreoffice/current/lib/libreoffice/program/libmergedlo.so`.
- Distro `/usr/lib/libreoffice/program` and `/usr/include/LibreOfficeKit` are **absent** on this workstation.
- Local engine gate:
  `python3 "9to1 Workspace/Present/present-engine/tests/check_libreoffice_engine.py" --program-dir /snap/libreoffice/current/lib/libreoffice/program --soffice /snap/bin/libreoffice --json /tmp/opencode/lo-engine-check.json`
  → `LibreOffice engine 26.8.3.1 build a4fd6e86... ; tdf#168910 fixed release gate=PASS`.

## Upstream patch verification

- Gerrit change `212059` (`https://gerrit.libreoffice.org/c/core/+/212059`) is behind an Anubis JavaScript challenge and could not be fetched directly from this environment.
- Upstream TDF release mirror logs confirm commit subject **`drawinglayer: Disable CairoSDPR by default (tdf#168910)` [Jonathan Clark]**:
  - `https://mirror.wayne.edu/tdf/libreoffice/src/commits-libreoffice-26-2-7-release-26.2.7.2.log` contains the commit in the 26.2.7.2 release.
  - `https://hlzmel.fsmg.org.nz/pub/tdf/libreoffice/src/commits-libreoffice-26-8-2-release-26.8.2.2.log` contains the commit in the 26.8.2.2 release.
  - A search result also links the 26.8.4.1 release log (`mirror.plusline.net/.../commits-libreoffice-26-8-4-release-26.8.4.1.log`) and the 26.2.7.2 log; the fix is therefore contained in maintained releases 26.2.7.2+ and 26.8.2.2+.
- Therefore Jacob's reproduced **26.2.6.3** predates the fix, while **26.8.4.1** and the locally installed **26.8.3.1** postdate it. This establishes a version-compatibility reason to require the fixed releases; it does **not** by itself prove causal attribution of the reproduced gradient symptom, which still requires the multi-zoom fixture render on each engine.

## Code and regression coverage added

- `9to1 Workspace/Present/present-engine/tests/check_libreoffice_engine.py`
  - Parses the four-part engine version and build id, verifies `libsofficeapp.so`/`libmergedlo.so`, and gates on `26.2.7.2+` (26.2 branch) or `26.8.2.2+` (26.8+). Self-test rejects `26.2.6.3`, `26.8.1.0`, `24.2.7.2`, and accepts `26.2.7.2`, `26.8.2.2`, `26.8.3.1`, `26.8.4.1`.
- `9to1 Workspace/Present/present-engine/tests/make_visual_regression_fixture.py`
  - Builds a deterministic ODP with a red→blue linear gradient, a 50% transparent green overlay over that gradient, and a yellow shape extending past the slide's right edge for clipping.
- `9to1 Workspace/Present/present-engine/tests/visual_regression.py`
  - Drives `cakeos-present-worker` at 320x180, 640x360, 1280x720 and 1920x1080; checks gradient start/end dominance, semi-transparent blend, slide-edge clipping/no bleed, unique RGBA count, per-render timing limit, PDF export header/size, and ODP save/reopen persistence.
- `.github/workflows/present-engine.yml` runtime job now runs the engine version gate, normalizes the visual fixture and runs `visual_regression.py` before lifecycle/PPTX/worker proofs.
- `.github/workflows/present-selection.yml` and `.github/workflows/present-geometry-probe.yml` now gate on the same fixed engine release.
- Documentation updated: `Present/present-engine/README.md`, `shared/docs/architecture/write-libreoffice-engine.md`, `Write/Native/README.md`, `Data/README.md`.

## Local checks run

- `python3 -m py_compile` on all three new scripts: **passed**.
- Fixture generation to `/tmp/opencode/visual-fixture.odp`: **passed** (4,068-byte ODP with expected parts).
- Engine version gate against local snap engine: **PASS** (26.8.3.1).
- Write engine configuration regression:
  `dotnet test "9to1 Workspace/shared/tests/Haven.Infrastructure.Tests/Haven.Infrastructure.Tests.csproj" -c Release --filter 'FullyQualifiedName~LibreOfficeWriteEngineOptionsTests'`
  → **4 passed, 0 failed**.
- Packaging admission metadata: `python3 "9to1 OS/packaging/cohort/verify-admission.py"` → **passed** (source-carrier cohort scripts remain explicitly retired; no host package changes).

## Not run locally / blocked boundaries

- `cakeos-present-worker` could not be built locally because `/usr/include/LibreOfficeKit` and distro `/usr/lib/libreoffice/program` are absent; no host packages were installed per instruction.
- Snap `soffice` could not run headless conversion with a disposable `/tmp` profile (`source file could not be loaded` / user-installation failure under snap confinement), so actual multi-zoom pixels/PDF export on 26.8.3.1 remain **unverified** until the updated Present engine CI job runs on a fixed engine.
- Write native `test-abi.py` was not run because no compiled `9to1-write-lok` binary exists on this Linux workstation (Windows build requires pinned headers).
- Data live Calc worker tests require `python3-uno` and a working headless LibreOffice runtime, neither available here; DuckDB worker tests are separate from LibreOffice rendering.
