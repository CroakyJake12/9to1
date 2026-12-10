using System.Text.Json;
using HavenOS.Home.Core;

namespace HavenOS.Home;

/// <summary>The V7 s13.C.1 provider choices for a blank model profile, in the authored order.
/// Each choice is a distinct setup route; none of them is presented as a configured profile.</summary>
public enum HomeModelProviderKind
{
    LocalGgufZip,
    RemoteServerApiKey,
    NineToOneCloud,
    CliProvider,
    Unsure,
}

/// <summary>One authored provider choice. The label and explanation are the user-facing text; the
/// route names the appropriate setup. A choice never supplies a credential or a model.</summary>
public sealed record HomeModelProviderChoice(
    HomeModelProviderKind Kind,
    string Label,
    string Description);

/// <summary>What a real connection test reported. Reachability is kept separate from verified
/// inference readiness, and a failed attempt stays a visible outcome rather than a success.</summary>
public enum HomeModelProviderConnectionState
{
    Untested,
    Reachable,
    InferenceReady,
    Failed,
}

/// <summary>The host's actual probe result. Only <see cref="HomeModelProviderConnectionState.InferenceReady"/>
/// is verified inference readiness; a reachable endpoint alone is not a usable model.</summary>
public sealed record HomeModelProviderProbeOutcome(
    HomeModelProviderConnectionState State,
    string Detail);

/// <summary>A provider setup draft for a blank model profile. It is a durable, editable attempt,
/// not an enabled picker profile. The credential handle is an opaque reference issued by the
/// device-local secure custody owner; the secret itself is never part of this record, and this
/// draft is never written into ordinary profile settings as a secret store.</summary>
public sealed record HomeModelProviderSetupDraft(
    string StableKey,
    string ProfileId,
    HomeModelProviderKind Kind,
    string DisplayName,
    string Endpoint,
    string ArtifactPath,
    string CliProviderId,
    string CredentialHandle,
    bool SubscriptionEntitlementReported,
    bool ArtifactValidated,
    HomeModelProviderConnectionState Connection,
    string ConnectionDetail,
    long Revision);

/// <summary>Validation of a setup draft. <see cref="CanTestConnection"/> is the real availability
/// of a connection test for this provider kind; <see cref="IsComplete"/> does not claim a loaded
/// model, only that the saved setup may become a picker-eligible configured profile.</summary>
public sealed record HomeModelProviderSetupDecision(
    bool Succeeded,
    bool IsComplete,
    bool CanTestConnection,
    string Code,
    string Explanation);

public static class HomeModelProviderSetupEditor
{
    public const int MaximumDisplayNameLength = 120;
    public const int MaximumEndpointLength = 2_000;
    public const int MaximumHandleLength = 200;

    /// <summary>The five s13.C.1 choices in the authored order. Local GGUF/Zip and Remote
    /// server/API key are first, cloud and CLI follow, and Unsure routes to the guidance chat.</summary>
    public static IReadOnlyList<HomeModelProviderChoice> Choices { get; } =
    [
        new(HomeModelProviderKind.LocalGgufZip, "Local GGUF/Zip",
            "Choose a GGUF or Zip model artifact already stored on this device. The artifact is validated locally before the profile can be enabled."),
        new(HomeModelProviderKind.RemoteServerApiKey, "Remote Server/API Key",
            "Connect to a server you control. The API key stays in a dedicated secure field, never in this draft or the guidance chat; testing checks the endpoint and then verifies inference readiness."),
        new(HomeModelProviderKind.NineToOneCloud, "9to1 Cloud (Subscription Required)",
            "Use a 9to1 Cloud subscription. The host must report the actual entitlement; no plan or capacity is assumed from this choice."),
        new(HomeModelProviderKind.CliProvider, "CLI Provider",
            "Use a supported command-line provider reported as installed on this device. Choosing a provider does not install or configure the CLI by itself."),
        new(HomeModelProviderKind.Unsure, "Unsure",
            "Answer where the model came from in the guidance chat and it will route you to the appropriate setup."),
    ];

    /// <summary>The guidance chat's explicit boundary. It never collects credentials; answers only
    /// route the user to a dedicated secure setup.</summary>
    public const string CredentialNotice =
        "Do not enter API keys, passwords, tokens, credentials or other private connection details in this chat. " +
        "This guidance chat does not collect credentials; your answers only route you to the right setup, " +
        "where credentials belong in dedicated secure fields.";

    public static string Title(HomeModelProviderKind kind) => kind switch
    {
        HomeModelProviderKind.LocalGgufZip => "Local GGUF/Zip setup",
        HomeModelProviderKind.RemoteServerApiKey => "Remote server setup",
        HomeModelProviderKind.NineToOneCloud => "9to1 Cloud setup",
        HomeModelProviderKind.CliProvider => "CLI provider setup",
        HomeModelProviderKind.Unsure => "Find the right setup",
        _ => "Provider setup",
    };

    public static string Label(HomeModelProviderKind kind) =>
        Choices.First(choice => choice.Kind == kind).Label;

    public static string Description(HomeModelProviderKind kind) =>
        Choices.First(choice => choice.Kind == kind).Description;

    public static string GuidanceQuestion =>
        "Where did you obtain the model you want this profile to use?";

    /// <summary>Validates the draft's actual fields for its provider kind. A blank name is refused,
    /// and a required field is named with its real state. The explanation never claims that a test
    /// ran, that a subscription exists, or that an incomplete draft is picker-eligible.</summary>
    public static HomeModelProviderSetupDecision Validate(HomeModelProviderSetupDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var name = draft.DisplayName?.Trim() ?? string.Empty;
        if (ContainsCredentialMaterial(draft.Endpoint) ||
            ContainsCredentialMaterial(draft.ArtifactPath) || ContainsCredentialMaterial(draft.CliProviderId) ||
            ContainsCredentialMaterial(draft.CredentialHandle))
            return Refuse("ProviderCredentialInDraft",
                "A credential or private connection detail was entered outside the secure field. " +
                "Leave it out of the profile name, endpoint, artifact path and provider choice; use the dedicated secure field.");
        if (name.Length == 0)
            return Refuse("ProviderProfileNameRequired",
                "Enter a profile name so the provider setup can be identified.");
        if (name.Length > MaximumDisplayNameLength)
            return Refuse("ProviderProfileNameTooLong",
                $"The profile name is {name.Length:N0} characters; the limit is {MaximumDisplayNameLength:N0}.");
        if (!Enum.IsDefined(draft.Kind))
            return Refuse("ProviderChoiceRequired", "Choose one of the provider setup choices.");

        return draft.Kind switch
        {
            HomeModelProviderKind.LocalGgufZip => ValidateLocal(draft),
            HomeModelProviderKind.RemoteServerApiKey => ValidateRemote(draft),
            HomeModelProviderKind.NineToOneCloud => ValidateCloud(draft),
            HomeModelProviderKind.CliProvider => ValidateCli(draft),
            HomeModelProviderKind.Unsure => Refuse("ProviderSetupGuidance",
                "This draft only opens guidance. Choose a provider setup after answering the guidance chat; " +
                "an incomplete draft is not a picker profile."),
            _ => Refuse("ProviderChoiceRequired", "Choose one of the provider setup choices."),
        };
    }

    private static HomeModelProviderSetupDecision ValidateLocal(HomeModelProviderSetupDraft draft)
    {
        var path = draft.ArtifactPath?.Trim() ?? string.Empty;
        if (path.Length == 0)
            return Refuse("LocalArtifactRequired",
                "Choose a GGUF or Zip artifact stored on this device.");
        if (!draft.ArtifactValidated)
            return new(true, false, false, "LocalArtifactUnvalidated",
                "Validate the selected local artifact before this profile can be enabled. " +
                "Validation checks the real file on this device.");
        return new(true, true, false, "LocalArtifactValidated",
            "The local artifact was validated on this device. The profile may be enabled; no connection test applies.");
    }

    private static HomeModelProviderSetupDecision ValidateRemote(HomeModelProviderSetupDraft draft)
    {
        var endpoint = draft.Endpoint?.Trim() ?? string.Empty;
        if (endpoint.Length == 0)
            return Refuse("RemoteEndpointRequired",
                "Enter the server endpoint. The API key belongs in the dedicated secure field, not here.");
        if (endpoint.Length > MaximumEndpointLength)
            return Refuse("RemoteEndpointTooLong",
                $"The endpoint is {endpoint.Length:N0} characters; the limit is {MaximumEndpointLength:N0}.");
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return Refuse("RemoteEndpointInvalid",
                "Enter an absolute http or https endpoint so the connection can be tested.");
        if (uri.UserInfo.Length > 0)
            return Refuse("ProviderCredentialInDraft",
                "The endpoint embeds a user or password. Enter the credential only in the dedicated secure field.");
        var handle = draft.CredentialHandle?.Trim() ?? string.Empty;
        if (handle.Length == 0)
            return new(true, false, false, "RemoteCredentialRequired",
                "A credential is required in the dedicated secure field before the connection can be tested. " +
                "This draft only stores a device-local handle, never the secret.");
        if (handle.Length > MaximumHandleLength)
            return Refuse("RemoteCredentialHandleInvalid",
                "The secure credential reference was refused. Enter the credential again in the dedicated secure field.");
        return draft.Connection switch
        {
            HomeModelProviderConnectionState.InferenceReady =>
                new(true, true, true, "RemoteInferenceReady",
                    "The test verified inference readiness. Reachability was observed first, but only this verified result enables the profile."),
            HomeModelProviderConnectionState.Reachable =>
                new(true, false, true, "RemoteReachableOnly",
                    "The endpoint is reachable, but inference readiness was not verified. Reachability alone does not enable the profile; test again."),
            HomeModelProviderConnectionState.Failed =>
                new(true, false, true, "RemoteTestFailed",
                    "The connection test failed. The setup stays editable; reachability and inference readiness are both unverified."),
            _ => new(true, false, true, "RemoteUntested",
                "Test the connection before this profile can be enabled. The test reports reachability separately from verified inference readiness."),
        };
    }

    private static HomeModelProviderSetupDecision ValidateCloud(HomeModelProviderSetupDraft draft)
    {
        if (!draft.SubscriptionEntitlementReported)
            return new(true, false, false, "CloudSubscriptionRequired",
                "A 9to1 Cloud subscription is required. No entitlement was reported, so the profile cannot be enabled yet.");
        return new(true, true, false, "CloudEntitlementReported",
            "The host reported an active 9to1 Cloud entitlement. Actual serving capacity remains the provider's to report.");
    }

    private static HomeModelProviderSetupDecision ValidateCli(HomeModelProviderSetupDraft draft)
    {
        var provider = draft.CliProviderId?.Trim() ?? string.Empty;
        if (provider.Length == 0)
            return Refuse("CliProviderRequired",
                "Choose a supported CLI provider reported as installed on this device.");
        return draft.Connection switch
        {
            HomeModelProviderConnectionState.InferenceReady =>
                new(true, true, true, "CliInferenceReady",
                    "The CLI provider was verified as ready for inference. Selecting it did not install or configure it."),
            HomeModelProviderConnectionState.Reachable =>
                new(true, false, true, "CliReachableOnly",
                    "The CLI provider responded, but inference readiness was not verified. Reachability alone does not enable the profile."),
            HomeModelProviderConnectionState.Failed =>
                new(true, false, true, "CliTestFailed",
                    "The CLI provider test failed. The setup stays editable; readiness is unverified."),
            _ => new(true, false, true, "CliUntested",
                "Test the CLI provider before this profile can be enabled."),
        };
    }

    /// <summary>Applies a real probe outcome to the draft. Only a verified outcome upgrades the
    /// state; a reachable-only or failed result never claims that the model can serve inference.</summary>
    public static HomeModelProviderSetupDraft ApplyProbe(HomeModelProviderSetupDraft draft,
        HomeModelProviderProbeOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(outcome);
        if (draft.Kind is not (HomeModelProviderKind.RemoteServerApiKey or HomeModelProviderKind.CliProvider))
            return draft;
        if (outcome.State is HomeModelProviderConnectionState.Untested)
            return draft with { Connection = HomeModelProviderConnectionState.Untested, ConnectionDetail = string.Empty };
        var detail = string.IsNullOrWhiteSpace(outcome.Detail) ? FallbackDetail(outcome.State) : outcome.Detail.Trim();
        return draft with { Connection = outcome.State, ConnectionDetail = detail };
    }

    public static HomeModelProviderSetupDraft MarkLocalArtifactValidated(HomeModelProviderSetupDraft draft, bool validated)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.Kind == HomeModelProviderKind.LocalGgufZip
            ? draft with { ArtifactValidated = validated }
            : draft;
    }

    /// <summary>Only a complete setup may become an eligible configured profile. An incomplete draft
    /// stays editable in Model Hub and is never offered for manual selection in the picker.</summary>
    public static bool IsPickerEligible(HomeModelProviderSetupDraft draft) =>
        Validate(draft) is { Succeeded: true, IsComplete: true };

    public static string FallbackDetail(HomeModelProviderConnectionState state) => state switch
    {
        HomeModelProviderConnectionState.InferenceReady => "Inference readiness was verified by the actual test.",
        HomeModelProviderConnectionState.Reachable => "The endpoint answered, but inference readiness was not verified.",
        HomeModelProviderConnectionState.Failed => "The actual test failed; the setup remains editable.",
        _ => "No connection test has run.",
    };

    /// <summary>A minimal guard against pasting a credential into an ordinary connection
    /// field. The full secret stays in device-local secure custody; this check only refuses the
    /// common key-shaped inline forms rather than treating an arbitrary string as a secret.</summary>
    public static bool ContainsCredentialMaterial(string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        return LooksLikeKey(value, "sk-") || LooksLikeKey(value, "sk_") ||
            LooksLikeKey(value, "ghp_") || LooksLikeKey(value, "xoxb-") ||
            LooksLikeKey(value, "AKIA") || LooksLikeKey(value, "Bearer ") ||
            value.Contains("api_key=", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("api-key=", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("password=", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("token=", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True only when the marker is followed by a long enough key-shaped run. This keeps
    /// ordinary words such as a name containing "sk-" from being refused as credentials.</summary>
    private static bool LooksLikeKey(string value, string marker)
    {
        var index = value.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        while (index >= 0)
        {
            var run = 0;
            for (var at = index + marker.Length; at < value.Length; at++)
            {
                var c = value[at];
                if (!char.IsLetterOrDigit(c) && c is not '-' and not '_') break;
                run++;
            }
            if (run >= 12) return true;
            index = value.IndexOf(marker, index + marker.Length, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    private static HomeModelProviderSetupDecision Refuse(string code, string explanation) =>
        new(false, false, false, code, explanation);

    /// <summary>The draft's durable key: the authenticated profile and the draft identity are
    /// length-prefixed, so two profiles cannot share or overwrite one another's attempt.</summary>
    public static string DraftKey(string profileId, string draftId)
    {
        var profile = profileId ?? string.Empty;
        var draft = draftId ?? string.Empty;
        return $"{profile.Length}:{profile}{draft.Length}:{draft}";
    }
}

public interface IHomeModelProviderSetupRepository
{
    Task<HomeModelProviderSetupDraft?> GetAsync(string stableKey, CancellationToken cancellationToken = default);

    /// <summary>Every draft owned by one authenticated local profile, ordered by provider identity.
    /// Another local profile's attempts are never returned.</summary>
    Task<IReadOnlyList<HomeModelProviderSetupDraft>> ListAsync(string profileId,
        CancellationToken cancellationToken = default);

    /// <summary>Saves only when <paramref name="expectedRevision"/> still matches the stored draft
    /// (zero for a first save). Null means the draft changed concurrently.</summary>
    Task<HomeModelProviderSetupDraft?> SaveAsync(HomeModelProviderSetupDraft draft, long expectedRevision,
        CancellationToken cancellationToken = default);
}

/// <summary>Durable provider-setup attempts through Home's canonical record store. A draft is an
/// editable setup, not an enabled profile; it is owned by the authenticated local profile and
/// contains no secret value.</summary>
public sealed class HomeModelProviderSetupRepository(IHomeCoreStateStore store) : IHomeModelProviderSetupRepository
{
    private const string RecordType = "home.model-provider-setup";

    public async Task<HomeModelProviderSetupDraft?> GetAsync(string stableKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(stableKey)) return null;
        var read = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new InvalidOperationException(read.Failure?.Message ?? "Home provider-setup state unavailable.");
        var envelope = read.State!.Records.SingleOrDefault(record => record.RecordId == RecordId(stableKey));
        return envelope is null ? null : Decode(envelope);
    }

    public async Task<IReadOnlyList<HomeModelProviderSetupDraft>> ListAsync(string profileId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return Array.Empty<HomeModelProviderSetupDraft>();
        var read = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new InvalidOperationException(read.Failure?.Message ?? "Home provider-setup state unavailable.");
        var prefix = RecordId($"{profileId.Length}:{profileId}");
        return read.State!.Records
            .Where(record => record.RecordId.StartsWith(prefix, StringComparison.Ordinal))
            .Select(Decode)
            .OrderBy(draft => draft.StableKey, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<HomeModelProviderSetupDraft?> SaveAsync(HomeModelProviderSetupDraft draft,
        long expectedRevision, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (!IsValidDraft(draft, expectedRevision)) return null;
        var normalized = Normalize(draft);
        var envelope = new HomeCoreStateRecord(RecordId(normalized.StableKey), RecordType, 1,
            HomeDataScope.DeviceLocal, HomeRecordAuthority.LocalCanonical, normalized.Revision,
            JsonSerializer.SerializeToElement(normalized));
        var write = await store.WriteAsync(envelope, expectedRevision, cancellationToken).ConfigureAwait(false);
        return write.IsSuccess
            ? Decode(write.State!.Records.Single(item => item.RecordId == envelope.RecordId))
            : null;
    }

    private static bool IsValidDraft(HomeModelProviderSetupDraft draft, long expectedRevision)
    {
        if (string.IsNullOrWhiteSpace(draft.StableKey) || string.IsNullOrWhiteSpace(draft.ProfileId) ||
            draft.Revision != expectedRevision + 1 ||
            !string.Equals(draft.StableKey,
                HomeModelProviderSetupEditor.DraftKey(draft.ProfileId, draft.DraftId()), StringComparison.Ordinal))
            return false;
        // A draft that does not validate is still allowed to persist: an incomplete attempt is
        // exactly what remains editable in Model Hub. Only a mismatched identity or revision, or
        // credential material, is refused.
        return !HomeModelProviderSetupEditor.ContainsCredentialMaterial(draft.Endpoint) &&
            !HomeModelProviderSetupEditor.ContainsCredentialMaterial(draft.ArtifactPath) &&
            !HomeModelProviderSetupEditor.ContainsCredentialMaterial(draft.CliProviderId) &&
            !HomeModelProviderSetupEditor.ContainsCredentialMaterial(draft.CredentialHandle);
    }

    private static HomeModelProviderSetupDraft Normalize(HomeModelProviderSetupDraft draft) => draft with
    {
        DisplayName = draft.DisplayName?.Trim() ?? string.Empty,
        Endpoint = draft.Endpoint?.Trim() ?? string.Empty,
        ArtifactPath = draft.ArtifactPath?.Trim() ?? string.Empty,
        CliProviderId = draft.CliProviderId?.Trim() ?? string.Empty,
        CredentialHandle = draft.CredentialHandle?.Trim() ?? string.Empty,
        ConnectionDetail = draft.ConnectionDetail?.Trim() ?? string.Empty,
    };

    private static HomeModelProviderSetupDraft Decode(HomeCoreStateRecord envelope)
    {
        if (envelope.SchemaVersion != 1 || envelope.RecordType != RecordType)
            throw new InvalidDataException("Unsupported Home provider-setup schema; state preserved.");
        var record = envelope.Payload.Deserialize<HomeModelProviderSetupDraft>()
            ?? throw new InvalidDataException("Home provider-setup payload is invalid.");
        if (string.IsNullOrWhiteSpace(record.StableKey) || string.IsNullOrWhiteSpace(record.ProfileId) ||
            envelope.RecordId != RecordId(record.StableKey) || envelope.Revision != record.Revision ||
            record.Revision < 1 || !Enum.IsDefined(record.Kind) || !Enum.IsDefined(record.Connection) ||
            !string.Equals(record.StableKey,
                HomeModelProviderSetupEditor.DraftKey(record.ProfileId, record.DraftId()), StringComparison.Ordinal) ||
            HomeModelProviderSetupEditor.ContainsCredentialMaterial(record.Endpoint) ||
            HomeModelProviderSetupEditor.ContainsCredentialMaterial(record.ArtifactPath) ||
            HomeModelProviderSetupEditor.ContainsCredentialMaterial(record.CliProviderId) ||
            HomeModelProviderSetupEditor.ContainsCredentialMaterial(record.CredentialHandle))
            throw new InvalidDataException("Home provider-setup identity, revision or fields are invalid.");
        return Normalize(record);
    }

    private static string RecordId(string stableKey) => "home.model-provider-setup:" + stableKey;
}

internal static class HomeModelProviderSetupDraftIdentity
{
    /// <summary>The draft component of the durable key. The profile component was already
    /// length-prefixed by <see cref="HomeModelProviderSetupEditor.DraftKey(string, string)"/>.</summary>
    public static string DraftId(this HomeModelProviderSetupDraft draft)
    {
        var key = draft.StableKey ?? string.Empty;
        var separator = key.IndexOf(':', StringComparison.Ordinal);
        if (separator <= 0 || !int.TryParse(key[..separator], out var length) || length < 0 ||
            separator + 1 + length > key.Length)
            return string.Empty;
        var rest = key[(separator + 1 + length)..];
        var next = rest.IndexOf(':', StringComparison.Ordinal);
        if (next <= 0 || !int.TryParse(rest[..next], out var draftLength) || draftLength < 0 ||
            next + 1 + draftLength != rest.Length)
            return string.Empty;
        return rest[(next + 1)..];
    }
}
