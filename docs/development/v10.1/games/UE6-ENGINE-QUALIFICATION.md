# Unreal Engine 6 — engine qualification for 9to1 Games

**Recorded:** 2026-12-22 (evening)  
**Owner:** Principal Games & Unreal Engine Engineer (`games-unreal`)  
**Worktree:** `/home/jacob/Documents/GitHub/9to1-worktrees/games-unreal-20261222`  
**Branch:** `games/unreal-20261222` (base `832e484bc760d383faaca9cdf96e4e82536f9125`)  
**Status:** source qualified at one pinned revision; **no runnable UE6 editor exists in this environment**, so no UE6 editor, Verse, Scene Graph runtime, C# host, Play/Stop or packaging claim is made.

> **23 December update:** the dedicated-host request and read-only preflight are now in
> `UE6-DEDICATED-HOST-HANDOFF.md` (`tools/games/ue6/preflight.py`, request `R-0027`). The earlier
> "219.98 GB dependency footprint" figure in §3 was a double-count of overlapping `Blob Size`,
> `Pack Size` and `Pack CompressedSize` rows; re-measured by row type the dependencies are **91.33 GB
> extracted blobs / 34.30 GB compressed packs / 125.63 GB peak with cache** (§8). No Setup.sh, UBT
> build or editor launch was started in this VM.

This record separates what the specification requires, what engine source is actually present,
what has been built, what has actually run and what remains unverified. It follows the 20 December
2026 owner decisions: use the latest available UE6 development revision; defer commercial
licensing/distribution decisions without blocking permitted engineering; resolve routine decisions
from the V10.1 Specification, the R2 Atlas and existing source.

## 1. Authoritative references used

| Reference | What was taken from it |
| --- | --- |
| V9 review candidate rev018, SHA-256 `b46525cd7c598139a3b2ce3f4e9e42043f571693148886fae2694e13ce23d153` | GAMES-UE6-01..09, GAMES-UE6-05..09 and NATIVE-01..04 as carried into the V10.1 Games part. |
| `Spec/deliverables/9to1-V10.1-Platform-Specification.md` (R2 pack) | GAMES-UE6-01 donor/legacy boundary; GAMES-UE6-02/03/04; G-ENG-01..05; G-ED-01..05; G-SG-01..08; G-PROJ-01..08; G-PLAY-01..05; G-PKG-01..03; GAMES-UE6-05 and TIB-01..06. |
| `docs/development/v10.1/OWNER-DIRECTION-20261220-PRIORITISATION.md` | Latest available UE6 development revision; licensing/distribution decisions deferred; Freefall already has an implementation; routine engineering decisions resolved from the specification, R2 Atlas and source. |
| `Audit` `OWNER-GAMES-UE6-20261217.md` and `UE6-EDITOR-FORK.md` | The earlier owner amendment and the recorded local UE6 source checkout. |
| R2 Atlas `Atlas/9to1-Atlas-V10.1-r2.html` | Target Games product experience: Scene hierarchy, viewport, components and assets select the same object; Development and Creation/Rendering share one project; Play/test is explicit and does not overwrite authored state; the CUI Visual Builder owns game UI authoring; the persistent AI bar receives project/scene context. |

The R2 Atlas is an interactive product reference, not an engine-readiness certificate. It was not
embedded as the production editor.

## 2. Designated engine checkout

The earlier `SEAM.md` said only `Engine/Source/Editor` was materialised. The tree was completed in
the 17 December follow-up; this pass re-read the actual checkout rather than relying on that note.

| Fact | Observed value |
| --- | --- |
| Local checkout | `/home/jacob/Documents/GitHub/9to1-games-unreal` |
| Local branch | `9to1/games-ue6` |
| Upstream | `https://github.com/UnrealEngine/UnrealEngine.git` (`blob:none` partial clone) |
| Upstream ref | `ue6-main`; local `ue6-main` also exists |
| HEAD | `8c550612d0b46732436a612bab768486ff220838` |
| HEAD date | 2026-12-11 12:13:21 -0500 |
| `Engine/Build/Build.version` | `MajorVersion: 6`, `MinorVersion: 0`, `PatchVersion: 0`, `BranchName: "UE6"` |
| Tracked paths | 252,273 (full source tree, no sparse checkout) |
| On-disk size | 4.4 GiB source + 700 MiB `.git`; `Engine/Binaries` is 424 MiB of bootstrap tools |
| Cleanliness | **not clean**: one pre-existing modification, `Engine/Source/ThirdParty/jemalloc/build/build.sh`; it was not touched by this pass |
| Licence | `LICENSE.md` is the Unreal Engine End User License Agreement, copyright 1998–2026 Epic Games; distribution/royalty terms are left to the deferred owner decision and were not treated as an engineering blocker |

This is a real UE6 development tree. It is **not** UnrealSharp, UE 5.8, UE 5.9, Toy Store Troubles, a
UEFN project or the user's installed game client. Nothing in this pass wrote to this checkout.

### 2.1 What the source contains (source-level availability only)

- Scene Graph / entity authoring is now in the `EntityFramework` plugin area:
  `Engine/Plugins/EntityFramework/Source/EntityLevel/{Public,Private}/SceneGraph`,
  `EntityFramework/Source/EntityEditor/{Public,Private}/SceneGraph`, and related test plugins.
  This is **source present**, not compiled or exercised here.
- Verse runtime/compiler sources exist, for example `Engine/Source/Runtime/VerseCompiler`,
  `Engine/Source/Runtime/CoreUObject/Public/Verse`, and `Engine/Plugins/Solaris/Source/VerseNative`.
  No Verse compiler binary was built or run.
- There is no `UnrealSharp` directory and no managed C# gameplay host in this tree. `Engine/Source/Runtime`
  contains no C# runtime. Under UE6's documented direction, new gameplay is Verse + Scene Graph; a
  first-class C# path for 9to1 on UE6 does not exist yet and must not be advertised.

## 3. Build status — measured, not assumed

No engine dependency setup, toolchain setup or editor build has been performed on this checkout.

| Prerequisite | Observed state |
| --- | --- |
| `Build/OneTimeSetupPerformed` | absent |
| `LINUX_MULTIARCH_ROOT` / `UE_SDKS_ROOT` | unset |
| Toolchain marker `Engine/Extras/ThirdPartyNotUE/SDKs/HostLinux/Linux_x64` | absent |
| `Engine/Config/Linux/Linux_SDK.json` | `MainVersion: v27_clang-23.1.5-rockylinux8` (bundled EpicClang 23 is under `Engine/Binaries/Linux/EpicClang/23`) |
| Editor binary | `Engine/Binaries/Linux/UnrealEditor` **absent**; `Engine/Binaries/Linux` contains only `EpicClang`, `UnrealBuildAccelerator` and `WhyInclude` |
| Dependency manifest | `Engine/Build/Commit.gitdeps.xml` (36 MB) lists 131,600 files |
| `GitDependencies --dry-run` | 131,601 lines beginning `Add …`: every dependency is outstanding |
| Dependency footprint | 111,650 manifest entries carry a `Size`; their sum is **219.98 GB** |
| Host capacity | 12 cores, 32.8 GB total RAM (~19 GB available during this pass), **276 GB free** on a 3.6 TB disk already 93% used |
| Other load | two other Haven builds/instances and an unrelated UE 5.8 engine (185 GB) are present on the same machine |

`Engine/Binaries/Linux/EpicClang/23` exists (include/share and its `Build.version`), but the
`HostLinux/Linux_x64` SDK required by `SetupToolchain.sh` from `Linux_SDK.json` does not. The probe's
UI wording "Linux toolchain is absent" refers to that missing installed SDK, not to the bundled
EpicClang directory.

`Setup.sh` would download that dependency set and run `BuildThirdParty.sh`; UBT would then need to
build the engine and editor. That is not a bounded task on this shared machine: the dependencies alone
would consume most of the remaining disk, and the editor build would exceed the currently free memory
if run alongside the other workers. It was **not** attempted. No claim is made that the tree fails to
compile — only that it has not been built or verified here.

### 3.1 Existing UE 5.8 fork (context only; excluded from this pass)

`/home/jacob/UnrealCSharp` is a **UE 5.8.4** source fork on branch
`ember-entity-csharp-component` (185 GB engine, 1.6 GiB demo project) with an UnrealSharp plugin,
`SceneGraph`/`SceneGraphUI` and C# gameplay API. It is a genuinely built Unreal integration and is
valuable design evidence for the authoring model, but it is not UE6: UnrealSharp targets UE 5.6–5.8
and UE6 removes the Actor framework it binds. It was read only for comparison and was **not modified**.
Toy Store Troubles is registered to that engine installation (`~/.config/Epic/UnrealEngine/Install.ini`);
that project and its installed engine were left untouched.

The V10.1 rule is explicit: **no production UE6 claim may be based on UE5 features.** That is why the
5.8 project is not counted as the designated Games engine.

## 4. Status summary

| Capability | Implemented | Available | Verified |
| --- | --- | --- | --- |
| UE6 source at pinned revision | yes (source only) | yes, as a source checkout | revision, version and build content verified by read-only commands |
| UE6 dependency setup and toolchain | no | no (219.98 GB outstanding) | not built |
| UE6 editor (`UnrealEditor`) | no | no | no binary; no launch attempted |
| UE6 Verse/Scene Graph runtime | no | no | no binary; source presence only |
| UE6 C# gameplay host | no | no | no UnrealSharp/C# host in UE6; design only |
| UE6 9to1 editor bridge / viewport host | no | no | blocked on editor build |
| UE6 Play/Stop/packaging | no | no | blocked on editor build |
| 9to1 engine catalog and truthful gating | **yes** | **yes** | build 0 errors; real product interaction on Xvfb :96 |
| Godot 4.7.2 mono legacy runtime | existing path | staged beside the app for the test | legacy project created, scene opened, Play started and Stop observed; see `GAMES-VERTICAL-SLICE.md` |

## 5. What this means for the first unspecified step

The initial vertical slice requires the real UE6 editor session behind the 9to1 CUI surfaces. Because
no UE6 editor binary exists, the UE6 editor steps (create/open scene, entity manipulation, C# component,
CUI HUD in Play, save/reopen, Play/observe/Stop) are **blocked**, not implemented. The product now says
so at the point of creating a new game: Unreal Engine 6 is the first engine entry, its real reason is
shown, and Create game is disabled for it. This prevents a UE6 selection from silently producing a
Godot project. See `GAMES-VERTICAL-SLICE.md` for the step-by-step status and `GAMES-HANDOFF.md` for
runnable QA steps and the build-out plan.

## 6. Immediate dependencies

1. **Engine build environment.** A machine with at least the 219.98 GB dependency footprint, room for
   engine build outputs and enough memory for a guarded editor build. With a clean dedicated disk this
   would be a normal Setup.sh + UBT `UnrealEditor` build; on this shared 276 GB-free, 31 GB-RAM machine
   it is not safe to start without displacing other 9to1 work.
2. **9to1 editor bridge on UE6.** An editor-side plugin/extension that exposes the real viewport
   surface, selection, transaction/undo and Play control described in `SEAM.md`, with an authenticated
   local control channel for the 9to1 CUI host. Not started; requires a runnable editor.
3. **C# gameplay on UE6.** UE6 has no Actor-based UClass host for UnrealSharp. A 9to1-owned managed
   host or a supported Epic C# bridge must be designed and qualified against real Verse/Scene Graph;
   until then TIB-01..06 must fail closed. No transaction-aware C#/Rust claim is made.
4. **Canonical project/scene staging.** `.9to1game` and `.scene` must become the authoritative authored
   form, with UE6-native files generated only inside a registered staging area (GFA-01..04). Today's
   legacy project creation still writes `project.godot` and `project.9to1game` as a sidecar; that is
   recorded as a known gap, not as UE6 parity.

## 7. Reproduce this qualification

```bash
cd /home/jacob/Documents/GitHub/9to1-games-unreal
git rev-parse HEAD
git show -s --format='%ci %s' HEAD
cat Engine/Build/Build.version
git ls-files | wc -l
ls Engine/Binaries/Linux
ls Engine/Extras/ThirdPartyNotUE/SDKs/HostLinux/Linux_x64
ls Engine/Build/OneTimeSetupPerformed
export DOTNET_ROOT=$HOME/.dotnet10 PATH=$HOME/.dotnet10:$PATH
./Engine/Binaries/DotNET/GitDependencies/linux-x64/GitDependencies --dry-run --root="$PWD" --no-cache | wc -l
```

Do not run `Setup.sh` or a build on a shared resource-limited machine without agreeing capacity and
disk with the other workers first.


## 8. 23 December recheck — dedicated-host request, measured VM blockers, dependency correction

**Priority context.** Product direction is now the real Unreal-powered vertical slice (canonical
`.9to1game`/`.scene` authoring is prior engine-independent progress, not engine execution). The
pinned source still has no build artefacts; this pass investigated host capabilities, delegation
and remote verification rather than adding another standalone canonical-data feature.

### 8.1 Measured VM state (2026-12-23 evening, read-only)

| Fact | Value |
| --- | --- |
| Checkout | branch `9to1/games-ue6`, HEAD `8c550612d0b46732436a612bab768486ff220838`, 252,273 tracked files, 4.4 GiB on disk, `.git` 700 MiB |
| Pre-existing diff | `Engine/Source/ThirdParty/jemalloc/build/build.sh` (CRLF warning; untouched) |
| `Engine/Binaries/Linux` | `EpicClang`, `UnrealBuildAccelerator`, `WhyInclude` only; **no `UnrealEditor`**; `Engine/Binaries` 424 MiB |
| Build state | `Engine/Build/OneTimeSetupPerformed` absent; `InstalledBuild.txt` absent; `Engine/Intermediate` and `Engine/Saved` absent; no `Engine/Binaries/DotNET/UnrealBuildTool`; no bundled `Engine/Binaries/ThirdParty/DotNet*`; SDK `Engine/Extras/ThirdPartyNotUE/SDKs/HostLinux/Linux_x64/v27_clang-23.1.5-rockylinux8` absent |
| Toolchain | `Linux_SDK.json` MainVersion `v27_clang-23.1.5-rockylinux8`; only `EpicClang/23` bootstrap present |
| Host | Ubuntu 24.04.5, kernel 7.0.0-44-generic x86_64, 12 logical CPUs (i9-14900K), **31.3 GiB RAM (18.8–22.4 GiB available)**, **4.0 GiB swap / 3.8 GiB used (96%)**, other workers active (load ~3.9–6.0) |
| Disk | `/dev/sda2` 3.6 TiB, 3.3 TiB used, **311.9 GiB free (92% used)** |
| GPU | VMware SVGA II `0x15ad:0x0405`, `/dev/dri/renderD128`; `nvidia-smi` cannot communicate with the driver; no `vulkaninfo`; 9 Vulkan ICD manifests (includes CPU/software ICDs) |
| System tools | `git`, `curl`, `make`, system `dotnet` 8.0.134; no system `clang` |

`python3 tools/games/ue6/preflight.py --stage host` exits 2 with
`PREFLIGHT=FAIL stage=host failed=4 warnings=3` — failures: `ram.total` (31.3 GiB < 64),
`ram.available` (21.6 GiB < 48), `swap.total` (4.0 GiB < 32), `gpu.hardware` (VMware `0x15ad`).
Warnings: swap 96% used, Vulkan tools missing, pre-existing jemalloc modification. `disk.free`
passes at 311.9 GiB against the 300 GiB nominal floor, so disk alone is no longer the blocker; the
decisive blockers are shared-host RAM/swap headroom, no hardware GPU and no dedicated host,
consistent with Compute ownership. **No Setup.sh/UBT/download was started.**

### 8.2 Dependency footprint correction

The earlier 219.98 GB figure came from summing every `Size="…"` regex match, which also captured
`CompressedSize` and both `<Blob>` and `<Pack>` rows. Re-measured by row type from
`Engine/Build/Commit.gitdeps.xml` (131,600 `<File>`, 86,952 `<Blob>`, 12,349 `<Pack>`):

- Blobs (extracted files): **91,330,612,967 bytes = 91.33 GB (85.05 GiB)**
- Packs uncompressed: 94,346,661,133 bytes = 94.35 GB
- Packs compressed download: **34,304,899,956 bytes = 34.30 GB**
- Peak with blob output plus compressed pack cache: **125.63 GB (117.0 GiB)**

Disk headroom for UBT intermediates/outputs is still required and unmeasured until a dedicated host
builds; 300 GiB free is the floor and 500 GiB is recommended.

### 8.3 Delegation and remote verification

No physical-host, remote-build, CI runner or credential interface exists in this environment; this
pass inspected only read-only git metadata and the coordination register and did not attempt host
access, sandbox bypass or external network calls. The authorised route is the coordination
register: Compute Infrastructure Lead `gemini-compute` owns compute infrastructure/GPU drivers;
Platform Engineering Lead `platform-engineering` owns Unreal/Games foundations; QA is
`qa-engineering`. Request **`R-0027`** was filed for an authorised dedicated physical Linux host (or
remote build/run worker) with a GPU-backed display, and notifications were sent to those three
workers. The complete host requirements, exact commands, expected outputs, P0/P1 verification and
return receipt are in **`UE6-DEDICATED-HOST-HANDOFF.md`**. No UE6 build/launch/Play claim is made
from this pass.
