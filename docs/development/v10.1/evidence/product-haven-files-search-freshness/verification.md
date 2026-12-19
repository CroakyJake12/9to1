# Files canonical search freshness — real product workflow (2026-12-19)

## Environment

- Source-built `Haven` Release binary from `v10.1-shared-foundations`, disposable profile `/tmp/opencode/platform-ui-profile`.
- Private `Xvfb :98` at `1440×920×24` with Openbox; shared `:0` and ALORA's `:99` untouched.
- Real pointer/keyboard XTest input after `windowfocus --sync`.

## Workflow observed

1. Open **Boards — Files**; search `Sharing`; press Enter. The canonical search panel showed:
   - **V10 canonical search — 1 indexed result for 'Sharing'.**
   - **V10 Sharing Folder** with **Folder · V10 Sharing Folder · exact anchor**.
2. Clear search; select `V10 Sharing Folder`; **Actions → Rename…**; enter `V10 Updated Source`; **Rename → Accept once**.
3. Search `Sharing` again. The canonical search panel showed the current canonical title **V10 Updated Source** and explicitly disclosed **Updated since search · run Search to refresh this source** instead of dropping the result or silently opening a stale anchor.
4. Screenshot: `haven-search-updated-source.png`.

## Product fix

- `V10FoundationService.SearchAsync` resolves the current canonical resource without revision, rather than resolving the indexed revision and filtering out an updated result.
- `FilesCanonicalSearchResult` now carries `UpdatedSinceSearch` and `CurrentRevision`; the anchor label tells the user to refresh before opening.
- `V10FoundationService.ResolveAnchorAsync` compares the result's indexed revision with the current canonical source revision and returns a neutral `stale` resolution with `The source changed since the search; run Search again to refresh the anchor.`; current permissions/existence are rechecked first.

## Automated evidence

- `FilesCanonicalSearchFreshnessTests.Canonical_search_reports_updated_since_search_and_rejects_a_stale_anchor`: **passed**.
- Targeted Files UI tests (canonical folder/sort surface, role change approval, existing-recipient scope editor): **passed**.
- `Haven.Desktop` Release build: **0 errors** (1 pre-existing WebRtcVadSharp warning).

## Scope

This is the real product-data/search workflow for canonical freshness; independent ALORA acceptance of the full `files.search` surface and reading/search-result expansion beyond the canonical Files owner remain pending.
