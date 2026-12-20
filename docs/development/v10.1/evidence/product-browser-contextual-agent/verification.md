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
  showing a dead control. Filed as R-0008 for platform foundation.
