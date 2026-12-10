# Atlas V6 parity · active checkpoint

Goal: finish the Atlas V6 parity pass for the remaining screens, components, themes and
interactions. Atlas: `~/Documents/9to1-reference/9to1 Atlas (Latest).html`, SHA-256
`d105c505626125be84ac15d8f21d0a9367f0891fa68abc9bfad067d7f208471e` (v5.2, 107 screens).
Authority: `docs/specification/owner-references/2026-11-27-v6-agent-atlas-v5.2/`. `main`;
local commits `959df81f6`..`9c7887eb3` (not pushed; see blockers).

## Done

- B1 density roles: `CuiFontRole` gained the seven Atlas roles, `CuiAtlasDensityRoles`
  owns their weights, every appearance publishes them, the CUI projection resolves them
  and an authored weight still wins.
- B2/B3 page titles in Settings, Explore, Home, Apps, Models, Hubs, Specialists,
  Dashboard, Train, New Tab are `PageTitle`; Settings section titles `SectionTitle`,
  scope/eyebrow labels `SectionLabel`, navigation 700/800.
- B4 Spaces rail, conversation rows, switcher: `navigationRole` 700/800, not 750/850.
- B5 `PageTitle` on Write, Present, Picture, Home Library, accent palette, Model
  settings, Spaces organisation, Wave, preference recovery, Files setup/recovery.

## Verified

`framework/CUI/Runtime.Tests` 887 tests: 872 pass, 15 fail, names identical to the
unchanged baseline. SpacesHomeCuiRenderingTests 16 pass, 1 fail ("Manage Spaces",
identical to baseline). Desktop and Spaces compile. B5 `.cui` files are runtime-parsed;
the CUI loader tests cover the role, not those screens.

## Blockers

- Push: no configured remote credential/route here; nothing was accessed.
- `Haven.Desktop.Tests` cannot start (`LinuxProviderSecretStore.DemandPrivate` at App
  init), so it cannot cover authored `.cui` screens here.

## Queue

1. Section titles/labels in remaining `.cui` screens (Boards, Data, Files, Chat, Games,
   Study, Dulche, Training, ThemeCreator, onboarding).
2. Settings destinations, Home picker/notifications, Spaces composer.
3. Remaining app screens, mobile routes and interaction states.
