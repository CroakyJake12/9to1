# Phase B on Linux · source audit and handoff

This inventory is pinned to the fetched main revision. The supplied checkout pointed to `81400baec`. The 1 January 2027 check of `git ls-remote --heads origin` returned the same 14 refs as on 31 December, before this branch was published.

## Main before the cloud changes

```text
a29fd9cc04bba79a900b42683c5417a4bedbfffc 2026-12-31T18:42:53Z Explain page reloads before a user changes the browser engine
```

```text
a29fd9cc0 Explain page reloads before a user changes the browser engine
919fee9b9 Coordinate hover and keyboard hints within each 9UI window
a75d0578d Give Build source panes and keyboard shortcuts one bounded document undo history
0cd5e0ddf Refresh the vector drawing held by the Boards 9UI image binding
ec6b4af21 Keep selected Boards commands readable using the button’s live 9UI foreground
7577c6be5 Accept timeline seeks in the gaps between Wave and Motion ruler marks
986668520 Refresh open Creative Brief history against the active editor revision and restore layered source names
491884168 Use registered Home names for native tab, address and recovery labels
811ce38dd Open project-bound creative briefs from all three editors with history and an unsent Chat handoff
0459dfeef Offer readable media filenames and a visible Studio review before choosing a destination
283455bd6 Keep layer actions and field-specific validation visible beside Frame previews
c0c16d826 Refresh custom objects on theme changes and keep media timing controls legible and steady
58d50d4e0 Capture Frame and Motion viewers at 9UI creation and clear stale Wave export details
b97dbb0d7 Share staged local output across Create, Connect attachments and Studio exports
dd4451aca Advertise MP4 only with the working GStreamer render components
```

## Remote branches

This checkout only fetched the main branch from origin. The second list comes directly from the remote.

```text
git branch -r
origin/main
```

```text
git ls-remote --heads origin
e09c5fbb9cbf60fc8c9db54a16687124cbb3952b	refs/heads/codex/overnight-haven-shell
99bc0c87465a68d98a9eac89a4e6434bb853dc4a	refs/heads/elliot/atlas-shell-alignment
aeed6917431819afa34b680212af779c4959e1e8	refs/heads/elliot/v7-frontend-20261204
b5dc26f69266360f3831da498258c75942cd496c	refs/heads/games-laptop-handoff
f492735d7e311fa0c507c7fee57f5f8795cd88d3	refs/heads/games/cloud-handoff-20261202
a29fd9cc04bba79a900b42683c5417a4bedbfffc	refs/heads/main
106dfeedd1bfabd07535041171c02221267d497a	refs/heads/recovery/20261116-224832-13c7eaa35a
ae3bdf46152c22fe8f831e8e120b711ee8e3194b	refs/heads/recovery/20261116-224832-57c370ccbc
3e46d1695834fabbcfabba618a8e0914d859f021	refs/heads/recovery/20261116-224832-8fc34d53fc
8de0484c99727ee2a1671d69ee0c91a7154b7126	refs/heads/recovery/20261116-224832-9df219f5cd
5804802a174ea0fa1d4d1c728ae8e7e6bb398ef2	refs/heads/recovery/20261116-224832-b63bfdf99e
6b8986c186863eceb6a6f08039e8e3de51307bfd	refs/heads/recovery/20261116-224832-ed40b4aec5
f3deb9ee1d5aacfef801eaba93a18b0404ab3ade	refs/heads/sprint/independence-2026-11-27
e7c3156aee0796ea25853accfd168242b452efa6	refs/heads/swarm/2026-11-24-local
```

No dedicated m10–m12 or Phase B branch was advertised. Two older Games handoffs exist. The first 30 subjects on main did not establish a Wave 2 merge. Forms, Workapps, Admin, Collection, Feed, Projector, Quick Launcher and Automations were left alone.

## Feature evidence on main

All entries describe source only. A route, service or test fixture does not demonstrate live acceptance. The paths below are relative to `9to1 Workspace/` unless a different root is shown.

| Area | Main at audit time |
|---|---|
| m10 | `Forms/CUI/UI/FormsWorkspace.cui` and `Forms/CUI/FormNativePreview.cs` exist. Work apps appear in `shared/src/Haven.Desktop/Views/Pages/Home/HomeSettingsCatalog.cs`. No completed standalone Workapps lane established. |
| m11 | Organisation administration exists in `Accounts/OrganisationAdministration.cs`. Collection and Projector have service and contract code such as `shared/src/NineToOne.V10/Information/CollectionBrowsingService.cs` and `shared/src/Haven.Application/Projector/ProjectorFoundation.cs`. The launcher uses `shared/src/Haven.Desktop/Services/GoSuggestionService.cs`. Complete Feed and launcher delivery is unverified. |
| m12 | `shared/src/Haven.Application/Automations/ScheduledTaskRuntime.cs` and `shared/src/Haven.Desktop/Views/Pages/Automations/UI/OriginalAutomationLibrary.cui` provide implementation. Wave completion remains unconfirmed. |
| Play | `shared/src/Haven.Application/Play/PlayMatchService.cs` defines the game and match logic. Lines 176–186 restrict preparation to differentiation. `shared/src/Haven.Desktop/Views/Pages/Play/Play.cui` lines 31 and 51 expose the narrow path. |
| Planner and Data | Existing recurrence, scheduling and repositories have tests in `shared/tests/Haven.Core.Tests/PlannerRecurrenceTests.cs` and `shared/tests/Haven.Infrastructure.Tests/PlannerRepositoryTests.cs`. Data has `Data/App/HavenOS.Data.App.csproj`, a Calc worker and `Data/workers/duckdb_worker.py`. |
| Files and Settings | Native Drive and offline UI exist in `Files/NativeUI/FilesNativeBrowserSurface.Drive.cs`. See also `cloud/files-drive/` from the repository root. `Home/Source/Home/Core/HomeThemePreferenceService.cs` and `shared/src/Haven.Desktop/Views/Pages/Home/HomeSettingsDestinationPage.cs` are maintained paths. |
| Maps, Voice and Train | See `shared/src/Haven.Application/Maps/MapsJourneyService.cs`, `shared/src/Haven.Desktop/Views/Pages/Voice/VoiceWorkspace.cui` and `shared/src/Haven.Desktop/Views/Pages/Training/TrainPage.Workflows.cs`. Live peripherals and compute remain unverified. |
| Games and Sculpt | The UE6 entry point in `shared/src/Haven.Desktop/Views/Pages/Games/GamesWorkspacePage.Ue6Editor.cs` coexists with a legacy engine adapter and embedded bridge in `shared/src/Haven.Infrastructure/Haven.Infrastructure.csproj`. On main the engine migration is incomplete. `shared/src/NineToOne.V10/Information/SculptWorkspaceService.cs` has the Sculpt contract. |
| Account, legal and distribution | `Accounts/Authentication.cs` and `Accounts/Remote/NativeCakeAccountSession.cs` exist. Backend identity is unverified. From repository root, `README.md` (build and ownership overview), `docs/specification/SOURCE-REGISTER.md`, `cloud/public-sites/src/legal.mjs` and `9to1 Workspace/shared/eng/publish-haven-linux.sh` exist. `9to1 OS/packaging/cohort/build-debs.sh` is retired. Main has a self-contained amd64 Debian builder at `9to1 Workspace/shared/scripts/linux/package-haven.sh`. The requested `packaging/` and `docs/legal/` directories were absent. I found no first-party Haven AppImage or Windows installer in the tracked files. The checked-in xdotool .deb is a tool dependency. |

## Five independent tasks identified before implementation

1. Validate authored game definitions and support review of model-generated drafts.
2. Exercise Planner recurrence and durable writes alongside Data schema and query checks.
3. Prevent stale Drive state and uncommitted settings changes from looking successful.
4. Harden journey, capture, training and editor handoffs while keeping the device and engine checks local.
5. Check installer contents, draft the operator disclosures and verify account state transitions.

## What failed on main

The push to `a29fd9cc04bba79a900b42683c5417a4bedbfffc` ran eight workflows. Six failed. The two Present checks passed ([53021896102](https://github.com/CroakyJake12/9to1/actions/runs/53021896102), [53021896205](https://github.com/CroakyJake12/9to1/actions/runs/53021896205)). The failures reproduced in source and workflow inputs. No production account credentials are needed to reproduce the offline checks.

| Workflow under `.github/workflows/` | Failure and branch evidence |
|---|---|
| [data-first-slice.yml](https://github.com/CroakyJake12/9to1/actions/runs/53021896117) | Missing XamlX and Avalonia.DBus sources, shell quoting, HUI pins from other repositories and moved worker paths. `.github/scripts/prepare-cui-build.sh` initialises exact gitlinks. Data and HUI built in Release. Calc, DuckDB and the .NET bridges ran against local fixtures. |
| [cohort-packages.yml](https://github.com/CroakyJake12/9to1/actions/runs/53021896180) | The same missing build inputs plus a retired producer that exits 2. CI builds Data and Present and verifies admission metadata. It produces no release cohort. |
| [build-haven-android.yml](https://github.com/CroakyJake12/9to1/actions/runs/53021896228) | Desktop speech code entered Android. After the platform guard and native dependency correction the Debug build completed. Device testing remains open. |
| [files-drive-candidate.yml](https://github.com/CroakyJake12/9to1/actions/runs/53021896194) | Duplicate compiled types (`CS0436`) and a web payload above 128 MiB. The Files build omits optional font assets and precompression. The measured output at `8e44ba32f` was 101,976,018 bytes. |
| [development-infrastructure.yml](https://github.com/CroakyJake12/9to1/actions/runs/53021896179) | Missing public donor inputs, stale fork comparison and V2 mappings, plus red 9UI checks. The original thresholds remain in force. The staged trees cover 38 bindings including five preserved snapshots that recursive Git alone cannot supply. Eight specification mappings still need review. |
| [canvas-rnote-poc.yml](https://github.com/CroakyJake12/9to1/actions/runs/53021896170) | The Rust build lacked the maintained patches. The rebuilt x64 library passed 22 Rust tests and the ABI 3 create/free probe. `--require-release-ready` still exits 2. The selected donor and the locked producer differ, and runner/package inputs lack immutable pins. Keep this release hold in place. |

For a push to `cloud/phase-b-nye`, the changed `.github/scripts/prepare-cui-build.sh` matches the paths in `cohort-packages.yml` and `development-infrastructure.yml`. Those workflows allow pushes on this branch. The other six workflows that ran on the main revision restrict push runs to `main`. Their local evidence and the branch’s hosted checks should be read separately.

The evidence test in `eng/spec-coverage/test_assess.py` pins exact counts. Repeating the index at `8e44ba32f` and with the donor changes produced 9,683 and 9,573 files. Five rows in the two pinned apps changed. Removing `GamesUiPlacementSafetyTests.cs` moved Spaces G0:L4949 from test to code, leaving two test matches. Word frequency moved the other four rows, including two weak single-word matches for Haven. These are static text matches only. The indexing rules and thresholds are unchanged.

## Changed routes and evidence

The [source register](../../specification/SOURCE-REGISTER.md), [December product decisions](../../specification/owner-references/2026-12-25-product/README.md) and [Gate 0 route list](9UI-ROUTES-20261231.md) govern the V8 sections below. The former Atlas is withdrawn. Evidence is limited to source, builds and headless tests. No local desktop acceptance is recorded. `Pages` below means `9to1 Workspace/shared/src/Haven.Desktop/Views/Pages`.

| Area and V8 section | Path and exercised behaviour | Local check |
|---|---|---|
| Play · s9.B.a | `Pages/Play/Play.cui` and `Haven.Application/Play/PlayQuizAuthoring.cs`. Edit a definition manually or request a local Dulche draft. Review the questions, change the choices, save and reopen. Invalid or cancelled output cannot publish. | Try real local models, keyboard and touch. |
| Planner · s6.B.b | `Pages/Plan/Planner.cui` and `Haven.Core/DomainLogic/PlannerRecurrence.cs`. Save a recurring event, change dates and reopen its reminders across calendar boundaries. | Check system time zones, notifications and the calendar editor. |
| Data · s5.B.d | `Data/RecordsUI/DataRecordViews.cui`. Apply filters by button and Enter, reopen each saved view, edit or discard fields and open read-only values. Validate schemas and preview SQL without applying writes. | Check large workbooks, charts, ink and the installed Calc bridge. |
| Files · s6.B.a | `Files/NativeUI/FilesDriveAuthorization.cs` and `Files/NativeUI/UI/FilesBrowser.cui`. Change profile or lose connectivity during a provider operation. PKCE, access checks, local mutations, retry and cancellation use isolated fixtures. | Verify the Linux secret store, consent, callback, revoke and offline recovery with an authorised test account. |
| Settings · s10.B.a | `Pages/Home/HomeSettingsDestinationPage.cs` and `Services/NativeHomeThemePreferences.cs`. Change display mode and observe the exact committed revision and palette. Verify stale writes and unavailable preferences. | Test system theme changes, scaling, contrast and restart. |
| Maps · s6.B.e | `Pages/Maps/MapsPage.axaml.cs` and `Haven.Application/Maps/MapsJourneyService.cs`. Reopen a saved journey and reject out-of-date directions or tile responses. | Check map rendering, actual devices, approved network routing and offline use. |
| Voice · s4.B.b | `Pages/Voice/VoiceWorkspace.cs`. Change ownership or lose the active session during attachment, send or end. | Test microphone, speakers, camera and permissions. |
| Train · s4.B.c | `Pages/Training/TrainPage.Actions.cs` and `Services/TrainServiceSession.cs`. Reopen the correct training journal, require matching save and resume receipts, reject stale work. | Run real GPU inference and ALORA jobs. |
| Games and Sculpt · s5.B.f, s7.B.d | `Pages/Games/GamesWorkspace.cui`, `Haven.Infrastructure/Games/GamesCanonicalProjectStore.cs` and `NineToOne.V10/Information/SculptWorkspaceService.cs`. Exercise project writes, undo, handoff and refusal paths. UE6 is externally provisioned. | Qualify the UE6 editor, rendered viewport and Blender Sculpt worker on the PC. |
| Account · s10.B.b | `Accounts/Authentication.cs` and `Accounts/Remote/NativeCakeAccountSession.cs`. Reject incomplete identities and distinguish lost authorisation from temporary unavailability. The protocol and helper use fixtures. `Haven.Desktop/Accounts/NativeAccountBindingsAdapter.cs` still keeps remote profile edits and billing unavailable. A failed refresh may require signing in again in older Home bindings. | Test a real sign-in, identity refresh, disconnection, retry and sign-out. |

### Authoring and merge boundaries

- Play no longer routes a subject to canned questions. In `shared/src/NineToOne.V10` the Play, Study and Decks examples belong to the host verifier. The contract checks answer labels and order, card targets, replacements and reviewed revisions. Subject terms in `Haven.Application/Notes/NotesAdvancedServices.cs` name maths notation tools. Editable examples in `Haven.Application/GenerativeUi/GenUiFirstTurnBenchmark.cs` are prompts.
- `Haven.Desktop/Services/GoSuggestionService.cs` still offers an Algebra suggestion in the excluded Quick Launcher. The separate preview templates in `Haven.Application/GenerativeUi/MoreTemplateRuntimes.cs` still need actual assessment and workflow operations. A preview message is insufficient evidence of a submission.
- Review `framework/CUI/Runtime/CuiControlTemplates.cs`, `App.UnifiedWorkspaceHost.Experiment.cs`, `HomeSettingsDestinationPage.cs`, `NativeHomeThemePreferences.cs`, `UserPreferencesService.cs`, `NativeFilesDesktopRoute.cs`, `Haven.Desktop.Tests.csproj`, `.gitmodules` and Linux packaging when integrating local Gate 0 or Wave 2 work. The two older Games branches predate removal of the previous engine. Check for local edits inside the retired Games submodule before switching worktrees. Keep the new project and UE6 paths when porting changes. Historical specifications and their coverage register remain unchanged.
- `71c45b923` removed the old engine bridge, submodule, runtime and associated fixtures. Review the removals with `git diff --stat f87b74dd1 71c45b923`. The active desktop page uses `GamesCanonicalProjectStore`. The earlier unregistered reader in `Files/NativeHost/NativeGamesProjectContentReader.cs` remains a stub.
- A synthetic web journey initially reached Cloudflare Access through the system proxy. There was no login or credential submission. Subsequent browser and Worker checks used a local test origin.

### What the headless results cover

On 1 January the integrated check built the thirteen root projects in `eng/development/phase-b/Headless.slnx` together with zero .NET warnings and errors. All 210 output paths in the build log were Release paths. Seven VSTest runs reused those outputs and passed 1,063 of 1,063 tests with zero skips. I compared the TRX test names with the per-area runs and found no missing or additional cases. The 369 Desktop tests are part of the 1,063.

The script also passed the standalone theme, Account, browser, V10, JavaScript, Games and packaging checks. The Account helper, 9UI framework and infrastructure suites ran separately. The table gives the breakdown without adding repeat runs.

| Selected tests | Passed |
|---|---|
| Desktop with `HavenDesktopTestScope=PhaseB` | 369 of 369 with zero skips. Play 3, Planner 7, Data 83, Settings 31, Maps 4, Voice 5, Train 50 and Games 186. |
| Core | Play 22, Planner 34, Data 34, Maps 24, Voice 34, Train 7 and Games 131. |
| Infrastructure and Application | Planner 48, Data 44, Maps 9, Voice 1 and Games 43 in Infrastructure. A further 57 Games tests in Application. |
| Files | 132 NativeUI, 50 CUI, 26 browser specs, 49 JavaScript checks and 109 Worker checks. These use local data and synthetic provider responses. |
| Home | 24 persistence tests and 36 theme integration checks. |
| Games | 27 workspace checks and 11 ARM inventory tests. The package tests do not execute the game engine or a device. |
| Account | The local authorisation and profile specs passed, as did 42 synthetic protocol checks and 13 helper-process checks. The helper checks passed in three successive runs. |
| V10 host | All 336 checks, including the previously failing context, Create brief and permission assertions. |
| Separate 9UI framework and infrastructure gates | 932 Runtime, 204 Compiler, 47 DevTools, 34 Markup and 12 AI tests. The infrastructure commands exercised 630 checks in 22 suites. We also compared the maintained Avalonia edits against the original pinned fork. |

The Data regression in `9to1 Workspace/Data/RecordsUI/DataRecordViews.cui` (`CUIR080`) now routes Enter through the declared `SubmitFilter` action. Locked values use a read-only text element. The tests exercise both the button and Enter routes. The desktop and Phase B copies of `libcakeos_canvas_rnote_poc.so` were byte-identical in the Release build (SHA-256 `6d0e3f5051badb5014138f22c79e343d990ac0649c1ea6e36dd285a536c366fe`). This checks the library used by the tests. It does not exercise a stylus or the rendered Canvas.

### Reproduce the headless checks

From the repository root on Linux x64, initialise the pinned compiler, terminal, Canvas, media, Boards and Office dependencies described in the [build overview](../../../README.md) and [package notes](../../../packaging/README.md). The cloud run used Debian 13 x64, .NET SDK 10.0.401, Node 24, npm, Python 3.12, dpkg and desktop-file-utils. Dependency audit was disabled for the local restore. This run gives no dependency vulnerability assessment. The [guarded build procedure](../workflow.md) applies on the PC. Keep the SDK and native build directories available. In a new integration checkout, initialise just the following source dependencies before building the [Canvas bridge](<../../../9to1 Workspace/Canvas/rnote-poc/PROVENANCE.md>) and preparing Boards and Office.

```bash
bash .github/scripts/prepare-cui-build.sh
git submodule update --init --depth 1 -- "9to1 Workspace/Terminal/Source/libvterm" "9to1 Workspace/Create/Media/FFmpeg"
```

Once the native dependencies are available, the following checks leave logs, TRX, test profiles and a V10 report in the temporary evidence directory printed by the script. The script takes the shared SDK lock separately for each .NET command.

```bash
npm ci --prefix cloud/files-drive --ignore-scripts
bash eng/development/phase-b/verify.sh
python3 -B eng/development/cui_test_ratchet.py check
```

Use a separate, fresh checkout with empty donor directories for the next three commands. The script fetches the specified public commits and refuses populated destinations.

```bash
GIT_TERMINAL_PROMPT=0 python3 -B eng/development/prepare_donor_audit.py
python3 -B eng/check-donor-sources.py
python3 -B .github/scripts/record-donor-audit-baselines.py check
```

The opt-in `HavenDesktopTestScope=PhaseB` uses its own output directory. The full portable test list is unchanged by that switch. The default unfiltered desktop test project has existing compilation errors in `TerminalPageLifecycleTests.cs` and `ChatComposerApprovalTests.cs`, including retired `TerminalPage` and `ConversationApprovalLevel.AskForApproval` references. The Phase B check makes no claim for that broader suite.

### Release boundaries

The [Debian recipe](../../../packaging/README.md) was exercised with a real framework-dependent Linux x64 publish on Debian 13. The initial validation used desktop code at `5c0b316313a4973ea6c409de25a3a0369d15395f` with the packaging changes under test. This predates the Account changes. It produced an unsigned `haven` package, version `0.1.0~phaseb1`, with no bundled Chromium or UE6 runtime. Keep the matching source and notices with the build. The generated archives are outside Git.

- The guarded Release build reported zero warnings and errors. Publishing first exposed a missing native Boards worker at `9to1 Workspace/Boards/engine/Boards.targets:17`. The pinned AppFlowy-Collab checkout at `4dfccefb9e4fd35240107b93fb4b5966295b452e` built offline with seven Rust lifetime warnings. The publisher then verified Boards, all 8,920 Office files, Create media and the Canvas library.
- Two builds from the same publish had identical bytes, size 380,522,770 and SHA-256 `6405d25fea4bbe23ea0043cb51795ad82b3576bed7c05fe8a6fb8ff029436ff1`. The extracted runtime matched all 9,337 published files. All 9,344 checksums passed. The desktop file and native receipts validated. The extracted `Haven --9to1-update-probe` reported `linux-x64` and the same full Git revision before any GUI setup.
- The eight Debian fixtures and 22 native archive tests passed under both 0077 and 0022. The earlier amd64 packager passed seven fixtures. The synthetic checks include refusal of mismatched workers, revisions and licences. ARM64, system installation, launches, updates and removal remain untested. Optional Office GTK, Qt and Java plug-in dependencies were unavailable in the sandbox.

Review the operator, retention, legal basis, international transfers, terms and contact placeholders in [the privacy draft](../../legal/PRIVACY_POLICY.md) and [the terms draft](../../legal/TERMS_OF_SERVICE.md). Release signing, distribution, installation, upgrade and removal need separate review.

### Source revisions

```text
8e44ba32f2b3e9b8c5b76bcf409841f28f7c4426 Repair clean-checkout CI dependencies, platform builds and headless contracts
ae5b9af2c8dbd6ff7afa43a61e62865804454902 Generalise Play quiz authoring with validated manual and local Dulche drafts
cc3c975fb92de7b2f2ba8f9c3308196f7506bb83 Anchor Planner series, reminders and schedule editing to saved local dates
99ec3c083e7020f010051a9f1c5ead0bc12a033a Bind Data tables to validated schemas and reveal read-only SQL previews
f984b90f8fd33c9a3de1421ad6bcff76d5561fd4 Bind native Drive to profile-scoped PKCE grants and recover Files operations safely
ebe94996df968809d9bf3ce3fc4a108e9b2acd15 Preserve Home appearance revisions and validate desktop runtime preferences
91256f73b4a9996a5e37667ce4c4bd464338e3ca Protect saved Maps journeys and discard stale directions and tile feedback
e78a4a161a7908b0be961ea16dcbeb5ef166a582 Verify local Voice sessions and clear private controls when ownership changes
f87b74dd183a5b9a789a99d68246ebe57938e83b Validate training journals and require matching receipts for saved setups and resumed jobs
71c45b92313ae9049b7e092449ade6922eef0e23 Retire the obsolete Games engine and qualify UE6 project, editor and Sculpt handoffs
5fc4cf5c204281fc0af4c8c0e09022b641557355 Restore Data record filters and editors and test Phase B against the desktop Canvas ABI
3d359e63a5293878d1519706278dd56832c1677d Keep 9UI radio marks visible on theme changes and verify current display contracts
a5eeca3e36775de9519d0630828773ebe89ec5b2 Reproduce pinned donor sources and verify maintained CUI changes in clean CI
5c0b316313a4973ea6c409de25a3a0369d15395f Validate authored Play and Decks content independently of examples and refresh V10 checks
23824fe3f87f9b7168b3c75aa3bff593f2db046b Build and verify a repeatable Haven Debian package from admitted Linux inputs
f7f8421bb5f5f1c5aac4be41ff15b6f12c3a7d67 Draft UK privacy and service terms for Haven and optional connections
03fa1aaedf31ff3a2c6edb4aed03499048b21fe2 Separate unavailable and signed-out Account states and reject stale identity receipts
```
