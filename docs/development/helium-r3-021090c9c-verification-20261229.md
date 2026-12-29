# Helium R3 + Empty-Setup Verification — `021090c9c1eca05754c394bdf3dc1a2da6ff1d45`

- **Branch:** `helium/cui-empty-setup-r3-epoch-20261229` (`021090c9c1eca05754c394bdf3dc1a2da6ff1d45`, preserved untouched)
- **Guard:** `OK`, `exit_code=0`, `169.7s`, 0 errors / 1 warning, `min_mem_available_mib=18416`, `peak_process_tree_rss_mib=831`, `floor_mib=8192`
- **Assembly:** `bin/x64/Release/net10.0/Haven.dll` SHA-256 `9a9a25ebbae09d1c9e574dddbaaf3ae37f02c431545e6eb3b486ea93b46bb25c`, MVID `dccc60bc-eb0f-4201-8216-e482ca9e3f53`
- **Profiles:** fresh closed clones on isolated `:197`, no provider, `unverified` items noted honestly below.

## Verified PASS
1. **Immediate `Packet.txt` + `@Cedar` + capabilities DB handoff (`03-swarm-immediate.png`):** real GTK portal picker attached `Packet.txt` (`6f2e335b…`, 93 B, SHA-256 `d940fe2b…`) onto `69aab655`; immediate `Swarm` switch showed `Packet.txt`, `@Cedar` text, named `Cedar [Lead]` / `Maple [Set lead]`, `Save swarm` enabled, 0 duplicate rows (`convs=4`). Saved `rev=9` → Recents unblocked (`e581dd46` round-trip) → `Single Model` `rev=10` restoring `Packet.txt`, `Web Search`, `Current time`, `9to1 Haven`, `@Cedar`. Closed SQLite retains both capability IDs (`372588d5…`, `8658106c…`); tool chips are not rendered on `ChatSpacePage` composer (separate parity item).
2. **Retained Team route → empty `New chat` → `Team` peek-back (`09`/`10` PNG):** no `"The Team chat selection changed"` error, cold `Cedar`/`Maple` rendered, `Save team` disabled, 0 new DB rows (`convs=4, teams=1`).
3. **1st-click empty 0-message `Swarm` save (`13-swarm-saved-first-click.png`):** `Maple` kept save disabled until `Cedar` `Set lead`; single click saved 0-message `3d078cc7-e9b8-4ba4-9c47-666814c57686` + root branch `50792f67…` (`rev=1, single_model=0, mode=1, msgs=0, convs=5`), `Single Model` → `rev=2, single_model=1`, compatibility `Team chat` row cleared cleanly (`15-compat-team-row.png`).
4. **Cold reopen (`run2`) & ordinary tab close:** `3d078cc7` → `Swarm` `rev=3` (`21-r2-3d07-swarm-cold.png`), `69aab655` `Packet.txt` (`22-r2-69aab-packet-cold.png`), ordinary tab close `X` closed cleanly to Explore with no `"Tab still open"` (`23-r2-tab-closed.png`). `RUN1_EXIT=0`, `RUN2_EXIT=0`, `cleanShutdown=true`, `recentUncleanStarts=[]`, SQLite `integrity=ok`.
5. **Internal deep links on compiled `021090c9c` (`deeplink/`):** typed directly in the private app's own address bar (`BrowseChrome.NavigateAsync`), fresh clone `/tmp/helium-r3-0210-deeplink-profile-20261229`:
   - `9to1://spaces/selected/b1000000-0000-0000-0000-000000000005/team-chat/3d078cc7-e9b8-4ba4-9c47-666814c57686` → exact `3d078cc7` (`Swarm`, `Roster (2)`, `Main`, `deeplink/02-dl-3d07.png`).
   - `9to1://spaces/selected/b1000000-0000-0000-0000-000000000005/team-chat/69aab655-f2e6-42a2-89ab-5fbf69f1d8a3` → exact `69aab655` (`Packet.txt`, `@Cedar`, `Cedar`+`Maple`, `Main`, `deeplink/03-dl-69aab.png`).
   - Adjacent `Chat groups` (`04-dl-groups.png`) and `Specialists` (`05-dl-specialists.png`) intact; `DL1_EXIT=0`, `cleanShutdown=true`, SQLite `integrity=ok`, `convs=5, msgs=0`.

## Honest Limits (`unverified`)
- External concurrent stale Space/profile authority refusal: `unverified` (not reproducible natively from a single-window UI without fabricating a fake test or mutating SQLite behind a live process).
