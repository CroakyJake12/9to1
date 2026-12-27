using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;
using NineToOne.Cui.AI;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private BuildAnnotationTargetSnapshot? _inspectorDraft;

    private bool InspectorDraftIsCurrent() =>
        _inspectorDraft is null || (TryGetAnnotationTarget(out var live) &&
            live is { PreviewState: BuildAnnotationPreviewState.CurrentValid } &&
            SameAnnotationTarget(_inspectorDraft, live));

    internal string? InspectorPreviewScope
    {
        get
        {
            lock (_gate)
            {
                if (!_active || _work.IsRetiring || CurrentSourceTab() is not { } tab) return null;
                var reference = _project.Reference;
                return $"{reference.WorkspaceId:N}/{reference.ProjectId:N}/{reference.RootId:N}/{AnnotationHash(tab.Path)}";
            }
        }
    }

    // A matching id on a Build toolbar, an old canvas or another project is never a source link.
    internal bool TryMapPreview(string profile, IReadOnlyList<Control> controls,
        out BuildAnnotationTargetSnapshot? snapshot, out BuildAnnotationElement[] elements)
    {
        Dispatcher.UIThread.VerifyAccess();
        elements = [];
        snapshot = null;
        if (profile != _annotationProfileId || string.IsNullOrEmpty(profile) || controls.Count is 0 or > 64 ||
            _pending || _cuiPreviewHost?.Content is not Control scene || !IsEffectivelyVisible ||
            !this.IsAttachedToVisualTree() || controls.Any(item => !item.IsEffectivelyVisible ||
                !ReferenceEquals(scene, item) && !item.GetVisualAncestors().Contains(scene)) ||
            !TryGetAnnotationTarget(out var live) || live is not { PreviewState: BuildAnnotationPreviewState.CurrentValid } ||
            live.RelativePath != live.PreviewRelativePath || live.SourceTextSha256 != live.PreviewRevisionIdentity)
            return false;

        var matched = new List<BuildAnnotationElement>(controls.Count);
        foreach (var item in controls)
        {
            var trace = CuiControlLoader.DescribeDeclaration(item);
            if (trace?.Id is not { Length: > 0 } id ||
                live.Elements.FirstOrDefault(element => element.AuthoredId == id) is not { Bounds: not null } element ||
                !StringComparer.OrdinalIgnoreCase.Equals(trace.Type, element.Type)) return false;
            matched.Add(element);
        }
        snapshot = live;
        elements = matched.ToArray();
        return true;
    }

    internal AppAiModelOption? AnnotationRoute =>
        _aiBarBridge is { Team.Active: false, ChosenModel: { } chosen } && _aiBarState is { } bar &&
        bar.ModelSelection?.ModelId == chosen.Id && bar.Models.Count(m => m.Id == chosen.Id) == 1 &&
        bar.Models.Contains(chosen) ? chosen : null;

    internal async Task<BuildAnnotationAcceptance> RequestFromInspectorAsync(BuildAnnotationNoteRequest request,
        AppAiModelOption? displayedRoute, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_aiBarState is not { } bar || !_active || _work.IsRetiring || _pending)
            return new(BuildAnnotationAcceptanceStatus.Unavailable, "Open the Build assistant and try again.");
        if (string.IsNullOrWhiteSpace(request.Note))
            return new(BuildAnnotationAcceptanceStatus.Refused, "Describe the change first.");
        if (_aiBarBridge?.Team is { Active: true, Locked: true })
            return new(BuildAnnotationAcceptanceStatus.Refused, "Finish the team brief or open a new brief in Build first.");
        if (bar.RequestState is AppAiRequestState.CapturingContext or AppAiRequestState.Generating
            or AppAiRequestState.WaitingForApproval or AppAiRequestState.ExecutingAction)
            return new(BuildAnnotationAcceptanceStatus.Refused, "Finish the current Build request first.");
        if (_aiBarPlacement == "hidden") await DispatchAiBarPlacementAsync("dev.ai-bar.floating", token);
        if (bar.Mode == FloatingAiBarMode.Collapsed) await bar.ExpandAsync(token);
        token.ThrowIfCancellationRequested();
        if (displayedRoute is not null)
        {
            if (displayedRoute != AnnotationRoute)
                return new(BuildAnnotationAcceptanceStatus.Stale, "The selected model changed. Check the destination and try again.");
            return await SubmitNoteCoreAsync(request, displayedRoute, token);
        }

        var prepared = PrepareAnnotationSubmission(request, token);
        if (prepared.Acceptance != null) return prepared.Acceptance;
        if (!ReferenceEquals(prepared.Bar, bar) || bar.RequestState is not
            (AppAiRequestState.Idle or AppAiRequestState.Completed or AppAiRequestState.Cancelled) || _pending)
            return new(BuildAnnotationAcceptanceStatus.Refused, "Check the Build assistant before adding the note.");
        _inspectorDraft = prepared.Target;
        bar.Prompt = ComposeAnnotationPrompt(prepared.Elements!, prepared.Note!);
        _aiComposer?.RefreshSurface();
        return new(BuildAnnotationAcceptanceStatus.Accepted, "Review the unsent request in Build and choose a model to send it.");
    }
}
