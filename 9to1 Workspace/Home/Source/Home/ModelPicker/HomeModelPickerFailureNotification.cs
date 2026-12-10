using HavenOS.Home.Core;

namespace HavenOS.Home;

/// <summary>V7 unified error presentation for the model picker. A consequential picker operation
/// failure is routed to the SAME shared Home notification owner instead of a second app-owned error
/// surface; the inline picker status remains the context-local recovery control. The payload carries
/// only the operation's safe authored code, message and stable coalescing identity, never provider
/// output, credentials or internal identifiers.</summary>
public sealed record HomeModelPickerFailureNotification(
    string CoalescingKey,
    string Title,
    string Message,
    bool Recoverable);

/// <summary>The shell-owned delivery seam for picker notifications. Production publishes through
/// the canonical shared notification service; tests and absent composition use no sink, so a missing
/// notification owner never turns a successful picker operation into a failure.</summary>
public interface IHomeModelPickerFailureSink
{
    Task PublishAsync(HomeModelPickerFailureNotification failure, CancellationToken cancellationToken = default);
}

/// <summary>Maps a refused picker operation onto one deduplicated notification. Routine validation
/// refusals while the user edits a value do not publish, so typing and disabled controls cannot
/// generate notification spam.</summary>
public static class HomeModelPickerFailureBridge
{
    /// <summary>The stable source identity used by the shared notification owner for picker errors.</summary>
    public const string SourceId = "home.models";

    /// <summary>Operations whose refusal is a real operation failure with retained work or a
    /// recoverable next step. Local edits (moving candidates, toggling sections, choosing a role or a
    /// value) are deliberately excluded because they are ordinary validation.</summary>
    public static bool IsOperationFailure(HomeModelPickerAction action) => action is
        HomeModelPickerAction.SaveRoute or
        HomeModelPickerAction.CommitReasoningLevel or
        HomeModelPickerAction.SaveFirstTimeContextPolicy or
        HomeModelPickerAction.RetryModelPreparation or
        HomeModelPickerAction.Refresh or
        HomeModelPickerAction.RefreshCatalogue or
        HomeModelPickerAction.RefreshConversation or
        HomeModelPickerAction.FinishAudit or
        HomeModelPickerAction.PreviewResolution;

    /// <summary>Builds the notification payload for a failed consequential operation. Returns null
    /// for a success or an excluded validation action. The coalescing key identifies the exact
    /// operation, refusal code and affected target so repeated identical failures update one retained
    /// notification while distinct failures stay separately inspectable.</summary>
    public static HomeModelPickerFailureNotification? TryCreate(HomeModelPickerActionRequest request,
        HomeCoreOperationResult<object> result, string? scope = null, string? category = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(result);
        if (result.Succeeded || !IsOperationFailure(request.Action)) return null;

        var code = string.IsNullOrWhiteSpace(result.Code) ? "OperationFailed" : result.Code.Trim();
        var target = string.Join('|', new[]
        {
            request.Scope ?? scope ?? string.Empty,
            request.Category ?? category ?? string.Empty,
            request.ProviderId ?? string.Empty,
            request.ModelId ?? string.Empty,
            request.ArtifactRevision ?? string.Empty,
            request.RouteId ?? string.Empty,
        });
        var key = $"model-picker:{request.Action}:{code}:{target}";
        var message = string.IsNullOrWhiteSpace(result.Message)
            ? "The model picker operation could not be completed."
            : result.Message.Trim();
        return new(key, TitleFor(request.Action), message, result.Recoverable);
    }

    /// <summary>A concise user-facing title naming the affected operation. It never repeats the raw
    /// exception text.</summary>
    public static string TitleFor(HomeModelPickerAction action) => action switch
    {
        HomeModelPickerAction.SaveRoute => "Model route not saved",
        HomeModelPickerAction.CommitReasoningLevel => "Reasoning level not changed",
        HomeModelPickerAction.SaveFirstTimeContextPolicy => "Context policy not saved",
        HomeModelPickerAction.RetryModelPreparation => "Model not loaded",
        HomeModelPickerAction.Refresh => "Model picker could not refresh",
        HomeModelPickerAction.RefreshCatalogue => "Model list could not refresh",
        HomeModelPickerAction.RefreshConversation => "Chat models could not refresh",
        HomeModelPickerAction.FinishAudit => "Model route audit not completed",
        HomeModelPickerAction.PreviewResolution => "Model route preview unavailable",
        _ => "Model operation failed",
    };
}
