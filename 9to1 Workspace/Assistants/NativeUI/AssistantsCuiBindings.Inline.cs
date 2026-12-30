using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Assistants.Contracts;

namespace HavenOS.Apps.Assistants.NativeUI;

public sealed partial class AssistantsCuiBindings
{
    private IReadOnlyList<CapabilityDefinition> _displayCatalogue = [];
    private IReadOnlyList<ChatInlinePosition> _positions = [];
    private sealed record PromptEdit(string Text, IReadOnlyList<ChatInlinePosition> Positions);
    private Guid[] _directedReads = [];
    internal bool InlineDirty { get; private set; }
    public IReadOnlyList<ChatInlinePosition> PromptPositions => _positions;

    public void SetDisplayCatalogue(IReadOnlyList<CapabilityDefinition> catalogue) =>
        _displayCatalogue = catalogue.ToArray();

    public IReadOnlyList<CapabilityDefinition> PromptChoices
    {
        get
        {
            if (!Current || ProfileVisible || _snapshot.ConversationBinding is not { } owner ||
                owner.Conversation is not { Mode: HavenMode.Chat, Kind: ConversationKind.Chat } ||
                _displayCatalogue.Count == 0) return [];
            return AssistantCapabilityPreferences.Resolve(owner.Definition.Configuration, _displayCatalogue)
                .Requested.Where(tool => AssistantCapabilityPreferences.PublicChatRead(tool) && tool.IsAttachable &&
                    tool.Availability is CapabilityAvailability.Available or CapabilityAvailability.PermissionRequired).ToArray();
        }
    }

    public IReadOnlyList<ChatInlineChip> ComposerItems
    {
        get
        {
            var result = new List<ChatInlineChip>();
            var choices = _directedReads.Length == 0 ? [] : PromptChoices;
            foreach (var position in _positions)
            {
                if (position.Kind == "attachment" &&
                    _attachmentRows.FirstOrDefault(file => file.Original.Id == position.Id) is { } row)
                    result.Add(new(position, row.Name, "file"));
                if (position.Kind == "capability" && _directedReads.Contains(position.Id))
                {
                    var choice = choices.FirstOrDefault(tool => tool.Id == position.Id);
                    result.Add(new(position, choice?.Name ?? "Unavailable tool", "plugin"));
                }
            }
            return result;
        }
    }

    internal ChatInlineDraftEdit InlineDraft() => new(_positions.ToArray(), _directedReads.ToArray());

    internal void MarkInlineSaved(ChatInlineDraftEdit saved)
    {
        if (saved.Positions.SequenceEqual(_positions) && saved.Tools is { } tools && tools.SequenceEqual(_directedReads))
            InlineDirty = false;
    }

    private void RestorePromptItems(AssistantConversationData? data)
    {
        if (!AssistantDraftAttachmentProjection.TryRead(data, out var files))
        {
            _positions = [];
            _directedReads = [];
            InlineDirty = false;
            return;
        }
        var draft = data?.Draft;
        var catalogue = draft?.CatalogueReferencesJson is { } json ? ChatDraftCatalogue.Read(json) : null;
        var ids = files.Select(file => file.Id).ToArray();
        _directedReads = catalogue?.Capabilities.Distinct().ToArray() ?? [];
        var positions = catalogue?.Positions(draft?.Content ?? "", ids)
            .Where(item => item.Kind is "capability" or "attachment").ToList() ?? [];
        foreach (var file in files)
            if (!positions.Any(item => item.Kind == "attachment" && item.Id == file.Id))
                positions.Add(new("attachment", file.Id, _prompt.Length));
        foreach (var id in _directedReads)
            if (!positions.Any(item => item.Kind == "capability" && item.Id == id))
                positions.Add(new("capability", id, _prompt.Length));
        _positions = ChatInlinePosition.Rebase(positions, draft?.Content ?? "", _prompt);
        InlineDirty = false;
    }

    public bool TrySetPrompt(string text, IReadOnlyList<ChatInlineChip> items) =>
        TrySetValue("Prompt", new PromptEdit(text, items.Select(item => item.Position).ToArray()));

    private void EditPrompt(string text, IReadOnlyList<ChatInlinePosition>? positions)
    {
        // Text edits never perform a detach. The actual file command requires
        // the Home review and original receipt, even for a selection cut.
        var retained = ChatInlinePosition.Rebase(_positions, _prompt, text);
        if (positions is not null)
        {
            var changes = positions.Where(item => item.IsValidFor(text) && retained.Any(p => p.Key == item.Key)).ToArray();
            retained = changes.Concat(retained.Where(p => changes.All(item => item.Key != p.Key)))
                .DistinctBy(item => item.Key).OrderBy(item => item.Offset).ToArray();
        }
        InlineDirty |= !retained.SequenceEqual(_positions);
        _positions = retained;
        _prompt = text;
        RefreshPromptProjection();
        PromptChanged?.Invoke();
    }

    public bool ChangePromptTool(Guid id, bool attach, ChatInlineAnchor at)
    {
        if (!CanChangeAttachments || ProfileVisible || _directedReads.Contains(id) == attach ||
            attach && !PromptChoices.Any(item => item.Id == id)) return false;
        _publish(() =>
        {
            if (!CanChangeAttachments) return;
            _directedReads = attach ? [.. _directedReads, id] : _directedReads.Where(key => key != id).ToArray();
            _positions = attach ? at.Insert(_positions, _prompt, "capability", id) :
                _positions.Where(p => p.Kind != "capability" || p.Id != id).ToArray();
            InlineDirty = true;
            SetAttachmentStatus(attach ? "Tool attached." : "Tool removed.", diagnostic: true);
        });
        return _directedReads.Contains(id) == attach;
    }
}
