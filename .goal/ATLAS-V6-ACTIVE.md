# Atlas V6 parity · active checkpoint

Goal: finish the 9to1 Interface Atlas V6 parity pass for remaining applications, screens,
components, themes and interactions. Atlas: `~/Documents/9to1-reference/9to1 Atlas (Latest).html`,
SHA-256 `d105c505626125be84ac15d8f21d0a9367f0891fa68abc9bfad067d7f208471e` (v5.2 content,
107 screens). Authority: `docs/specification/owner-references/2026-11-27-v6-agent-atlas-v5.2/`.
Branch `main`; local commit `959df81f6` not pushed (see blockers).

## Completed

- B1 (959df81f6) Atlas v5.2 density roles in the shared shell: `CuiFontRole` gained
  PageTitle/SectionTitle/SectionLabel/Navigation/SelectedNavigation/FieldLabel/
  DialogHeading; `CuiAtlasDensityRoles` is the single weight definition; every appearance
  publishes it; the CUI font projection resolves it; authored weights still win.
- B2 page titles authored as `FontRole="PageTitle"` in Settings, Explore, Home, Apps,
  Models/Discover, Hubs, Specialists, Dashboard, Train, New Tab widgets/shortcuts.
- B2 Settings navigation uses Navigation 700 / SelectedNavigation 800 / SectionLabel 750
  instead of literal 600/700 with no selected weight.
- B3 Settings section titles → SectionTitle (900); scope and eyebrow labels →
  SectionLabel (750).
- B4 Spaces sidebar and switcher navigation use Navigation 700 / SelectedNavigation 800
  instead of 750/850, bound as `navigationRole` and covered by the rendering test.

## Verified

`framework/CUI/Runtime.Tests`: 887 tests, 872 pass, 15 fail; the 15 names are identical at
the unchanged baseline, so no new regression. Desktop and Spaces compile.
`HavenOS.Spaces.Tests`: SpacesHomeCuiRenderingTests 16 pass, 1 fail ("Manage Spaces"),
that failure is identical at the unchanged baseline.

## Blockers

- Push: this checkout has no configured remote credential/route; nothing was accessed.
- `Haven.Desktop.Tests` cannot start here: `LinuxProviderSecretStore.DemandPrivate` fails
  during App init (environment permission), so authored `.cui` documents are only covered by
  the CUI loader tests, not the Desktop suite.

## Queue

1. Section titles and section labels across remaining authored `.cui` screens.
2. Settings destinations: account, models, permissions, apps, storage, mesh, privacy,
   accessibility, notifications, advanced, provider detail.
3. Spaces composer/permissions/emoji/attachments/specialists; Home picker, notifications.
4. Boards, Write, Present, Data, Files, Build, Link, Sculpt, mobile routes, onboarding.
