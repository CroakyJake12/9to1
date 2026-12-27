# Review Build 12 — 52-item bug tracker

Updated: 2026-12-27T14:35:00Z  
Main base: `a87e29455875edbfce4c4fb4ba6eca244f9fbf9b`  
Tiers: OPEN → WRITTEN → COMPILED → LIVE_VERIFIED → RESTART_VERIFIED → QA_SIGNED → MERGED_PUSHED

| ID | Cat | Owner | Stage | Item | QA ref |
|---|---|---|---|---|---|
| H01 | Haven & CUI | W4 | OPEN | Global Content Width applies across ALL hosted 9to1 surfaces (not just Chat); Content Width is no longer under the toolbar/sidebar switcher and sits in Layout/Display | QA-Haven-01/02 |
| H02 | Haven & CUI | W1 | OPEN | Switching configured models does not ask for permission | QA-Haven-03 |
| H03 | Haven & CUI | W4 | OPEN | Hovering buttons does not unexpectedly tint the background colour | QA-Haven-04 |
| H04 | Haven & CUI | W4 | OPEN | Shared dropdown triggers and popups match normal control proportions | QA-Haven-05 |
| H05 | Haven & CUI | W4 | OPEN | Tab keyboard focus outline highlights the entire tab pill | QA-Haven-02 |
| H06 | Haven & CUI | W4 | OPEN | Scrollbars sit at far right of root page containers (except explicitly inner-scrollable containers) | QA-Haven-16 |
| H07 | Haven & CUI | W4 | OPEN | Sidebars/drawers/panels animate smoothly on open/close and respect Reduce Motion | QA-Haven-17 |
| H08 | Haven & CUI | W1 | OPEN | Home sidebar changes save and reload across a cold restart | QA-Haven-05 |
| H09 | Haven & CUI | W1 | OPEN | Sidebar editor adds/moves dividers, drops items on the exact intended side, and uses a straight-line insertion indicator | QA-Haven-06 |
| H10 | Haven & CUI | W1 | OPEN | Briefing empty state looks clean, balanced and aligned to global content width | QA-Haven-07 |
| H11 | Haven & CUI | W1 | OPEN | Dashboard customisation bar and widget cards use the modern 9UI design language | QA-Haven-08 |
| H12 | Haven & CUI | W1 | OPEN | Models Discover shows 9to1 recommended models and tucks Code filter into More filters | QA-Haven-09 |
| H13 | Haven & CUI | W1 | OPEN | My Models replaces Downloaded Models and lists downloaded local + configured cloud models in Discover card design | QA-Haven-09 |
| H14 | Haven & CUI | W1 | OPEN | Review 11 model-profile auto-setup and accurate context-limit display remain intact for local and cloud models | QA-Haven-09 |
| H15 | Haven & CUI | W1 | OPEN | Home Ask AI routes and sends prompts cleanly instead of showing "check your settings" | QA-Haven-18 |
| H16 | Haven & CUI | W1 | OPEN | Assistants sidebar destination opens an overview grid of all assistants and current activity | QA-Haven-10 |
| H17 | Haven & CUI | W1 | OPEN | Mesh Pair a device screen is clean/uncluttered with single primary action; clicking anywhere on a device tile opens a Device Options modal, not an inline panel | QA-Haven-11 |
| H18 | Haven & CUI | W1 | OPEN | Device Options modal provides working name, icon, chat/files/settings sync toggles, fingerprint/details and revoke with confirmation | QA-Haven-11 |
| H19 | Haven & CUI | W1 | OPEN | Settings & Spaces menus unified under new design language: consistent sliders/navigation spacing, no massive gap/indent before sub-page tiles, dropdowns replace side-by-side buttons, switches replace toggle buttons | QA-Haven-12 |
| H20 | Haven & CUI | W1 | OPEN | Metallic and Western themes are removed from the picker | QA-Haven-13 |
| H21 | Haven & CUI | W1 | OPEN | Bubble, Frosted and Comic theme tiles show yellow ! badge with hover tooltip "This theme is still under construction" | QA-Haven-13 |
| H22 | Haven & CUI | W1 | OPEN | Keybinds allows toggling individual keybinds on/off and binding actions/automations, persisting across restart | QA-Haven-14 |
| H23 | Haven & CUI | W1 | OPEN | Shared Floating AI Bar is wired into Settings | QA-Haven-15 |
| H24 | Haven & CUI | W4 | OPEN | Compile-time CUI guard: duplicate control IDs and missing icon keys fail at build time instead of crashing Haven | QA-Haven-CUI-guard |
| S01 | Spaces | W3 | OPEN | Dragging and dropping files onto the shared compose bar attaches them cleanly through the real file-import path | QA-Spaces-01 |
| S02 | Spaces | W3 | OPEN | Assistants conversation view displays the shared italic thinking/stage-timing log | QA-Spaces-02 |
| S03 | Spaces | W3 | OPEN | Attach menu has full controls/icons, no legacy apps such as "Go", and attached pills render inline with the composer | QA-Spaces-03 |
| S04 | Spaces | W3 | OPEN | Spaces and shared status checks show no false "no local model loaded" warning when a configured cloud model is active | QA-Spaces-04 |
| S05 | Spaces | W3 | OPEN | Emoji picker and formatting toolbar are polished onto modern 9UI (categories/search/icons/outside-click dismissal) | QA-Spaces-05 |
| S06 | Spaces | W3 | OPEN | Study setup streamlined (redundant Start session/New chat removed, My Progress real persisted view) and Space/Assistant setup unified on new design language with dropdowns/switches | QA-Spaces-06/07 |
| W01 | Write | W2 | OPEN | CRITICAL: interacting with Properties, Review and other panels never crashes; repeated open/interact/close cycles exit cleanly | QA-Write-01 |
| W02 | Write | W2 | OPEN | Rich-text paste preserves headings, bold/italic/underline, lists and links | QA-Write-02 |
| W03 | Write | W2 | OPEN | Pasted images preserve and render in Write | QA-Write-02 |
| W04 | Write | W2 | OPEN | Ctrl+B, Ctrl+I and Ctrl+U shortcuts work reliably | QA-Write-03 |
| W05 | Write | W2 | OPEN | Live Markdown triggers work (e.g. "# " → Heading 1, "## " → Heading 2) | QA-Write-03 |
| W06 | Write | W2 | OPEN | Headings 3–6 exist with a clear Edit styles entry point | QA-Write-04 |
| W07 | Write | W2 | OPEN | Font and style toolbar boxes accept direct typing/searching | QA-Write-04 |
| W08 | Write | W2 | OPEN | Toolbar buttons show clear hover highlights | QA-Write-04 |
| W09 | Write | W2 | OPEN | Shared visual Colour Picker + palette replaces the hardcoded 4 named colours | QA-Write-07 |
| W10 | Write | W2 | OPEN | Grammar flags offer actionable replacement suggestions | QA-Write-05 |
| W11 | Write | W2 | OPEN | Real right-click context menu for selected text, links and grammar flags | QA-Write-05 |
| W12 | Write | W2 | OPEN | Line spacing and indentation live in their own Paragraph menu, not under Highlight | QA-Write-08 |
| W13 | Write | W2 | OPEN | Insert opens a compact dropdown that dismisses on outside click (not a fullscreen overlay) | QA-Write-12 |
| W14 | Write | W2 | OPEN | Sections detaches to a floating rounded panel, titles align with 6-dot drag handle and 3-dot menu, clicking any item jumps viewport and caret | QA-Write-06 |
| W15 | Write | W2 | OPEN | Word count, selected view mode and selected section each appear once only | QA-Write-11 |
| W16 | Write | W2 | OPEN | Review panel split into focused lightweight sub-interfaces (Comments / Suggest-mode Review / Proofing) | QA-Write-09 |
| W17 | Write | W2 | OPEN | Document Layout intuitive; entire Open Document tile is clickable | QA-Write-12 |
| W18 | Write | W2 | OPEN | Shared Floating AI Bar wired into Write, centred in usable workspace with real document context | QA-Write-10 |
| W19 | Write | W2 | OPEN | Pen tool provides smooth freeform ink anywhere over the document with a compact pen toolbar (no laggy white canvas box) | QA-Write-13 |
| B01 | Browser Engines | W3 | OPEN | Chromium Google sign-in works without "This browser or app may not be secure" | QA-Browser-01 |
| B02 | Browser Engines | W3 | OPEN | Chromium renders crisply at actual device resolution, DPI/scale and viewport aspect ratio during browsing and resizing | QA-Browser-02 |
| B03 | Browser Engines | W3 | OPEN | Firefox input latency fixed; clicks, typing, scrolling and drag/selection respond promptly at native crisp resolution | QA-Browser-03 |

## Phase 2 addendum (post Gate 1)

- Worker 2: Boards donor parity (rich blocks, hierarchy/links, ink, templates) alongside Connect/MCP/Planner/Automations.
- Worker 3: Canvas (Rnote) donor parity eliminating placeholder tools alongside Frame/Wave, Games UE6.
- Worker 4: Present donor parity alongside Voice & Vision capture and Data context menus.
- Present, Boards, Canvas extend donor-parity rule and reuse Phase 1 shared primitives (rich clipboard, shared CUI Colour Picker, typeable font/style controls, right-click context menus, Floating AI Bar).
- Motion and non-core OAuth connectors remain stretch goals only after core items pass QA.
