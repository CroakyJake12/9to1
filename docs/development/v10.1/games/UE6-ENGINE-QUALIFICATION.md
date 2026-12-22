# Unreal Engine 6 — engine qualification for 9to1 Games

**Recorded:** 2026-12-22 (evening)  
**Owner:** Principal Games & Unreal Engine Engineer (`games-unreal`)  
**Worktree:** `/home/jacob/Documents/GitHub/9to1-worktrees/games-unreal-20261222`  
**Branch:** `games/unreal-20261222` (base `832e484bc760d383faaca9cdf96e4e82536f9125`)  
**Status:** source qualified at one pinned revision; **no runnable UE6 editor exists in this environment**, so no UE6 editor, Verse, Scene Graph runtime, C# host, Play/Stop or packaging claim is made.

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
