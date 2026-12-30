using Haven.Core;

namespace Haven.Application;

/// <summary>Numeric preferences for one exact model. Never a provider route,
/// permission, system prompt, executable instruction or credential.</summary>
public sealed record ChatModelPreferences(ModelProviderIdentity Identity, int? ContextLimit,
    int? OutputLimit, double? Temperature, double? RepetitionPenalty, bool Review)
{
    public int ContextFor(ModelDescriptor model, int fallback)
    {
        if (model.ProviderIdentity != Identity || fallback <= 0 || ContextLimit <= 0 ||
            model.Name != ProviderModelDescriptor.RequestNameFor(Identity.ProviderId, Identity.ModelId))
            throw new InvalidOperationException("The saved chat preferences no longer match this model.");
        var requested = ContextLimit ?? (!Identity.IsLocal ? model.InitialCloudBudget : null) ?? fallback;
        return model.ReportedContextWindow is > 0 and var window ? Math.Min(requested, window) : requested;
    }

    // Share the real adapter's allocation before capturing Space sources,
    // selecting history, estimating tokens or offering schemas to a model.
    internal static GenerationOptions ConstrainWindow(ModelDescriptor model, EffortLevel effort, GenerationOptions current)
    {
        if (current.ContextLimit <= 0) throw new InvalidOperationException("Choose a positive context limit.");
        var limit = model.ReportedContextWindow is > 0 and var reported
            ? Math.Min(current.ContextLimit, reported) : current.ContextLimit;
        if (model.Evidence?.UsesEffortContext == true)
            limit = LocalInferenceRuntimeProfile.Create(effort, limit).ContextLimit;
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
