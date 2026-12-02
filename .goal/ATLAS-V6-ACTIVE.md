# Atlas V6 parity · active checkpoint

Goal: finish the 9to1 Interface Atlas V6 parity pass for remaining applications, screens,
components, themes and interactions. Atlas: `~/Documents/9to1-reference/9to1 Atlas (Latest).html`,
SHA-256 `d105c505626125be84ac15d8f21d0a9367f0891fa68abc9bfad067d7f208471e` (v5.2, 107 screens).
Authority: `docs/specification/owner-references/2026-11-27-v6-agent-atlas-v5.2/`. `main`; local
commits `959df81f6`, `c0fa18195`, `8744d626d`, `61396e136` (not pushed, see blockers).

## Done

- B1 density roles in the shell: `CuiFontRole` gained PageTitle/SectionTitle/SectionLabel/
  Navigation/SelectedNavigation/FieldLabel/DialogHeading; `CuiAtlasDensityRoles` owns the
  weights; every appearance publishes them; the CUI projection resolves them and an authored
  weight still wins.
- B2/B3 Settings, Explore, Home, Apps, Models, Hubs, Specialists, Dashboard, Train and New
  Tab page titles are `PageTitle`; Settings section titles `SectionTitle`; scope/eyebrow
  labels `SectionLabel`; Settings navigation Navigation 700 / SelectedNavigation 800.
- B4 Spaces rail, conversation rows and switcher use `navigationRole` 700/800, not 750/850.

## Verified

`framework/CUI/Runtime.Tests` 887 tests: 872 pass, 15 fail, the 15 names identical at the
unchanged baseline. `HavenOS.Spaces.Tests` SpacesHomeCuiRenderingTests 16 pass, 1 fail
("Manage Spaces", identical at baseline). Desktop and Spaces compile.

## Blockers

- Push: no configured remote credential/route in this checkout; nothing was accessed.
- `Haven.Desktop.Tests` cannot start (`LinuxProviderSecretStore.DemandPrivate` during App
  init), so authored `.cui` documents lack Desktop-suite coverage here.

## Queue

1. Section titles/labels in remaining authored `.cui` screens (Boards, Data, Files, Write,
   Present, Spaces, Chat, Games, Study, Dulche, Training).
2. Settings destinations, Home picker/notifications, Spaces composer/permissions/attachments.
3. Remaining app screens, mobile routes, onboarding, components and interaction states.
