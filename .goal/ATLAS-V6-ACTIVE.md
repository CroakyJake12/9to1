# Atlas V6 parity · active checkpoint

Goal: finish the 9to1 Interface Atlas V6 parity pass for remaining applications, screens,
components, themes and interactions. Atlas: `~/Documents/9to1-reference/9to1 Atlas (Latest).html`,
SHA-256 `d105c505626125be84ac15d8f21d0a9367f0891fa68abc9bfad067d7f208471e` (v5.2 content,
107 registered screens, banner v4/v5.2). Authority: `docs/specification/owner-references/
2026-11-27-v6-agent-atlas-v5.2/README.md` and `docs/development/v6-independence-readiness-20261127.md`.
Branch `main`, base `a4091182f`, tree clean apart from an untracked exported transcript.

## Completed this pass

- B1 shared-shell Atlas v5.2 density roles. `CuiFontRole` now carries page, section,
  label, navigation, selected-navigation, field-label and dialog-heading roles;
  `CuiAtlasDensityRoles` (framework/CUI/Themes) is the single definition of their weights
  and resource keys; the Professional, non-high-contrast theme publishes them; the CUI font
  projection resolves them; authored instance values still win. Settings and Explore page
  titles now declare `FontRole="PageTitle"`. Owner exclusions (composer, permission picker,
  message menu, floating panels, document content) are untouched.

## Queue (in order)

1. Author every remaining Atlas page/section title as its role; consume the catalogue-row,
   tile, dialog-action and toolbar grouping metrics through real shared-shell owners.
2. Settings screens: account, models, permissions, apps, storage, mesh, privacy,
   accessibility, notifications, advanced, provider detail.
3. Spaces shell: composer, permissions, emoji, attachments, specialists, assistants.
4. Home model picker, notifications, new tab and its customisation/widgets screens.
5. Boards, Write, Present, Data, Files, Build, Link, Sculpt and remaining app screens.
6. Themes/appearance, components, states, mobile routes and onboarding intelligence.

## Evidence rules

Headless render + unit tests are distinct from native observation. Native inspection of the
changed routes is still outstanding for every visual batch; record it, do not claim it.
