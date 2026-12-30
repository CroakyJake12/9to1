using Haven.Application;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>Conversation-owned pending messages. Only the originating Chat can
/// commit a move, removal or enqueue. Task follow-ups have their own owner.</summary>
internal interface IChatQueueActions
{
    bool Busy { get; }
    bool Invalid { get; }
    bool CanQueue { get; }
    bool CanRecover { get; }
    bool WillContinue { get; }
    IReadOnlyList<ChatQueuedText> Entries { get; }
    ValueTask Queue();
    ValueTask Change(string command, ChatQueuedText entry);
}

public sealed partial class ChatComposerBindings
{
    private IChatQueueActions? QueueOwner => (_source as ChatHavenScene.HavenComposerSource)?.PendingQueue;
    private Guid? _expandedFollowUp;
    private Guid? _confirmRemoveFollowUp;

    private static bool QueueCommand(string command) => command is "composer.followup-toggle" or
        "composer.followup-earlier" or "composer.followup-later" or "composer.followup-remove" or
        "composer.followup-cancel" or "composer.followup-edit";

    private bool TryReadQueue(string path, out object? value)
    {
        value = null;
        if (!path.StartsWith("Composer.FollowUps", StringComparison.Ordinal)) return false;
        var owner = QueueOwner;
        var entries = owner?.Entries ?? [];
        value = path switch
        {
            "Composer.FollowUps" => entries,
            "Composer.FollowUpsVisible" => entries.Count > 0 || owner?.Invalid == true,
            "Composer.FollowUpsHeading" => owner?.Invalid == true ? "Saved follow-ups unavailable" : owner?.WillContinue == true
                ? $"Queued for this chat ({entries.Count})" : $"Saved for later ({entries.Count})",
            "Composer.FollowUpsHint" => owner?.Invalid == true ? "The queue could not be read. Its contents have been preserved." :
                owner?.Busy == true ? "Saving…" : owner?.WillContinue == true
                    ? "Continues after a successful reply if the composer stays empty." :
                entries.Count == ChatDraftQueueChange.Capacity ? "Queue full. Move or remove a follow-up to make room." :
                owner?.CanRecover == true ? "Choose a message to review it in the composer." :
                    "A follow-up can move to an empty draft when the chat is idle.",
            _ => null
        };
        return value is not null;
    }

    private bool ReadQueueItem(ChatQueuedText item, string path, out object? value)
    {
        var owner = QueueOwner;
        var entries = owner?.Entries ?? [];
        var index = -1;
        for (var i = 0; i < entries.Count; i++)
            if (ReferenceEquals(entries[i], item)) { index = i; break; }
        var canEdit = index >= 0 && owner is { Busy: false } && !_source.IsSafetyLocked;
        var preview = item.Text.AsSpan().Trim();
        var snippet = preview.Length <= 96 ? preview.ToString() :
            preview[..(char.IsHighSurrogate(preview[95]) ? 95 : 96)].ToString() + "…";
        var count = item.CatalogueReferencesJson is { } raw
            ? ChatDraftCatalogue.Read(raw)?.Inline?.Length ?? item.Files.Count : item.Files.Count;
        var details = count switch { 0 => "", 1 => "1 item · ", _ => $"{count} items · " };
        value = path switch
        {
            "Id" => item.Id.ToString("N"),
            "Label" => $"{index + 1}. {details}{snippet.ReplaceLineEndings(" ")}",
            "Text" => item.Text,
            "Expanded" => item.Id == _expandedFollowUp,
            "Indicator" => item.Id == _expandedFollowUp ? "▴" : "▾",
            "Earlier" => canEdit && index > 0,
            "Later" => canEdit && index + 1 < entries.Count,
            "CanRecover" => canEdit && owner!.CanRecover,
            "Remove" => item.Id == _confirmRemoveFollowUp ? "Confirm removal" : "Remove",
            "Confirming" => item.Id == _confirmRemoveFollowUp,
            _ => null
        };
        return value is not null;
    }

    private ValueTask DispatchQueueAction(string command, object? parameter)
    {
        if (QueueOwner is not { Busy: false } owner || _source.IsSafetyLocked ||
            parameter is not string key || !Guid.TryParseExact(key, "N", out var id) ||
            owner.Entries.FirstOrDefault(entry => entry.Id == id) is not { } item) return ValueTask.CompletedTask;
        if (command == "composer.followup-toggle")
        {
            _expandedFollowUp = _expandedFollowUp == id ? null : id;
            _confirmRemoveFollowUp = null;
            Refresh();
            return ValueTask.CompletedTask;
        }
        if (_expandedFollowUp != id) return ValueTask.CompletedTask;
        if (command == "composer.followup-remove" && _confirmRemoveFollowUp != id)
        {
            _confirmRemoveFollowUp = id;
            Refresh();
            return ValueTask.CompletedTask;
        }
        _confirmRemoveFollowUp = null;
        if (command == "composer.followup-cancel")
        {
            Refresh();
            return ValueTask.CompletedTask;
        }
        return owner.Change(command, item);
    }
}
