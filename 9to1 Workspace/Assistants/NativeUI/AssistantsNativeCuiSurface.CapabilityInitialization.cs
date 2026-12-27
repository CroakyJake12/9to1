using Haven.Application;
using System.Runtime.ExceptionServices;
using HavenOS.Apps.Assistants.Contracts;

namespace HavenOS.Apps.Assistants.NativeUI;

public sealed partial class AssistantsNativeCuiSurface
{
    private AssistantConfigurationDraft.Submission? _configurationInitializationTarget;
    private AssistantOriginalCapabilityInitializationIntent? _configurationInitializationIntent;
    private AssistantOriginalCapabilityInitializationObservation? _configurationInitializationDelivery;
    private long _configurationInitializationRequest;

    private bool IsConfigurationInitializationCurrent(AssistantConfigurationDraft.Submission submitted, long request) =>
        !IsRetiring && request == _configurationInitializationRequest &&
        ReferenceEquals(submitted, _configurationInitializationTarget) &&
        AssistantConfigurationCapabilityPreferences.IsCurrent(Bindings.OriginalDraft, submitted) &&
        _controller.Snapshot.SelectedAssistant is { } selected &&
        selected.Identity == submitted.Identity && selected.Revision == submitted.ExpectedRevision;

    private async Task ReviewConfigurationCapabilityInitializationAsync(CancellationToken token)
    {
        if (Bindings.IsActionAvailable("assistants.configuration.capabilities.setup.review") != true) return;
        if (!await CheckLibraryAsync(true, null, token)) return;
        var submitted = Bindings.OriginalDraft!.CaptureSubmission();
        var request = checked(++_configurationInitializationRequest);
        _configurationInitializationTarget = submitted; _configurationInitializationIntent = null;
        PublishSynchronous(() =>
        {
            Bindings.BeginOriginalCapabilityInitializationReview(submitted);
            Bindings.SetOriginalCapabilityInitializationBusy(true);
        });
        try
        {
            var intent = await SourceAsync(() => _controller.PrepareOriginalConfigurationCapabilityInitializationAsync(Guid.NewGuid(), token));
            if (IsConfigurationInitializationCurrent(submitted, request)) PublishSynchronous(() =>
            {
                if (IsConfigurationInitializationCurrent(submitted, request) &&
                    Bindings.PublishOriginalCapabilityInitializationIntent(submitted, intent))
                    _configurationInitializationIntent = intent;
            });
        }
        catch
        {
            if (IsConfigurationInitializationCurrent(submitted, request))
                PublishSynchronous(() => Bindings.SetOriginalCapabilityInitializationStatus("Couldn’t check tools. Review your local library and try again."));
            throw;
        }
        finally { CompleteConfigurationInitializationBusy(submitted, request); }
    }

    private async Task StartConfigurationCapabilityInitializationAsync(CancellationToken token)
    {
        var submitted = _configurationInitializationTarget; var intent = _configurationInitializationIntent;
        var request = _configurationInitializationRequest;
        if (submitted is null || intent is null || !IsConfigurationInitializationCurrent(submitted, request) ||
            Bindings.IsActionAvailable("assistants.configuration.capabilities.setup.start") != true) return;
        AssistantOriginalCapabilityInitializationObservation? delivery = null;
        var failures = new List<Exception>();
        var initialized = false;
        PublishSynchronous(() => Bindings.SetOriginalCapabilityInitializationBusy(true));
        try
        {
            delivery = await SourceAsync(() => _controller.StartOriginalConfigurationCapabilityInitializationAsync(intent, token));
            _configurationInitializationDelivery = delivery; // SAME delivery retained before any pending UI callback.
            if (IsConfigurationInitializationCurrent(submitted, request)) PublishSynchronous(() =>
            {
                if (IsConfigurationInitializationCurrent(submitted, request))
                    Bindings.SetOriginalCapabilityInitializationStatus("Setup is running. Review its individual request in Home; this Assistant remains open while you do so.");
            });
            // Business setup now belongs to its process issuer. This action owns
            // observation delivery only; normal close first retires that delivery
            // and then joins the SAME wait. Unsaved form edits remain protected.
            ReleasePreparationBlock();
            if (IsRetiring) delivery.RequestOriginalRetirement();
            if (_presentToolSetup is { } present && IsConfigurationInitializationCurrent(submitted, request) &&
                await SourceAsync(delivery.ObservePendingReviewAsync) is { Length: > 0 } requestId &&
                IsConfigurationInitializationCurrent(submitted, request))
                await SourceAsync(() => present(requestId, token), viewWithdrawal: true);
            var completion = await SourceAsync(() => _controller.WaitOriginalConfigurationCapabilityInitializationAsync(delivery, CancellationToken.None));
            if (!ReferenceEquals(completion.OriginalObservation, delivery))
                throw new UnauthorizedAccessException("The setup result belongs to another original delivery.");
            if (IsConfigurationInitializationCurrent(submitted, request)) PublishSynchronous(() =>
            {
                if (!IsConfigurationInitializationCurrent(submitted, request)) return;
                initialized = completion.Kind == CapabilityOriginalInitializationCompletionKind.Initialized;
                _configurationInitializationIntent = null;
                Bindings.ClearInitializationIntent();
                Bindings.SetOriginalCapabilityInitializationStatus(completion.Kind switch
                {
                    CapabilityOriginalInitializationCompletionKind.Initialized => "Built-in tools are ready. Choose the integrations to use.",
                    CapabilityOriginalInitializationCompletionKind.DeclinedBeforeEffect => "Setup declined. No tools were added.",
                    CapabilityOriginalInitializationCompletionKind.ObservationRetired => "This view detached from setup. The original operation remains owned by the application.",
                    _ => throw new InvalidOperationException("The actual setup delivery returned an unsupported outcome.")
                });
            });
        }
        catch (Exception cause) { failures.Add(cause); }
        finally
        {
            // Detach only the SAME returned observation. Never close the global
            // initializer, Home WRITE claim, catalogue, registry or SQL store.
            if (delivery is not null)
                try { await SourceAsync(() => _controller.CloseOriginalObservationAsync(delivery)); }
                catch (Exception cause) { failures.Add(cause); }
            if (ReferenceEquals(delivery, _configurationInitializationDelivery))
                _configurationInitializationDelivery = null;
            try { CompleteConfigurationInitializationBusy(submitted, request); }
            catch (Exception cause) { failures.Add(cause); }
        }
        if (initialized && failures.Count == 0 && IsConfigurationInitializationCurrent(submitted, request))
            await ReadConfigurationCapabilitiesAsync(token);
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException("Actual setup delivery/publication/close originals failed.", failures);
    }

    private void CompleteConfigurationInitializationBusy(AssistantConfigurationDraft.Submission submitted, long request)
    {
        if (IsRetiring || request != _configurationInitializationRequest ||
            !ReferenceEquals(submitted, _configurationInitializationTarget)) return;
        PublishSynchronous(() =>
        {
            if (!IsRetiring && request == _configurationInitializationRequest &&
                ReferenceEquals(submitted, _configurationInitializationTarget))
                Bindings.SetOriginalCapabilityInitializationBusy(false);
        });
    }
}
