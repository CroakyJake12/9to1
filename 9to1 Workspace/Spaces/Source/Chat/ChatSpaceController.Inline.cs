using Haven.Application;
using Haven.Core;

namespace HavenOS.Apps.Spaces.Chat;

public sealed partial class ChatSpaceController
{
    private static IReadOnlyList<ChatInlinePosition> ReadPositions(ConversationDraft? draft,
        IReadOnlyList<MessageAttachment> files, IReadOnlyList<ChatSpaceToolReference> tools)
    {
        var text = draft?.Content ?? "";
        var saved = draft?.CatalogueReferencesJson is { } json ? ChatDraftCatalogue.Read(json) : null;
        var positions = saved?.Positions(text, files.Select(f => f.Id).ToArray())
            .Where(position => position.Kind == "attachment" ||
                position.Kind == "capability" && tools.Any(tool => tool.Id == position.Id)).ToList() ?? [];
        // Existing references without a position have a deterministic end slot.
        foreach (var file in files)
            if (!positions.Any(item => item.Kind == "attachment" && item.Id == file.Id))
                positions.Add(new("attachment", file.Id, text.Length));
        foreach (var tool in tools)
            if (!positions.Any(item => item.Kind == "capability" && item.Id == tool.Id))
                positions.Add(new("capability", tool.Id, text.Length));
        return positions;
    }

    private static ChatInlineInput? CaptureInline(ChatSpaceComposer composer)
    {
        var items = new List<ChatInlineChip>();
        foreach (var position in composer.Inline)
        {
            if (position.Kind == "attachment" && composer.Attachments.FirstOrDefault(item => item.Id == position.Id) is { } file)
                items.Add(new(position, file.OriginalName, "file"));
            if (position.Kind == "capability" && composer.Tools.FirstOrDefault(item => item.Id == position.Id) is { } tool)
                items.Add(new(position, tool.Name, "plugin"));
        }
        return ChatInlineInput.Capture(composer.Draft, composer.Draft.Trim(), items);
    }

    public async Task<ConversationDraftConflictException?> CheckpointDraftAsync(ChatSpaceComposer expected,
        CancellationToken token)
    {
        var view = CurrentView();
        lock (_gate)
            if (!Matches(view) || !ReferenceEquals(_state.Composer, expected) || _state.IsSafetyLocked ||
                expected.IsSending || expected.IsEditing || _state.IsLoading) return null;
        try { await SaveCurrentDraftAsync(view, token).ConfigureAwait(false); }
        catch (ConversationDraftConflictException conflict) { return conflict; }
        return null;
    }

    public async Task SelectToolAsync(ChatSpaceToolReference tool, ChatSpaceComposer original,
        ChatInlineAnchor anchor, string text, CancellationToken token)
    {
        var view = CurrentView();
        if (tool.Id == Guid.Empty || !tool.Available || !TryBeginMutation(view)) return;
        try
        {
            lock (_gate)
                if (!ReferenceEquals(_state.Composer, original) || _state.IsSafetyLocked || original.IsEditing ||
                    original.Tools.Any(item => item.Id == tool.Id) || CaptureDraftOwner(view) is null) return;
            Change(state =>
            {
                if (!ReferenceEquals(state.Composer, original) || state.IsSafetyLocked) return state;
                var current = ChatInlinePosition.Rebase(original.Inline, original.Draft, text);
                _composerVersion++;
                return state with
                {
                    Composer = original with
                    {
                        Draft = text,
                        Tools = [.. original.Tools, tool],
                        Inline = anchor.Insert(current, text, "capability", tool.Id)
                    },
                    Status = new($"{tool.Name} attached.", ChatSpaceStatusTone.Success, false) { IsDiagnostic = true }
                };
            }, view);
            await SaveCurrentDraftAsync(view, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException) { Fail(error, view); }
        finally { EndMutation(view); }
    }

    // Rejected submissions return to the same draft. Offset every item by the
    // exact prefix (including the separator) without taking any newer text.
    private static ChatSpaceComposer RecoverInline(ChatSpaceComposer current, IEnumerable<Submission> pending)
    {
        var text = current.Draft;
        var positions = current.Inline.ToList();
        var tools = current.Tools.ToList();
        var files = current.Attachments.ToList();
        foreach (var entry in pending)
        {
            var input = entry.Composer;
            if (text.Length > 0 && input.Draft.Length > 0) text += "\n\n";
            var prefix = text.Length;
            text += input.Draft;
            foreach (var position in input.Inline)
                if (positions.All(item => item.Key != position.Key))
                    positions.Add(position with { Offset = position.Offset + prefix });
            tools.AddRange(input.Tools.Where(tool => tools.All(item => item.Id != tool.Id)));
            files.AddRange(input.Attachments.Where(file => files.All(item => item.Id != file.Id)));
        }
        return current with { Draft = text, Attachments = files, Tools = tools, Inline = positions };
    }
}
