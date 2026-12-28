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
- Ordinary local Files folder creation prompts are reproduced and diagnosed below. A trusted human-vs-programmatic invocation contract is absent in this reviewed path, so changing permission policy would risk bypassing real AI/external authorization. No permission policy was changed. Existing-profile ownership, external/model authorization and storage guards remain intact.
- Shared explicit HoverTint modes compile and render in Home. Files-specific opt-in is in a separate worker’s branch, requiring combined-candidate verification. Other CUI controls and other themes not fully audited.
- Dropdown rows in the examined interface-scale selector were compact and readable in Professional and Glow; no unconditional global size/icon change. Specific problematic dropdowns must be audited individually with actual apps and semantic icons.
- Voice conversion is a scoped read-only migration; other legacy HUI settings (providers, privacy, extensions, security and shared app settings) still need owner-preserving migrations. No incomplete fake settings were added.
- Narrow-window normal profile access verified down to the native desktop minimum 720px; fallback verified using supported toolbar editing. Sub-720 desktop width not exercised.
- No whole-product UI acceptance score, release acceptance, main integration or deployment is claimed.


## Ordinary local Files action — exact reproduced permission interruption

On the already built second candidate, in the same private profile, open Files from Home, select the Write library under This device, choose New → Folder, type `Terra permission fixture`, and click Create folder. Actual Home review asks “Allow Files to create this folder?” with “Requested by You” and “It has effects outside this workspace.” Details identify the local-profile actor, one exact `files.item` scope and Files as the target app. Declining produces “Folder was not created. Home did not grant this request.” The private directory `home/Documents/9to1/Write/Terra permission fixture` was confirmed absent. No real owner or external files were involved. Capture evidence in `52016af73/`: `permission_write_library.png`, `permission_new_menu.png`, `permission_folder_prompt.png`, `permission_folder_result.png`, `permission_folder_details.png`, and `permission_folder_declined.png`.

The action catalog's `FilesServiceActionCatalog.Mutate` classifies even routine local CreateFolder as having external side effects. `FilesNativeBrowserActionPolicySource` then mandates per-action review. This is the same broad catalog/policy as general Files actions, not a classification restricted to verified local human gestures. `FilesNativeBrowserSurface.DispatchAsync` (public CUI action dispatcher, line 692) retains the original authenticated actor, current page/selection and mutation session. Its native mutation preparation (line 1044) calls `FilesNativeBrowserService.Mutations.cs` which validates the exact revision, physical directory and canonical resource scope, calls `AuthorizeForActorAsync` (line 910), and requires `BeginExecutionCapabilityAsync` (line 948) before publication. These fences are correct and kept.

The CUI `ICuiActionDispatcher` contract in `framework/CUI/Core/CuiRuntimeContracts.cs` receives a command, parameter and cancellation token; its optional lifetime contract explicitly does not attest authority or trusted identity. `CuiControlLoader` routes actual Button/MenuItem events (line 1412), keyboard submit, and authored effects to the host dispatch pipeline (line 990). Native routed Click arguments are also raisable programmatically. Neither the actor name nor the retained UI context establishes that a human performed the gesture. No existing trusted one-shot provenance contract has been found for this path.

Recommended follow-up, not implemented here: design a distinct host-authenticated native-human invocation whose unforgeable, one-shot proof is bound to the exact live UI/session/actor, resource/revision, arguments digest and routine local action; expire it on replacement, closure or mutation. It must not be a markup parameter, public boolean, caller-declared origin, generic native-click flag, or automatic approval. A trusted human submission could itself provide the narrowly scoped authorization for this reversible local action, still passing Home's policy/capability/commit fences. Agent, automated, external, stale, out-of-scope, destructive and security-sensitive routes keep their current authorization requirements. Before changing classification, verify this provenance implementation in the actual app and prove untrusted callers still cannot authorize the same operation. Until that trusted contract exists, retain the explicit prompt. No source authorization or broker changes were made in this investigation.
