# Haven correction pass — 28 December 2026

This isolated branch addresses a subset of the owner’s current Haven defect list. It does not modify main, the installed app or the active profile. No deployment was performed.

## Exact revisions and build evidence

- Base: `73a3d9e53e5bcf2f0bcb604a26996ebdc1a14220`.
- First interaction candidate: `7d1bb461cadf672f8ef1ebc9f459abe3fd804162`.
- Second interaction candidate: `52016af7387521080ad3dc47985c6161319830d8`.
- Desktop `Haven.Desktop.csproj`, Release `net10.0`, `-m:1`, `UseSharedCompilation=false`, `EnableWindowsTargeting=true`, under the existing serial SDK lock and an 8 GiB available-memory guard. Both builds exited 0. Second build 171.7s; min available 68,533 MiB; 1 pre-existing WebRtcVadSharp native-platform warning, 0 errors. No automated code-test suite was run (owner interaction-first directive).
- Missing new-worktree XamlX and Avalonia.DBus sources were populated only in this isolated tree from locally pinned Git archives, not downloaded or copied as mutable dependencies.
- Actual source-built Haven apphost, 1280×800 private authenticated Xvfb/Openbox, separate mode-700 HOME/XDG/HAVEN_DATA_DIR, local onboarding with no model download, no account/credential usage. Closed each exercised app normally with exit 0. Captures are real application screenshots. Private evidence directory: `~/.local/state/9to1-operations/terra-haven-evidence-20261228/`; second candidate screenshots and receipt in `52016af73/`.

## Actual interaction outcomes

| Scenario | Observed outcome | Evidence |
|---|---|---|
| First candidate Home sidebar editor: select Dashboard then click same row again | First click shows Edit shortcut; second returns Add to sidebar | `first.png`, `second.png` |
| First candidate regular profile control present/absent | Normal toolbar profile opens menu; redundant top ellipsis absent. Removing Profile through real toolbar editor and Save makes a single top fallback visible, which opens the menu | `profile.png`, `fallback_saved.png`, `fallback_open.png` |
| Second candidate Natural→Wide by dragging actual slider | Wide remains selected; Home content expands without reducing shell or sidebar | `52016af73/layout_before.png`, `width_drag_wide.png`, `home_saved.png` |
| Second candidate add Files shortcut and Save | `Sidebar saved` appears; Files shows in Home navigation | `52016af73/sidebar_dirty.png`, `sidebar_saved.png`, `home_saved.png` |
| Second candidate cold reopen (normal close then repeat launch, same disposable profile) | Wide and Files both persisted; Glow theme also retained | `52016af73/cold_width.png`, `cold_home.png` |
| Second candidate Professional dark ordinary and explicit outline hover | Hover Briefing fills only its row, while edit icon shows outline only; main workspace unchanged | `52016af73/home_idle.png`, `hover_default.png`, `hover_outline.png` |
| Second candidate Professional tooltip | Actual profile tooltip background dominant pixel reduced from RGB(59,59,61) to RGB(50,51,53); unchanged text dominant RGB(226,226,226) | `tooltip.png`, `52016af73/tooltip_new.png` |
| Second candidate Voice settings | Search and select Voice, canonical panel renders real zero local custom profiles; existing Vision & Voice destination remains visibly unavailable rather than presenting fake controls | `52016af73/voice_panel.png` |
| Second candidate Glow theme | Theme switched through normal settings. Default row fill and separate Outline retained; accessibility dropdown and tooltip readable, with distinct theme layering | `52016af73/glow_theme_selected.png`, `glow_hover_default.png`, `glow_hover_outline.png`, `glow_dropdown.png`, `glow_tooltip.png` |

## Scope remaining / not established

- Owner’s existing-profile width/sidebar failure remains unproven. Two fresh private profiles save and cold-reopen successfully. Pending width status and explicit refusal messages now preserve guarded storage ownership. The actual failure/refusal path was not induced against real or synthetic ownership records; do not claim it fixed the owner's precise cause.
- User-authored permission prompts outside these layout paths remain to diagnose. Existing-profile ownership, external/model authorization and storage guards were not weakened.
- Shared explicit HoverTint modes compile and render in Home. Files-specific opt-in is in a separate worker’s branch, requiring combined-candidate verification. Other CUI controls and other themes not fully audited.
- Dropdown rows in the examined interface-scale selector were compact and readable in Professional and Glow; no unconditional global size/icon change. Specific problematic dropdowns must be audited individually with actual apps and semantic icons.
- Voice conversion is a scoped read-only migration; other legacy HUI settings (providers, privacy, extensions, security and shared app settings) still need owner-preserving migrations. No incomplete fake settings were added.
- Narrow-window normal profile access verified down to the native desktop minimum 720px; fallback verified using supported toolbar editing. Sub-720 desktop width not exercised.
- No whole-product UI acceptance score, release acceptance, main integration or deployment is claimed.
