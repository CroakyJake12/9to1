# UE6 dedicated build and GPU render host — handoff

**Recorded:** 2026-12-23  
**Owner:** Principal Games & Unreal Engine Engineer (`games-unreal`)  
**Coordination:** request `R-0027` (Compute Infrastructure Lead `gemini-compute`; Platform
Engineering Lead `platform-engineering`; QA `qa-engineering` copied)  
**Engine checkout under test:** `/home/jacob/Documents/GitHub/9to1-games-unreal`, branch
`9to1/games-ue6`, HEAD `8c550612d0b46732436a612bab768486ff220838`  
**Status:** the UE6 tree is source-only. **No UE6 Setup.sh, UBT build, editor launch or Play has been
run in this VM.** This document is the precise handoff needed to delegate P0 (build a real UE6 editor)
and the first real-editor verification to an authorised dedicated physical host or remote build/run
worker. It is not UE6 acceptance.

## 1. Why the build cannot start in this VM

Measured read-only on 2026-12-23 (commands and outputs reproducible with
`tools/games/ue6/preflight.py`):

| Prerequisite | Measured value this VM | Dedicated-host minimum |
| --- | --- | --- |
| OS / kernel | Ubuntu 24.04.5 LTS, kernel 7.0.0-44-generic, x86_64 | Linux x86_64 (Ubuntu 24.04 baseline) |
| CPU | 12 logical CPUs (i9-14900K, 1 thread/core) | 8 cores minimum; 12–16 recommended |
| RAM | **31.3 GiB total, 18.8–22.4 GiB available** | **64 GiB total minimum, 128 GiB recommended; ≥48 GiB available at start** |
| Swap | **4.0 GiB total, 3.8 GiB used (96%)** | **32 GiB minimum, 64 GiB recommended; largely free at start** |
| Disk at engine root | 311.9 GiB free on `/dev/sda2` (3.3 TiB used of 3.6 TiB, 92% used) | 300 GiB free minimum; **500 GiB recommended** |
| GPU / driver | VMware SVGA II (`0x15ad:0x0405`), `/dev/dri/renderD128`; `nvidia-smi` cannot communicate with driver; no `vulkaninfo` | **Physical GPU with working driver + Vulkan**, non-VMware; real renderer/PIE acceptance |
| Build tools | `git`, `curl`, `make`; system `dotnet` 8.0.134; no system `clang`; UE bundled SDK/toolchain absent | Setup.sh pre-provisioned (build-essential + network) |
| Other load | Shared host with other workers active (load average ~3.9–6.0) | Dedicated; no other builds/instances |

`python3 tools/games/ue6/preflight.py --stage host` currently reports:

```text
CHECK PASS os.linux-x64: Ubuntu 24.04.5 LTS (x86_64)
CHECK PASS cpu.cores: 12 logical CPUs (minimum 8)
CHECK FAIL ram.total: 31.3 GiB total, 21.6 GiB available (minimum 64 GiB total)
CHECK FAIL ram.available: 21.6 GiB available (minimum 48 GiB)
CHECK FAIL swap.total: 4.0 GiB total, 3.8 GiB used (minimum 32 GiB)
CHECK WARN swap.usage: 96% of swap used; a dedicated host should start with swap largely free
CHECK PASS disk.free: 311.9 GiB free ... (minimum 300 GiB free ...)
CHECK PASS tool.git / tool.curl / tool.make
CHECK PASS gpu.render-node: /dev/dri/renderD128
CHECK FAIL gpu.hardware: GPU vendors ['0x15ad']; a physical GPU with working drivers is required for renderer/PIE acceptance
CHECK WARN gpu.vulkan-tools: vulkaninfo missing; 9 Vulkan ICD manifest(s)
CHECK PASS engine.dir / engine.revision: 8c550612d0b46732436a612bab768486ff220838
CHECK WARN engine.clean: modified: M Engine/Source/ThirdParty/jemalloc/build/build.sh
CHECK PASS engine.tracked-files: 252273 tracked files (full UE6 source tree)
CHECK PASS engine.version: 6.0.0 (UE6)
PREFLIGHT=FAIL stage=host failed=4 warnings=3
```

The four failing checks are host resources/GPU, not the source revision. The disk figure now passes
the 300 GiB nominal check, but the shared host has exhausted swap (3.8/4 GiB), has half the minimum
RAM, runs other workers, and has no hardware GPU for renderer/PIE verification. Starting Setup.sh or
UBT here would risk other workers' sessions and cannot establish real rendering. **No Setup.sh, UBT,
GitDependencies download or editor launch was started.**

## 2. Engine tree and artefact condition (fresh measurement)

| Item | Observed |
| --- | --- |
| Checkout | `/home/jacob/Documents/GitHub/9to1-games-unreal` (4.4 GiB on disk) |
| Git | branch `9to1/games-ue6`; HEAD `8c550612d0b46732436a612bab768486ff220838`; remote `upstream https://github.com/UnrealEngine/UnrealEngine.git` (`blob:none` partial clone) |
| Dirty state | one pre-existing modification, `Engine/Source/ThirdParty/jemalloc/build/build.sh` (CRLF warning; **untouched by this pass**; do not carry it into a dedicated checkout) |
| Source | 252,273 tracked files; `Engine/Build/Build.version` = 6.0.0, BranchName `UE6`; `Engine/Source` 2.2 GiB |
| `Engine/Binaries/Linux` | only `EpicClang`, `UnrealBuildAccelerator`, `WhyInclude`; **no `UnrealEditor`**; `Engine/Binaries` 424 MiB |
| Build outputs | `Engine/Build/OneTimeSetupPerformed` **absent**; `Engine/Build/InstalledBuild.txt` absent; `Engine/Intermediate` and `Engine/Saved` absent; `Engine/Build/BatchFiles/Linux/` has `Build.sh`, `Setup.sh`, `GenerateProjectFiles.sh`, `SetupToolchain.sh`, `SetupEnvironment.sh`, `BuildThirdParty.sh` |
| Toolchain | `Engine/Config/Linux/Linux_SDK.json` `MainVersion = v27_clang-23.1.5-rockylinux8`; `Engine/Extras/ThirdPartyNotUE/SDKs/HostLinux/Linux_x64` **absent**; bundled `Engine/Binaries/Linux/EpicClang/23` exists as bootstrap only |
| Dotnet/UBT | no `Engine/Binaries/ThirdParty/DotNet*`; no `Engine/Binaries/DotNET/UnrealBuildTool`; system `dotnet` 8.0.134 present |
| Dependency manifest | `Engine/Build/Commit.gitdeps.xml` 36.3 MB; 131,600 `<File>` entries, 86,952 `<Blob>` entries, 12,349 `<Pack>` entries |

### 2.1 Dependency footprint correction (measured, replaces the earlier 219.98 GB figure)

The earlier qualification summed every `Size="…"` attribute in `Commit.gitdeps.xml`, which matched
both `<Blob Size>` and `<Pack Size>` and also `<Pack CompressedSize>` (the regex suffix `Size`
matches `CompressedSize`). That double counted the manifest and reported 219.98 GB. Re-measured by
row type on 2026-12-23:

| List | Meaning | Measured |
| --- | --- | --- |
| 86,952 `<Blob Size>` rows | extracted dependency files on disk | **91,330,612,967 bytes = 91.33 GB (85.05 GiB)** |
| 12,349 `<Pack Size>` rows | uncompressed pack archives | 94,346,661,133 bytes = 94.35 GB |
| 12,349 `<Pack CompressedSize>` rows | download size of packs | 34,304,899,956 bytes = **34.30 GB** |
| Blobs + compressed pack cache | peak disk while Setup.sh holds both | **125.63 GB (117.0 GiB)** |

The 131,600 `<File>` entries (131,601 `GitDependencies --dry-run` lines including the summary) remain
correct. Reproduce:

```bash
python3 - <<'PY'
import re
data = open('/home/jacob/Documents/GitHub/9to1-games-unreal/Engine/Build/Commit.gitdeps.xml','rb').read()
blob = sum(int(x) for x in re.findall(rb'<Blob\b[^>]*?\bSize="(\d+)"', data))
packs = re.findall(rb'<Pack\b[^>]*?>', data)
pack = sum(int(re.search(rb'\bSize="(\d+)"', r).group(1)) for r in packs)
comp = sum(int(re.search(rb'\bCompressedSize="(\d+)"', r).group(1)) for r in packs)
print('blobs', blob, 'pack_uncompressed', pack, 'pack_download', comp, 'peak', blob + comp)
PY
```

Disk still needs generous headroom for UBT build outputs/intermediates (not measured because no
build was run); 300 GiB free is the minimum and 500 GiB is recommended on a dedicated filesystem.

## 3. Delegation and remote verification findings

- **No physical-host or remote-build interface exists in this worktree or environment.** No host
  credentials, SSH configuration, CI runner, remote execution service or build-farm endpoint for UE6
  was found in the Games worktree, the 9to1 checkout or the coordination register. No attempt was
  made to obtain host access, bypass VM isolation, read credentials or contact an external service;
  git remote configuration was only inspected read-only.
- **Authorised route is the coordination register.** Compute Infrastructure Lead `gemini-compute`
  (Gemini 4 Neon; Thunder/Basalt/Dulche, GPU drivers and compute infrastructure) exclusively owns
  compute infrastructure; platform/product workers consume documented interfaces and submit compute
  requests rather than configuring compute directly. Platform Engineering Lead
  `platform-engineering` (alias `deepseek`) owns Unreal/Games foundations and platform coordination;
  QA is `qa-engineering`.
- **Filed request:** `R-0027` — *Authorised dedicated UE6 build and GPU render host for 9to1 Games
  P0/P1* — asks Compute/Foundations to nominate or provision an authorised dedicated physical Linux
  host (or a remote build/run worker) meeting §4, to confirm authorised Epic UnrealEngine source/CDN
  access, and to return the §8 receipt. Notifications were sent to `gemini-compute`,
  `platform-engineering` and `qa-engineering`. No host access has been granted or attempted.
- **If a remote worker is provided instead of a local physical host**, it must run the same §5–§8
  procedure on that host and keep the built engine there; PIE/renderer verification must execute
  against its physical GPU/display, with evidence (log excerpt + screenshot) returned. Transferring
  the 100+ GiB built engine back into this VM is neither required nor recommended. If the remote
  runner is headless and has no hardware Vulkan GPU, it can complete P0 build + headless launch
  smoke, but renderer/PIE acceptance remains unverified until a GPU-backed session is available.

## 4. Required dedicated host specification

| Resource | Minimum | Recommended | Why |
| --- | --- | --- | --- |
| OS | Linux x86_64 (Ubuntu 24.04 baseline) | Ubuntu 24.04 LTS dedicated | `Setup.sh` / `Build.sh` Linux path; API parity with this qualification |
| CPU | 8 physical/logical cores | 12–16+ cores | UBT compile time; `-MaxParallelActions=8` memory guard |
| RAM | 64 GiB total, ≥48 GiB available | 128 GiB | UE6 editor build link/compile steps; prevents swap thrash |
| Swap | 32 GiB, largely free | 64 GiB | Safety net under build peaks |
| Disk | 300 GiB free at engine path | 500 GiB free on a dedicated filesystem | 125.6 GB gitdeps peak (blobs + compressed cache) + UBT intermediates/outputs/headroom |
| GPU | **Physical GPU with working driver + Vulkan**, not VMware/virtio software only; ≥8 GiB VRAM | NVIDIA/AMD ≥16 GiB VRAM, working `nvidia-smi`/`vulkaninfo`, healthy display | Actual UE6 viewport renderer and PIE behaviour (real engine renderer requirement) |
| Display | X11 or Wayland display for editor window | Physical display or GPU-backed X/Wayland at 1280×720+ | Editor launch screenshot and Play/Stop observation |
| Tools | `git`, `curl`, `make`, `build-essential`; `vulkaninfo` for qualification; screenshot tool (`import`/`xwd`/`gnome-screenshot`) | Xvfb/xdotool only if GPU-backed or for input automation | Setup/UBT and evidence capture |
| Network | Authorised access to Epic UnrealEngine GitHub remote and `cdn.unrealengine.com` (toolchain + GitDependencies) | Pre-warmed mirror/cache with same manifest | Source checkout, 34.30 GB compressed dependencies, Linux SDK toolchain |
| Access | Owner-authorised Epic account/credentials already available on host; dedicated worker | No credentials copied into repo, logs or receipts | License/EULA and supply-chain safety |

Do not use Toy Store Troubles, the owner's UE 5.8 fork (`/home/jacob/UnrealCSharp`), UEFN/Fortnite
projects or another worker's install as the UE6 engine; UE 5.8 and UE6 are not interchangeable.

## 5. Exact host procedure

Copy the read-only preflight script from this worktree to the host, or run it from a shared secure
checkout: `tools/games/ue6/preflight.py` (Python 3 standard library only; it never downloads,
installs, builds or edits).

### 5.1 Checkout at the pinned revision

```bash
export NINE_TO_ONE_UE6_ROOT=/srv/9to1/9to1-games-unreal
# Authorised host credentials for the UnrealEngine GitHub repo must already be configured.
git clone https://github.com/UnrealEngine/UnrealEngine.git "$NINE_TO_ONE_UE6_ROOT"
cd "$NINE_TO_ONE_UE6_ROOT"
git checkout 8c550612d0b46732436a612bab768486ff220838
test "$(git rev-parse HEAD)" = "8c550612d0b46732436a612bab768486ff220838"
cat Engine/Build/Build.version     # expect 6.0.0 / BranchName UE6
git ls-files | wc -l              # expect 252273
git status --short                # expect clean; do not carry the VM jemalloc CRLF diff
```

A full clone may take time; a `--filter=blob:none` partial clone like the VM checkout is equivalent
if HEAD, `Build.version` and tracked-file count match.

### 5.2 Preflight (before any download/build)

```bash
python3 /path/to/preflight.py --engine "$NINE_TO_ONE_UE6_ROOT" --stage host --json \
  > /tmp/ue6-preflight-host.json
python3 /path/to/preflight.py --engine "$NINE_TO_ONE_UE6_ROOT" --stage host
```

Expected on a qualifying host: exit 0 and `PREFLIGHT=PASS stage=host failed=0` (warnings allowed
only for `swap.usage` at low use or `engine.clean` if a documented local modification exists; a
modified tree should be clean for the canonical build). **If any `CHECK FAIL` remains (RAM, swap,
disk, physical GPU), stop and return the JSON; do not start Setup.sh.**

### 5.3 Dependency and toolchain setup (dedicated host, after PASS)

```bash
cd "$NINE_TO_ONE_UE6_ROOT"
./Setup.sh --force 2>&1 | tee /tmp/ue6-setup.log
```

`Setup.sh` runs GitDependencies (131,600 files, 34.30 GB compressed packs / 91.33 GB extracted blobs
into the checkout, cache under `.git/ue-gitdeps`), installs the bundled toolchain
`v27_clang-23.1.5-rockylinux8` from `cdn.unrealengine.com` via `SetupToolchain.sh`, runs
`BuildThirdParty.sh`, prints `Setup successful.` and creates `Engine/Build/OneTimeSetupPerformed`.
If `build-essential` is missing on Ubuntu it may invoke `sudo apt-get install -y build-essential`;
pre-provision it on the dedicated host or ensure the worker has authorised sudo. This is a long
download/build step; run it in a durable session and keep the log.

```bash
python3 /path/to/preflight.py --engine "$NINE_TO_ONE_UE6_ROOT" --stage build-ready
# expect PREFLIGHT=PASS stage=build-ready
test -f Engine/Build/OneTimeSetupPerformed
test -d Engine/Extras/ThirdPartyNotUE/SDKs/HostLinux/Linux_x64/v27_clang-23.1.5-rockylinux8
```

### 5.4 Build the UE6 editor with UBT (memory-guarded)

```bash
cd "$NINE_TO_ONE_UE6_ROOT"
Engine/Build/BatchFiles/Linux/Build.sh UnrealEditor Linux Development \
  -WaitMutex -NoHotReload -MaxParallelActions=8 2>&1 | tee /tmp/ue6-editor-build.log
Engine/Build/BatchFiles/Linux/Build.sh ShaderCompileWorker Linux Development \
  -WaitMutex -MaxParallelActions=8 2>&1 | tee /tmp/ue6-scw-build.log
```

`Build.sh` updates/builds UnrealBuildTool and runs `UnrealBuildTool.dll`. `-MaxParallelActions=8` and
`-NoHotReload` are recognised UBT options in the pinned source
(`BuildConfiguration.cs` / `TargetDescriptor.cs`). If the host shows memory pressure, stop safely and
rerun with `-MaxParallelActions=4` after adding headroom; do not run parallel heavy builds alongside
other workers. Do not edit engine source to force a build; capture the first errors and report them
back with the logs.

Expected artefacts:

```bash
test -x Engine/Binaries/Linux/UnrealEditor
test -x Engine/Binaries/Linux/ShaderCompileWorker
sha256sum Engine/Binaries/Linux/UnrealEditor Engine/Binaries/Linux/ShaderCompileWorker
./Engine/Binaries/Linux/UnrealEditor -version 2>&1 | tee /tmp/ue6-editor-version.txt
python3 /path/to/preflight.py --engine "$NINE_TO_ONE_UE6_ROOT" --stage runtime-ready
# expect PREFLIGHT=PASS stage=runtime-ready
```

### 5.5 P0 launch on a disposable empty project (real editor, real GPU)

Only on a host with hardware GPU/Vulkan and an authorised display:

```bash
mkdir -p /tmp/ue6-empty
cat > /tmp/ue6-empty/Empty.uproject <<'JSON'
{"FileVersion":3,"EngineAssociation":"","Category":"","Description":"Disposable empty UE6 launch check","Modules":[]}
JSON
nvidia-smi 2>&1 | tee /tmp/ue6-nvidia-smi.txt || true
vulkaninfo --summary 2>&1 | tee /tmp/ue6-vulkan-summary.txt || true
cd "$NINE_TO_ONE_UE6_ROOT"
DISPLAY=:0 ./Engine/Binaries/Linux/UnrealEditor /tmp/ue6-empty/Empty.uproject \
  -windowed -resx=1280 -resy=720 -log > /tmp/ue6-empty-editor.log 2>&1 &
echo $! > /tmp/ue6-empty-editor.pid
```

Expected within a few minutes: the process is alive; `/tmp/ue6-empty-editor.log` contains engine
version `6.0.0` and a `LogRHI` line naming the hardware Vulkan device (record the exact lines); the
editor window opens on the disposable empty project (capture a screenshot to
`ue6-empty-editor-host.png`); no fatal error. Close the editor normally and record exit. If the log
shows llvmpipe/software Vulkan or the VMware adapter instead of the physical GPU, record P0 launch
smoke as software-only and **do not** mark renderer/PIE acceptance passed.

### 5.6 P1 real editor-bridge check (once P0 passes)

The source plugin already exists in this worktree:
`9to1 Workspace/Games/Source/Unreal/GamesEditorBridge` (content-only Python plugin; see its
`README.md` and `PROTOCOL.md`; contract-verified only, never loaded in UE6).

```bash
PROJ=/tmp/ue6-bridge-project
mkdir -p "$PROJ/Plugins"
# copy the GamesEditorBridge folder as a real directory (not a symlink) into "$PROJ/Plugins/GamesEditorBridge"
cat > "$PROJ/Bridge.uproject" <<'JSON'
{"FileVersion":3,"EngineAssociation":"","Category":"","Description":"Disposable UE6 bridge check","Plugins":[{"Name":"GamesEditorBridge","Enabled":true}]}
JSON
cd "$NINE_TO_ONE_UE6_ROOT"
DISPLAY=:0 ./Engine/Binaries/Linux/UnrealEditor "$PROJ/Bridge.uproject" \
  -windowed -resx=1280 -resy=720 -log > /tmp/ue6-bridge-editor.log 2>&1 &
echo $! > /tmp/ue6-bridge-editor.pid
# Expect: Saved/9to1/editor-bridge.json (mode 0600) and log "9to1 editor bridge: listening on 127.0.0.1:<port>"
stat -c '%a %n' "$PROJ/Saved/9to1/editor-bridge.json"
BRIDGE="$WT/tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll"
dotnet "$BRIDGE" bridge "$PROJ/Saved/9to1/editor-bridge.json" status
dotnet "$BRIDGE" bridge "$PROJ/Saved/9to1/editor-bridge.json" play
sleep 3
dotnet "$BRIDGE" bridge "$PROJ/Saved/9to1/editor-bridge.json" status
dotnet "$BRIDGE" bridge "$PROJ/Saved/9to1/editor-bridge.json" pause   # optional if supported
dotnet "$BRIDGE" bridge "$PROJ/Saved/9to1/editor-bridge.json" resume  # optional if supported
dotnet "$BRIDGE" bridge "$PROJ/Saved/9to1/editor-bridge.json" save
dotnet "$BRIDGE" bridge "$PROJ/Saved/9to1/editor-bridge.json" stop
sleep 3
dotnet "$BRIDGE" bridge "$PROJ/Saved/9to1/editor-bridge.json" status
```

Expected: `welcome engine=Unreal Engine 6 version=6.0.0 ... capabilities=pause,play,resume,save,status,stop`
from the real editor; `status` JSON `isPlaying=false` then `true` after `play`, `false` after `stop`;
`sceneGraphAuthoring:false`, `csharpHosting:false`, `viewportEmbedding:false`; errors are reported as
structured codes, never as success. Record every command output; redact the handshake token from any
copied JSON.

## 6. What the host run unlocks — and what still remains

- P0 defines the gate in `GAMES-VERTICAL-SLICE.md`: an executable
  `Engine/Binaries/Linux/UnrealEditor` at `8c550612d0b4`, reporting UE 6.0.0, opening a disposable
  empty project with hardware rendering.
- P1 (bridge status/play/stop) is only the first editor-session seam. The 14-step slice still needs:
  canonical `.9to1game`/`.scene` → UE6 Scene Graph sync (P2); actual viewport embedding, selection,
  inspector projection and transactions (P1 remainder); a C# gameplay host on UE6 with Tree/ Verse
  qualification (P3); Play/Stop isolation with authored HUD and no write-back (P4); save/close/reopen
  and packaging (P5). None of those is claimed by this handoff.
- Until a host returns real P0/P1 evidence, the 9to1 product continues to show UE6 as unavailable and
  refuses to create a mislabelled Godot project as UE6. Canonical authoring work (`f8472c44b`) is
  prior engine-independent progress, not UE6 execution.

## 7. Decisions requested

1. `gemini-compute` / `platform-engineering`: assign or nominate an authorised dedicated physical
   Linux host (or remote build/run worker) meeting §4, with a GPU-backed display for P0/P1, and
   confirm the authorised Epic source/CDN access path.
2. Approve the build window and resource budget (≥64 GiB RAM, ≥32 GiB swap, ≥300–500 GiB free disk,
   hours of guarded build); confirm who runs `Setup.sh --force` and UBT.
3. If no physical/remote host can be provided, confirm that P0 remains externally blocked so the
   objective cannot claim UE6 execution; do not substitute UE 5.8, Godot, a mock renderer or
   canonical-data tests for UE6 acceptance.

## 8. Evidence to return from the host

Return a receipt (text/JSON, redacted of credentials and handshake tokens) containing:

1. Host identity/date/OS/CPU/RAM/swap/disk/GPU/driver/Vulkan/display facts and both preflight JSONs
   (`--stage host` before Setup, `--stage runtime-ready` after build).
2. Evidence checkout `git rev-parse HEAD`, `git status --short`, `Build.version`, tracked file count.
3. `/tmp/ue6-setup.log` tail including `Setup successful.` and `Engine/Build/OneTimeSetupPerformed`
   existence; SDK directory check.
4. Build commands, exit codes, elapsed time, UBT summary tail or first errors; SHA-256/size of
   `UnrealEditor` and `ShaderCompileWorker`.
5. `UnrealEditor -version` output; empty-project launch log excerpt with engine version + hardware
   RHI device; `ue6-empty-editor-host.png` screenshot; graceful close result.
6. P1 bridge command outputs and handshake metadata (mode, port, pid, engine/version/capabilities;
   token redacted), plus editor log excerpt.
7. Any failures, deviations and remaining limitations; keep the engine build on the host unless a
   later coordinated transfer is agreed.
