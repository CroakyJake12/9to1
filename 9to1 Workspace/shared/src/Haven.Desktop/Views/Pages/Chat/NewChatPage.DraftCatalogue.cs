using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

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
        var selected = new ChatDraftCatalogue(_activeAgent?.Id,
            _activeInstructions.Select(item => item.Id).ToArray(),
            snapshot.Apps.Where(item => snapshot.ExplicitAppIds.Contains(item.Id)).Select(item => item.Id).ToArray(),
            snapshot.Capabilities.Select(item => item.Id).ToArray());
        return selected.Encode(_composerInput.Text, _pendingAttachmentIds,
            _composerInput.InlineItems.Select(item => item.Position));
    }

    // Keep the same frozen catalogue envelope as the text revision. An edit
    // while the live catalogue loads must not erase its unresolved IDs.
    private void RecordInlineEdit(Conversation owner, string before, string after)
    {
        if (_draftCatalogueOwner != owner.Id || _draftCatalogue is null) return;
        _draftCatalogue = ChatDraftCatalogue.MergePositions(_draftCatalogue, before, after, _pendingAttachmentIds,
            _composerInput.InlineItems.Select(item => item.Position).ToArray());
    }

    private void RememberDraftCatalogue(bool enqueue = true)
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
        if (enqueue && !owner.IsTemporary)
            ObserveDraftChange(CaptureOriginalDraftMutation(owner,
                _composerInput.Text, _pendingAttachmentIds));
    }

    private void RestoreInlineAfterRefusal(OriginalAcceptedSend send)
    {
        if (send.Target.Id != _conversation.Id || _composerInput.Text != send.Consumed.Content ||
            Volatile.Read(ref _originalComposerRevision) != send.Revision) return;
        RestoreInlinePositions(send.Consumed.CatalogueReferences, send.Consumed.Content);
        RefreshAttachmentStatus();
    }

    // Only an acknowledged new input consumes its explicit tool and app
    // priorities. A refusal, a regeneration or a newer composer owns its
    // own selection. Persistent specialists and instructions keep their scope.
    private void RetireTurnSelections(OriginalAcceptedSend send, ChatInlineInput input)
    {
        if (send.Target.Id != _conversation.Id || OriginalDraftInputOwner.Id != send.Target.Id ||
            Volatile.Read(ref _originalComposerRevision) != send.Revision) return;
        var changed = false;
        foreach (var chip in input.Items)
        {
            if (chip.Position.Kind == "capability") changed |= _taskAttachments.RemoveCapability(chip.Position.Id);
            if (chip.Position.Kind == "app") changed |= _taskAttachments.RemoveApp(chip.Position.Id);
            if (chip.Position.Kind == "tab" && WorkContext is null)
                changed |= _appReferences.RemoveAll(item => item.TabId == chip.Position.Id) != 0;
        }
        if (changed)
        {
            RefreshAttachmentStatus();
            RefreshResponseControls();
        }
        // The temporary owner has no durable draft retirement callback.
        // Freeze only the remaining selections against the new editor text.
        if (send.Target.IsTemporary && _conversation.IsTemporary &&
            Volatile.Read(ref _originalComposerRevision) == send.Revision)
            RememberDraftCatalogue(enqueue: false);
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
        RestoreInlinePositions(draft.CatalogueReferencesJson, draft.Content);
        ResolveDraftCatalogue();
    }

    private void RestoreInlinePositions(string? catalogue, string text)
    {
        var positions = catalogue is null ? null : ChatDraftCatalogue.Read(catalogue)?.Inline;
        _composerInput.RestoreInline(positions?.Where(position => position is not null &&
            position.IsValidFor(text)).ToArray() ?? []);
    }

    private void ResolveDraftCatalogue()
    {
        // Spaces supplies its live catalogue after the conversation and draft.
        // A switch, an explicit removal or a newer selection wins over this load.
        if (!_catalogueReady || !_restoreCatalogueWhenReady || _conversation.IsTemporary ||
            _draftCatalogueOwner != _conversation.Id || _draftCatalogue is not { } json) return;
        _restoreCatalogueWhenReady = false;
        var saved = ChatDraftCatalogue.Read(json);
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
