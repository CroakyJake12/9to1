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
