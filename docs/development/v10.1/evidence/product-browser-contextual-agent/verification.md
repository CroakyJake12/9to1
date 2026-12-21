# Haven/browser contextual agent in the shared CUI composer — product verification

**Date:** 2026-12-20
**Request:** R-0005 / C-0005 (V10-REQ-00506)
**Surface:** `browser.contextual-agent`

## Implemented in the production Browse workspace

- Added `V10HavenBrowserContextService`, the product projection of canonical
  `IHavenBrowserContextService` (`rt.HavenBrowserContexts`). It forwards
  start/inspect/target details/remove/operation selection/navigation invalidation/
  fresh target/filter to the canonical service using the runtime owner context and
  owns no browser-context state.
- Added `BrowserContextualAgentHost` (registered in `App.UnifiedWorkspaceHost`)
  and mounted the single shared `ChatComposerCuiView` into the production
  `BrowseNativeWorkspace` top-bar **Context agent** entry through a narrow
  `Object Type="contextual.agent"` host. The same `ChatComposer.cui`/bindings
  render in the shared composer for Haven spaces chat.
- `BrowserContextualAgentSource` implements the optional
  `IChatComposerHavenContext` port over the canonical service. It owns only the
  live draft/presentation projection.
- Extended the shared canonical composer CUI and bindings with:
  - an explicit row of rounded context pills above the composer input, with
    item-type icon before title, actual identity (`kind:itemId`), and distinct
    **Details** and **Remove** actions;
  - a details panel showing state, captured revision, available scope/scope state,
    neutral denied-source note (captured source is never shown when canonical
    returns null), captured source when available, permitted operations, browser
    operations and stale recovery;
  - three separate browser operation choices: **Read the page**, **Control the
    current tab**, **Operate selected tabs**;
  - a fresh-target chooser with a search input bound to canonical contextual
    option filtering and fresh choices returned by canonical filtering;
  - stale message and instruction retention.
- Added item-type `context-*.svg` CUI assets (tab/Group/workspace/artifact).

## Real UI verification

Private Xvfb `:98` (1440×920) + Openbox; fresh disposable profile
`/tmp/haven-r0005b-home` / `/tmp/haven-r0005b-profile`; source-built Haven
Release binary.

1. Opened a real web tab through the shell address field
   (`https://example.com/`, Firefox/Gecko engine unavailable, Chromium explicitly
   offered). Selected tab is `Example.com`.
2. Clicked **Context agent** in the shell top bar. The shared composer opened
   with the canonical controls (`Aa`, emoji, options sliders, send arrow) and two
   explicit rounded pills:
   - `Example.com` with the tab item-type icon before the title, `tab:` identity
     and distinct **Details** / **×** actions;
   - `Browse workspace` with the workspace item-type icon, `workspace:` identity
     and distinct **Details** / **×** actions.
   Status: **“2 explicit browser context targets attached: Example.com, Browse workspace.”**
   Evidence: `contextual-agent-composer.png`.
3. Opened **Details** on `Example.com`. The canonical details showed
   `Tab`, identity, `Current`, captured revision, `Available scope: target-only · available`,
   neutral access note, **Captured source** `Page 'Example.com' at https://example.com/.`,
   permitted operations and the three separate browser operation buttons.
4. Toggled browser operations in the real composer:
   - **Read the page** and **Control the current tab** each toggled
     independently through canonical `SelectOperationsAsync`; the check indicator
     and permitted operations updated while the other choices stayed separate.
   Evidence: `contextual-agent-operations.png` (`Control the current tab`
   selected; `Read the page` and `Operate selected tabs` not selected).
5. Navigated the selected tab to `https://example.org/` through the shell address
   field. Canonical `InvalidateTargetAsync` marked the tab target stale; the panel
   status showed **“A context target is stale after navigation; choose a fresh
   target. Your instruction is preserved.”** The draft instruction remained
   unchanged, and the fresh-target chooser appeared with its filter input.
   Evidence: `contextual-agent-stale-fresh.png`.
6. Removed a pill earlier through its dedicated **×** action: canonical
   `RemoveTargetAsync` removed only that target, the remaining target stayed, and
   the instruction was retained (**“No browser context targets remain; the draft
   instruction is retained.”**).

## Limits / follow-ups

- Contextual option filtering is wired to canonical `FilterContextOptionsAsync`
  and its fresh choices are projected from the returned canonical candidates. In
  this Xvfb run the CUI fresh-search input did not accept XTest keyboard focus,
  so query-driven narrowing of the displayed fresh choices is not
  interaction-verified here; the foundation verified query filtering and the
  product source/bindings call the canonical filtered result.
- A fresh-target choice refresh was not selected in this run because the fresh
  choice rows were below the bottom of the 920px test window; the canonical
  `RefreshTargetAsync` path and stale instruction retention are wired.
- Canonical denied scope was foundation-verified; the product details renderer
  hides captured source when canonical returns null and shows the neutral access
  note. No product UI flow creates a second principal/revoked grant in this fresh
  profile, so the denied rendering remains code-path plus foundation verified.
- **Missing foundation capability:** the canonical
  `IHavenBrowserContextService` has no `AddTargetAsync` (adding a new explicit
  target after start) or canonical draft-instruction update. The browser composer
  therefore honestly withholds the `+`/Attach control (`HasAdd=false`) rather than
  showing a dead control. Filed as R-0024 for platform foundation.

## R-0024 explicit target addition and draft-update integration (2026-12-21)

**Request:** R-0024 / C-0023 (V10-REQ-00506), foundation delivery
`43ed19389` in `rt.HavenBrowserContexts/HavenBrowserContextService`.

- `V10HavenBrowserContextService` now forwards canonical `AddTargetAsync` and
  `UpdateDraftInstructionAsync` with the runtime owner context.
- `BrowserContextualAgentSource` now exposes `HasAdd=true` after start and opens
  the shared-composer **+**/Attach chooser through `IChatComposerHavenContext`.
- The attach chooser projects available tab/Group/workspace/artifact candidates
  through canonical `FilterContextOptionsAsync`, excludes already attached pills,
  and adds the chosen target through canonical `AddTargetAsync`. It shows an
  honest empty message when no browser targets remain.
- Typed draft changes call canonical `UpdateDraftInstructionAsync` (coalesced) and
  the pending draft write is awaited before explicit target addition, removal,
  operation changes, fresh-target refresh and navigation invalidation.
- Extended the shared CUI composer (`ChatComposer.cui` + composer bindings) with
  the real **+**/Attach button state and an authored attach panel containing
  heading, close action, filter input, message and explicit target rows.
- `Haven.Desktop` Release build: **Build succeeded, 0 errors** with the guarded
  build helper. Final product commit `f2be198f9` rebased onto platform main
  `db887d3b5`; Release rebuild succeeded 0 errors and the full UI sequence was
  re-run on fresh profile `/tmp/opencode/haven-r0024c-home` +
  `/tmp/opencode/haven-r0024c-profile` with the same result (3 targets, typed
  draft retained, stale target on navigation, fresh chooser, and Read-only
  operation selection). Final evidence: `contextual-agent-final-stale-details.png`
  and `intel.haven-browser-context.final.json`.

### Real product UI verification

Private Xvfb `:98`; source-built Haven Release binary; brand-new disposable
profile `/tmp/opencode/haven-r0024b-home` + `/tmp/opencode/haven-r0024b-profile`.
Controlled local fixture content was served only from `127.0.0.1:8765`
(`alpha.html`, `beta.html`, `gamma.html`); no external target was opened. The
private runtime has no Firefox/Gecko engine and Chromium did not start, so the
tabs retained their real identity/address metadata and the canonical captured
source fell back to `Page '127.0.0.1' at <local fixture URL>.`.

1. Opened **New Tab**, navigated the shell address field to
   `http://127.0.0.1:8765/alpha.html`, added a second tab and navigated it to
   `http://127.0.0.1:8765/beta.html`.
2. Clicked **Context agent** in the shell top bar. The shared composer opened
   with 2 explicit pills (selected beta tab identity `tab:f7b59eb5…` and
   `Browse workspace`), the draft `Ask about this page.` and the new **+**
   button.
3. Clicked **+**. The attach panel opened with **Attach browser context**, its
   close action, filter input and one remaining explicit candidate:
   `127.0.0.1 · tab · tab:de3bd90abef94c428833a768af91fcf3` (the alpha tab).
   Evidence: `contextual-agent-attach-open.png`.
4. Selected the composer draft, typed `Review alpha fixture before navigating`,
   and confirmed canonical persistence:
   `draftInstruction = "Review alpha fixture before navigating"` while both
   existing pills remained intact. The audit contained
   `haven_context.draft_instruction_updated`.
5. Clicked the candidate in the attach panel. The shared composer rendered 3
   explicit pills (beta tab, Browse workspace and the newly added alpha tab) and
   retained the typed draft. The attach panel reported **“No more browser targets
   are available to attach.”** Canonical state contains the appended
   `tab:de3bd90a…` target and retains `readPage=true`,
   `controlCurrentTab=false`, `operateSelectedTabs=false`. The audit contained
   `haven_context.target_added`.
   Evidence: `contextual-agent-target-added.png`.
6. Closed the attach panel, then navigated the selected beta tab to
   `http://127.0.0.1:8765/gamma.html` through the shell address field.
   Canonical `haven_context.target_stale` marked the beta tab target stale and
   requested a fresh target; the shared composer kept the unsent draft
   `Review alpha fixture before navigating`, displayed **“A context target is
   stale after navigation; choose a fresh target. Your instruction is
   preserved.”**, and showed the fresh-target chooser.
   Evidence: `contextual-agent-draft-navigation-stale.png`.
7. Opened **Details** on the stale pill. The panel showed the **Stale** state and
   stale explanation, `Available scope: target-only · available`, **Browser
   operations** with **Read the page** selected and **Control the current tab** /
   **Operate selected tabs** still unselected, and the fresh-target filter/list.
   Evidence: `contextual-agent-stale-details-operations.png`.
8. Persisted canonical state (copied alongside as
   `intel.haven-browser-context.json`) confirms one context
   `browser-context-5adfa20d368a4610b60c171c4e86dae9`, the retained typed
   draft, the three targets including the appended alpha tab, the stale beta tab
   with its navigation explanation, `freshTargetRequested=true`, and
   `readPage=true` / `controlCurrentTab=false` / `operateSelectedTabs=false`.
   Audit actions recorded: `haven_context.opened`,
   `haven_context.target_added`, `haven_context.draft_instruction_updated`
   (coalesced) and `haven_context.target_stale`. No send action occurred.

### Limits / defects

- **Renderer unavailable in this private environment:** Firefox/Gecko is not
  installed and the offered Chromium backend could not start. The target pills,
  captured revision/address, stale navigation, draft and operation choices were
  exercised with real tab identity/address metadata and local fixture URLs, but
  page DOM text extraction and Chromium-rendered fixture content are not
  interaction-verified here.
- **Denied source capability remains foundation-verified:** this disposable local
  profile runs as the device owner, so a resource-scoped denied account or
  revoked grant is not present in the real UI. Operation capabilities not
  granted by default (**Control the current tab**, **Operate selected tabs**)
  stayed unselected and `false` in canonical state before and after target
  addition and navigation; neutral denied-source rendering was not re-exercised in
  this pass.
- Observed in the first run: when **Details** was already open during navigation,
  the panel kept its previous `Current` state until it was closed and reopened;
  the pill `Stale` state, top stale message, fresh chooser and retained draft
  updated immediately. The fresh run opened Details after navigation and showed
  the canonical stale details correctly.
