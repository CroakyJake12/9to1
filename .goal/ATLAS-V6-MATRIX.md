# Interface Atlas V6 · verification matrix

Authoritative Atlas: `~/Documents/9to1-reference/9to1 Atlas (Latest).html` — v5.2, 27 November 2026,
SHA-256 `d105c505626125be84ac15d8f21d0a9367f0891fa68abc9bfad067d7f208471e`, 107 registered screens.
Source register: `docs/specification/owner-references/2026-11-27-v6-agent-atlas-v5.2/README.md`.

Nothing in this matrix is claimed as fully verified. Implementation, automated verification and
native observation are recorded separately, and a screen only moves to `NATIVE` after it has been
inspected in the running app.

Status: `TODO` not started · `IMPL` source reviewed against the Atlas · `AUTO` automated checks
exist and pass · `NATIVE` inspected in the running app · `FAIL` known defect · `never` not
natively observed. Owner: a path quoted in source for that exact screen id, else the owning app
project (`app:`), else `unmapped`. Typography: `roles` authored through the Atlas roles,
`literal` still literal weights, `-` no authored CUI owner.

| # | Screen | Atlas title | Owner | App | Tests | Type | Layout | Func | State | Resp | Native |
|--:|---|---|---|---|--:|---|---|---|---|---|
| 1 | `home-apps` | Home · Apps | `Views/Pages/Home/UnifiedHome.cui` | Home | 2 | roles | TODO | TODO | TODO | TODO | never |
| 2 | `home-dashboard` | Home · Dashboard | `Views/Pages/Home/Dashboard.cui`<br>`Views/Pages/Home/UnifiedHome.cui`<br>`Views/Pages/Home/UnifiedHomePage.cs` | Home | 2 | roles | TODO | TODO | TODO | TODO | never |
| 3 | `home-models` | Models · Discover | `Views/Pages/Home/UnifiedHome.cui` | Home | 1 | roles | TODO | TODO | TODO | TODO | never |
| 4 | `home-library` | Home · Library | `Views/Pages/Home/UnifiedHome.cui` | Home | 1 | roles | TODO | TODO | TODO | TODO | never |
| 5 | `home-mesh` | Home · Mesh & devices | `Views/Pages/Home/UnifiedHome.cui` | Home | 1 | roles | TODO | TODO | TODO | TODO | never |
| 6 | `host-newtab` | 9to1 · New Tab | unmapped | Browse | 0 | - | TODO | TODO | TODO | TODO | never |
| 7 | `host-browser` | 9to1 · Browser | unmapped | Browse | 0 | - | TODO | TODO | TODO | TODO | never |
| 8 | `account` | Home · Account & permissions | `Mail/UI/MailWorkspace.cui`<br>`Views/Pages/Home/HomeSettingsCatalog.cs`<br>`Mail/Contracts/MailResults.cs` | Home | 9 | literal | TODO | TODO | TODO | TODO | never |
| 9 | `onboarding` | 9to1 · Welcome | unmapped |  | 0 | - | TODO | TODO | TODO | TODO | never |
| 10 | `home-models-installed` | Models · Installed and saved | app: `shared/src/Haven.Desktop/Views/Pages/Home` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 11 | `home-model-details` | Models · Capability and requirements | app: `shared/src/Haven.Desktop/Views/Pages/Home` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 12 | `host-newtab-customise` | New Tab · Customisation | unmapped | Browse | 0 | - | TODO | TODO | TODO | TODO | never |
| 13 | `host-newtab-widgets` | New Tab · Add a widget | unmapped | Browse | 0 | - | TODO | TODO | TODO | TODO | never |
| 14 | `host-model-picker` | 9to1 · Model picker | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 15 | `host-notifications` | 9to1 · Notifications | app: `shared/src/Haven.Desktop/Views/Pages/Home` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 16 | `boards-ink` | Boards · Draw on the page | app: `Boards/hui/Views/Boards.cui` | Boards | 0 | - | TODO | TODO | TODO | TODO | never |
| 17 | `boards-add` | Boards · Add page or section | app: `Boards/hui/Views/Boards.cui` | Boards | 0 | - | TODO | TODO | TODO | TODO | never |
| 18 | `boards-typing` | Boards · Typing within a block | app: `Boards/hui/Views/Boards.cui` | Boards | 0 | - | TODO | TODO | TODO | TODO | never |
| 19 | `boards-insert` | Boards · Insert a block | app: `Boards/hui/Views/Boards.cui` | Boards | 0 | - | TODO | TODO | TODO | TODO | never |
| 20 | `boards-editor` | Boards · Native page | app: `Boards/hui/Views/Boards.cui` | Boards | 0 | - | TODO | TODO | TODO | TODO | never |
| 21 | `boards-context` | Boards · Block actions | app: `Boards/hui/Views/Boards.cui` | Boards | 0 | - | TODO | TODO | TODO | TODO | never |
| 22 | `boards-recovery` | Boards · Save recovery | app: `Boards/hui/Views/Boards.cui` | Boards | 0 | - | TODO | TODO | TODO | TODO | never |
| 23 | `write-editor` | Write · Page View | app: `shared/src/Haven.Desktop/Views/Pages/Write + apps/Web/Write` | Write | 0 | - | TODO | TODO | TODO | TODO | never |
| 24 | `write-continuous` | Write · Continuous View | app: `shared/src/Haven.Desktop/Views/Pages/Write + apps/Web/Write` | Write | 0 | - | TODO | TODO | TODO | TODO | never |
| 25 | `write-review` | Write · Selection & review | app: `shared/src/Haven.Desktop/Views/Pages/Write + apps/Web/Write` | Write | 0 | - | TODO | TODO | TODO | TODO | never |
| 26 | `present-transitions` | Present · Transitions | app: `shared/src/Haven.Desktop/Views/Pages/Present + apps/Web/Productivity/Present` | Present | 0 | - | TODO | TODO | TODO | TODO | never |
| 27 | `present-actions` | Present · Actions graph | app: `shared/src/Haven.Desktop/Views/Pages/Present + apps/Web/Productivity/Present` | Present | 0 | - | TODO | TODO | TODO | TODO | never |
| 28 | `present-presenter` | Present · Presenter view | app: `shared/src/Haven.Desktop/Views/Pages/Present + apps/Web/Productivity/Present` | Present | 0 | - | TODO | TODO | TODO | TODO | never |
| 29 | `spaces-permissions` | Spaces · Conversation permissions | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 30 | `spaces-emoji` | Spaces · Native emoji picker | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 31 | `spaces-chat` | Spaces · Conversation | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 32 | `spaces-compose` | Spaces · Draft and contextual shelf | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 33 | `spaces-attachments` | Spaces · Attach menu | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 34 | `spaces-running` | Tasks · Run summary and approval | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 35 | `spaces-specialists` | Spaces · Specialists | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 36 | `spaces-assistants` | Assistants · Persistent collaborators | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 37 | `spaces-study` | Study · Learning dashboard | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 38 | `study-subject` | Study · Maths topic tracker | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 39 | `study-topic` | Study · Lesson and Revision Bank | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 40 | `study-session` | Study · Session modes and source policy | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 41 | `cards-study` | Cards · Study overview | app: `Cards` | Cards | 0 | - | TODO | TODO | TODO | TODO | never |
| 42 | `cards-review` | Cards · Focused review | app: `Cards` | Cards | 0 | - | TODO | TODO | TODO | TODO | never |
| 43 | `cards-edit` | Cards · Rich card editor | `Cards/CUI/UI/CardsWorkspace.cui` | Cards | 0 | literal | TODO | TODO | TODO | TODO | never |
| 44 | `spaces-research` | Research · Plan, sources and outputs | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 45 | `spaces-shopping` | Shopping · Requirements and comparison | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 46 | `spaces-manage` | Spaces · Settings and permission scope | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 47 | `spaces-translate` | Translate · Conversational localisation | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 48 | `data` | Data · Spreadsheet | `Views/Pages/Chat/NewChatPage.cs`<br>`Views/Pages/Data/DataPage.Activity.cs`<br>`Views/Pages/Data/DataPage.SharedInk.cs` | Data | 27 | - | TODO | TODO | TODO | TODO | never |
| 49 | `data-approval` | Data · Review an AI mutation | app: `shared/src/Haven.Desktop/Views/Pages/Data` | Data | 0 | - | TODO | TODO | TODO | TODO | never |
| 50 | `files` | Files · Local files and details | `Views/Pages/Games/GamesWorkspacePage.cs`<br>`Views/Pages/Home/HomeSettingsCatalog.cs`<br>`Views/Pages/Home/HomeAppHubCatalogue.cs` | Files | 47 | - | TODO | TODO | TODO | TODO | never |
| 51 | `planner` | Planner · Week and unscheduled tasks | `Views/Pages/Home/HomeAppHubCatalogue.cs`<br>`Views/Pages/Home/HomeSettingsCatalog.cs`<br>`eng/development/test_check_donor_sources.py` | Planner | 2 | - | TODO | TODO | TODO | TODO | never |
| 52 | `automations` | Automations · Draft graph and activation | `Views/Pages/Home/HomePage.axaml.cs`<br>`Views/Pages/Home/HomeAppHubCatalogue.cs`<br>`Views/Pages/Home/HomeSettingsCatalog.cs` | Automations | 7 | - | TODO | TODO | TODO | TODO | never |
| 53 | `forms` | Forms · Assessment builder | `Views/Pages/Forms/FormsPage.cs`<br>`Views/Pages/Home/HomeAppHubCatalogue.cs`<br>`Views/Pages/Home/HomeSettingsCatalog.cs` | Forms | 8 | - | TODO | TODO | TODO | TODO | never |
| 54 | `picture` | Picture · Layered composition | `Views/Pages/Home/HomeSettingsCatalog.cs`<br>`Views/Pages/Home/HomeAppBrandingIcons.cs`<br>`Views/Pages/Settings/SettingsHavenScene.cs` | Picture | 13 | - | TODO | TODO | TODO | TODO | never |
| 55 | `wave` | Wave · Audio timeline and mixer | `Views/Pages/Home/HomeAppHubCatalogue.cs`<br>`Views/Pages/Home/HomeAppsCuiBindings.cs`<br>`Views/Pages/Home/HomeSettingsCatalog.cs` | Wave | 2 | - | TODO | TODO | TODO | TODO | never |
| 56 | `motion` | Motion · Video editing workspace | `Views/Pages/Home/HomeAppHubCatalogue.cs`<br>`Views/Pages/Home/HomeAppsCuiBindings.cs`<br>`Views/Pages/Home/HomeSettingsCatalog.cs` | Motion | 4 | - | TODO | TODO | TODO | TODO | never |
| 57 | `connect-mail` | Connect · Mail and a reply draft | app: `Connect` | Connect | 0 | - | TODO | TODO | TODO | TODO | never |
| 58 | `connect-messages` | Connect · Team conversation | app: `Connect` | Connect | 0 | - | TODO | TODO | TODO | TODO | never |
| 59 | `maps` | Maps · Route and place details | `Views/Pages/Maps/MapsPage.axaml.cs`<br>`Views/Pages/Home/HomeAppHubCatalogue.cs`<br>`Views/Pages/Home/HomeSettingsCatalog.cs` | Maps | 5 | - | TODO | TODO | TODO | TODO | never |
| 60 | `shelf` | Shelf · Curated launch collection | `Views/Pages/Home/HomeSettingsCatalog.cs`<br>`Views/Pages/Home/HomeAppHubCatalogue.cs`<br>`Views/Pages/Home/HomeAppBrandingIcons.cs` | Shelf | 3 | - | TODO | TODO | TODO | TODO | never |
| 61 | `vision-voice` | Vision & Voice · Live session | unmapped | Vision & Voice | 0 | - | TODO | TODO | TODO | TODO | never |
| 62 | `play` | Play · Human and Agent quiz match | `Views/Pages/Chat/NewChatPage.cs`<br>`Views/Pages/Games/GamesWorkspacePage.cs`<br>`Views/Pages/Home/HomeAppHubCatalogue.cs` | Play | 8 | - | TODO | TODO | TODO | TODO | never |
| 63 | `build-code` | Build · Code workspace | app: `Build` | Build | 0 | - | TODO | TODO | TODO | TODO | never |
| 64 | `build-sites` | Build · Sites editor | app: `Build` | Build | 0 | - | TODO | TODO | TODO | TODO | never |
| 65 | `build-stacks` | Build · Stacks conflict review | app: `Build` | Build | 0 | - | TODO | TODO | TODO | TODO | never |
| 66 | `ai-studio` | AI Studio · Agent builder and test | `Views/Pages/Home/HomeSettingsCatalog.cs`<br>`Views/Pages/Home/HomeAppBrandingIcons.cs` | AI Studio | 1 | - | TODO | TODO | TODO | TODO | never |
| 67 | `terminal` | Terminal · Command workspace | `Terminal/Terminal.cui`<br>`Views/Pages/Home/HomeAppHubCatalogue.cs`<br>`Views/Pages/Home/HomeSettingsCatalog.cs` | Terminal | 10 | literal | TODO | TODO | TODO | TODO | never |
| 68 | `mini-computer` | Mini Computer · Virtual machine | `MiniComputer/MiniComputer.cui`<br>`Views/Pages/Home/HomeSettingsCatalog.cs`<br>`Assistants/NativeUI/AssistantsCuiBindings.cs` | Mini Computer | 1 | literal | TODO | TODO | TODO | TODO | never |
| 69 | `games` | Games · Scene and components | `Views/Pages/Home/HomeAppHubCatalogue.cs`<br>`Views/Pages/Home/HomeSettingsCatalog.cs`<br>`eng/development/sprint_integration_preflight.py` | Games | 3 | - | TODO | TODO | TODO | TODO | never |
| 70 | `link-flow` | Link · Continuous Flow document | app: `Flow` | Link | 0 | - | TODO | TODO | TODO | TODO | never |
| 71 | `link-binder` | Link · Binder overview and detail | app: `Flow` | Link | 0 | - | TODO | TODO | TODO | TODO | never |
| 72 | `prototype` | Prototype · Interactive spring explorer | `Views/Pages/Home/HomeSettingsCatalog.cs` | Prototype | 0 | - | TODO | TODO | TODO | TODO | never |
| 73 | `paths` | Paths · Branching learning route | `Views/Pages/Home/HomeAppHubCatalogue.cs`<br>`Views/Pages/Home/HomeSettingsCatalog.cs`<br>`eng/dulche/service/rag.py` | Paths | 0 | - | TODO | TODO | TODO | TODO | never |
| 74 | `replay` | Replay · Historical checkpoint | `Views/Pages/Home/HomeSettingsCatalog.cs`<br>`eng/dulche/linux-vfio/proof_safety.py`<br>`eng/thunder/test_recurrent_cache_plan.py` | Replay | 0 | - | TODO | TODO | TODO | TODO | never |
| 75 | `variants` | Present · Compare Variants | app: `shared/src/Haven.Desktop/Views/Pages/Present + apps/Web/Productivity/Present` | Present | 0 | - | TODO | TODO | TODO | TODO | never |
| 76 | `admin` | 9to1 Admin · People and policy scope | `Views/Pages/Home/HomeAppHubCatalogue.cs`<br>`Views/Pages/Home/HomeSettingsCatalog.cs`<br>`cloud/cake-id-auth/src/auth.ts` | Admin | 3 | - | TODO | TODO | TODO | TODO | never |
| 77 | `os-go` | 9to1OS · Desktop and Go | app: `../9to1 OS` | 9to1OS | 0 | - | TODO | TODO | TODO | TODO | never |
| 78 | `launcher` | Launcher · Mobile home | `Views/Pages/Chat/NewChatPage.cs`<br>`Views/Pages/Home/HomeAppHubCatalogue.cs`<br>`Views/Pages/Home/HomeSettingsCatalog.cs` | Launcher | 3 | - | TODO | TODO | TODO | TODO | never |
| 79 | `appearance` | Appearance · Theme and accent preferences | `Views/Pages/Home/HomeSettingsCatalog.cs`<br>`Views/Pages/Settings/SettingsHavenScene.cs`<br>`Views/Pages/Home/HomeSettingsDestinationPage.cs` | Home | 2 | - | TODO | TODO | TODO | TODO | never |
| 80 | `custom-theme` | Create Theme · Authoring and preview | `Views/Pages/Home/HomeSettingsCatalog.cs`<br>`Views/Pages/Home/HomeSettingsDestinationPage.cs` | Home | 1 | - | TODO | TODO | TODO | TODO | never |
| 81 | `components` | Components · Buttons, inputs and control states | `Studio/HavenOS.Studio/Program.cs`<br>`Studio/HavenOS.Studio/AIStudio/AIStudioApi.cs`<br>`tools/astra-migration/current/custody/verify-failed65-individual-components66d.py` | Home | 7 | - | TODO | TODO | TODO | TODO | never |
| 82 | `states` | States · Recovery and persistence reference | app: `shared/src/Haven.Desktop/Views/Pages/Home` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 83 | `settings-account` | Settings · Account & subscription | `Views/Pages/Home/Settings/HomeAtlasSettingsView.cs` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 84 | `settings-models` | Settings · AI & models | `Views/Pages/Home/HomeSettingsCatalog.cs` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 85 | `settings-permissions` | Settings · Permissions & trust | `Views/Pages/Home/HomeSettingsCatalog.cs`<br>`Views/Pages/Home/Settings/HomeAtlasSettingsView.cs` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 86 | `settings-apps` | Settings · Apps & updates | `Views/Pages/Home/HomeSettingsCatalog.cs`<br>`Views/Pages/Home/Settings/HomeAtlasSettingsView.cs` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 87 | `settings-storage` | Settings · Storage | `Views/Pages/Home/HomeSettingsCatalog.cs` | Home | 1 | - | TODO | TODO | TODO | TODO | never |
| 88 | `settings-mesh` | Settings · Mesh & devices | `Views/Pages/Home/HomeSettingsCatalog.cs`<br>`Views/Pages/Home/Settings/HomeAtlasSettingsView.cs` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 89 | `settings-privacy` | Settings · Privacy | `Views/Pages/Home/HomeSettingsCatalog.cs`<br>`Views/Pages/Home/Settings/HomeAtlasSettingsView.cs` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 90 | `settings-accessibility` | Settings · Accessibility | `Views/Pages/Home/Settings/HomeAtlasSettingsView.cs` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 91 | `settings-notifications` | Settings · Notifications | `Views/Pages/Home/HomeSettingsCatalog.cs`<br>`Views/Pages/Home/Settings/HomeAtlasSettingsView.cs` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 92 | `settings-advanced` | Settings · Advanced | `Views/Pages/Home/HomeSettingsCatalog.cs` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 93 | `settings-provider` | Settings · Provider access detail | `Views/Pages/Home/HomeSettingsCatalog.cs`<br>`Views/Pages/Home/Settings/HomeAtlasSettingsView.cs` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 94 | `mobile-chat` | Mobile · Spaces conversation | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 95 | `mobile-study` | Mobile · Study dashboard | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 96 | `mobile-boards` | Mobile · Boards page drawer | app: `Boards/hui/Views/Boards.cui` | Boards | 0 | - | TODO | TODO | TODO | TODO | never |
| 97 | `mobile-permissions` | Mobile · Conversation permissions | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |
| 98 | `home-assistants` | Home · Assistants | `Views/Pages/Home/UnifiedHome.cui` | Home | 2 | roles | TODO | TODO | TODO | TODO | never |
| 99 | `home-specialists` | Home · Specialists | `Views/Pages/Home/UnifiedHome.cui` | Home | 1 | roles | TODO | TODO | TODO | TODO | never |
| 100 | `collaboration-review` | Present · Review an AI change | app: `shared/src/Haven.Desktop/Views/Pages/Present + apps/Web/Productivity/Present` | Present | 0 | - | TODO | TODO | TODO | TODO | never |
| 101 | `sculpt-workspace` | Sculpt · 3D workspace | unmapped | Sculpt | 0 | - | TODO | TODO | TODO | TODO | never |
| 102 | `theme-reference-comic` | Comic · Owner reference | app: `shared/src/Haven.Desktop/Views/Pages/Home` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 103 | `onboarding-intelligence` | Setup · Choose your intelligence | app: `shared/src/Haven.Desktop/Views/Pages/Home` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 104 | `atlas-v4-review` | v4 review · Start here | app: `shared/src/Haven.Desktop/Views/Pages/Home` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 105 | `atlas-v5-review` | Atlas v5 · Layout review | app: `shared/src/Haven.Desktop/Views/Pages/Home` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 106 | `atlas-v5-coverage` | Atlas v5 · Apps and screens | app: `shared/src/Haven.Desktop/Views/Pages/Home` | Home | 0 | - | TODO | TODO | TODO | TODO | never |
| 107 | `atlas-agent-review` | Agent · Added interface coverage | app: `Spaces/UI` | Spaces | 0 | - | TODO | TODO | TODO | TODO | never |

## Roll-up

- Registered: 107. Implementation reference: 43. Owning app known: 57. Unmapped: 7.
- Route-referencing automated tests: 29 screens (references, not passes).
- Typography through the Atlas roles: 7; still literal: 4; no authored CUI owner: 96.
- Fully verified screens: 0. Natively observed screens: 0.

Verification evidence for this batch: Desktop suite `UnifiedHomeContentTests` 158 tests, 117 pass / 41
fail, with the failure set identical at the unchanged baseline; Spaces `SpacesHomeCuiRenderingTests`
16 pass / 1 pre-existing fail; Browse `BrowseNativeUiTests.Selected_tab*` 1 pass / 1 pre-existing fail.
`Haven.Desktop.Tests` now starts: the test app writes to its own 0700 `HAVEN_DATA_DIR`, and
production credential custody is unchanged (it still refuses an insecure existing root).
