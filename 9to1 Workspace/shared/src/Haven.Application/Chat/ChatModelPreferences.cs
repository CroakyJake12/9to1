using Haven.Core;

namespace Haven.Application;

/// <summary>Numeric preferences for one exact model. Never a provider route,
/// permission, system prompt, executable instruction or credential.</summary>
public sealed record ChatModelPreferences(ModelProviderIdentity Identity, int? ContextLimit,
    int? OutputLimit, double? Temperature, double? RepetitionPenalty, bool Review)
{
    public int? LearnedContextLimit { get; init; }

    public int ContextFor(ModelDescriptor model, int fallback)
    {
        if (model.ProviderIdentity != Identity || fallback <= 0 || ContextLimit <= 0 ||
            model.Name != ProviderModelDescriptor.RequestNameFor(Identity.ProviderId, Identity.ModelId))
            throw new InvalidOperationException("The saved chat preferences no longer match this model.");
        var saved = ContextLimit ?? (!Identity.IsLocal ? model.InitialCloudBudget : null);
        var requested = saved ?? fallback;
        if (LearnedContextLimit is > 0 and var measured)
        {
            requested = Math.Min(requested, measured);
            if (!Identity.IsLocal) saved = requested;
        }
        return Bound(model, requested, saved);
    }

    private static int Bound(ModelDescriptor model, int requested, int? saved)
    {
        if (requested <= 0) throw new InvalidOperationException("Choose a positive context limit.");
        if (saved is > 0 && model.ProviderIdentity is { IsLocal: false } &&
            model.Evidence?.Context == ModelEvidenceSource.Estimated)
            return Math.Min(requested, saved.Value);
        return model.ReportedContextWindow is > 0 and var window ? Math.Min(requested, window) : requested;
    }

    internal static int WindowFor(ModelDescriptor model, GenerationOptions? options)
    {
        var saved = options?.CloudContextBudget is { } budget && budget.Model == model.ProviderIdentity
            ? budget.Limit : model.InitialCloudBudget;
        return Bound(model, options?.ContextLimit ?? 32768, saved);
    }

    public static int ApplyEffort(ModelDescriptor model, EffortLevel effort, int validatedLimit) =>
        model.Evidence?.UsesEffortContext == true
            ? LocalInferenceRuntimeProfile.Create(effort, validatedLimit).ContextLimit : validatedLimit;

    // Share the real adapter's allocation before capturing Space sources,
    // selecting history, estimating tokens or offering schemas to a model.
    public static GenerationOptions ConstrainWindow(ModelDescriptor model, EffortLevel effort, GenerationOptions current)
    {
        var limit = ApplyEffort(model, effort, WindowFor(model, current));
        return limit == current.ContextLimit ? current : current with { ContextLimit = limit };
    }

    internal GenerationOptions Apply(ModelDescriptor model, GenerationOptions current)
    {
        if (OutputLimit is <= 0 or > 1_000_000 || Temperature is { } t && (!double.IsFinite(t) || t is < 0 or > 2) ||
            RepetitionPenalty is { } penalty && (!double.IsFinite(penalty) || penalty is < 0 or > 2))
            throw new InvalidOperationException("Review the saved response limits for this model.");
        var output = current.OutputTokenLimit;
        if (OutputLimit is { } ceiling) output = output is > 0 ? Math.Min(ceiling, output.Value) : ceiling;
        return current with
        {
            ContextLimit = ContextFor(model, current.ContextLimit),
            CloudContextBudget = !Identity.IsLocal && (ContextLimit ?? model.InitialCloudBudget ?? LearnedContextLimit) is > 0 and var budget
                ? (Identity, Math.Min(budget, LearnedContextLimit ?? int.MaxValue)) : null,
            OutputTokenLimit = output,
            Temperature = Temperature ?? current.Temperature,
            ProfileRepetitionPenalty = model.Evidence?.CanRequestRepetitionPenalty == true ? RepetitionPenalty : null
        };
    }
}

public interface IChatModelPreferencesReader
{
    Task<ChatModelPreferences?> ReadForChatAsync(ModelDescriptor model, string? expectedProfile, CancellationToken token);
}

public sealed partial class ChatSessionService
{
    private IChatModelPreferencesReader? _modelPreferences;

    public void BindModelPreferences(IChatModelPreferencesReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var previous = Interlocked.CompareExchange(ref _modelPreferences, reader, null);
        if (previous is not null && !ReferenceEquals(previous, reader))
            throw new InvalidOperationException("The current Home model preference owner cannot be replaced.");
    }
}
