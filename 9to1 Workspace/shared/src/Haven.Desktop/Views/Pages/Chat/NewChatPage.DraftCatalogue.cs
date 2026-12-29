using System.Text.Json;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

// Only durable catalogue IDs travel with a draft. Live tab content and
// permission decisions must never be reconstructed from draft text.
internal sealed record DraftCatalogue(Guid? Specialist, Guid[] Instructions, Guid[] Apps, Guid[] Capabilities)
{
    internal static DraftCatalogue? Read(string json)
    {
        if (json.Length > 65536) return null;
        try
        {
            return JsonSerializer.Deserialize<DraftCatalogue>(json) is
                { Apps: not null, Instructions: not null, Capabilities: not null } current ? current : null;
        }
        catch (JsonException) { return null; }
    }
}

public sealed partial class NewChatPage
{
    private Guid _draftCatalogueOwner;
    private string? _draftCatalogue;
    private bool _catalogueReady;
    private bool _restoreCatalogueWhenReady;
    private IReadOnlyList<AgentDefinition> _availableAgents = [];
    private IReadOnlyList<PromptDefinition> _availableInstructions = [];

    private string? DescribeDraftCatalogue()
    {
        var snapshot = _taskAttachments.Snapshot();
        if (_activeAgent is null && _activeInstructions.Count == 0 && snapshot.ExplicitAppIds.Count == 0 &&
            snapshot.Capabilities.Count == 0) return null;
        return JsonSerializer.Serialize(new DraftCatalogue(_activeAgent?.Id,
            _activeInstructions.Select(item => item.Id).ToArray(),
            snapshot.Apps.Where(item => snapshot.ExplicitAppIds.Contains(item.Id)).Select(item => item.Id).ToArray(),
            snapshot.Capabilities.Select(item => item.Id).ToArray()));
    }

    private void RememberDraftCatalogue()
    {
        if (_disposed || _originalWork.IsRetiring) return;
        var owner = OriginalDraftInputOwner;
        if (owner.Id != _conversation.Id) return;
        var references = DescribeDraftCatalogue();
        lock (_originalDraftGate)
        {
            if (_draftCatalogueOwner == owner.Id && _draftCatalogue == references) return;
            _draftCatalogueOwner = owner.Id;
            _draftCatalogue = references;
            _restoreCatalogueWhenReady = false;
            Interlocked.Increment(ref _originalComposerRevision);
        }
        if (!owner.IsTemporary)
            _ = EnqueueOriginalDraftMutationAsync(CaptureOriginalDraftMutation(owner,
                CaptureUnsentDraftText(_composerInput.Text, _scene.QueuedComposerMessages), _pendingAttachmentIds));
    }

    private void ResetDraftCatalogue()
    {
        lock (_originalDraftGate)
        {
            _draftCatalogueOwner = Guid.Empty;
            _draftCatalogue = null;
            _restoreCatalogueWhenReady = false;
        }
    }

    private void RestoreDraftCatalogue(ConversationDraft draft)
    {
        if (draft.ConversationId != _conversation.Id || _conversation.IsTemporary ||
            string.IsNullOrWhiteSpace(draft.CatalogueReferencesJson)) return;
        lock (_originalDraftGate)
        {
            if (draft.ConversationId != _originalDraftRestoreConversationId ||
                Volatile.Read(ref _originalComposerRevision) != _originalDraftRestoreRevision ||
                OriginalDraftInputOwner.Id != draft.ConversationId) return;
            _draftCatalogueOwner = draft.ConversationId;
            _draftCatalogue = draft.CatalogueReferencesJson;
            _restoreCatalogueWhenReady = true;
        }
        ResolveDraftCatalogue();
    }

    private void ResolveDraftCatalogue()
    {
        // Spaces supplies its live catalogue after the conversation and draft.
        // A switch, an explicit removal or a newer selection wins over this load.
        if (!_catalogueReady || !_restoreCatalogueWhenReady || _conversation.IsTemporary ||
            _draftCatalogueOwner != _conversation.Id || _draftCatalogue is not { } json) return;
        _restoreCatalogueWhenReady = false;
        var saved = DraftCatalogue.Read(json);
        if (saved is null)
        {
            _scene.SetStatus("Some saved references couldn’t be read. Review your draft before sending.");
            return;
        }

        var unavailable = false;
        if (saved.Specialist is { } agentId)
        {
            _activeAgent = _availableAgents.FirstOrDefault(item => item.IsEnabled && item.Id == agentId);
            unavailable |= _activeAgent is null;
        }
        foreach (var id in saved.Instructions.Distinct())
        {
            var instruction = _availableInstructions.FirstOrDefault(item => item.IsEnabled && item.Id == id);
            if (instruction is null) unavailable = true;
            else if (_activeInstructions.All(row => row.Id != id)) _activeInstructions.Add(instruction);
        }
        foreach (var id in saved.Apps.Distinct())
        {
            var app = _availableApps.FirstOrDefault(item => item.IsEnabled && item.Id == id);
            if (app is null) unavailable = true;
            else _taskAttachments.AttachApp(app);
        }
        foreach (var id in saved.Capabilities.Distinct())
        {
            var capability = _availableCapabilities.FirstOrDefault(item => item.Id == id && item.IsEnabled && item.IsAttachable &&
                item.Availability is CapabilityAvailability.Available or CapabilityAvailability.PermissionRequired);
            if (capability is null) { unavailable = true; continue; }
            var owner = _availableApps.FirstOrDefault(app => app.IsEnabled &&
                app.Key.Equals(capability.OwnerAppKey, StringComparison.OrdinalIgnoreCase));
            if (owner is null && !capability.OwnerAppKey.Equals(CapabilityRegistryCatalog.GeneralOwner, StringComparison.OrdinalIgnoreCase))
            { unavailable = true; continue; }
            _taskAttachments.AttachCapability(capability, owner);
        }
        RefreshAttachmentStatus();
        RefreshResponseControls();
        if (unavailable) _scene.SetStatus("A saved reference is no longer available. Review your draft before sending.");
    }
}
