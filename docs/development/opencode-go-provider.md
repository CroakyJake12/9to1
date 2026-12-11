# OpenCode Go direct provider — setup and bounds

Canonical implementation: `OpenCodeGoModelProvider`
(`9to1 Workspace/shared/src/Haven.Infrastructure/Providers/OpenCodeGoModelProvider.cs`),
registered in `ServiceCollectionExtensions` beside OpenAI/OpenRouter and wrapped by the
canonical `ManagedProviderDulcheAdapter` like every other Dulche provider. All inference
goes through Dulche; apps never call the relay directly.

## Authorised route only

- Endpoint: `https://opencode.ai/zen/go/v1/` (OpenAI-compatible chat completions;
  `/inference/go/v1/` is also accepted). The Zen console translates every Go text model
  to this surface (official docs: https://opencode.ai/docs/go).
- The pay-per-use Zen base (`https://opencode.ai/zen/v1/`) is **refused** by
  `ValidateConfiguration`. There is no paid fallback, no model substitution, and no
  silent provider switching: a missing entitlement surfaces as an error, never a
  different route.
- Free-route models (e.g. `muse-ember-1.1-free`, `space-bunny-free` when listed by
  `GET /zen/go/v1/models`) are used only when the entitled key admits them; the server
  decides entitlement, this provider never spoofs identity or headers beyond the
  relay-required stable `x-opencode-session` routing id.

## Credentials (explicit, canonical)

The API key is read only from the canonical secret store
(`IProviderSecretStore`, provider `opencode-go`, secret `api-key`):

1. Subscribe to OpenCode Go in the OpenCode Zen console: https://opencode.ai/auth
2. Copy the API key from the console.
3. Store it through the canonical store, e.g. `SetAsync("opencode-go", "api-key", key)`,
   and enable the `opencode-go` provider configuration with endpoint
   `https://opencode.ai/zen/go/v1/`.

No key is read from `OPENCODE_API_KEY` environment variables, OpenCode CLI config, or
any client database. Do not paste keys into source, logs, or tickets.

Without a stored key, `CheckHealthAsync` reports unhealthy with the exact setup
blocker (`OpenCodeGoModelProvider.SetupBlockerMessage`) and makes no network call;
`GetModelsAsync` returns no models.

## Behaviour

- Auth: `Authorization: Bearer <key>` from the secret store (shared base).
- Session affinity: `x-opencode-session` stable opaque id via
  `OpenCodeGoSessionHeaderHandler` on the named client only.
- Usage: provider-confirmed token counts (`usage` object) are captured into
  `ProviderUsageCaptureBuffer` as `ProviderConfirmed` snapshots.
- Cancellation: the caller's token is propagated to every HTTP operation.
- Status: `IsLocal == false`; no local GPU/device semantics are claimed for cloud
  execution. Model residency/loading are not applicable and are not advertised.

## Verified 2026-12-11 (Ember 9 lane)

- `GET https://opencode.ai/zen/go/v1/models` → HTTP 200, 37 models including
  `muse-ember-1.1-free` (public list; entitlement still requires a key).
- Unauthenticated chat probe → HTTP 401 `authentication_error` ("OpenCode Go requires
  an API key") once the session header is present; HTTP 400 `MissingSessionID`
  without it. No authorised key was present on this workstation
  (`OPENCODE_API_KEY` unset, no `opencode-go` secret configured), so live completion
  and the disposable cloud mission remain **pending key setup** — see the migration
  receipt. Nothing was extracted from any client credential store.

## Native mission-host admission (lane08, 2026-12-11)

The autonomous mission engine admits the same route through
`OpenCodeGoDeveloperGateway` (`IDeveloperModelGateway`): `NativeAgent.Host`
accepts `--provider opencode-go` at `configure` (default remains
`dulche-socket`, so existing configurations/sessions are unchanged and no
route ever substitutes for the configured one). The key is resolved only
from the canonical protected credential store by the host composition
(`LinuxProviderSecretStore` gated like the desktop, or the Windows store);
environment variables and OpenCode client configuration are never read.
Without a stored key, status/completion surface the exact
`SetupBlockerMessage` with no network call. In the desktop app the provider
now has a built-in disabled configuration, so Settings → Provider
connections shows OpenCode Go with that blocker until a key is stored
through its secure field; Connect refuses non-Go endpoints (including the
pay-per-use Zen base) before saving anything and never enables cloud
fallback for this provider. Live entitled completion remains pending key
setup in that UI.
