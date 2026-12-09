# Linux x64 Games HUD release feed

The release package is not embedded in each game project. It belongs under the
running application's managed directory. An ordinary Games project must never
receive the 14 MB dependency archive or a feed configuration file. Build needs
to be able to open that same project without excluding arbitrary project files.

Use `prepare_games_hud_release_feed.py` with the pinned two-root runtime
comparison, exact historical notices archive, reviewed local Godot SDK feed,
exact unattached prepared starter, and a fresh private output directory. It
will emit deterministic **unsigned, uninstalled** inputs. The old archive
supplies notices only, never executable members. The 33 closure members include
the independently rebuilt MicroCom donor, which is disclosed as locally rebuilt.

After independent package and notice review, the actual distribution owner must
sign the emitted runtime and starter messages separately, using RSA-PSS/SHA-256
with a SHA-256-length salt. The public SPKI only may be passed to the trusted
Haven build as `GamesHudDistributionPublicKey`; never place a signing key in
a project, app feed, test checkout, conversation, or generic build log. A
default build does not have a trusted Games HUD owner. Do not reuse any private
canary archive or temporary fixture key for release.

The owning distribution puts the signed runtime and optional starter in
separate read-only siblings:

- `managed/games-hud/`: the seven exact unsigned runtime-feed members plus its
  `owner-signature.bin`.
- `managed/games-hud-starter/`: `starter-members.zip` plus its independent
  `owner-signature.bin`.

The package and manifest, exact local SDK sidecars, signature, folder and
member identities are checked by the installed app. The prepared workspace
uses the ordinary Contents → Attach HUD → scene draft → Save → Play flow.
Installed-route SDK seeding/build uses an isolated offline cache, never the
global NuGet config or package cache. Do not enable the fixture opt-in for an
installed build. The signed starter reader only returns vetted bytes; it does
not grant any project write or register/modify an existing project. Existing
arbitrary projects still need the normal scoped setup/publication owner.

An unsigned build, private demo, or package preparation is not a release.
Before promotion, test the exact signed candidate in a disposable native
project: Build open/edit/save, Games Attach review/cancel/accept, separate Save,
real C# click, Stop, cold reopen, and old/changed/missing runtime refusal.
Retain exact original project bytes, app and engine identities, evidence and
the previous package for rollback.
