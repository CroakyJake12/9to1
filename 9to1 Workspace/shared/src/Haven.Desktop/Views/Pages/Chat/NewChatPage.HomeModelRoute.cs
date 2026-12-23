using Avalonia.Threading;
using Haven.Application;
using Haven.Application.Haven;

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
            !_modelCatalogueCurrent || !CanUseSelectedModel || _selectedModel is not { } selected ||
            AdmittedCatalogueEntry(selected) is not { } admitted) return null;

        var identity = admitted.ProviderIdentity;
        var known = identity is not null && !string.IsNullOrWhiteSpace(identity.ProviderId) &&
            !string.IsNullOrWhiteSpace(identity.ModelId);
        var presentation = new HavenTopBarModelInfo(admitted.Label, false, 0, string.Empty,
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
            !string.Equals(_committedHomeModelName, admitted.Name, StringComparison.Ordinal) ||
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
            Name = admitted.Label,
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

        var provider = snapshot?.ProviderId;
        var model = snapshot?.ModelId;
        var name = string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(model)
            ? null
            : string.Equals(provider, "ollama", StringComparison.OrdinalIgnoreCase) ? model : $"{provider}:{model}";
        _modelSelectionRevision++;
        _hasCommittedHomeRoute = true;
        _appliedHomeModelProjection = snapshot is null ? null : snapshot with
        { AdvertisedReasoningIds = Array.AsReadOnly((snapshot.AdvertisedReasoningIds ?? []).ToArray()) };
        _committedHomeModelName = name;
        // A canonical picker choice is also the user's retained configuration. New
        // screens still admit it against their own fresh catalogue before enabling Send.
        _preferences.SetModelDefaults(name, _preferences.DefaultEffort);
        _selectedModel = name is null || !_modelCatalogueCurrent ? null : _admittedCatalogue.FirstOrDefault(
            entry => string.Equals(entry.Name, name, StringComparison.Ordinal));
        _modelAvailability = _selectedModel is null ? ChatModelAvailability.Unavailable : ChatModelAvailability.Available;
        if (_selectedModel is not null) _modelAvailabilityCause = null;
        SetProjectionStatus(_selectedModel is null
            ? "The selected model is unavailable in this conversation. Refresh the model list or choose another model."
            : null);
        _scene.SetConversationHeader(CaptureOriginalConversationTarget(), _conversation.Title, SelectedModelLabel);
        ModelChanged?.Invoke(this, EventArgs.Empty);
        PublishOriginalModelGateVisual();
        return true;
    }
}
