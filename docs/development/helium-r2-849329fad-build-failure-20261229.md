# Helium R2 Guarded Build Failure Receipt — `849329fad48e477e62400a3f51d9df387113fb6c`

- **Branch:** `helium/cui-coordination-r2-20261229`
- **Commit built:** `849329fad48e477e62400a3f51d9df387113fb6c`
- **SDK slot acquired:** `2026-12-29T00:39:38Z`
- **SDK slot finished & released:** `2026-12-29T00:42:18Z` (`LOCK_FREE` verified immediately; not reacquired)
- **Guard result:** `exit_code: 1`, `seconds: 160.3`, `min_mem_available_mib: 16383`, `peak_process_tree_rss_mib: 764`, `floor_mib: 8192`
- **Submodules cloned locally (exact gitlink SHAs):**
  - `Avalonia.DBus` -> `864a05282841bf04006890f04d11d60d1a046aa9`
  - `XamlX` -> `009d4815470cf4bf71d1adbb633a5d81dcb2bb52`
- **Warnings:** 1 pre-existing (`WebRtcVadSharp` AnyCPU/x64)
- **Errors (3, all in `Haven.Desktop` net10.0; zero CUI/XAML errors):**
  1. `AssistantTeamsPanel.cs(213,36): error CS1061: 'AssistantCatalogueObservation' does not contain a definition for 'Availability'`
  2. `AssistantTeamsPanel.cs(317,17): error CS0103: The name 'bound' does not exist in the current context`
  3. `ChatSpacePage.ModeAndMentions.cs(819,27): error CS1061: 'AssistantCatalogueObservation' does not contain a definition for 'Availability'`
- **Raw build log preserved on host:** `/tmp/helium-r2-8493-build-20261229/build.log` (mode `700` dir)
- **Follow-up source fix (same branch, NOT yet rebuilt):**
  - Replaced `catalogue.Availability` with `catalogue.HostCapabilities` (`AssistantCanonicalContracts.cs:79`, `AssistantCapabilityObservation.Reason`).
  - Replaced out-of-scope `bound` with `draft.ConversationId` in `AssistantTeamsPanel.SaveAsync`.
