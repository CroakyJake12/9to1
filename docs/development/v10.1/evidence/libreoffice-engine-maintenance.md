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

## Executed checks (real runtime evidence)

All execution used the existing fixed snap engines on this host without changing host packages or creating a fork. Headers for build use were fetched read-only into `/tmp/opencode` from the matching LibreOffice tags/commits; the Present worker binary was built in `/tmp/opencode` and given the snap program directory through a temporary harness override (the repository worker/CMake remain unchanged).

- **Engine version gate** against local snap 26.8.3.1: **PASS** (build `a4fd6e86cd619179930a2f492a627308c395aa49`). Self-test rejects 26.2.6.3/26.8.1.0/24.2.7.2 and accepts 26.2.7.2/26.8.2.2/26.8.3.1/26.8.4.1.
- **Present visual regression on LibreOffice 26.8.3.1** (`visual_regression.py` against the built `cakeos-present-worker`):
  - `zoom_320x180=passed unique_rgba=399 overlay_green_lead=33.7 render_seconds=0.024`
  - `zoom_640x360=passed unique_rgba=695 overlay_green_lead=33.7 render_seconds=0.002`
  - `zoom_1280x720=passed unique_rgba=870 overlay_green_lead=33.5 render_seconds=0.006`
  - `zoom_1920x1080=passed unique_rgba=963 overlay_green_lead=33.5 render_seconds=0.013`
  - `pdf_export=passed bytes=15434`, `odp_roundtrip=passed bytes=17848`, `visual_regression=passed`.
- **Present visual regression on LibreOffice 26.8.2.2** (snap rev 386): all four zooms passed (0.032/0.002/0.006/0.013s), `pdf_export=passed bytes=15434`, `odp_roundtrip=passed bytes=17851`, `visual_regression=passed`.
- **Normalized fixture run (CI path)** through `soffice --headless --convert-to odp` (Impress filter) on 26.8.3.1: all four zooms passed (0.046/0.003/0.006/0.014s), PDF export 15,434 bytes, ODP round-trip 18,316 bytes, `visual_regression=passed`.
- **Write ABI** (`test-abi.py` against Linux `.so` compiled from `Write/Native/9to1_write_lok.cxx` with pinned `d3fca73f` headers): **PASS: 9 native ABI assertions**.
- **Write Writer render/edit/save/reopen probe** (`lok_probe.cxx` on 26.8.3.1): **PASS**, build id `a4fd6e86...`, `512x512x4` tile = 1,048,576 bytes, edit marker persisted in round-trip ODT (9,210 bytes).
- **Data live Calc regression** (`test_workers.test_calc()` on snap 26.8.3.1 via snap `pyuno`/UNO): **Calc worker integration checks passed**.
- **Write engine configuration tests**: **4 passed, 0 failed**.
- **Packaging**: `verify-admission.py` passed; `verify-debs.sh` passed via retired source-carrier admission gate.
- Fixture generation and `py_compile`: **passed**.

## Remaining boundaries

- The reproduced **unfixed 26.2.6.3** engine was not available locally (no unfixed snap remains), so causal attribution of the original symptom is still **not proven**; only fixed 26.8.2.2 and 26.8.3.1 multi-zoom runs are recorded.
- GitHub Actions itself was not dispatched (no push/deploy permitted); the workflow steps are the reproducible CI path on a fixed engine runner.
