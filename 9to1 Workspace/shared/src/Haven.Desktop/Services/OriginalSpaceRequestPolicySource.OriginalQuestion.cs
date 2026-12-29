using System.Runtime.CompilerServices;
using Haven.Application;
using Haven.Desktop.Views.Pages.Chat;

namespace Haven.Desktop.Services;

internal sealed partial class OriginalSpaceRequestPolicySource : IOriginalChatQuestionNativeSource
{
    // Transient input identity handoff on the existing actual policy source.
    // The weak key is the exact original input instance, not a conversation ID
    // or reconstructed metadata; one actual invocation can claim it once.
    private readonly object _questionInputsGate = new();
    private readonly ConditionalWeakTable<PersistedChatInputIntent, NewChatPage.OriginalQuestionSendRegistration>
        _questionInputs = new();

    internal bool RegisterOriginalQuestionInput(NewChatPage.OriginalQuestionSendRegistration registration)
    {
        if (!registration.CanRegister(this)) return false;
        lock (_questionInputsGate)
        {
            if (_questionInputs.TryGetValue(registration.Input, out _)) return false;
            _questionInputs.Add(registration.Input, registration);
            return true;
        }
    }

    internal void ReleaseOriginalQuestionInput(NewChatPage.OriginalQuestionSendRegistration registration)
    {
        lock (_questionInputsGate)
            if (_questionInputs.TryGetValue(registration.Input, out var actual) && ReferenceEquals(actual, registration))
                _questionInputs.Remove(registration.Input);
    }

    public IOriginalChatQuestionNativeInput? ClaimOriginalQuestionInput(PersistedChatInputIntent sameInput,
        ChatOrdinaryOriginalInvocation original, CancellationToken originalBusiness)
    {
        NewChatPage.OriginalQuestionSendRegistration registration;
        lock (_questionInputsGate)
        {
            if (!_questionInputs.TryGetValue(sameInput, out registration!)) return null;
            _questionInputs.Remove(sameInput);
        }
        return registration.TryClaim(this, sameInput, original, originalBusiness) ? registration : null;
    }

    private NewChatPage.OriginalQuestionSendRegistration RequireOriginalQuestionInput(
        IOriginalChatQuestionNativeInput input, ChatOrdinaryOriginalInvocation original)
    {
        if (input is not NewChatPage.OriginalQuestionSendRegistration registration || !registration.Owns(this, original))
            throw new InvalidOperationException("The original question input belongs to another native source.");
        return registration;
    }

    public Task<IOriginalChatQuestionNativeAdmission?> CaptureOriginalQuestionNativeAsync(
        IOriginalChatQuestionNativeInput input, ChatOrdinaryOriginalInvocation original,
        PersistedChatInputReceipt sameReceipt, Guid operationId, Guid assistantMessageId, CancellationToken token)
    {
        var registration = RequireOriginalQuestionInput(input, original);
        return registration.Page.CaptureOriginalQuestionAdmissionAsync(registration, sameReceipt, operationId, assistantMessageId, token);
    }

    public Task<OriginalChatQuestionNativeDisposition> ValidateOriginalQuestionNativeAsync(
        IOriginalChatQuestionNativeInput input, ChatOrdinaryOriginalInvocation original,
        IOriginalChatQuestionNativeAdmission sameAdmission, bool requirePresented, CancellationToken token)
    {
        var registration = RequireOriginalQuestionInput(input, original);
        return registration.Page.ValidateOriginalQuestionAdmissionAsync(registration, sameAdmission, requirePresented, token);
    }

    public Task<OriginalChatQuestionNativeDisposition> PresentOriginalQuestionNativeAsync(
        IOriginalChatQuestionNativeInput input, ChatOrdinaryOriginalInvocation original,
        IOriginalChatQuestionNativeAdmission sameAdmission, OriginalChatQuestionPresentationCapability capability,
        CancellationToken token)
    {
        var registration = RequireOriginalQuestionInput(input, original);
        return registration.Page.PresentOriginalQuestionAdmissionAsync(registration, sameAdmission, capability, token);
    }

    public Task ReleaseOriginalQuestionNativeAsync(IOriginalChatQuestionNativeInput input,
        ChatOrdinaryOriginalInvocation original, IOriginalChatQuestionNativeAdmission sameAdmission)
    {
        var registration = RequireOriginalQuestionInput(input, original);
        return registration.Page.ReleaseOriginalQuestionAdmissionAsync(registration, sameAdmission);
    }
}
