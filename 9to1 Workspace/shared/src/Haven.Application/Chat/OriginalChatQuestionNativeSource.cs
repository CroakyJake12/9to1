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
