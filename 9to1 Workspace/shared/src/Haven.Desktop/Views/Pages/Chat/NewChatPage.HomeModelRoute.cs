using Avalonia.Threading;
using Haven.Application;
using Haven.Application.Haven;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    internal long ModelSelectionRevision => _modelSelectionRevision;
    private HavenModelProjectionSnapshot? _appliedHomeModelProjection;

    /// <summary>Observe the selected admitted catalogue entry without I/O or route changes.
    /// A stale picker receipt cannot read a newer conversation/model selection. Reasoning
    /// metadata is used only when the current Home snapshot is the exact route already applied.</summary>
    internal HavenTopBarModelInfo? ReadModelPresentation(AuthenticatedResourceActor actor,
        long expectedSelectionRevision, HavenModelProjectionSnapshot? currentHome)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed || _originalWork.IsRetiring || _modelSelectionRevision != expectedSelectionRevision ||
            _selectedModel is not { } selected) return null;
        var admitted = _modelCatalogueCurrent ? AdmittedCatalogueEntry(selected) : null;
        if (admitted is null &&
            (!_hasCommittedHomeRoute ||
             _appliedHomeModelProjection is not { ProviderId: { Length: > 0 } configuredProvider, ModelId: { Length: > 0 } configuredModel } ||
             selected.ProviderIdentity is not { } configuredIdentity ||
             !string.Equals(configuredIdentity.ProviderId, configuredProvider, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(configuredIdentity.ModelId, configuredModel, StringComparison.OrdinalIgnoreCase)))
            return null;

        var identity = admitted?.ProviderIdentity ?? selected.ProviderIdentity;
        var known = identity is not null && !string.IsNullOrWhiteSpace(identity.ProviderId) &&
            !string.IsNullOrWhiteSpace(identity.ModelId);
        var label = admitted?.Label ?? selected.Label;
        var presentation = new HavenTopBarModelInfo(label, false, 0, string.Empty,
            known && identity!.IsLocal, false, null, null, false, null, LocalityKnown: known);
        var applied = _appliedHomeModelProjection;
        if (!_hasCommittedHomeRoute || applied is null || currentHome is null ||
            applied.Actor != actor || currentHome.Actor != actor ||
            applied.AuthenticationRevision != actor.AuthenticationRevision ||
            currentHome.AuthenticationRevision != actor.AuthenticationRevision ||
            applied.ScopeName != "User" || applied.ScopeId != actor.ProfileId ||
            currentHome.ScopeName != applied.ScopeName || currentHome.ScopeId != applied.ScopeId ||
            string.IsNullOrWhiteSpace(applied.RouteId) || applied.RouteRevision <= 0 ||
            currentHome.RouteId != applied.RouteId || currentHome.RouteRevision != applied.RouteRevision ||
            string.IsNullOrWhiteSpace(applied.ProviderId) || string.IsNullOrWhiteSpace(applied.ModelId) ||
            currentHome.ProviderId != applied.ProviderId || currentHome.ModelId != applied.ModelId ||
            currentHome.SelectedReasoningId != applied.SelectedReasoningId ||
            currentHome.AdvertisedReasoningIds is null || applied.AdvertisedReasoningIds is null ||
            !currentHome.AdvertisedReasoningIds.SequenceEqual(applied.AdvertisedReasoningIds, StringComparer.Ordinal) ||
            !string.Equals(_committedHomeModelName, selected.Name, StringComparison.Ordinal) ||
            known && (identity!.ProviderId != applied.ProviderId || identity.ModelId != applied.ModelId))
            return presentation;

        // Revalidate the scale even for callers constructing a record directly.
        // Legacy EffortLevel never supplies an ordinal or a percentage.
        var validated = HavenModelProjectionSnapshot.CreateValidated(actor, actor.AuthenticationRevision,
            applied.ScopeName, applied.ScopeId, applied.RouteId, applied.RouteRevision, applied.Generation,
            applied.ProviderId, applied.ModelId, applied.IsLocal, applied.LocalityKnown,
            applied.AdvertisedReasoningIds, applied.SelectedReasoningId).ToPresentation();
        return validated with
        {
            Name = label,
            IsLocal = known ? identity!.IsLocal : validated.IsLocal,
            LocalityKnown = known || validated.LocalityKnown is true
        };
    }

    /// <summary>Apply only a current, actor-bound Home route to this already selected
    /// conversation. This changes future sends, not the model captured by an active send,
    /// and never submits a pending instruction.</summary>
    internal bool ApplyCommittedHomeModelRoute(HavenModelProjectionSnapshot? snapshot,
        AuthenticatedResourceActor actor, long expectedSelectionRevision)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed || _originalWork.IsRetiring || _modelSelectionRevision != expectedSelectionRevision) return false;
        if (snapshot is not null &&
            (snapshot.Actor != actor || snapshot.ScopeName != "User" ||
             !string.Equals(snapshot.ScopeId, actor.ProfileId, StringComparison.Ordinal)))
            return false;

        if (snapshot is not null && (snapshot.AuthenticationRevision != actor.AuthenticationRevision ||
            snapshot.RouteRevision <= 0 || string.IsNullOrWhiteSpace(snapshot.RouteId))) return false;
        var name = HomeRequestName(snapshot);
        if (snapshot is not null && name is null) return false;
        if (_hasCommittedHomeRoute && _committedHomeModelName == name &&
            _appliedHomeModelProjection is { } previous && snapshot is not null &&
            previous.Actor == actor && previous.RouteId == snapshot.RouteId &&
            previous.RouteRevision == snapshot.RouteRevision &&
            previous.SelectedReasoningId == snapshot.SelectedReasoningId &&
            previous.AdvertisedReasoningIds.SequenceEqual(snapshot.AdvertisedReasoningIds, StringComparer.Ordinal))
            return true;
        _modelSelectionRevision++;
        _hasCommittedHomeRoute = true;
        _appliedHomeModelProjection = snapshot is null ? null : snapshot with
        { AdvertisedReasoningIds = Array.AsReadOnly((snapshot.AdvertisedReasoningIds ?? []).ToArray()) };
        _committedHomeModelName = name;
        // Route persistence belongs to Home. The compatibility preference is
        // projected once by the authenticated workspace, never by each chat.
        var admitted = name is null || !_modelCatalogueCurrent ? null : _admittedCatalogue.FirstOrDefault(
            entry => string.Equals(entry.Name, name, StringComparison.Ordinal));
        _selectedModel = admitted ?? (name is not null && _appliedHomeModelProjection is not null
            ? ConfiguredModelDescriptor(name, _appliedHomeModelProjection)
            : null);
        _modelAvailability = admitted is null ? ChatModelAvailability.Unavailable : ChatModelAvailability.Available;
        _modelAvailabilityCause = null;
        // A change of default must not erase a running job's permission,
        // progress, or pause message. It affects the next ordinary send.
        if (!IsSending && CanonicalPermissionWaiting is null && !new NativeTaskComposerActions(this).IsPassPaused)
            SetProjectionStatus(_modelAvailability == ChatModelAvailability.Unavailable
                ? "The selected model is unavailable. Refresh the model list or choose another model."
                : null);
        _scene.SetConversationHeader(CaptureOriginalConversationTarget(), _conversation.Title, SelectedModelLabel);
        ModelChanged?.Invoke(this, EventArgs.Empty);
        PublishOriginalModelGateVisual();
        return true;
    }

    /// <summary>Display-only descriptor for a saved Home route whose model is not currently
    /// admitted by the provider catalogue. It preserves the configured name for header/top-bar
    /// presentation; send admission still requires the exact model to be in the live catalogue.</summary>
    private static ModelDescriptor ConfiguredModelDescriptor(string? name, HavenModelProjectionSnapshot? snapshot)
    {
        var providerId = snapshot?.ProviderId ?? string.Empty;
        var modelId = snapshot?.ModelId ?? string.Empty;
        var display = !string.IsNullOrWhiteSpace(snapshot?.DisplayName) ? snapshot.DisplayName :
            providerId == "dulche-local" ? "Saved local model" :
            string.IsNullOrWhiteSpace(modelId) ? name ?? "Unavailable model" : modelId;
        var identity = snapshot?.LocalityKnown == true &&
            !string.IsNullOrWhiteSpace(providerId) && !string.IsNullOrWhiteSpace(modelId)
            ? new ModelProviderIdentity(providerId, modelId, snapshot.IsLocal)
            : null;
        return new ModelDescriptor(name ?? display, 0, providerId, string.Empty, string.Empty,
            new HashSet<ToolCapability> { ToolCapability.Text }, DateTimeOffset.UnixEpoch)
        {
            DisplayName = display,
            ProviderIdentity = identity
        };
    }

    internal static string? HomeRequestName(HavenModelProjectionSnapshot? snapshot) =>
        TryHomeModelName(snapshot, out var name) ? name : null;

    private static bool TryHomeModelName(HavenModelProjectionSnapshot? snapshot, out string? name)
    {
        name = null;
        if (snapshot is not { ScopeName: "User", Actor: { } actor, ProviderId: { } providerId, ModelId: { } modelId } ||
            string.IsNullOrWhiteSpace(providerId) || string.IsNullOrWhiteSpace(modelId) ||
            !string.Equals(snapshot.ScopeId, actor.ProfileId, StringComparison.Ordinal)) return false;
        name = string.Equals(providerId, "ollama", StringComparison.OrdinalIgnoreCase)
            ? modelId : $"{providerId}:{modelId}";
        return true;
    }

    private async Task<HavenModelProjectionSnapshot?> ResolveConfiguredHomeAsync(CancellationToken token)
    {
        if (_homeModels is null || _selectedModel is not null) return null;
        var observed = await AwaitChatOriginalAsync(_homeModels.ResolveAsync(_originalPresentationGeneration, token));
        if (TryHomeModelName(observed, out _)) return observed;
        var configured = await AwaitChatOriginalAsync(_homeModels.ResolveConfiguredAsync(_originalPresentationGeneration, token));
        return TryHomeModelName(configured, out _) ? configured : null;
    }

    private void ApplyConfiguredHomeFallbackOriginalUi(HavenModelProjectionSnapshot configured, string? homeDefault)
    {
        _hasCommittedHomeRoute = true;
        _appliedHomeModelProjection = configured with
        { AdvertisedReasoningIds = Array.AsReadOnly((configured.AdvertisedReasoningIds ?? []).ToArray()) };
        _committedHomeModelName = homeDefault;
        _selectedModel = ConfiguredModelDescriptor(homeDefault, _appliedHomeModelProjection);
        _modelAvailability = ChatModelAvailability.Unavailable;
        SetProjectionStatus(_selectedModel is null
            ? NoLocalModelStatus
            : "The selected model is unavailable. Refresh the model list or choose another model.");
        _scene.SetConversationHeader(CaptureOriginalConversationTarget(), _conversation.Title, SelectedModelLabel);
    }
}
