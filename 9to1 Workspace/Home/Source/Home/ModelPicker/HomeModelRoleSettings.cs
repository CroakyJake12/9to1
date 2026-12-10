using System.Text.Json;
using HavenOS.Home.Core;

namespace HavenOS.Home;

/// <summary>The V7 s13.C.15 role type choices, in the authored order. The type is an
/// orchestration preference for this profile; it does not itself grant capabilities or
/// permissions to the selected model.</summary>
public enum HomeModelRoleType
{
    Default,
    Mentor,
    Coordinator,
    Worker,
    SwarmWorker,
    Review,
    Safety,
}

/// <summary>The V7 s13.C.15 load triggers, in the authored order. A trigger never bypasses
/// capability, residency, headroom, entitlement, permission or scheduler admission checks.</summary>
public enum HomeModelRoleLoadTrigger
{
    Automatically,
    OnDemand,
    OnStartup,
    WhenIdle,
    WhenAssigned,
    OnFailover,
    Manually,
    PlanRequirement,
    Custom,
}

/// <summary>The V7 s13.C.16 unload choices, in the authored order. Loading and residency
/// remain independent policies with the existing Dulche lifecycle owner.</summary>
public enum HomeModelRoleUnloadTrigger
{
    Automatically,
    AfterTaskCompletion,
    AfterInactivity,
    WhenResourcesNeeded,
    Never,
}

/// <summary>The V7 s13.C.17 review requirements, in the authored order. No choice removes
/// mandatory review, permissions or provider/account boundaries.</summary>
public enum HomeModelRoleReviewRequirement
{
    Automatically,
    AlwaysReview,
    ConsequentialActions,
    FinalOutput,
    None,
}

/// <summary>Preferred mentor/coordinator. Auto lets the owning coordinator choose; None keeps
/// no preference. Selecting a specific eligible profile requires the eligible profile
/// catalogue owner, which this build does not have, so no profile identity is invented here.</summary>
public enum HomeModelCoordinationChoice
{
    Automatic,
    None,
}

/// <summary>One durable Advanced Role Settings record for a model profile (V7 s13.C.15–C.17).
/// Every value is a saved orchestration preference owned by the authenticated local profile and
/// the exact model. It never stands in for an assigned role, an admitted worker, a loaded model
/// or a permission grant.</summary>
public sealed record HomeModelRoleSettingsRecord(
    string StableKey,
    string ProfileId,
    string ModelStableKey,
    bool RoleEnabled,
    HomeModelRoleType RoleType,
    string CustomRoleInstructions,
    HomeModelRoleLoadTrigger LoadTrigger,
    string CustomLoadCondition,
    bool AllowModelAssignment,
    HomeModelCoordinationChoice PreferredMentor,
    HomeModelCoordinationChoice PreferredCoordinator,
    int Independence,
    HomeModelRoleReviewRequirement ReviewRequirements,
    string EscalationConditions,
    HomeModelRoleUnloadTrigger UnloadTrigger,
    int InactivityMinutes,
    int RolePriority,
    bool AllowResourcePreemption,
    bool AllowBackgroundExecution,
    int MaximumInstances,
    long Revision);

public sealed record HomeModelRoleSettingsValidation(
    bool Succeeded,
    string Explanation);

/// <summary>The authored labels, order and validation for Advanced Role Settings. Unsupported or
/// unknown values are refused rather than silently mapped to a supported one.</summary>
public static class HomeModelRoleSettingsEditor
{
    public const int MaximumCustomRoleInstructionsLength = 4_000;
    public const int MaximumCustomLoadConditionLength = 500;
    public const int MaximumEscalationConditionsLength = 1_000;
    public const int MaximumInstancesLimit = 64;
    public const int MaximumInactivityMinutes = 1_440;

    public const string OrchestrationBoundary =
        "Saved as orchestration preferences for this profile. A load trigger or assignment " +
        "permission does not bypass capability, residency, headroom, entitlement, permission or " +
        "scheduler admission checks, and it does not prove that a worker was assigned or loaded.";

    public static IReadOnlyList<HomeModelRoleType> TypeOrder { get; } =
    [
        HomeModelRoleType.Default,
        HomeModelRoleType.Mentor,
        HomeModelRoleType.Coordinator,
        HomeModelRoleType.Worker,
        HomeModelRoleType.SwarmWorker,
        HomeModelRoleType.Review,
        HomeModelRoleType.Safety,
    ];

    public static IReadOnlyList<HomeModelRoleLoadTrigger> LoadTriggerOrder { get; } =
    [
        HomeModelRoleLoadTrigger.Automatically,
        HomeModelRoleLoadTrigger.OnDemand,
        HomeModelRoleLoadTrigger.OnStartup,
        HomeModelRoleLoadTrigger.WhenIdle,
        HomeModelRoleLoadTrigger.WhenAssigned,
        HomeModelRoleLoadTrigger.OnFailover,
        HomeModelRoleLoadTrigger.Manually,
        HomeModelRoleLoadTrigger.PlanRequirement,
        HomeModelRoleLoadTrigger.Custom,
    ];

    public static IReadOnlyList<HomeModelRoleUnloadTrigger> UnloadTriggerOrder { get; } =
    [
        HomeModelRoleUnloadTrigger.Automatically,
        HomeModelRoleUnloadTrigger.AfterTaskCompletion,
        HomeModelRoleUnloadTrigger.AfterInactivity,
        HomeModelRoleUnloadTrigger.WhenResourcesNeeded,
        HomeModelRoleUnloadTrigger.Never,
    ];

    public static IReadOnlyList<HomeModelRoleReviewRequirement> ReviewOrder { get; } =
    [
        HomeModelRoleReviewRequirement.Automatically,
        HomeModelRoleReviewRequirement.AlwaysReview,
        HomeModelRoleReviewRequirement.ConsequentialActions,
        HomeModelRoleReviewRequirement.FinalOutput,
        HomeModelRoleReviewRequirement.None,
    ];

    public static IReadOnlyList<HomeModelCoordinationChoice> CoordinationOrder { get; } =
    [
        HomeModelCoordinationChoice.Automatic,
        HomeModelCoordinationChoice.None,
    ];

    public static string TypeLabel(HomeModelRoleType type) => type switch
    {
        HomeModelRoleType.Default => "Default",
        HomeModelRoleType.Mentor => "Mentor",
        HomeModelRoleType.Coordinator => "Coordinator",
        HomeModelRoleType.Worker => "Worker",
        HomeModelRoleType.SwarmWorker => "Swarm Worker",
        HomeModelRoleType.Review => "Review",
        HomeModelRoleType.Safety => "Safety",
        _ => type.ToString(),
    };

    public static string LoadTriggerLabel(HomeModelRoleLoadTrigger trigger) => trigger switch
    {
        HomeModelRoleLoadTrigger.Automatically => "Automatically — the scheduler decides from role, work and resources",
        HomeModelRoleLoadTrigger.OnDemand => "On demand",
        HomeModelRoleLoadTrigger.OnStartup => "On startup — Dulche service startup",
        HomeModelRoleLoadTrigger.WhenIdle => "When idle — spare resources",
        HomeModelRoleLoadTrigger.WhenAssigned => "When assigned",
        HomeModelRoleLoadTrigger.OnFailover => "On failover",
        HomeModelRoleLoadTrigger.Manually => "Manually",
        HomeModelRoleLoadTrigger.PlanRequirement => "Plan Requirement — the admitted Plan Implementation Procedure requires it",
        HomeModelRoleLoadTrigger.Custom => "Custom — natural-language condition",
        _ => trigger.ToString(),
    };

    public static string UnloadTriggerLabel(HomeModelRoleUnloadTrigger trigger) => trigger switch
    {
        HomeModelRoleUnloadTrigger.Automatically => "Automatically",
        HomeModelRoleUnloadTrigger.AfterTaskCompletion => "After task completion",
        HomeModelRoleUnloadTrigger.AfterInactivity => "After inactivity",
        HomeModelRoleUnloadTrigger.WhenResourcesNeeded => "When resources are needed",
        HomeModelRoleUnloadTrigger.Never => "Never automatically, subject to necessary safety and recovery operations",
        _ => trigger.ToString(),
    };

    public static string ReviewLabel(HomeModelRoleReviewRequirement review) => review switch
    {
        HomeModelRoleReviewRequirement.Automatically => "Automatically",
        HomeModelRoleReviewRequirement.AlwaysReview => "Always review",
        HomeModelRoleReviewRequirement.ConsequentialActions => "Review consequential actions",
        HomeModelRoleReviewRequirement.FinalOutput => "Review final output",
        HomeModelRoleReviewRequirement.None => "No additional role review",
        _ => review.ToString(),
    };

    public static string CoordinationLabel(HomeModelCoordinationChoice choice) => choice switch
    {
        HomeModelCoordinationChoice.Automatic => "Auto",
        HomeModelCoordinationChoice.None => "None",
        _ => choice.ToString(),
    };

    /// <summary>Validates a saved or edited record. Limits carry their real counts, a custom load
    /// condition is required only for the authored Custom trigger, and no value is mapped onto an
    /// unsupported provider level or profile identity.</summary>
    public static HomeModelRoleSettingsValidation Validate(HomeModelRoleSettingsRecord settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var instructions = settings.CustomRoleInstructions?.Trim() ?? string.Empty;
        var condition = settings.CustomLoadCondition?.Trim() ?? string.Empty;
        var escalation = settings.EscalationConditions?.Trim() ?? string.Empty;
        if (!Enum.IsDefined(settings.RoleType) || !Enum.IsDefined(settings.LoadTrigger) ||
            !Enum.IsDefined(settings.UnloadTrigger) || !Enum.IsDefined(settings.ReviewRequirements) ||
            !Enum.IsDefined(settings.PreferredMentor) || !Enum.IsDefined(settings.PreferredCoordinator))
            return new(false, "Choose one of the authored role settings in this build.");
        if (instructions.Length > MaximumCustomRoleInstructionsLength)
            return new(false,
                $"The custom role instructions are {instructions.Length:N0} characters; the limit is " +
                $"{MaximumCustomRoleInstructionsLength:N0}.");
        if (condition.Length > MaximumCustomLoadConditionLength)
            return new(false,
                $"The custom load condition is {condition.Length:N0} characters; the limit is " +
                $"{MaximumCustomLoadConditionLength:N0}.");
        if (settings.LoadTrigger == HomeModelRoleLoadTrigger.Custom && condition.Length == 0)
            return new(false,
                "Describe the custom load condition so the request can be inspected. It is not a provider-native load level.");
        if (escalation.Length > MaximumEscalationConditionsLength)
            return new(false,
                $"The escalation conditions are {escalation.Length:N0} characters; the limit is " +
                $"{MaximumEscalationConditionsLength:N0}.");
        if (settings.Independence is < 0 or > 100)
            return new(false, "Independence is a 0–100 supervision preference.");
        if (settings.RolePriority is < 0 or > 100)
            return new(false, "Role priority is a 0–100 scheduling preference.");
        if (settings.MaximumInstances is < 1 or > MaximumInstancesLimit)
            return new(false,
                $"Maximum instances is {settings.MaximumInstances}; choose 1–{MaximumInstancesLimit}.");
        if (settings.InactivityMinutes is < 0 or > MaximumInactivityMinutes)
            return new(false,
                $"The inactivity interval is {settings.InactivityMinutes} minutes; choose 0–" +
                $"{MaximumInactivityMinutes:N0}. Zero keeps no inactivity interval.");
        if (settings.UnloadTrigger == HomeModelRoleUnloadTrigger.AfterInactivity && settings.InactivityMinutes < 1)
            return new(false,
                "Choose an inactivity interval of at least one minute for After inactivity.");
        var explanation = OrchestrationBoundary;
        if (settings.LoadTrigger == HomeModelRoleLoadTrigger.Custom)
            explanation += " The custom condition is stored as written; Tekton has not translated it " +
                "into validated rules in this build.";
        if (!settings.RoleEnabled)
            explanation += " The role is disabled, so it does not participate in orchestration; " +
                "this does not delete the role or the profile.";
        return new(true, explanation);
    }
}

public interface IHomeModelRoleSettingsRepository
{
    Task<HomeModelRoleSettingsRecord?> GetAsync(string stableKey,
        CancellationToken cancellationToken = default);

    /// <summary>Saves only when <paramref name="expectedRevision"/> still matches the stored
    /// settings (zero for a first save). Null means it changed concurrently.</summary>
    Task<HomeModelRoleSettingsRecord?> SaveAsync(HomeModelRoleSettingsRecord settings,
        long expectedRevision, CancellationToken cancellationToken = default);
}

/// <summary>Durable Advanced Role Settings through Home's canonical record store. They are owned by
/// the authenticated local profile and the exact model, and never stand in for a scheduled role,
/// an admitted worker or a permission decision.</summary>
public sealed class HomeModelRoleSettingsRepository(IHomeCoreStateStore store)
    : IHomeModelRoleSettingsRepository
{
    private const string RecordType = "home.model-role-settings";

    public static string ProfileKey(string profileId, string modelStableKey) =>
        $"{profileId.Length}:{profileId}{modelStableKey.Length}:{modelStableKey}";

    public async Task<HomeModelRoleSettingsRecord?> GetAsync(string stableKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(stableKey)) return null;
        var read = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new InvalidOperationException(read.Failure?.Message ?? "Home role-settings state unavailable.");
        var envelope = read.State!.Records.SingleOrDefault(record => record.RecordId == RecordId(stableKey));
        return envelope is null ? null : Decode(envelope);
    }

    public async Task<HomeModelRoleSettingsRecord?> SaveAsync(HomeModelRoleSettingsRecord settings,
        long expectedRevision, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var validation = HomeModelRoleSettingsEditor.Validate(settings);
        if (!validation.Succeeded) return null;
        if (string.IsNullOrWhiteSpace(settings.StableKey) || string.IsNullOrWhiteSpace(settings.ProfileId) ||
            string.IsNullOrWhiteSpace(settings.ModelStableKey) || settings.Revision != expectedRevision + 1 ||
            !string.Equals(settings.StableKey,
                ProfileKey(settings.ProfileId, settings.ModelStableKey), StringComparison.Ordinal))
            return null;
        var normalized = settings with
        {
            CustomRoleInstructions = settings.CustomRoleInstructions?.Trim() ?? string.Empty,
            CustomLoadCondition = settings.CustomLoadCondition?.Trim() ?? string.Empty,
            EscalationConditions = settings.EscalationConditions?.Trim() ?? string.Empty,
        };
        var envelope = new HomeCoreStateRecord(RecordId(normalized.StableKey), RecordType, 1,
            HomeDataScope.DeviceLocal, HomeRecordAuthority.LocalCanonical, normalized.Revision,
            JsonSerializer.SerializeToElement(normalized));
        var write = await store.WriteAsync(envelope, expectedRevision, cancellationToken).ConfigureAwait(false);
        return write.IsSuccess
            ? Decode(write.State!.Records.Single(item => item.RecordId == envelope.RecordId))
            : null;
    }

    private static HomeModelRoleSettingsRecord Decode(HomeCoreStateRecord envelope)
    {
        if (envelope.SchemaVersion != 1 || envelope.RecordType != RecordType)
            throw new InvalidDataException("Unsupported Home role-settings schema; state preserved.");
        var settings = envelope.Payload.Deserialize<HomeModelRoleSettingsRecord>()
            ?? throw new InvalidDataException("Home role-settings payload is invalid.");
        if (string.IsNullOrWhiteSpace(settings.StableKey) || string.IsNullOrWhiteSpace(settings.ProfileId) ||
            string.IsNullOrWhiteSpace(settings.ModelStableKey) ||
            envelope.RecordId != RecordId(settings.StableKey) ||
            envelope.Revision != settings.Revision || settings.Revision < 1 ||
            !string.Equals(settings.StableKey,
                ProfileKey(settings.ProfileId, settings.ModelStableKey), StringComparison.Ordinal) ||
            !HomeModelRoleSettingsEditor.Validate(settings).Succeeded)
            throw new InvalidDataException("Home role-settings identity, revision or settings are invalid.");
        return settings with
        {
            CustomRoleInstructions = settings.CustomRoleInstructions.Trim(),
            CustomLoadCondition = (settings.CustomLoadCondition ?? string.Empty).Trim(),
            EscalationConditions = (settings.EscalationConditions ?? string.Empty).Trim(),
        };
    }

    private static string RecordId(string stableKey) => "home.model-role-settings:" + stableKey;
}
