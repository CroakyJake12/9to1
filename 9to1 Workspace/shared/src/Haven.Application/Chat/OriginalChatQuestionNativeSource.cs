namespace Haven.Application;

/// <summary>Opaque exact native input held by the actual bound original source.
/// A persisted input identity, copied request, or arbitrary implementation of
/// this interface is not a current native presentation.</summary>
public interface IOriginalChatQuestionNativeInput { }

/// <summary>Read-only observation of an admitted original native presentation.
/// Withdrawal is a real no-answer observation, never implicit user cancellation.</summary>
public interface IOriginalChatQuestionNativeAdmission
{
    long PresentationGeneration { get; }
    Task Withdrawn { get; }
}

public enum OriginalChatQuestionNativeDisposition { Unavailable, Current }

/// <summary>Optional port on the SAME trusted original Space policy source
/// already bound by application composition. The real native implementation
/// authenticates its own one-shot input and mounted owner. This is not a
/// registration API, permission grant or alternate Chat sender.</summary>
public interface IOriginalChatQuestionNativeSource
{
    IOriginalChatQuestionNativeInput? ClaimOriginalQuestionInput(PersistedChatInputIntent sameInput,
        ChatOrdinaryOriginalInvocation original, CancellationToken originalBusiness);

    Task<IOriginalChatQuestionNativeAdmission?> CaptureOriginalQuestionNativeAsync(
        IOriginalChatQuestionNativeInput input, ChatOrdinaryOriginalInvocation original,
        PersistedChatInputReceipt sameReceipt, Guid operationId, Guid assistantMessageId, CancellationToken token);

    Task<OriginalChatQuestionNativeDisposition> ValidateOriginalQuestionNativeAsync(
        IOriginalChatQuestionNativeInput input, ChatOrdinaryOriginalInvocation original,
        IOriginalChatQuestionNativeAdmission sameAdmission, bool requirePresented, CancellationToken token);

    Task<OriginalChatQuestionNativeDisposition> PresentOriginalQuestionNativeAsync(
        IOriginalChatQuestionNativeInput input, ChatOrdinaryOriginalInvocation original,
        IOriginalChatQuestionNativeAdmission sameAdmission, OriginalChatQuestionPresentationCapability capability,
        CancellationToken token);

    // Release only this exact presentation; never resolve, cancel, answer,
    // reissue or mutate a stored request. Source cleanup owns those decisions.
    Task ReleaseOriginalQuestionNativeAsync(IOriginalChatQuestionNativeInput input,
        ChatOrdinaryOriginalInvocation original, IOriginalChatQuestionNativeAdmission sameAdmission);
}

/// <summary>Each mounted chat page issues and retires its own native binding. Only
/// the live turn holds the registered provider receipt and the actual answer.</summary>
public interface IChatQuestionSurface
{
    Task<IOriginalChatQuestionNativeAdmission?> CaptureAsync(PersistedChatInputReceipt input,
        Guid operationId, Guid replyId, CancellationToken token);
    Task<OriginalChatQuestionNativeDisposition> ValidateAsync(IOriginalChatQuestionNativeAdmission admission,
        bool presented, CancellationToken token);
    Task<OriginalChatQuestionNativeDisposition> PresentAsync(IOriginalChatQuestionNativeAdmission admission,
        OriginalChatQuestionPresentationCapability capability, CancellationToken token);
    Task ReleaseAsync(IOriginalChatQuestionNativeAdmission admission);
}

internal sealed class OrdinaryQuestionSurface(IOriginalChatQuestionNativeSource source,
    IOriginalChatQuestionNativeInput input, ChatOrdinaryOriginalInvocation original) : IChatQuestionSurface
{
    public Task<IOriginalChatQuestionNativeAdmission?> CaptureAsync(PersistedChatInputReceipt receipt,
        Guid operation, Guid reply, CancellationToken token) =>
        source.CaptureOriginalQuestionNativeAsync(input, original, receipt, operation, reply, token);
    public Task<OriginalChatQuestionNativeDisposition> ValidateAsync(IOriginalChatQuestionNativeAdmission admission,
        bool presented, CancellationToken token) =>
        source.ValidateOriginalQuestionNativeAsync(input, original, admission, presented, token);
    public Task<OriginalChatQuestionNativeDisposition> PresentAsync(IOriginalChatQuestionNativeAdmission admission,
        OriginalChatQuestionPresentationCapability capability, CancellationToken token) =>
        source.PresentOriginalQuestionNativeAsync(input, original, admission, capability, token);
    public Task ReleaseAsync(IOriginalChatQuestionNativeAdmission admission) =>
        source.ReleaseOriginalQuestionNativeAsync(input, original, admission);
}

internal interface IQuestionTurnOwner
{
    TimeSpan RemainingQuestionTime(TimeSpan maximum) => maximum;
    bool OwnsOriginalQuestionToken(CancellationToken token);
    Task<T> CaptureQuestionDecision<T>(Func<Task<T>> factory, Action<Task<T>> acquired);
    Task<T> Read<T>(Func<Task<T>> factory, CancellationToken token);
    Task Read(Func<Task> factory, CancellationToken token);
    Task<T> WriteResult<T>(Func<Task<T>> factory);
    Task CleanupOriginalQuestionAsync(Func<Task> factory);
}

internal sealed class TeamQuestionOwner(CloudflareOriginalTaskLedger ledger, CancellationToken turn,
    TeamParticipantDeadline deadline) : IQuestionTurnOwner
{
    public TimeSpan RemainingQuestionTime(TimeSpan maximum) => deadline.Remaining(maximum);
    public bool OwnsOriginalQuestionToken(CancellationToken token) => turn.CanBeCanceled && turn == token;
    public Task<T> CaptureQuestionDecision<T>(Func<Task<T>> factory, Action<Task<T>> acquired) =>
        ledger.Invoke(() =>
        {
            var task = ledger.Track(factory());
            acquired(task);
            return task;
        });
    public Task<T> Read<T>(Func<Task<T>> factory, CancellationToken token) => ledger.Invoke(factory);
    public Task Read(Func<Task> factory, CancellationToken token) => ledger.Invoke(factory);
    public Task<T> WriteResult<T>(Func<Task<T>> factory) => ledger.Invoke(factory);
    public Task CleanupOriginalQuestionAsync(Func<Task> factory) => ledger.Invoke(factory);
}
