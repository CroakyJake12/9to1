# Blitz / Freefall computer-use — partial product verification

**Date:** 2026-12-22
**Request:** R-0014 / C-0013 (V10-REQ-02800–02811)
**Surface:** `intel.freefall-blitz`

## Implemented / mounted

- `V10FreefallBlitzService` projects canonical pinned Freefall donor identity,
  donor translation/refusal and typed dispatch plus Blitz session/observation/
  action APIs.
- Authored `Views/Pages/Blitz/BlitzWorkspace.cui` and
  `BlitzWorkspaceCuiView` (`CuiRichParser` + `CuiSceneHost`) over that service.
- Mounted **Blitz** top-bar button + `blitz.workspace` host in the real production
  shell (`App.UnifiedWorkspaceHost` → `BrowseNativeWorkspace` +
  `BrowseWorkspace.cui`).
- Release build: **Build succeeded, 0 Error(s)**.

## Real UI verification (synthetic only)

Private Xvfb `:98`; disposable profile; source-built Release binary. No real
Blitz session, click, type, launch or OS action was performed.

1. **Blitz** rendered in the real Automations top bar and opened the authored CUI
   panel with the pinned Freefall donor identity (MIT, commit `a6bd2ef7f`,
   485 files, digest `06da0fcc…55ed6c`).
   Evidence: `blitz-panel.png`.
2. Donor command `say Synthetic Blitz ready` → **Translate donor command**:
   typed `say`, capability `blitz.observe`, `requiresReview=False`,
   `complete=True`; status `Donor command translated into a canonical observable
   typed action.` Nothing dispatched.
   Evidence: `blitz-donor-translated.png`.
3. Donor command `click 10 20` → translation: typed `click`,
   `requiresReview=True`, capability `blitz.action`, complete; status says exact
   review/approval is required before dispatch. Panel showed
   `Not dispatched: review/approval required.`
   Evidence: `blitz-review-required.png`.
4. Donor command `fly 1 2` → canonical refusal
   `Freefall command 'fly' is not part of the adopted canonical Blitz command
   bridge.`; no typed action or receipt.
   Evidence: `blitz-unsupported-refused.png`.
5. Typed dispatch with `scroll 10 20 30 40`, session `blitz-session-1`,
   approval `approval-1`: canonical returned
   `The Blitz session does not exist.` with no receipt.
   Evidence: `blitz-session-missing.png`.

## Outstanding gaps — R-0014 not ready

- **No Blitz session exists** in the disposable profile; no UI control to open an
  authorized synthetic Blitz session, so Guardian permission enforcement at
  dispatch, session sequence/receipt, observe/act/takeover/close and recording
  boundaries were not verified.
- **No canonical receipt** was produced; typed dispatch through an actual session
  remains unverified.
- Platform-adapter qualification for Linux X11/Wayland, Windows and macOS
  (V10-ADD-047) is not recorded.
- R-0014 remains `ACKNOWLEDGED`; R-0012 Connect/Planner/search-owner gaps and
  R-0017–R-0023, R-0025 remain pending.

## Synthetic Blitz session verified (2026-12-22)

- Added explicit synthetic-fixture controls to the authored Blitz CUI/host:
  **Create synthetic thread**, **Open synthetic session**, **Observe session**,
  **Take over session**, **Close session**, and a canonical session-state line.
- Release build: `Build succeeded, 0 Error(s)`.
- Real Files/CUI panel, disposable profile only:
  1. **Create synthetic thread** called canonical
     `ThreadService.CreateThreadAsync` with `ThreadMode.Pal`, storage `local`;
     canonical `intel.threads.json` created
     `thread-2b6001ba787449e791a71d16f1d453c6` titled
     `Synthetic Blitz fixture thread`. No real thread/OS target involved.
     Evidence: `blitz-synthetic-thread.png`.
  2. **Open synthetic session** through `V10FreefallBlitzService.OpenAsync`:
     canonical `intel.blitz.json` created active session
     `blitz-b80f21918c20410eb0a19a7b79c98ba5` on that thread with
     `effectiveModelId = synthetic-model`, negotiated representation
     `screenshot`, `fallbackStatus = native`, `recordingEnabled = false`,
     lease `blitz-lease-c403c5dc…`, state `active`. Guardian dispatch
     permission was evaluated canonically (`blitz.open`/LocalWrite) and allowed;
     audit `blitz.session_opened`. Opening performed no OS action.
     Evidence: `blitz-session-opened.png`.
  3. **Observe session** created canonical observation frame
     `frame-66d128b3424e4dd49ad666d7e88d0f10`, sequence `1`, representation
     `screenshot`, digest `8aa3bd7b…`.
  4. **Take over session** set canonical participant
     `participant-synthetic-takeover`, session state stayed `active`; audit
     `blitz.takeover`. No OS control was exercised.
     Evidence: `blitz-session-observed-takeover.png`.
  5. **Close session** set canonical state `closed`; audit
     `blitz.session_closed`. Evidence: `blitz-session-closed.png`.
  6. Re-opened a second synthetic session on the same thread
     (`blitz-b70689152d594aa28841d6102e68f9c…`, active) to demonstrate the
     session boundary is per session; no OS action was performed.

## Remaining R-0014 gaps

- Typed dispatch/action receipt through an active session was **not completed**:
  the donor command translation in this run remained
  `No donor command translated yet.` and `Dispatch typed command` produced no
  `ActionAck`/receipt. Therefore `ActAsync`/`receiptId` success remains
  unverified; no real click/type was ever sent.
- Guardian permission was checked/allowed at open, but a denied-permission path
  and `Guardian` enforcement on a typed dispatch were not exercised.
- Recording opt-in and inspect/takeover denial paths were not exercised.
- Platform-adapter qualification (Linux X11/Wayland, Windows, macOS per
  V10-ADD-047) is not recorded.
- `audit-actions.txt` contains only `blitz.session_opened`, `blitz.takeover`,
  `blitz.session_closed` (no `blitz.session_observed` or act audit observed).
- R-0014 remains `ACKNOWLEDGED`, not `READY_FOR_INTEGRATION`.

## Typed dispatch attempt through active session (2026-12-22)

- Added explicit synthetic-fixture controls: **Create synthetic thread**,
  **Open synthetic session**, **Observe session**, **Take over session**,
  **Close session** and a canonical session-state line.
- Verified the first synthetic session lifecycle in real UI: thread
  `thread-2b6001ba787449e791a71d16f1d453c6` created through canonical
  `ThreadService.CreateThreadAsync`; session
  `blitz-b80f21918c20410eb0a19a7b79c98ba5` opened active with
  `blitz.open` Guardian permission evaluated/allowed; observation frame
  `frame-66d128b3424e4dd49ad666d7e88d0f10` (sequence 1, `screenshot`);
  takeover set participant `participant-synthetic-takeover`; close set state
  `closed`. Audit: `blitz.session_opened`, `blitz.takeover`,
  `blitz.session_closed`.
- Re-opened a second active synthetic session
  `blitz-b70689152d594aa28841d6102e68f9c…`; donor command
  `say Synthetic Blitz ready` translated canonically to typed `say`,
  capability `blitz.observe`, `requiresReview=false`, `complete=true`.
- Clicked **Dispatch typed command** with approval `approval-1` within that active
  session. Canonical `ActionAck` returned **denied** with receipt
  `operation-re0d3e4f9404ce8a0078684be4c49c…` and reason
  `The exact approval is not valid (approval_not_found)`. Audit
  `blitz.action` outcome `denied`. No OS action was performed.
- Evidence: `blitz-session-controls.png`, `blitz-synthetic-thread.png`,
  `blitz-session-opened.png`, `blitz-session-observed-takeover.png`,
  `blitz-session-closed.png`, `blitz-action-approval-denied.png`,
  `intel.threads.json`, `intel.blitz.json`, `audit-actions.txt`.
- Release build: `Build succeeded, 0 Error(s)`.

## Remaining R-0014 gaps

- The typed dispatch reached canonical but was **denied for approval_not_found**;
  a successful acknowledged `ActionAck` (`ack = acknowledged`, receipt success,
  session sequence increment) was not obtained. The synthetic approval reference
  was not a valid canonical approval; setting up a valid synthetic approval was
  not completed.
- Guardian permission was allowed at open; a **denied-permission enforcement**
  path on open/action was not exercised.
- `recordingEnabled=true` opt-in (policy allows) and inspect/takeover denial
  paths were not exercised.
- Platform-adapter qualification for Linux X11/Wayland, Windows and macOS
  (V10-ADD-047) is not recorded.
- `blitz.session_observed` and `blitz.action` acknowledged audit entries were
  not produced; observed audit has `blitz.action` denied.
- R-0014 remains `ACKNOWLEDGED`, not `READY_FOR_INTEGRATION`.

## Typed dispatch acknowledged with synthetic canonical approval (2026-12-22)

- Added synthetic-fixture **Create synthetic approval** to the Blitz CUI/host.
  It translates `say Synthetic Blitz ready`, requests a canonical Guardian
  approval for `blitz.action` / `F-INTEL` / `blitz.target` target
  `target-synthetic-1@rev-1`, scope local/main/local-owner, risk Medium,
  exact parameters hash matching the translation, and decides it as
  `Approved` (medium risk may be decided by the local-owner caller).
- Verified in the real CUI on the disposable profile:
  - Created synthetic fixture thread `thread-49d4873ca9c04feb1ab7a47bc663de…`
    and opened active Blitz session `blitz-89e5038b099748f787ef7fdcab416c32`.
  - **Create synthetic approval** produced canonical approval
    `approval-389be11132e047fcaa831797229f7314`:
    caller `user:local-owner`, action `blitz.action@10.1.0`, target
    `target-synthetic-1@rev-1`, exact parameters hash `8ffe25db…4b8c58`,
    `state = Approved`, `singleUse = true`.
  - Donor command `say Synthetic Blitz ready` translated to typed `say`
    (`blitz.observe`, `requiresReview=false`, complete).
  - **Dispatch typed command** with that approval produced canonical
    `ActionAck`:
    - action `freefall-8ffe25db4df01b7d`
    - `ack = acknowledged`
    - `sequence = 1` (session observation sequence incremented 0 → 1)
    - `receipt = operation-ed7fc226f5564caeacbc7e625e998a9d6`
    - `reason = none`
  - Audit has `blitz.action` acknowledged; no OS action was sent by the panel.
- Evidence: `blitz-synthetic-approval.png`,
  `blitz-typed-dispatch-acknowledged.png`, `intel.blitz.json`,
  `guardian.authority.json`, `intel.threads.json`, `audit-actions.txt`.
- Release build: `Build succeeded, 0 Error(s)`.

## Remaining R-0014 gaps

- Guardian **denied-permission** path (deny-by-default enforcement) and
  `ActionAck = denied` for review/permission paths were not exercised; the
  prior `approval_not_found` denial remains recorded.
- Recording opt-in (`recordingEnabled=true`) and recording-policy denial were
  not exercised.
- Platform-adapter qualification for Linux X11/Wayland, Windows and macOS
  (V10-ADD-047) is not recorded.
- R-0014 remains `ACKNOWLEDGED`; not `READY_FOR_INTEGRATION`.

## Recording/deny control reopen attempt (2026-12-22)

- Reopened the built candidate on the disposable profile. The Automations shell
  rendered, but the real **Blitz** top-bar control did not open its panel on
  repeated pointer clicks or keyboard activation; the **Task effects** and model
  picker panels opened normally, and the Blitz button showed its tooltip. Because
  the Blitz panel could not be reopened, **Start session recording**,
  recording-policy denial and the **Guardian deny policy layer** transport were
  not exercised; no new screenshots/canonical state were captured for them.
- No OS action was performed. R-0014 remains `ACKNOWLEDGED`.

## Recording opt-in verified; deny-layer UI did not dispatch (2026-12-22)

- Replaced the parameterised deny-policy CUI buttons with explicit
  `blitz.deny-policy` and `blitz.clear-policy` actions.
- Release build: `Build succeeded, 0 Error(s)`.
- Opened the Blitz panel in the real Automations shell (Task effects → Tab →
  Blitz) on the disposable profile and created a new synthetic fixture thread
  `thread-49d4873ca9c04fe1ab7a47bc663deaf2` with active session
  `blitz-db11df8b41dd484abec43de698102151`.
- Clicked **Start session recording** through the CUI:
  canonical `intel.blitz.json` session handle now has
  `recordingEnabled = true`, `recordingClassification = "synthetic-session"`,
  session `state = active`, revision `rev-1`; CUI status showed
  `Opted the synthetic Blitz session into recording; no OS capture was started
  by this product panel.` Evidence: `blitz-recording-enabled.png`,
  `blitz-recording-state.png`.
- **Guardian deny policy layer did not change** in the disposable profile:
  `policyLayers = []` and `policyRevision = 77` after clicking **Set deny
  policy layer** (and Clear); no canonical deny-layer state was written this
  run and no Guardian-denied `blitz.action` re-test followed. No OS action was
  performed by the panel.
- Remaining R-0014 gaps: Guardian deny-by-default enforcement path still not
  verified in real UI; recording-policy denial (`allowRecording=false`) not
  exercised; platform-adapter qualification for Linux X11/Wayland, Windows and
  macOS (V10-ADD-047) still unrecorded. R-0014 remains `ACKNOWLEDGED`.

## Deny-layer retest attempt (2026-12-22)

- After recording opt-in succeeded (above), clicked **Set deny policy layer** on the
  active session panel. Canonical `guardian.authority.json` still reports
  `policyLayers: []` and `policyRevision` unchanged at the value after the
  synthetic approval/recording; the panel status text remained the recording
  opt-in message, so the deny-policy action did not dispatch in this run.
- Thus Guardian deny-by-default permission enforcement and a canonical
  denied-permission `blitz.action` remain unverified. No OS action was performed.
- The recording opt-in state and evidence from the prior section remain valid.

## Guardian deny policy layer and denied dispatch verified (2026-12-22)

- Clicked **Set deny policy layer** at the corrected real pointer coordinate on the
  active session panel. Canonical `guardian.authority.json` now records:
  - `policyLayers = [{ "layer": "synthetic-deny", "allowedScopes": [], "deny": true }]`
  - `policyRevision = 80`
  - CUI policy status: `Canonical Guardian deny policy layer set for synthetic verification.`
  - No OS action was performed.
- Clicked **Dispatch typed command** with the active synthetic session and approved
  synthetic approval. Canonical Guardian denied before operation dispatch; CUI
  showed `No canonical receipt: The principal is not authorised to …`
  (permission denied). No `ActionAck`, receipt, or OS action was produced by
  this step; the earlier acknowledged receipt from before the deny layer remains
  recorded in canonical history.
- Evidence: `blitz-deny-layer-set.png`,
  `blitz-guardian-denied-dispatch.png`, `guardian.authority.json`,
  `intel.blitz.json`, `audit-actions.txt`.
- Release build: `Build succeeded, 0 Error(s)`.

## Remaining R-0014 gaps

- Recording-policy denial (`allowRecording=false`) was not exercised.
- Platform-adapter qualification for Linux X11/Wayland, Windows and macOS
  (V10-ADD-047) is not recorded.
- R-0014 remains `ACKNOWLEDGED`; not `READY_FOR_INTEGRATION`.

## Recording-policy session attempt (2026-12-22)

- Added a synthetic **Open no-recording session** control to the Blitz CUI/host
  using `SessionPolicy("policy-no-recording", ["observe","act"], AllowRecording=false)`.
- Release build: `Build succeeded, 0 Error(s)`.
- On the disposable profile, the current deny policy layer blocked some bridge
  ownership operations (`Blitz bridge unavailable: The principal is not authorised for
  this section ownership operation.`) and the new **Open no-recording session**
  control did not dispatch on repeated clicks in this run; a session with
  `policy.allowRecording=false` was therefore not created and the canonical
  `The session policy does not admit opt-in recording.` denial was not captured.
- No OS capture or action was performed. The previously verified deny layer
  (`synthetic-deny`) remains canonical; `policyRevision = 80`.

## Recording-policy denial verified (2026-12-22)

- Added **Open no-recording session** to the authored Blitz CUI/host, using
  `SessionPolicy("policy-no-recording", ["observe","act"], AllowRecording=false)`.
  Release build: `Build succeeded, 0 Error(s)`.
- After clearing the disposable fixture's earlier `synthetic-deny` layer for this
  isolated check (fixture hygiene; prior deny evidence remains recorded), real UI
  created synthetic fixture thread `thread-49d4873ca9c04fe1ab7a47bc663deaf2`.
- Opened session `blitz-117561a6efaf4bf9bcfa2938749d26cc` from the authored
  **Open no-recording session** control:
  - canonical `policy.allowRecording = false`
  - `handle.recordingEnabled = false`
  - session state `active`, sequence `0`, fallback `native`
  - CUI session line: `active · effective model synthetic-model · 1
    representation(s) · sequence 0 · recording: False · policy: no recording ·
    fallback: native`.
  Evidence: `blitz-no-recording-session-open.png`.
- Clicked **Start session recording** on that session. Canonical Blitz
  `SetRecordingAsync` rejected it; CUI showed
  `blitz.set-recording could not complete: The session policy does not admit
  opt-in recording.` Recording remained `false`; no capture, action or OS
  interaction occurred.
  Evidence: `blitz-recording-policy-denied.png`.
- Prior verified R-0014 flows are unchanged: donor translation/review-required/
  unsupported refusal, synthetic thread + active session, observation/takeover/
  close, synthetic approval + acknowledged dispatch/receipt/sequence `0 → 1`, and
  `synthetic-deny` Guardian policy layer + denied dispatch with no OS action.

## Remaining R-0014 gap

- Platform-adapter qualification for Linux X11/Wayland, Windows and macOS
  (V10-ADD-047) is not recorded. This verification ran on Linux Xvfb/X11 only;
  Wayland, Windows and macOS qualification requires those platform hosts and is
  outside the disposable Linux profile.
- R-0014 therefore remains `ACKNOWLEDGED`, not `READY_FOR_INTEGRATION`.
