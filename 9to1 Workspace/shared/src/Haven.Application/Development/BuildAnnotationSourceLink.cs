using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Haven.Application;

/// <summary>State of the CUI preview that produced an annotation target.</summary>
public enum BuildAnnotationPreviewState
{
    CurrentValid,
    LastValid,
    Stale,
    Error
}

public enum BuildAnnotationAcceptanceStatus
{
    Accepted,
    Stale,
    Refused,
    Unavailable
}

/// <summary>Exact current Build project/workspace identity. Identity only; no grant.</summary>
public sealed record BuildAnnotationProjectIdentity(
    Guid WorkspaceId,
    long WorkspaceRevision,
    Guid ProjectId,
    long ProjectRevision,
    Guid RootId,
    string? RepositoryBindingId,
    string ProjectName);

/// <summary>One-based source range relative to the current Build project source file.</summary>
public sealed record BuildAnnotationSourceRange(
    string RelativePath,
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn);

/// <summary>Logical-pixel rectangle bounded within the current preview surface.</summary>
public sealed record BuildAnnotationBounds(double X, double Y, double Width, double Height);

/// <summary>One currently rendered or mapped CUI preview element with its exact source location.</summary>
public sealed record BuildAnnotationElement(
    string ElementIdentity,
    string? AuthoredId,
    string Type,
    string Name,
    int Depth,
    BuildAnnotationSourceRange Range,
    BuildAnnotationBounds? Bounds,
    bool IsSelected);

/// <summary>Validated Build workbench preview-to-source snapshot for the current project revision.</summary>
public sealed record BuildAnnotationTargetSnapshot(
    string ProfileId,
    BuildAnnotationProjectIdentity Project,
    string RelativePath,
    string SourceTextSha256,
    long DraftRevision,
    BuildAnnotationPreviewState PreviewState,
    string PreviewRelativePath,
    string PreviewRevisionIdentity,
    double PreviewWidth,
    double PreviewHeight,
    IReadOnlyList<BuildAnnotationElement> Elements,
    IReadOnlyList<BuildAnnotationElement> SelectedElements);

/// <summary>An explicit annotation note for the exact validated target and selected elements.</summary>
public sealed record BuildAnnotationNoteRequest(
    string Note,
    BuildAnnotationTargetSnapshot Target,
    IReadOnlyList<string> ElementIdentities);

public sealed record BuildAnnotationAcceptance(
    BuildAnnotationAcceptanceStatus Status,
    string Message,
    string? RequestReference = null);

/// <summary>Receipt for an edit already committed by Build's owned edit path.</summary>
public sealed record BuildOwnedEditReceipt(
    string ProfileId,
    BuildAnnotationProjectIdentity Project,
    string RelativePath,
    string BaseTextSha256,
    string NewTextSha256,
    string NewText,
    long ResultingDraftRevision,
    string EditReference);

public sealed record BuildPreviewReloadResult(
    bool Reloaded,
    BuildAnnotationPreviewState PreviewState,
    string Message,
    long DraftRevision,
    string PreviewRevisionIdentity);

/// <summary>
/// Build-owned source-link contract exposed by the current DeveloperProjectWorkbenchPage
/// instance (never a static store). The workbench validates the exact current project,
/// rendered preview revision and element ranges on every call. Callers receive no new
/// source, write, execution or inference authority; note delivery uses Build's existing
/// shared worker request bar and its normal 9to1 route and permission policy.
/// </summary>
public interface IBuildAnnotationSourceLink
{
    /// <summary>Capture the current validated target. Call on the UI thread; false means
    /// no active Build preview is available for annotation.</summary>
    bool TryGetAnnotationTarget(out BuildAnnotationTargetSnapshot? snapshot);

    /// <summary>Resolve one element identity from the current validated target only.</summary>
    bool TryResolveElement(string elementIdentity, out BuildAnnotationElement? element);

    /// <summary>Subscribe to target/selection/draft/preview changes; null means the
    /// workbench closed or has no annotatable preview. Dispose to unsubscribe.</summary>
    IDisposable SubscribeChanged(Action<BuildAnnotationTargetSnapshot?> onChanged);

    /// <summary>Deliver an explicit annotation note to the existing shared worker
    /// request path for the current project revision. Refuses stale targets, local-draft
    /// conflicts, unavailable worker bars and busy requests without calling a model itself.</summary>
    Task<BuildAnnotationAcceptance> SubmitNoteAsync(BuildAnnotationNoteRequest request, CancellationToken cancellationToken);

    /// <summary>Adopt a confirmed owned edit receipt when it does not overwrite a local
    /// draft, then hot-reload the CUI preview through Build's existing preview owner.</summary>
    Task<BuildPreviewReloadResult> NotifyOwnedEditCommittedAsync(BuildOwnedEditReceipt receipt, CancellationToken cancellationToken);
}
