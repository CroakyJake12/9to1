# Native Home Connections overview (29 December 2026)

Private candidate from frozen 42b6f50f6fbc14c2e8f503bd3bce9f0dc8ad021c.
This is the approved safe read-only slice, rather than a duplicate or
unavailable edit/probe form. No new provider registry, runtime route,
provider execution, credential write/read, GPU configuration or service
request has been introduced or run. Desktop/Android resource declarations
are limited to the one new authored CUI resource.

## Actual route and owners

- App.UnifiedWorkspaceHost.cs creates HomeSettingsDestinationPage after
  the existing Browse/Home route admission. Exact canonical address is
  browse://home/settings/settings-providers (category ai-providers).
  Label is now Connections. The actual HomeSettings.cui mounts a new
  HomeModelConnections read-only overview of the existing supported
  inbound model providers. It receives DesktopCloudModels only for the
  host's exact authenticated actor/profile that matches the issued
  Settings request, and borrows the same admitted page work/lifetime.
- DesktopCloudModels.ReadAsync already checks current authenticated
  profile, exact registered provider, saved kind/locality and
  connectedProfile ownership. The overview only reads those saved
  metadata records; it does not call the provider inventory, secret store,
  model execution, health check, or service. It re-admits the exact Home
  request before publishing the bounded rows and rejects a retired view.
  Foreign actor/refused records show unavailable; unowned legacy rows
  expose no URL/model. Displayed owned endpoint uses the same existing
  provider-specific safe BaseUrl validation and existing redaction guard.
  Saved enablement is described as configuration, not health/readiness.
  One explicit Refresh settings button reads metadata only.
- Entering the Connections category no longer constructs the retained
  SettingsHavenPage integrations section eagerly, because its original
  initialization also refreshes provider catalogues. A genuine existing
  provider-and-service-connections button mounts exactly that retained
  section explicitly, with a warning that opening it may refresh
  catalogues. It remains available for other providers, calendar and MCP,
  and existing edits/tests; nothing is replaced by non-functional
  Save/Test controls. Return to overview withdraws that legacy projection
  without disposing its retained owner; the existing Settings lifecycle
  still disposes it on final close. Compatibility cannot be switched while
  an original overview metadata read is settling.
- Existing HomeDulcheExternalSettings and DulcheProvider.cui are retained
  for the actual outward authenticated local listener/clients/OpenCode
  operations (separately labelled External inference clients). They use
  the existing admitted local client. This is not an incoming provider
  registry. Existing Models and connection setup link opens the actual
  browse://home/models address. Models' Add model → Cloud provider
  existing secure setup or Dulche catalogue/device/model-profile/Swarm
  controls remain unchanged. Canonical Browse currently only admits the
  existing models destination; no unsupported nested route, private
  query or fake deep-link was invented.
- Original Models workflow, DesktopCloudModels, provider transports,
  legacy binding models, provider store/DI, Android shared shell
  compatibility, Chat/Astra, Helium UI and existing test sources are
  byte-for-byte unchanged. This is a new metadata/navigation projection
  and honest admission boundary, not full duplication retirement.
- The new overview owns its actual async metadata observation through
  DesktopOriginalWorkLifetime, mounted view epoch, Home request
  admission before and after, no new writes, and actual close/drain. Its
  initial read is deferred until the actual initial Settings refresh
  establishes the current admitted generation; no stale first read or
  post-detach publication.

## Why write/probe integration requires the next shared owner change

Existing DesktopCloudModels (Models and multiple app/editor/workforce
consumers) has a fixed list of openai-compatible/openai/openrouter IDs,
actor checks and a private static Gate. Its existing save path validates
endpoint and metadata, disables before credential rotation, writes the
actual provider config/key, then checks catalogue. The existing
configuration store supports stable ID/kind/endpoint/locality/metadata,
but UpsertAsync has an internal file-write gate only, stamping UpdatedAt;
there is no expected-row CAS, atomic config+credential binding or common
gate spanning first-party mutation callers. Provider transport rereads
the current store/key at request time rather than accepting an immutable
authorized endpoint+credential revision for an explicit check.

Actual first-party desktop mutation sites at frozen base:
- ProviderConnectionsViewModel.ConnectAsync:172/188 sets credential and
  config; DisconnectAsync:283/286 deletes credential and disables config.
- ModelRoutingSettingsViewModel.SaveAsync:114 upserts the complete row
  captured by the older UI, potentially overwriting endpoint/owner changes.
- OriginalLocalTaskConsole.ProviderConfiguration.cs uses original
  provider configuration writes for the separately guarded Strata route.
- DesktopCloudModels.SaveAsync uses its own Gate; other writers do not
  share it. Its execution lease pins a previous published endpoint and
  UpdatedAt for the admitted app/model route, but does not globally
  protect against the legacy direct writes.

A speculative new editor Save/Test was removed from this candidate:
post-request revision checking cannot prevent a concurrent retargeted
request or mismatched key, and a read-then-Upsert can overwrite a newer
legacy row. The correct prerequisite is one canonical configuration
mutation owner spanning all actual writers: exact expected row/revision
CAS, stable per-provider credential custody and version binding,
disable-before-key change and truthful committed/failed disposition.
Then explicit probe/actual provider execution must capture and use the
same actor-authorized exact endpoint and credential revision throughout
the real transport, with current authorization and fail-closed stale
result. Do not add new HTTP paths, automatic testing, credential reads to
the editor, implicit fallback, or treat a stale result check as prevention.
Coordinate that backend/lifetime work with Astra separately. Existing
legacy and Models workflows are retained without claiming their
historical concurrency gap is fixed.

For multiple independent arbitrary compatible endpoints the fixed
ModelProviderRegistry DI list, custom provider ID, DesktopCloudModels
Ids and actual scoped execution registry must be extended through that
same existing canonical store/owner; simply saving additional records
would make them unroutable. Guarded local Dulche installed model/device/
profile identity, service ManagedServing registrations and Swarm
contract remain separate genuine owners (existing Models/Dulche Swarm
configuration already selects actual registered model/device/profiles;
no new script registry, slot/capacity or 32-worker readiness claim).

## Verification and pending actual evidence

Static only: exact isolated source diff, 5 XML resource/project
documents well-formed, existing eng/spec-coverage/surface_conformance.py
check passed (no new foreign rendering or lost authored CUI), test source
unchanged, git diff --check clean. No SDK/build/app launch, credential or
profile state inspection, model/provider/GPU/service action, main edits,
push or deploy.

When granted a guarded SDK slot, compile exact generic desktop Release
offline. Use a fresh private owner-only profile, private display, no
configured live provider/network, explicit nonexistent Dulche socket,
no live user data. Navigate actual native Settings → AI → Connections
and actual address, inspect authored CUI row layout/typography/actions,
explicit metadata Refresh and hide/return/cold. Use an authorized
synthetic metadata fixture only via existing provider configuration
store if needed, including owned/foreign/legacy/no-provider rows; no key,
real endpoint or fake health result. Observe absence of incoming model
provider requests and no automatic legacy owner creation (existing
outward local service unavailable is truthful). Click genuine existing
management route in isolated profile and actual Models/Dulche route,
do not connect/test/start anything; confirm the original owner mounts,
navigation/back/close/cold settle. Actual provider save/probe, secure
key version/CAS, dual-GPU runtime/slot qualification and full
legacy edit-owner migration remain OPEN. Android resource linkage is
static only unless a supported actual platform build/interaction is
performed. No full UI audit acceptance until rendered interactions.
