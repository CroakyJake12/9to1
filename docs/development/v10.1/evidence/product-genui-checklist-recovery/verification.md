# D-0076: relaunch crash and checklist behaviour

Date: 2026-12-25. Product branch `product/v10.1-production`.

## Root cause

- Trusted Generative UI `HavenToggle` components are created as direct
  `HavenSwitch` controls. The `HavenSwitch` constructor never resolved the shared
  CUI ToggleSwitch theme, so Avalonia applied an empty template and
  `ToggleSwitch.OnApplyTemplate` threw `KeyNotFoundException: Could not find
  control 'PART_MovingKnobs'` when a persisted conversation containing a
  `haven-ui` checklist restored on relaunch.
- The CUI switch template renders only the track and thumb, so the checklist
  item label carried in the `label` property was never shown beside the switch.
- The checklist runtime only patched its status text on toggle; the document's
  toggle `value` reverted the switch after each action. Its Add action was a
  status-only placeholder.
- Structural GenUI patches could not repaint: `GenerativeUiSurface` queued a
  rebuild that reused the retained activity TextBlock while it was still
  parented to the previous StackPanel, so replacing the tree threw.

## Implementation

- `HavenSwitch` now resolves `HavenControlThemeResolver.For(typeof(ToggleSwitch))`
  so direct HavenUI/Generative UI switches use the shared CUI template.
- Both Trusted GenUI renderers (`GenerativeUiSurface` and
  `HavenGenUiSceneSurface`) render a visible row label when `HavenToggle` has a
  `label` property, while keeping toggle state updates and input capture wired.
- `ChecklistTemplateRuntime` patches the toggled item's `value`, updates
  completion status/progress, and implements Add by inserting a real new
  checklist item above the add row and clearing the input. Empty input gives
  clear feedback instead of a false success.
- `GenUiInstanceStore` accepts component `children` Append/Replace patches, with
  full contract validation on the resulting document.
- `GenerativeUiSurface` detaches the retained activity element before attaching
  it to a replacement tree during structural rebuilds.

## Verified through the real product UI

- Guarded Release build of `Haven.Desktop.csproj`: exit 0, peak process tree
  RSS 740 MiB, minimum available memory 17639 MiB.
- Real desktop X11 (`:98`, 1440x920), disposable mode-700 copy of QA profile64
  and its home, product binary from
  `9to1 Workspace/shared/src/Haven.Desktop/bin/x64/Release/net10.0`:
  1. Relaunch of the profile containing the Spaces conversation and persisted
     checklist directive opened successfully with the checklist rendered and
     no `KeyNotFoundException` or unhandled exception. Repeated on three
     additional fresh copies (4 relaunch runs total, all alive with no error).
  2. Checklist rendered all five item labels beside their switches, plus the
     add input, Add button and `5 items` status
     (`relaunch-checklist-labelled.png`).
  3. Clicked the first switch: it stayed checked (accent track, thumb right),
     status became `1 of 5 complete`, and the action summary showed
     `Item completed.`.
  4. Typed `Run final verification` into `Add a new item…` and clicked Add:
     a new labelled switch row appeared above the Add row, the input cleared,
     status became `6 items`, the first switch stayed checked, and the activity
     summary showed `Item added.` (`checklist-toggle-and-add.png`).
  5. Toggled the new item and added `Second added item`: both added rows
     appeared in order, the checked states (first and `Run final verification`)
     were preserved, status became `7 items`, and the process remained alive
     (`checklist-second-add-and-toggle.png`).

## Scope note

Checklist toggle/added-item state is held by the conversation's in-memory
generated UI instance; relaunch recreates the template from the stored message
directive (pre-existing behaviour, unchanged here). The primary interaction was
verified on the native `GenerativeUiSurface` mounted in the Spaces chat; the
matching visible-label update in the scene renderer was implemented alongside it.
