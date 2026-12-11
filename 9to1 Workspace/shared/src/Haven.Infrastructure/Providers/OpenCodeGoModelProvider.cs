/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/Providers/OpenCodeGoModelProvider.cs, in the Infrastructure layer, where persistence, providers, Windows integration, and external I/O are implemented.
 * What: This file owns OpenCodeGoModelProvider, the direct native Dulche cloud provider for the authorised official OpenCode Go API. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: Platform and persistence details are contained here so higher layers do not acquire external-system coupling.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>
/// Direct OpenCode Go cloud provider. Uses only the authorised official Go
/// subscription API (<c>https://opencode.ai/zen/go/v1/</c>, OpenAI-compatible
/// chat completions; the Zen console translates every Go text model to this
/// surface). There is deliberately no pay-per-use Zen fallback: a configured
/// endpoint outside the Go namespace is refused, paid models are never
/// substituted silently, and no credential is ever read from an external
/// client database. Credentials come only from the canonical
/// <see cref="IProviderSecretStore"/> (<c>opencode-go</c> / <c>api-key</c>).
/// Execution is remote/cloud (<see cref="IModelProvider.IsLocal"/> is false);
/// provider-confirmed usage is captured by the shared base into
/// <see cref="ProviderUsageCaptureBuffer"/>, and cancellation is the caller's
/// token propagated to every HTTP operation.
/// </summary>
public sealed class OpenCodeGoModelProvider : OpenAiCompatibleModelProviderBase
{
    private readonly IProviderSecretStore _secrets;

    public OpenCodeGoModelProvider(
        IHttpClientFactory clients,
        IProviderConfigurationStore configurations,
        IProviderSecretStore secrets,
        ProviderUsageCaptureBuffer usageCapture)
        : base(clients, configurations, secrets, usageCapture)
    {
        _secrets = secrets;
    }
    /// <summary>Canonical provider id used by Dulche routes and the secret store.</summary>
    public const string ProviderId = "opencode-go";

    /// <summary>Precise operator setup blocker shown when no entitled key is configured.</summary>
    public const string SetupBlockerMessage =
        "OpenCode Go is not configured: no API key is stored for 'opencode-go' in the canonical credential store. " +
        "Subscribe to OpenCode Go in the OpenCode Zen console (https://opencode.ai/auth), copy the API key, " +
        "then store it via IProviderSecretStore.SetAsync(\"opencode-go\", \"api-key\", key) and enable the provider. " +
        "No fallback provider or paid route will be used silently.";

    public override string Id => ProviderId;
    public override string DisplayName => "OpenCode Go";
    public override ModelProviderKind Kind => ModelProviderKind.OpenAICompatible;
    protected override string DefaultEndpoint => DefaultEndpointForConfiguration;

    /// <summary>The authorised Go endpoint used as the built-in configuration default.</summary>
    public const string DefaultEndpointForConfiguration = "https://opencode.ai/zen/go/v1/";

    /// <summary>
    /// Refuses any endpoint outside the authorised Go namespace. In particular the
    /// pay-per-use Zen base (<c>https://opencode.ai/zen/v1/</c>) is rejected so a
    /// missing Go entitlement can never fall back to paid usage.
    /// </summary>
    protected override void ValidateConfiguration(ProviderConfiguration configuration)
    {
        if (!Uri.TryCreate(configuration.Endpoint, UriKind.Absolute, out var endpoint)
            || endpoint.Scheme != Uri.UriSchemeHttps
            || !string.Equals(endpoint.Host, "opencode.ai", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(endpoint.UserInfo)
            || !string.IsNullOrEmpty(endpoint.Query)
            || !string.IsNullOrEmpty(endpoint.Fragment)
            || !(endpoint.AbsolutePath.StartsWith("/zen/go/v1", StringComparison.Ordinal)
                || endpoint.AbsolutePath.StartsWith("/inference/go/v1", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                "OpenCode Go requires the authorised Go endpoint (https://opencode.ai/zen/go/v1/). " +
                "Refusing other endpoints, including the pay-per-use Zen base, so no paid fallback can occur silently.");
        }
    }

    /// <summary>
    /// Health is honest about configuration: without a stored entitled key the
    /// provider reports unhealthy with the exact setup blocker and makes no
    /// network call (the public models endpoint answers without a key and must
    /// not be mistaken for entitlement).
    /// </summary>
    public override async Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken)
    {
        var key = await _secrets.GetAsync(Id, "api-key", cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(key))
            return new(Id, false, SetupBlockerMessage, TimeSpan.Zero, DateTimeOffset.UtcNow);
        return await base.CheckHealthAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Without a stored key there are no entitled models to advertise.</summary>
    public override async Task<IReadOnlyList<ProviderModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken)
    {
        var key = await _secrets.GetAsync(Id, "api-key", cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(key))
            return [];
        return await base.GetModelsAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Adds the relay's required stable <c>x-opencode-session</c> routing header
/// (opaque per-provider-process id; without it the Go relay returns HTTP 400
/// MissingSessionID even for authorised keys). Registered only for the named
/// <c>Haven.ModelProvider.opencode-go</c> client.
/// </summary>
public sealed class OpenCodeGoSessionHeaderHandler : DelegatingHandler
{
    public OpenCodeGoSessionHeaderHandler() : this(Guid.NewGuid().ToString("N")) { }

    public OpenCodeGoSessionHeaderHandler(string sessionId)
    {
        SessionId = sessionId;
    }

    /// <summary>The stable opaque session id sent on every request of this handler instance.</summary>
    public string SessionId { get; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.TryAddWithoutValidation("x-opencode-session", SessionId);
        return base.SendAsync(request, cancellationToken);
    }
}
