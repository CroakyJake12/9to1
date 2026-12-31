using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;

namespace HavenOS.Apps.Spaces.Chat.Presentation;

/// <summary>Canonical semantic actions raised by the shared CUI Chat transcript.</summary>
public enum ChatTranscriptAction
{
    Copy,
    Edit,
    ReadAloud,
    Regenerate,
    Branch,
    Sources,
    Delete,
    Forget,
    ChooseModel
}

/// <summary>Original row identity retained for owner-specific actions, search and code blocks.</summary>
public interface IChatTranscriptRow
{
    Guid Id { get; }
    string Content { get; }
}

public sealed record ChatTranscriptActionRequest(Guid MessageId, ChatTranscriptAction Action)
{
    public IChatTranscriptRow? OriginalRow { get; init; }
}
public sealed record ChatTranscriptCodeActionRequest(Guid MessageId, CuiMarkdownCodeActionRequest Request);

public sealed record ChatTranscriptAttachment(Guid Id, string OriginalName);

public sealed record ChatTranscriptCitation(int Number, string Title, string Source);

public sealed record ChatTranscriptToolActivity(
    Guid Id,
    string Status,
    string Title,
    string Meta,
    string Detail,
    bool Succeeded,
    bool HasDeferredInvocations)
{
    public bool IsRunning { get; init; }
    public bool IsUnconfirmed { get; init; }
    public bool WasStopped { get; init; }
    public string? Arguments { get; init; }
    public string? Output { get; init; }
    public string? Artifact { get; init; }
    public string? Permission { get; init; }

    public static ChatTranscriptToolActivity From(ToolActivity item) => From(item, true);

    // A preview only proves that the tool had started. The final receipt may
    // still be in the journal if Stop or a failed stream withdrew its reader.
    public static ChatTranscriptToolActivity From(ToolActivity item, bool responseActive)
    {
        var unconfirmed = item.IsRunning && !responseActive;
        var status = unconfirmed ? "Unconfirmed" : item.IsRunning ? "Running" :
            item.WasStopped ? "Stopped" : item.Succeeded ? "Completed" : "Failed";
        if (item.HasDeferredInvocations) status += " · follow-up registered";
        var metadata = new List<string>();
        if (item.Duration > TimeSpan.Zero) metadata.Add(item.Duration.TotalSeconds < 1
            ? item.Duration.TotalMilliseconds < 1 ? "<1 ms" : $"{item.Duration.TotalMilliseconds:0} ms" : $"{item.Duration.TotalSeconds:0.#} s");
        if (item.ExitCode is { } code) metadata.Add($"Exit {code}");
        if (item.LinesAdded != 0 || item.LinesRemoved != 0) metadata.Add($"+{item.LinesAdded} -{item.LinesRemoved}");
        var detail = unconfirmed ? "Output stopped before the result arrived. Check the action before retrying." : item.Detail;
        return new(item.Id, status, item.Title, string.Join(" · ", metadata), detail, item.Succeeded,
            item.HasDeferredInvocations)
        {
            Arguments = item.ArgumentSummary, Output = item.OutputExcerpt, Artifact = item.ArtifactPath,
            IsRunning = item.IsRunning && responseActive, IsUnconfirmed = unconfirmed,
            WasStopped = item.WasStopped, Permission = item.PermissionBasis
        };
    }
}

/// <summary>One independently expandable public progress row aligned flush with message text.
/// Never carries raw hidden reasoning, command arguments, file paths or tool output.</summary>
public sealed record ChatTranscriptProgressStep(
    string Id,
    string Icon,
    string Title,
    string Detail,
    bool IsActive,
    bool Succeeded)
{
    /// <summary>Canonical stage enum for registered monochrome icon resolution; null for icon-less notices.</summary>
    public ChatExecutionStage? Stage { get; init; }

    /// <summary>True only when the host supplied a branch-qualified scope permitting isolated disclosure toggling.
    /// Defaults to false so unscoped structured steps render read-only without persisting cross-branch state.</summary>
    public bool CanExpand { get; init; }
    public long? Milliseconds { get; init; }

    public static IReadOnlyList<ChatTranscriptProgressStep> From(ChatResponseProgress progress, bool canExpand = false) =>
        progress.Steps?.Select(step => new ChatTranscriptProgressStep(step.OccurrenceKey, step.Icon, step.Title,
            step.Detail ?? string.Empty, step.IsActive, step.Succeeded)
        {
            Stage = string.IsNullOrEmpty(step.Icon) ? null : step.Stage,
            CanExpand = canExpand,
            Milliseconds = step.Milliseconds
        }).ToArray() ?? [];
}

/// <summary>
/// Immutable presentation shared by Chat and Assistants. Owns no backend store, model selection or
/// permission authority; callers supply only their already-admitted rendered state.
/// </summary>
public sealed record ChatTranscriptMessage(
    Guid Id,
    MessageRole Role,
    string Content,
    string SpeakerLabel,
    string? ModelByline,
    bool AvatarVisible,
    string? AvatarSource,
    bool IsStreaming,
    string? ProgressHistory,
    string? StageIcon,
    string? StageText,
    string? Rate,
    IReadOnlyList<ChatTranscriptAttachment> Attachments,
    IReadOnlyList<ChatTranscriptCitation> Citations,
    IReadOnlyList<ChatTranscriptToolActivity> ToolActivities,
    bool HasGeneratedContent,
    bool ShowCopy,
    bool CanCopy,
    bool ShowEdit,
    bool CanEdit,
    bool ShowReadAloud,
    bool CanReadAloud,
    string? ReadAloudTooltip,
    bool ShowRegenerate,
    bool CanRegenerate,
    bool ShowBranch,
    bool CanBranch,
    bool ShowSources,
    bool CanSources,
    bool ShowDelete,
    bool CanDelete,
    bool ShowForget,
    bool CanForget) : IChatTranscriptRow
{
    public IChatTranscriptRow? OriginalRow { get; init; }
    // The same logical message moves from a session into a durable branch
    // exactly once. Its old row must lose every session-only gesture.
    public bool IsSessionOnly { get; init; }
    public string? ActivityStatus { get; init; }
    public IReadOnlyList<ChatInlineChip> InlineChips { get; init; } = [];
    public bool ReadingAloud { get; init; }
    public bool OfferModelChoice { get; init; }
    /// <summary>Explicit public progress text, separate from the answer, stages and action log.</summary>
    public string? AssistantUpdates { get; init; }
    public string? SteeringNote { get; init; }

    /// <summary>Conversation/branch/message/participant scope prefix isolating per-step
    /// disclosures across branches, messages and Team participants.</summary>
    public string? ScopeKey { get; init; }
    public ChatContextUsage? Usage { get; init; }

    /// <summary>Ordered per-occurrence public progress steps with independent disclosure state.</summary>
    public IReadOnlyList<ChatTranscriptProgressStep> ProgressSteps { get; init; } = [];

    /// <summary>Typed canonical stage for a standalone live stage indicator; null when inactive or untyped.</summary>
    public ChatExecutionStage? ActiveStage { get; init; }
}
