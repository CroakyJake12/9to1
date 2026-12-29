using CakeOS.Cui.Runtime;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>Canonical semantic actions raised by the shared CUI Chat transcript.</summary>
internal enum ChatTranscriptAction
{
    Copy,
    Edit,
    ReadAloud,
    Regenerate,
    Branch,
    Sources,
    Delete,
    Forget
}

internal sealed record ChatTranscriptActionRequest(Guid MessageId, ChatTranscriptAction Action);
internal sealed record ChatTranscriptCodeActionRequest(Guid MessageId, CuiMarkdownCodeActionRequest Request);

internal sealed record ChatTranscriptAttachment(Guid Id, string OriginalName);

internal sealed record ChatTranscriptCitation(int Number, string Title, string Source);

internal sealed record ChatTranscriptToolActivity(
    Guid Id,
    string Status,
    string Title,
    string Meta,
    string Detail,
    bool Succeeded,
    bool HasDeferredInvocations);

/// <summary>One independently expandable public progress row aligned flush with message text.
/// Never carries raw hidden reasoning, command arguments, file paths or tool output.</summary>
internal sealed record ChatTranscriptProgressStep(
    string Id,
    string Icon,
    string Title,
    string Detail,
    bool IsActive,
    bool Succeeded);

/// <summary>
/// Immutable presentation projection shared by Ordinary Chat (<see cref="ChatHavenScene"/>)
/// and Team Chat (<see cref="ChatSpacePage"/>). Owns no backend store, model selection or
/// permission authority; callers supply only their already-admitted rendered state.
/// </summary>
internal sealed record ChatTranscriptMessage(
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
    bool CanForget)
{
    /// <summary>Conversation/branch/message/participant scope prefix isolating per-step
    /// disclosures across branches, messages and Team participants.</summary>
    public string? ScopeKey { get; init; }

    /// <summary>Ordered per-occurrence public progress steps with independent disclosure state.</summary>
    public IReadOnlyList<ChatTranscriptProgressStep> ProgressSteps { get; init; } = [];
}
