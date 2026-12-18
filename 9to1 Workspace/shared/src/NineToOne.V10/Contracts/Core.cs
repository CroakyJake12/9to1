using System.Globalization;
using System.Text.Json.Serialization;

namespace NineToOne.V10.Contracts;

/// <summary>Stable V10 contract identifiers and value shapes shared by every foundation.</summary>
public static class V10Contract
{
    public const string Version = "10.1.0";
    public const int PolicySchemaVersion = 1;
}

public enum PrincipalKind { User, Device, Service, Agent, Organisation, Guest }
public enum ErrorCategory { Validation, Permission, NotFound, Conflict, Unavailable, Timeout, Cancelled, Unsupported, Internal }
public enum EffectClass { Pure, LocalRead, LocalWrite, ExternalReversible, ExternalIrreversible, Prohibited }
public enum RiskClass { Low, Medium, High, Critical }
public enum ResourceAvailability { Available, Missing, Stale, Denied, Unavailable }
public enum PolicyDecisionKind { Allow, Deny, ReviewRequired, Unknown }
public enum GrantState { Issued, Effective, Constrained, Expired, Revoked }
public enum ApprovalState { Requested, Pending, Approved, Denied, Expired, Withdrawn, Cancelled }
public enum OperationState { Pending, Committed, Denied, Failed, Cancelled, Unknown }
public enum JobState { Queued, Admitted, Running, Paused, Stopping, Stopped, Cancelled, Completed, Failed, Unknown }
public enum WindowState { Created, Restoring, Visible, Minimized, Maximized, Fullscreen, Hidden, PoppedOut, Closing, Closed }
public enum SurfaceKind { Content, Dialog, Panel, Overlay, Popout }
public enum UpdateState { Available, Downloading, Verified, Staged, Applying, Applied, Failed, RolledBack }
public enum DeviceState { Discovered, Authorised, Bound, Online, Offline, Revoked }
public enum ResidencyState { NotLoaded, Loading, Loaded, Serving, Draining, Suspended, Evicted, Failed }
public enum RunState { Queued, Starting, Running, WaitingInput, WaitingApproval, Paused, ToolRunning, Compacting, Completed, Failed, Cancelled, Stopped }
public enum GoalState { Proposed, Active, Paused, WaitingInput, WaitingApproval, Blocked, Completed, Failed, Cancelled }
public enum CheckpointState { Captured, Verified, Available, Restored, Unavailable }
public enum ThreadMode { Pal, Agent, AssistantGoal, DelegatedChild }
public enum Classification { Public, Private, Secret, OrganisationConfidential }
public enum MemoryCompartment { Public, Private, Secret }
public enum TransactionState { Open, Validating, Prepared, Committing, Committed, Partial, Aborted, Failed }
public enum SyncState { LocalOnly, SyncPending, Synced, Conflict }
public enum DiagnosticSeverity { Error, Warning, Info, Hint }
public enum DiagnosticSourceKind { Deterministic, Heuristic, ModelSuggestion }
public enum ApprovalRisk { Low, Medium, High, Critical }
public enum RecoveryOutcome { Completed, Partial, Failed, Unknown }
public enum TransferMode { Reference, LiveEmbed, PinnedEmbed, Copy, Fork, Move, Snapshot, Export }
public enum ModelReadiness { Unloaded, Loading, Loaded, Unavailable }
public enum InferenceRouteKind { Basalt, Colossus, Strata, Lightning }
public enum ExtensionLifecycle { Declared, Validated, Installed, Enabled, Disabled, Updating, Failed, Removed }
public enum BuildState { Planned, Queued, Running, Completed, Failed, Cancelled, Cached }
public enum DeploymentState { Planned, Reviewed, Applying, Applied, Failed, Partial, RolledBack }

/// <summary>A safe, stable error shape. It never carries secret payloads or private memory.</summary>
public sealed record Remedy(string Kind, string Description, string? Owner = null);

public sealed record ErrorEnvelope(
    string Code,
    ErrorCategory Category,
    string Message,
    bool Retryable,
    string Owner,
    IReadOnlyList<Remedy> Remedies,
    string TraceId,
    string? DetailsSchema = null)
{
    public static ErrorEnvelope From(V10Exception exception, string traceId)
    {
        var error = exception.Error with { TraceId = traceId };
        return new ErrorEnvelope(error.Code, error.Category, error.Message, error.Retryable, error.Owner, error.Remedies, error.TraceId, error.DetailsSchema);
    }
}

public sealed class V10Exception : Exception
{
    public V10Exception(V10Error error) : base(error.Message) => Error = error;

    public V10Error Error { get; }
}

public sealed record V10Error(
    string Code,
    ErrorCategory Category,
    string Message,
    bool Retryable,
    string Owner,
    IReadOnlyList<Remedy> Remedies,
    string TraceId,
    string? DetailsSchema = null);

/// <summary>Validated RFC 3339 instant helper; all persisted instants are UTC.</summary>
public readonly record struct Timestamp(DateTimeOffset Value)
{
    public static Timestamp Now => new(DateTimeOffset.UtcNow);

    public string ToRfc3339() => Value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public static Timestamp Parse(string text) =>
        new(DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

    public override string ToString() => ToRfc3339();
}

public readonly record struct Duration(long Milliseconds)
{
    public static Duration FromSeconds(double seconds) => new(checked((long)Math.Round(seconds * 1000.0)));

    public TimeSpan ToTimeSpan() => TimeSpan.FromMilliseconds(Milliseconds);
}

/// <summary>Semantic version with deterministic ordering used by capability and manifest contracts.</summary>
public readonly record struct SemVer(int Major, int Minor, int Patch, string? PreRelease = null, string? Build = null)
    : IComparable<SemVer>
{
    public static SemVer Current => new(10, 1, 0);

    public static SemVer Parse(string value)
    {
        if (!TryParse(value, out var parsed))
        {
            throw new FormatException($"'{value}' is not a valid semantic version.");
        }

        return parsed;
    }

    public static bool TryParse(string? value, out SemVer parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var text = value.Trim();
        var plus = text.IndexOf('+');
        string? build = null;
        if (plus >= 0)
        {
            build = text[(plus + 1)..];
            text = text[..plus];
        }

        var dash = text.IndexOf('-');
        string? pre = null;
        if (dash >= 0)
        {
            pre = text[(dash + 1)..];
            text = text[..dash];
        }

        var parts = text.Split('.');
        if (parts.Length != 3 ||
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor) ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var patch))
        {
            return false;
        }

        parsed = new SemVer(major, minor, patch, pre, build);
        return true;
    }

    public int CompareTo(SemVer other)
    {
        var result = Major.CompareTo(other.Major);
        if (result != 0) return result;
        result = Minor.CompareTo(other.Minor);
        if (result != 0) return result;
        result = Patch.CompareTo(other.Patch);
        if (result != 0) return result;
        if (PreRelease is null && other.PreRelease is null) return 0;
        if (PreRelease is null) return 1;
        if (other.PreRelease is null) return -1;
        return string.CompareOrdinal(PreRelease, other.PreRelease);
    }

    public override string ToString() =>
        Build is null
            ? PreRelease is null ? $"{Major}.{Minor}.{Patch}" : $"{Major}.{Minor}.{Patch}-{PreRelease}"
            : PreRelease is null ? $"{Major}.{Minor}.{Patch}+{Build}" : $"{Major}.{Minor}.{Patch}-{PreRelease}+{Build}";
}

public sealed record ResourceRef(string ResourceId, string Owner, string Type, string? Revision = null, Scope? Scope = null)
{
    [JsonIgnore]
    public string IdentityKey => $"{Owner}/{Type}/{ResourceId}";

    public ResourceRef WithRevision(string? revision) => this with { Revision = revision };

    public ResourceRef WithoutRevision() => this with { Revision = null };

    public override string ToString() => Revision is null ? IdentityKey : $"{IdentityKey}@{Revision}";
}

public sealed record PrincipalRef(string PrincipalId, PrincipalKind Kind);

public sealed record CapabilityRef(string CapabilityId, string Version);

public sealed record Scope(
    string TenantId,
    string WorkspaceId,
    string PrincipalId,
    string? Purpose = null,
    string? DeviceId = null);

public sealed record RequestContext(
    string RequestId,
    PrincipalRef Principal,
    string? SessionId,
    Scope Scope,
    DateTimeOffset? Deadline = null,
    string? Locale = null,
    string? TraceId = null)
{
    public static RequestContext For(PrincipalRef principal, Scope scope, string? sessionId = null, DateTimeOffset? deadline = null) =>
        new(
            $"req-{Guid.NewGuid():N}",
            principal,
            sessionId,
            scope,
            deadline,
            null,
            $"trace-{Guid.NewGuid():N}");
}

public sealed record CapabilityDescriptor
{
    public required string CapabilityId { get; init; }
    public required string Version { get; init; }
    public required string Owner { get; init; }
    public required string Provider { get; init; }
    public IReadOnlyList<string> Consumers { get; init; } = [];
    public IReadOnlyList<string> EntryPoints { get; init; } = [];
    public IReadOnlyList<EffectClass> Effects { get; init; } = [];
    public IReadOnlyList<string> RequiredScopes { get; init; } = [];
    public string Lifecycle { get; init; } = "active";
    public IReadOnlyList<string> PlatformMatrix { get; init; } = [];
    public IReadOnlyList<string> BackendMatrix { get; init; } = [];
    public string Health { get; init; } = "healthy";
    public string RecoveryRules { get; init; } = "owner-recovery";
    public string Description { get; init; } = "";
}

public sealed record OperationEnvelope(
    string OperationId,
    PrincipalRef Actor,
    string CapabilityId,
    string CapabilityVersion,
    ResourceRef Target,
    string? ExpectedRevision,
    Scope Scope,
    EffectClass EffectClass,
    string IdempotencyKey,
    string? ApprovalRef = null,
    string? ParametersHash = null,
    string? Purpose = null,
    RiskClass Risk = RiskClass.Medium,
    string? SessionId = null,
    string? CorrelationId = null);

public sealed record OperationReceipt(
    string ReceiptId,
    string OperationId,
    OperationState State,
    string Owner,
    EffectClass EffectClass,
    string IdempotencyKey,
    DateTimeOffset CompletedAt,
    string? ResourceRevision = null,
    AuditReceipt? Audit = null,
    ErrorEnvelope? Error = null,
    string? ExternalOutcome = null,
    string? ApprovalRef = null)
{
    public bool IsSuccess => State == OperationState.Committed;
}

public sealed record OperationDispatchResult(
    OperationReceipt Receipt,
    bool Replayed,
    string? ResultReference = null,
    string? Data = null);

public sealed record AuditReceipt(string AuditId, string EventId, long Sequence, DateTimeOffset RecordedAt, string Hash);

public sealed record AuditEvent(
    string EventId,
    DateTimeOffset OccurredAt,
    PrincipalRef Actor,
    string? ActorSession,
    string Action,
    ResourceRef Target,
    string TargetOwner,
    Scope Scope,
    string Outcome,
    string? DecisionRef,
    string? ReceiptRef,
    IReadOnlyDictionary<string, string> Metadata);

public sealed record AuditQuery(
    string? Action = null,
    string? TargetOwner = null,
    string? ResourceId = null,
    string? ActorId = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    int Skip = 0,
    int Take = 100);

public sealed record AuditPage(IReadOnlyList<AuditEvent> Events, int Total, string? NextCursor = null);

public sealed record EventEnvelope<T>(
    string EventId,
    string Type,
    string Version,
    DateTimeOffset OccurredAt,
    PrincipalRef Actor,
    ResourceRef Subject,
    T Data,
    string? CorrelationId = null,
    string? CausationId = null);

public sealed record Subscription(
    string SubscriptionId,
    string Filter,
    string? Cursor = null,
    int MaxInFlight = 8,
    string Backpressure = "bounded");

public static class V10Guard
{
    public static string Required(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw Validation($"value.{name}.required", name, $"A non-empty {name} is required.");
        }

        return value.Trim();
    }

    public static void NotNull<T>(T? value, string name) where T : class
    {
        if (value is null)
        {
            throw Validation($"value.{name}.required", name, $"{name} is required.");
        }
    }

    public static V10Exception Validation(string code, string owner, string message, string? traceId = null) =>
        new(new V10Error(code, ErrorCategory.Validation, message, false, owner, [], traceId ?? "local"));

    public static V10Exception Denied(string code, string owner, string message, string? traceId = null, params Remedy[] remedies) =>
        new(new V10Error(code, ErrorCategory.Permission, message, false, owner, remedies, traceId ?? "local"));

    public static V10Exception Conflict(string code, string owner, string message, string? traceId = null) =>
        new(new V10Error(code, ErrorCategory.Conflict, message, true, owner, [], traceId ?? "local"));

    public static V10Exception NotFound(string code, string owner, string message, string? traceId = null) =>
        new(new V10Error(code, ErrorCategory.NotFound, message, false, owner, [], traceId ?? "local"));

    public static V10Exception Unavailable(string code, string owner, string message, string? traceId = null, bool retryable = true) =>
        new(new V10Error(code, ErrorCategory.Unavailable, message, retryable, owner, [], traceId ?? "local"));

    public static V10Exception Unsupported(string code, string owner, string message, string? traceId = null) =>
        new(new V10Error(code, ErrorCategory.Unsupported, message, false, owner, [], traceId ?? "local"));

    public static void EnsureContext(RequestContext? ctx, CancellationToken ct)
    {
        NotNull(ctx, nameof(ctx));
        ct.ThrowIfCancellationRequested();
        if (ctx!.Deadline is { } deadline && DateTimeOffset.UtcNow >= deadline)
        {
            throw new V10Exception(new V10Error(
                "platform.deadline_exceeded",
                ErrorCategory.Timeout,
                "The request deadline elapsed before the operation completed.",
                true,
                "F-PLAT",
                [],
                ctx.TraceId ?? "local"));
        }
    }
}
