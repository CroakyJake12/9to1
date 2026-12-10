using System.Globalization;
using System.Text.Json;
using HavenOS.Home.Core;

namespace HavenOS.Home;

/// <summary>V7 application phase for one attempt to apply a requested model setting to the
/// affected inference sessions. Succeeded, Failed and Partial result come only from actual
/// session acknowledgements.</summary>
public enum HomeModelApplicationPhase { NoPending, Validating, Applying, Succeeded, Failed, Partial }

/// <summary>One affected session's own outcome. A failed or unresolved session never inherits
/// another session's confirmed allocation.</summary>
public enum HomeModelApplicationSessionState { Validating, Applying, Succeeded, Failed, Unresolved }

/// <summary>The exact retained request captured when Apply was pressed: the authenticated local
/// profile, exact model/role, requested tokens, affected scope and attempt number.</summary>
public sealed record HomeModelApplicationRequest(
    string ProfileId,
    string ModelStableKey,
    string Role,
    int RequestedTokens,
    string Scope,
    int AttemptNumber);

/// <summary>One affected inference session. A null confirmed allocation means the session's
/// allocation is unknown and is shown as unverified, never as zero.</summary>
public sealed record HomeModelApplicationSession(
    string SessionId,
    string Name,
    HomeModelApplicationSessionState State,
    int? ConfirmedTokens);

public sealed record HomeModelApplicationAttempt(
    long Revision,
    HomeModelApplicationRequest Request,
    HomeModelApplicationPhase Phase,
    string Outcome,
    DateTimeOffset StartedAtUtc,
    IReadOnlyList<HomeModelApplicationSession> Sessions)
{
    public bool HasUnresolved => Sessions.Any(session => session.State is
        HomeModelApplicationSessionState.Failed or HomeModelApplicationSessionState.Unresolved);
}

public sealed record HomeModelApplicationDecision(
    bool Succeeded,
    string Code,
    string Explanation,
    HomeModelApplicationAttempt? Attempt);

/// <summary>Pure V7 s4.C.b.i.4–6 application state. It validates a genuine request, names each
/// affected session, resolves outcomes individually and retries only unresolved scope.</summary>
public static class HomeModelApplicationEditor
{
    public const int MaximumSessions = 64;
    public const int MaximumAttempts = 16;

    public static HomeModelApplicationDecision Begin(HomeModelApplicationRequest requested,
        IReadOnlyList<HomeModelApplicationSession> affected, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(affected);
        if (string.IsNullOrWhiteSpace(requested.ProfileId) || string.IsNullOrWhiteSpace(requested.ModelStableKey))
            return Refuse("ApplicationScopeUnavailable", "The authenticated profile and exact model are required.");
        if (!IsKnownRole(requested.Role))
            return Refuse("ApplicationRoleUnavailable", "Choose the Inference, Vision or Voice role before applying.");
        if (requested.RequestedTokens <= 0)
            return Refuse("ApplicationTokensInvalid", "Choose a positive whole-token request before applying.");
        if (string.IsNullOrWhiteSpace(requested.Scope))
            return Refuse("ApplicationScopeUnavailable", "The affected session scope is required; nothing was applied.");
        if (requested.AttemptNumber < 1)
            return Refuse("ApplicationAttemptInvalid", "The attempt number must be positive.");
        if (affected.Count is < 1 or > MaximumSessions)
            return Refuse("ApplicationSessionsUnavailable", affected.Count == 0
                ? "No connected inference runtime reports affected sessions; nothing can be applied."
                : $"An attempt can name at most {MaximumSessions:N0} affected sessions.");
        if (affected.Any(session => session is null || string.IsNullOrWhiteSpace(session.SessionId) ||
                string.IsNullOrWhiteSpace(session.Name) || session.ConfirmedTokens is <= 0) ||
            affected.Select(session => session.SessionId).Distinct(StringComparer.Ordinal).Count() != affected.Count)
            return Refuse("ApplicationSessionsUnavailable",
                "Affected sessions must have unique stable identities and only known positive allocations.");

        var attempt = new HomeModelApplicationAttempt(1, requested, HomeModelApplicationPhase.Validating,
            "Validating the retained request against the affected sessions.", now,
            affected.Select(session => new HomeModelApplicationSession(session.SessionId, session.Name,
                HomeModelApplicationSessionState.Validating, session.ConfirmedTokens)).ToArray());
        return new(true, "ApplicationValidating",
            "The retained request is being validated. Duplicate submission is disabled.", attempt);
    }

    public static HomeModelApplicationDecision Advance(HomeModelApplicationAttempt attempt)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        if (attempt.Phase != HomeModelApplicationPhase.Validating)
            return Refuse("ApplicationPhaseInvalid", "Only a validating attempt can begin applying.");
        return new(true, "ApplicationApplying", "Applying the retained request to the affected sessions.",
            attempt with
            {
                Phase = HomeModelApplicationPhase.Applying,
                Outcome = "Applying the retained request to the affected sessions.",
                Sessions = attempt.Sessions.Select(session => session with
                {
                    State = HomeModelApplicationSessionState.Applying
                }).ToArray()
            });
    }

    /// <summary>Records one session's own acknowledgement. Success requires the confirmed
    /// allocation it actually reports; a failure or an unknown outcome keeps the last confirmed
    /// allocation rather than inheriting another session's result.</summary>
    public static HomeModelApplicationDecision Acknowledge(HomeModelApplicationAttempt attempt,
        string sessionId, bool succeeded, int? confirmedTokens, string? explanation = null)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        if (attempt.Phase is not (HomeModelApplicationPhase.Validating or HomeModelApplicationPhase.Applying))
            return Refuse("ApplicationPhaseInvalid", "Only a pending application can acknowledge a session.");
        var session = attempt.Sessions.FirstOrDefault(item =>
            StringComparer.Ordinal.Equals(item.SessionId, sessionId));
        if (session is null)
            return Refuse("ApplicationSessionUnknown", "That session is not in the retained affected scope.");
        if (succeeded && confirmedTokens is not > 0)
            return Refuse("ApplicationOutcomeUnconfirmed",
                "A successful acknowledgement must report the session's confirmed positive allocation.");

        var sessions = attempt.Sessions.Select(item => item.SessionId != sessionId ? item : item with
        {
            State = succeeded ? HomeModelApplicationSessionState.Succeeded
                : HomeModelApplicationSessionState.Failed,
            ConfirmedTokens = succeeded ? confirmedTokens : item.ConfirmedTokens
        }).ToArray();
        return new(true, "ApplicationOutcomeRecorded",
            explanation ?? $"Recorded the session outcome. Confirm completion when every session has reported.",
            attempt with
            {
                Phase = HomeModelApplicationPhase.Applying,
                Outcome = explanation ?? "Recording individual session outcomes.",
                Sessions = sessions
            });
    }

    /// <summary>Marks sessions that reported no acknowledgement as unresolved and resolves the
    /// attempt from the outcomes actually recorded.</summary>
    public static HomeModelApplicationDecision Complete(HomeModelApplicationAttempt attempt, string? explanation = null)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        if (attempt.Phase is not (HomeModelApplicationPhase.Validating or HomeModelApplicationPhase.Applying))
            return Refuse("ApplicationPhaseInvalid", "Only a pending application can be completed.");
        var sessions = attempt.Sessions.Select(session =>
            session.State is HomeModelApplicationSessionState.Applying or HomeModelApplicationSessionState.Validating
                ? session with { State = HomeModelApplicationSessionState.Unresolved }
                : session).ToArray();
        var succeeded = sessions.Count(session => session.State == HomeModelApplicationSessionState.Succeeded);
        var unresolved = sessions.Count(session => session.State is
            HomeModelApplicationSessionState.Failed or HomeModelApplicationSessionState.Unresolved);
        var phase = unresolved == 0 && succeeded == sessions.Length ? HomeModelApplicationPhase.Succeeded
            : succeeded > 0 ? HomeModelApplicationPhase.Partial
            : HomeModelApplicationPhase.Failed;
        var outcomes = sessions.Select(session => $"{session.Name}: {StateLabel(session.State)}" +
            (session.ConfirmedTokens is { } tokens ? $" ({tokens:N0} tokens)" : " (allocation unknown)"));
        var text = explanation ?? phase switch
        {
            HomeModelApplicationPhase.Succeeded => "Every affected session confirmed the retained request.",
            HomeModelApplicationPhase.Partial => "Some affected sessions confirmed the request; the others remain unresolved.",
            _ => "No affected session confirmed the request. The attempted value and last usable allocation are retained."
        };
        return new(phase != HomeModelApplicationPhase.Failed, phase switch
        {
            HomeModelApplicationPhase.Succeeded => "ApplicationSucceeded",
            HomeModelApplicationPhase.Partial => "ApplicationPartial",
            _ => "ApplicationFailed"
        }, string.Join("\n", outcomes.Append(text)), attempt with
        {
            Phase = phase,
            Outcome = text,
            Sessions = sessions
        });
    }

    /// <summary>Starts a new attempt over only the failed or unresolved sessions, preserving every
    /// session that already confirmed its allocation.</summary>
    public static HomeModelApplicationDecision RetryUnresolved(HomeModelApplicationAttempt attempt,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        if (attempt.Phase is not (HomeModelApplicationPhase.Failed or HomeModelApplicationPhase.Partial) ||
            !attempt.HasUnresolved)
            return Refuse("ApplicationRetryUnavailable", "Only a failed or partial attempt with unresolved sessions can be retried.");
        var retry = attempt.Request with { AttemptNumber = attempt.Request.AttemptNumber + 1 };
        return new(true, "ApplicationRetrying",
            "Retrying only the unresolved sessions; confirmed allocations are preserved.",
            attempt with
            {
                Revision = attempt.Revision + 1,
                Request = retry,
                Phase = HomeModelApplicationPhase.Validating,
                StartedAtUtc = now,
                Outcome = "Retrying only the unresolved sessions; confirmed allocations are preserved.",
                Sessions = attempt.Sessions.Select(session => session.State == HomeModelApplicationSessionState.Succeeded
                    ? session
                    : session with { State = HomeModelApplicationSessionState.Validating }).ToArray()
            });
    }

    public static string StateLabel(HomeModelApplicationSessionState state) => state switch
    {
        HomeModelApplicationSessionState.Validating => "Validating",
        HomeModelApplicationSessionState.Applying => "Applying",
        HomeModelApplicationSessionState.Succeeded => "Succeeded",
        HomeModelApplicationSessionState.Failed => "Failed",
        _ => "Unresolved"
    };

    public static string PhaseLabel(HomeModelApplicationPhase phase) => phase switch
    {
        HomeModelApplicationPhase.NoPending => "No pending application",
        HomeModelApplicationPhase.Validating => "Validating",
        HomeModelApplicationPhase.Applying => "Applying",
        HomeModelApplicationPhase.Succeeded => "Succeeded",
        HomeModelApplicationPhase.Partial => "Partial result",
        _ => "Failed"
    };

    private static bool IsKnownRole(string role) => role is "chat" or "voice" or "vision";

    private static HomeModelApplicationDecision Refuse(string code, string message) =>
        new(false, code, message, null);
}

public sealed record HomeModelApplicationSessionResult(
    string SessionId,
    bool Succeeded,
    int? ConfirmedTokens,
    string Code,
    string Explanation);

/// <summary>The real inference-runtime port: it reports the sessions that would be affected and
/// acknowledges their own outcomes when the retained request is applied. A host without a connected
/// runtime supplies no source, so the profile editor states that nothing can be applied.</summary>
public interface IHomeModelApplicationSessionSource
{
    Task<IReadOnlyList<HomeModelApplicationSession>> ReadAffectedAsync(string modelStableKey,
        string role, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HomeModelApplicationSessionResult>> ApplyAsync(
        HomeModelApplicationAttempt attempt, CancellationToken cancellationToken = default);
}

public interface IHomeModelApplicationRepository
{    Task<IReadOnlyList<HomeModelApplicationAttempt>> ListAsync(string profileId, string modelStableKey,
        CancellationToken cancellationToken = default);

    Task<HomeModelApplicationAttempt?> AppendAsync(string profileId, string modelStableKey,
        HomeModelApplicationAttempt attempt, CancellationToken cancellationToken = default);
}

/// <summary>Durable attempted applications through Home's canonical record store. A profile and
/// model own their attempts; the newest bounded history is retained after success or failure.</summary>
public sealed class HomeModelApplicationRepository(IHomeCoreStateStore store) : IHomeModelApplicationRepository
{
    private const string RecordType = "home.model-application";

    public static string ProfileKey(string profileId, string modelStableKey)
    {
        var profile = profileId ?? string.Empty;
        var model = modelStableKey ?? string.Empty;
        return $"{profile.Length}:{profile}{model.Length}:{model}";
    }

    public async Task<IReadOnlyList<HomeModelApplicationAttempt>> ListAsync(string profileId,
        string modelStableKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(profileId) || string.IsNullOrWhiteSpace(modelStableKey))
            return Array.Empty<HomeModelApplicationAttempt>();
        var read = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new InvalidOperationException(read.Failure?.Message ?? "Home application state unavailable.");
        var envelope = read.State!.Records.SingleOrDefault(record =>
            record.RecordId == RecordId(ProfileKey(profileId, modelStableKey)));
        return envelope is null ? Array.Empty<HomeModelApplicationAttempt>() : Decode(envelope);
    }

    public async Task<HomeModelApplicationAttempt?> AppendAsync(string profileId, string modelStableKey,
        HomeModelApplicationAttempt attempt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        if (string.IsNullOrWhiteSpace(profileId) || string.IsNullOrWhiteSpace(modelStableKey) ||
            !string.Equals(attempt.Request.ProfileId, profileId, StringComparison.Ordinal) ||
            !string.Equals(attempt.Request.ModelStableKey, modelStableKey, StringComparison.Ordinal))
            return null;
        var read = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new InvalidOperationException(read.Failure?.Message ?? "Home application state unavailable.");
        var id = RecordId(ProfileKey(profileId, modelStableKey));
        var envelope = read.State!.Records.SingleOrDefault(record => record.RecordId == id);
        var expected = envelope?.Revision ?? 0;
        var existing = envelope is null ? [] : Decode(envelope);
        // One retained state per attempt number: a validating/applying/completed transition updates
        // that attempt instead of appending duplicate history rows.
        var history = existing.Where(item =>
                item.Request.AttemptNumber != attempt.Request.AttemptNumber)
            .Append(attempt)
            .OrderBy(item => item.Request.AttemptNumber)
            .TakeLast(HomeModelApplicationEditor.MaximumAttempts).ToArray();
        var replacement = new HomeCoreStateRecord(id, RecordType, 1,
            HomeDataScope.DeviceLocal, HomeRecordAuthority.LocalCanonical, expected + 1,
            JsonSerializer.SerializeToElement(history, HomeModelApplicationJson.Options));
        var write = await store.WriteAsync(replacement, expected, cancellationToken).ConfigureAwait(false);
        return write.IsSuccess ? attempt : null;
    }

    private static HomeModelApplicationAttempt[] Decode(HomeCoreStateRecord envelope)
    {
        if (envelope.SchemaVersion != 1 || envelope.RecordType != RecordType)
            throw new InvalidDataException("Unsupported Home application schema; state preserved.");
        var attempts = JsonSerializer.Deserialize<List<HomeModelApplicationAttempt>>(envelope.Payload,
            HomeModelApplicationJson.Options)
            ?? throw new InvalidDataException("The saved application state is empty; state preserved.");
        if (attempts.Count > HomeModelApplicationEditor.MaximumAttempts ||
            attempts.Select(attempt => attempt.Request.AttemptNumber).Distinct().Count() != attempts.Count)
            throw new InvalidDataException("The saved application state is invalid; state preserved.");
        return attempts.OrderByDescending(attempt => attempt.Request.AttemptNumber).ToArray();
    }

    private static string RecordId(string key) => "home.model-application:" + key;
}

public static class HomeModelApplicationJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = false };
}
