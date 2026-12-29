# Haven desktop CUI inventory · 29 December 2026

Source review at `44a69222fff0b763bd5a4c3b2ca50568f641a53c` and the accompanying Files changes. [Specification V8](../specification/owner-references/2026-12-10-v8/README.md) matched SHA-256 `3f56f8c5def2de7f79b57a6630539e4489511d3a8bc896c3cfc60664045da6d3`. Files scope covers s6.A.ii–vi and s6.B.a.i.2–5. The [25–26 December decisions](../specification/owner-references/2026-12-25-product/README.md) withdraw Atlas and retain the Windows Files layout reference and shared CUI requirements.

## Desktop routes

`App.InitialProductRoute.cs` selects the unified workspace for ordinary Haven. `App.UnifiedWorkspaceHost.cs` supplies the native factories and companion drawers. These findings trace source registrations. Runtime admission, rendering and interaction remain unverified.

| Surface | Route and remaining work |
| --- | --- |
| Files | `FilesBrowseAppContentSession` uses `FilesNativeBrowserSurface` and `FilesBrowser.cui`. This pass moves the sort selector and the setup and recovery controls to CUI bindings. Search, name editing, sharing fields, list host, row context menus and parts of the organisation views still use host-created controls. |
| Planner and Automations | The registered factories open `PlannerWorkspace` with `Planner.cui` and `OriginalAutomationLibraryDesktopPage` with `OriginalAutomationLibrary.cui`. The older scene and AXAML classes serve different code paths. |
| Task inventory, Task activity, Actions, Organise and Work | The unified host supplies CUI drawer views to `BrowseNativeWorkspace`. The separate task-run route mounts `SpaceTaskWidgetPage`. Its file-change review injects a selector and two read-only text boxes. |
| Write, Present and Data | Their Browse sessions construct the actual editor pages. Each still mounts a `HavenSceneControl` for its main scene alongside targeted CUI panels such as shared ink or freehand tools. These are active migration candidates. |
| Voice, Train, Games and Integrations | The registered workspaces and Integrations drawer load CUI documents but supply some ordinary buttons, selectors or fields through `BindAuthoredControl`. Distinguish these controls from specialised content renderers and shared composer mounts. |

## Alternate and retained code

The alternate `MainView` shell has its own Projects, Tasks and Automations routes, including `NativeProjectsPage`, `NativeTasksSpacePage` and `NativeAutomationsPage`. The separate `SpaceTasksDashboardCuiScene` reads the compiled Spaces CUI bundle. No direct unified registration was found for `ActivityLogPage`, `NotesPage`, `NativePlanPage` or `AutomationsPage`. File presence alone does not establish the default launch path. No legacy sources were removed.

## Files verification still required

- In a standard Haven tab, open Files. Visit Recent and return to This device. Check the destination defaults, then change the order with the pointer and keyboard. Confirm the selected item stays selected, sort order changes and the choice survives switching tabs. Sort applies to the displayed page.
- In the alternate Files host with internal folder tabs, choose a date or size order. Switch folders in separate tabs and back. Confirm each tab keeps its choice. The change uses existing in-memory view state.
- In a disposable profile, move only the fixture workspace while Files is closed. Reopen Files. Check the displayed paths, cancel the picker, select the intended matching workspace, then reopen and verify the original content. Check the multiple-match case and the no-match case separately. Only the latter offers a new workspace.
- First use normally provisions the default workspace. If that fails, verify that cancelling or choosing a nonempty folder preserves existing files and that an empty local folder opens through the original setup service.
