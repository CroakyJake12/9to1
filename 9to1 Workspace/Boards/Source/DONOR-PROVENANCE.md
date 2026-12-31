# Boards external donor source

## Linux x64 document worker, 31 December 2026

The 31 December client gitlink at `Source/AppFlowy-Client` preserves [the exact client snapshot](https://github.com/CroakyJake12/donor-appflowy/commit/29c9b46d7ef019b53fc223a4e63730665d1522dd). Older installations may already have a private source directory at `Source/AppFlowy`. Leave it untouched. The maintained AGPL folder and database fork and its reconstruction instructions are in [the worker](../engine/THIRD-PARTY.md). The build stages all modified Rust files and records their hashes.

The [headless engine](../engine/THIRD-PARTY.md) uses the exact Rust Collab revision in the 0.14.11 frontend lock. `AppFlowyBoard` below is the historical widget. The newer Rust dependency supplies document, folder and table operations. The canonical Board session still owns the user file, permission checks and undo history. The Flutter presentation and external network services are excluded from the worker.

Initialise only the required source from the repository root.

```bash
git submodule update --init -- "9to1 Workspace/Boards/Source/AppFlowy-Collab"
cargo fetch --locked --target x86_64-unknown-linux-gnu --manifest-path "9to1 Workspace/Boards/engine/Cargo.toml"
```

Run the following build under the existing guarded SDK workflow. Use a Linux x64 Rust toolchain supporting edition 2024, with rustfmt in PATH for the upstream protobuf generator. Python 3.11 or newer is required. The build runs offline.

```bash
python3 -B eng/development/build_boards_linux_x64.py
python3 -B eng/development/build_boards_linux_x64.py --verify
```

A source archive may be used instead of the local submodule checkout for staging. Pass `--archive` and the path of the [pinned archive](https://codeload.github.com/AppFlowy-IO/AppFlowy-Collab/tar.gz/4dfccefb9e4fd35240107b93fb4b5966295b452e). The builder checks the archive digest. It still requires the recorded gitlink and the frozen dependency cache. Keep generated protobufs and build products out of the source directories. A change to the revision requires a reviewed update of the gitlink, archive digest, worker lock and licences together.

Selected 2026-09-24 UTC from live upstream default branches; see `eng/donor-sources.json` for branch, runtime and compatibility boundaries. These source trees are unmodified. Nested Git checkouts are detached at the listed SHAs.

| Donor | Upstream URL and commit | Controlled fork URL and commit | Source | Licence retained |
| --- | --- | --- | --- | --- |
| AppFlowy Board | https://github.com/AppFlowy-IO/appflowy-board @ `804d7898ac0becabf73e45527baf5d5c573cd6bb` | https://github.com/CroakyJake12/appflowy-board @ `804d7898ac0becabf73e45527baf5d5c573cd6bb` | `Source/AppFlowyBoard` | `LICENSE` (AGPL-3.0 OR MPL-2.0; Boards selects MPL-2.0) |
| Rnote | https://github.com/flxzt/rnote @ `1a728d6a85db3528f9c79dc0990700e91b22696f` | https://github.com/CroakyJake12/rnote @ `1a728d6a85db3528f9c79dc0990700e91b22696f` | `Source/Rnote` | `LICENSE` (GPL-3.0-or-later) |

AppFlowy Board proof still uses its existing pin; Rnote freeform integration at this latest commit is not proven. No donor files were modified or patched. Source presence is separate from integration and physical UI acceptance.

## Pinned as submodules 30 October 2026 - measured state, including what is NOT consumed

- `Source/AppFlowyBoard` gitlink pinned at `804d7898ac0becabf73e45527baf5d5c573cd6bb`
  (`git describe` -> `0.1.0-41-g804d789`, i.e. 41 commits past tag v0.1.0). Previously this donor was
  declared in `.gitmodules` with **no gitlink in HEAD**, so `git submodule update` could never fetch it.
- Discrepancy recorded, not resolved: the donor registry describes the consumer as "Board proof uses
  the older **0.1.2 package** pin", yet no package or project reference to AppFlowy exists in any
  Boards project (verified by search). The only file named after the donor,
  `contract/AppFlowyBoardEventAdapter.cs`, is pure C# mapping from described AppFlowy callbacks onto
  Haven command records and **links no Flutter, Dart or AppFlowy code**. So Boards is currently a
  first-party implementation with a donor-parity checklist, not a build on donor code.
- `Source/Rnote` gitlink pinned at the recorded manifest commit
  `1a728d6a85db3528f9c79dc0990700e91b22696f` (`git describe` -> `v0.14.2-36-g1a728d6a`; its
  `Cargo.toml` declares `version = "0.15.0"`). **No Boards build consumes Rnote today** - the only
  references are parity/evidence documents. This pin therefore records the documented donor revision,
  it is not a build dependency.
- Cross-donor note: Canvas pins the same donor at **v0.14.2** (`8cac558fa73e`), the version its bridge
  actually compiles against, while Boards records the **v0.15.0** line. That divergence is unresolved
  and is now visible in the pins rather than hidden in prose.

## AppFlowy pinned snapshot (2026-10-31, Stage A UI mirror)

- Upstream: https://github.com/AppFlowy-IO/AppFlowy and https://github.com/AppFlowy-IO/AppFlowy
- Controlled fork: https://github.com/CroakyJake12/appflowy-9to1
- Extracted from `refs/tags/0.14.11` at commit `5cf3a365dec0d59f64bad1ee4bb1050471a39b93` (fetch date 2026-10-31).
- Local tree: `9to1 Workspace/Boards/Source/AppFlowy` - 4543 files, content digest `9f8d94e88ee5f5d94687d674583e304c0507298853f6900c9cf524b8749bcde4` (sha256 over every relative path plus that file's sha256). The digest is what makes a silent in-place edit of donor source detectable.
- Modules kept: frontend/ (appflowy_flutter UI, including the board widget, + rust-lib engine)
- Licence: AGPL-3.0-only (read from the pinned tree's LICENSE); notices read from the tree: `LICENSE`
- Fork state: the exact pinned object is reachable in the controlled fork (measured with the GitHub API on this date). That is object reachability, **not** a submodule gitlink: the tree is not committed to this repository and recursive checkout cannot materialise it. Converting the snapshot into a fork submodule pin is a separate verified unit.
- Why snapshot rather than submodule: Owner decision 2026-10-31: fork the newest AppFlowy rather than the old stand-alone board widget package, because the board view lives inside the application and the shared engine comes from frontend/rust-lib. The previously pinned appflowy-board package stays in history and remains what the app itself depends on (pubspec pins e8317c0d1af8).
- Evidence level: source materialisation and licence custody only. Nothing here is built, run, rendered, packaged or accepted.

## AppFlowy snapshot pushed to a remote 31 October 2026 - measured

The AppFlowy frontend snapshot was disk-only: `git ls-files` returned **0 tracked files** for
`Source/AppFlowy`, so a clean checkout, a reset or another machine would have lost the donor UI
reference entirely. It is now on a remote:

- repository `https://github.com/CroakyJake12/donor-appflowy`, branch `main`
- commit `29c9b46d7ef019b53fc223a4e63730665d1522dd`, tag `upstream-0.14.11-5cf3a365dec0`
- upstream it preserves: `AppFlowy-IO/AppFlowy` tag `0.14.11` @ `5cf3a365dec0d59f64bad1ee4bb1050471a39b93`
- 4,543 files; content digest verified by `git archive`-exporting the pushed commit into a clean
  directory and recomputing `eng/check-donor-sources.py` `snapshot_digest`: it equalled the recorded
  `9f8d94e88ee5f5d94687d674583e304c0507298853f6900c9cf524b8749bcde4`
- the tree was not edited, formatted or pruned. Two files needed `git add -f` because the donor
  tree's own `.gitignore` would otherwise drop them (`frontend/appflowy_flutter/assets/translations/mr-IN.json`,
  `frontend/rust-lib/flowy-sqlite/.env`) and the recorded snapshot includes them.

Verification evidence: `git ls-remote` shows `29c9b46d7ef0` as `HEAD`, `refs/heads/main` and that tag.
Conversion to an in-repo submodule/gitlink is still outstanding; the loose tree remains the
materialisation the donor gate checks by digest. The same disk-only exposure exists for the other
six snapshot donors (LibreOffice x3, CodeOSS, Gitea, Thunderbird) and is being closed the same way.
