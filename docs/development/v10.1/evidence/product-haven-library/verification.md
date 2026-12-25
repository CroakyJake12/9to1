# Haven Desktop — Production Home Library V10 integration verification

**Verified:** 2026-12-25T07:49:53.281177+00:00

**Workflow ID:** `product.haven-library-ui.composition-open-favourites-availability-search`

## Integration (production surface, not a Settings card)

- `V10LibraryService` consumes canonical `V10Runtime.HavenLibrary`; registered in `App.axaml.cs`.
- `App.UnifiedWorkspaceHost.CreateHomeLibraryPage` passes it into `HomeLibraryDestinationPage`.
- `HomeLibraryDestinationPage.V10Library.cs` projects canonical V10 state on every real Library `SearchAsync`.
- `Home/UI/Home.cui` now contains `library-v10-integrity` inside the real `library-page` fragment, so the V10 integrity/availability/search contract renders directly on the production **Library** page (`browse://home/library`).

## Real workflow (private Xvfb :97 + Openbox, disposable profile)

1. Launched source-built Haven Release, clicked Continue locally, entered `browse://home/library` in the top address bar and opened the real production Library tab.
2. The real Library page rendered title/description, Recent/Favourites/Shared view buttons, Search Library input, All apps filter, Search/Refresh/More filters, Name/App/Location/Availability/Modified columns, source notice, and the new **V10 Library integrity** panel.
3. V10 panel showed `Search index failure: search failed; this is not proof you have no files` and canonical summary: View Recent/Recent, Favourites, Shared; query `zzz`; columns `[Name, App, Location, Availability, Last opened]`; row identities/availability; favourite add/remove without moving; shared discoverable/accessibility and revocation removes previews/metadata with no false empty replacement; states Saved locally/Synced/Sync pending/Cloud only/Source missing/Access denied with recovery routes and truthful offline; rename/move resolves artifact identity. Screenshot `library-v10-rendered.png`.
4. The real page disclosed `Boards: The original local library is not accessible to this operating-system user. Preserve it and repair access. Files: Set up Files in Home before browsing its folder references.` The V10 panel correctly presented this as an index failure rather than proof of no files.
5. Clicked **Favourites**: real view switched and the V10 summary changed to `View Favourites/Recent, Favourites, Shared` — `library-v10-favourites.png`.
6. Clicked **Shared**: real view switched and the V10 summary changed to `View Shared/Recent, Favourites, Shared` with shared/revocation data — `library-v10-shared.png`.
7. Relaunched against the same profile, reopened `browse://home/library`, and observed the production Library page + V10 integrity panel reloaded; final desktop log contained no exception/failure lines.

## Verification commands

- `dotnet build "9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj" -c Release -m:4 --nologo` → **0 errors**, 1 pre-existing WebRtcVadSharp warning (`desktop-release-build.txt`).
- V10 Host runtime verification: **327/327 passed** (`docs/development/v10.1/evidence/runtime-verification.json`).

## Limits (not claimed)

- This is the real production Home Library page, but the fresh profile had no accessible Boards/Files source, so it displayed a real source/index failure and no artifact rows could be opened or favourited.
- No-results UI with accessible items was not reached because the source index failed; no-results and index-failure logic are runtime-verified.
- Connected-project hub presentation (`V10-REQ-02331`) remains foundation-verified only, not integrated into a production hub surface.
- Actual artifact opening, favourite mutation, shared revocation and narrow layout of the V10 panel were not exercised in this UI run.
- Complete acceptance and independent QA remain pending (independent QA 0/2,978 VERIFIED).
