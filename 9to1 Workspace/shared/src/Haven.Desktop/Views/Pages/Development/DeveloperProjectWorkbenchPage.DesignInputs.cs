using System.Globalization;
using Haven.Desktop.Services;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Development;

/// <summary>
/// Workbench presentation of canonical development design inputs: Visual
/// Planning proposals and notes, the generative UI study, the complete In-Depth
/// Plan beside its implementation plan, Ping Pong retained sources and
/// handover history, accepted designs and implementation changes whose
/// departing requirements/decisions block dependent work. All state is owned by
/// IDevelopmentDesignInputsService; this page owns only input drafts.
/// </summary>
public sealed partial class DeveloperProjectWorkbenchPage
{
    private sealed record DevDesignProposalItem(
        string ProposalId, string Title, string Revision, string Label,
        bool Selected, bool AccentOutline, string ChangeNote, string ThumbnailReference)
    {
        public string AccessibleName => "Select Visual Planning proposal " + Title;
    }

    private sealed record DevDesignPingPongItem(
        string ContributionId, string AuthorLine, string Text, string TimeLine,
        bool FromRetainedSource, int Sequence)
    {
        public string AccessibleName => "Ping Pong contribution " + ContributionId + " by " + AuthorLine;
    }

    private V10DevelopmentDesignInputsService? _devDesignService;
    private bool _devDesignServiceResolved;
    private DevelopmentDesignInputsView? _devDesignInputs;
    private DevelopmentVisualPlanningDetailView? _devDesignVisualDetail;
    private DevelopmentGenerativeUiStudyView? _devDesignStudy;
    private DevelopmentPingPongDetailView? _devDesignPingPong;
    private bool _devDesignPanelOpen;
    private bool _devDesignBusy;
    private string _devDesignStatus = "Open the design view to read Visual Planning, the In-Depth Plan and Ping Pong inputs beside this project.";
    private string _devDesignProposalId = string.Empty;
    private string _devDesignProposalTitle = string.Empty;
    private string _devDesignProposalContent = string.Empty;
    private string _devDesignProposalRevision = "rev-1";
    private string _devDesignProposalChangeNote = string.Empty;
    private string _devDesignProposalThumbnailKind = "layout";
    private string _devDesignProposalThumbnailRef = string.Empty;
    private string _devDesignPlanningNotes = string.Empty;
    private string _devDesignSpecId = string.Empty;
    private string _devDesignSpecRev = "rev-1";
    private string _devDesignSpecification = string.Empty;
    private string _devDesignPlanId = string.Empty;
    private string _devDesignPlanRev = "rev-1";
    private string _devDesignPlan = string.Empty;
    private string _devDesignPingPongSourceId = string.Empty;
    private string _devDesignPingPongSourceKind = "design";
    private string _devDesignPingPongSourceContent = string.Empty;
    private string _devDesignPingPongSourceRevision = "rev-1";
    private string _devDesignPingPongContributionId = string.Empty;
    private string _devDesignPingPongContribution = string.Empty;
    private string _devDesignPingPongAuthor = string.Empty;
    private string _devDesignAcceptedId = string.Empty;
    private string _devDesignAcceptedRev = "rev-1";
    private string _devDesignAcceptedSummary = string.Empty;
    private string _devDesignAcceptedRequirements = string.Empty;
    private string _devDesignChangeId = string.Empty;
    private string _devDesignChangeDescription = string.Empty;
    private string _devDesignChangeDesignId = string.Empty;
    private string _devDesignChangeDeparts = "yes";
    private string _devDesignChangeRequirement = string.Empty;
    private string _devDesignDecisionId = string.Empty;
    private string _devDesignDecision = string.Empty;
    private string _devDesignDependentWork = string.Empty;

    private V10DevelopmentDesignInputsService? ResolveDevDesignService()
    {
        if (_devDesignServiceResolved) return _devDesignService;
        _devDesignServiceResolved = true;
        _devDesignService = global::Haven.Desktop.App.Services?.GetService(typeof(V10DevelopmentDesignInputsService))
            as V10DevelopmentDesignInputsService;
        return _devDesignService;
    }

    private string DevDesignContextId() => "devctx-" + _project.Reference.ProjectId.ToString("N");

    private static string[] SplitDevDesignValues(string text) =>
        text.Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToArray();

    private static bool IsDevDesignTrue(string text) =>
        text.Trim() is "yes" or "true" or "1" or "depart" or "departs";

    private bool TryGetDevelopmentDesignValue(string path, out object? value)
    {
        if (!path.StartsWith("DevDesign", StringComparison.Ordinal) &&
            !path.StartsWith("CanDevDesign", StringComparison.Ordinal) &&
            !path.StartsWith("ShowDevDesign", StringComparison.Ordinal))
        {
            value = null;
            return false;
        }
        lock (_gate)
        {
            var inputs = _devDesignInputs;
            var visual = inputs?.VisualPlanningView;
            var detail = _devDesignVisualDetail;
            var study = _devDesignStudy;
            var pingPong = _devDesignPingPong;
            value = path switch
            {
                "DevDesignAvailable" => ResolveDevDesignService() is not null,
                "DevDesignPanelOpen" => _devDesignPanelOpen,
                "DevDesignStatus" => _devDesignStatus,
                "DevDesignViewOpen" => inputs is not null,
                "DevDesignSummary" => inputs is null ? "No design inputs are recorded yet." :
                    $"Visual Planning: {(visual?.Title ?? "none")} · In-Depth Plan: {(inputs.InDepthPlanView is null ? "none" : inputs.InDepthPlanView.SpecificationId)} · " +
                    $"Ping Pong sources: {inputs.PingPongSources.Count} · Accepted designs: {inputs.AcceptedDesigns.Count} · " +
                    $"Implementation changes: {inputs.ImplementationChanges.Count} · Blocked dependent work: {(inputs.BlockedDependentWork.Count == 0 ? "none" : string.Join(", ", inputs.BlockedDependentWork))}",
                "DevDesignVisualSummary" => visual is null ? "Visual Planning: no selected interface proposal." :
                    $"Visual Planning · {visual.Title} ({visual.Revision}) · selected: {visual.Selected} · available from design view: {visual.AvailableFromDesignView} · {visual.Proposal}",
                "DevDesignInDepthSummary" => inputs?.InDepthPlanView is not { } depth
                    ? "In-Depth Plan: complete specification and implementation plan not recorded."
                    : $"In-Depth Plan · {depth.SpecificationId}@{depth.SpecificationRevision} beside {depth.ImplementationPlanId}@{depth.ImplementationPlanRevision}\n" +
                      depth.CompleteSpecification + "\nImplementation plan:\n" + depth.ImplementationPlan,
                "DevDesignVisualDetailVisible" => detail is not null,
                "DevDesignVisualDetailTitle" => detail is null ? string.Empty :
                    $"Visual Planning · {detail.Mode} · {detail.Proposals.Count} proposal(s)",
                "DevDesignVisualDetailMessage" => detail?.Message ?? string.Empty,
                "DevDesignProposals" => detail?.Proposals.Select(proposal => new DevDesignProposalItem(
                    proposal.ProposalId, proposal.Title, proposal.Revision, proposal.Label,
                    proposal.Selected, proposal.AccentOutline, proposal.ChangeNote ?? string.Empty,
                    proposal.ThumbnailReference)).ToArray() ?? [],
                "ShowDevDesignProposals" => detail is { Proposals.Count: > 0 },
                "DevDesignSelectedProposal" => detail is null ? string.Empty :
                    $"Selected: {detail.SelectedTitle} · {detail.SelectedRevision}\n{detail.SelectedProposal}\nDecisions and revisions: " +
                    (string.IsNullOrWhiteSpace(detail.DecisionsAndRevisions) ? "not recorded" : detail.DecisionsAndRevisions) +
                    $" · planning notes saved: {detail.PlanningNotesSaved}",
                "CanDevDesignSaveNotes" => !_devDesignBusy && ResolveDevDesignService() is not null &&
                    detail is not null && _devDesignPlanningNotes is not null,
                "CanDevDesignOpenStudy" => !_devDesignBusy && ResolveDevDesignService() is not null &&
                    detail is { SelectedProposalId.Length: > 0 },
                "DevDesignStudyVisible" => study is not null,
                "DevDesignStudyText" => study is null ? string.Empty :
                    $"Generative UI study {study.StudyId} · {study.Mode} · {study.SelectedTitle} ({study.SelectedRevision})\n" +
                    $"{study.SelectedProposal}\nDecisions and revisions: {(string.IsNullOrWhiteSpace(study.DecisionsAndRevisions) ? "not recorded" : study.DecisionsAndRevisions)}\n" +
                    $"Composition retained: {study.RetainsSelectedComposition} · Decisions retained: {study.RetainsDecisions} · " +
                    $"Opened before implementation: {study.OpensBeforeImplementation} · Implementation started: {study.ImplementationStarted}\n" +
                    study.WindowLayout + "\n" + study.Message,
                "DevDesignPingPongVisible" => pingPong is not null,
                "DevDesignPingPongTitle" => pingPong is null ? string.Empty :
                    $"Ping Pong · {pingPong.Mode} · phase: {pingPong.Phase}",
                "DevDesignPingPongDescription" => pingPong?.Description ?? string.Empty,
                "DevDesignPingPongFieldLabel" => pingPong?.ContributionFieldLabel ?? string.Empty,
                "DevDesignPingPongHandoverLabel" => pingPong?.HandOverButtonLabel ?? string.Empty,
                "DevDesignPingPongMessage" => pingPong?.Message ?? string.Empty,
                "DevDesignPingPongHistory" => pingPong?.ExchangeHistory.Select(entry => new DevDesignPingPongItem(
                    entry.ContributionId, "Author: " + entry.Author, entry.Text,
                    entry.At.LocalDateTime.ToString("g", CultureInfo.CurrentCulture),
                    entry.FromRetainedSource, entry.Sequence)).ToArray() ?? [],
                "ShowDevDesignPingPongHistory" => pingPong is { ExchangeHistory.Count: > 0 },
                "CanDevDesignHandover" => !_devDesignBusy && ResolveDevDesignService() is not null &&
                    pingPong is not null && !string.IsNullOrWhiteSpace(_devDesignPingPongContribution),
                "CanDevDesignRetainSource" => !_devDesignBusy && ResolveDevDesignService() is not null &&
                    !string.IsNullOrWhiteSpace(_devDesignPingPongSourceId) &&
                    !string.IsNullOrWhiteSpace(_devDesignPingPongSourceContent) &&
                    !string.IsNullOrWhiteSpace(_devDesignPingPongSourceRevision) &&
                    (_devDesignPingPongSourceKind.Trim() is "design" or "scaffold"),
                "DevDesignPageProposalId" => _devDesignProposalId,
                "DevDesignPageProposalTitle" => _devDesignProposalTitle,
                "DevDesignPageProposal" => _devDesignProposalContent,
                "DevDesignPageProposalRevision" => _devDesignProposalRevision,
                "DevDesignPageProposalChangeNote" => _devDesignProposalChangeNote,
                "DevDesignPageProposalThumbnailKind" => _devDesignProposalThumbnailKind,
                "DevDesignPageProposalThumbnailRef" => _devDesignProposalThumbnailRef,
                "DevDesignPagePlanningNotes" => _devDesignPlanningNotes,
                "DevDesignPageSpecId" => _devDesignSpecId,
                "DevDesignPageSpecRevision" => _devDesignSpecRev,
                "DevDesignPageSpecification" => _devDesignSpecification,
                "DevDesignPagePlanId" => _devDesignPlanId,
                "DevDesignPagePlanRevision" => _devDesignPlanRev,
                "DevDesignPagePlan" => _devDesignPlan,
                "DevDesignPagePingPongSourceId" => _devDesignPingPongSourceId,
                "DevDesignPagePingPongSourceKind" => _devDesignPingPongSourceKind,
                "DevDesignPagePingPongSourceContent" => _devDesignPingPongSourceContent,
                "DevDesignPagePingPongSourceRevision" => _devDesignPingPongSourceRevision,
                "DevDesignPagePingPongContributionId" => _devDesignPingPongContributionId,
                "DevDesignPagePingPongContribution" => _devDesignPingPongContribution,
                "DevDesignPagePingPongAuthor" => _devDesignPingPongAuthor,
                "DevDesignPageAcceptedId" => _devDesignAcceptedId,
                "DevDesignPageAcceptedRevision" => _devDesignAcceptedRev,
                "DevDesignPageAcceptedSummary" => _devDesignAcceptedSummary,
                "DevDesignPageAcceptedRequirements" => _devDesignAcceptedRequirements,
                "DevDesignPageChangeId" => _devDesignChangeId,
                "DevDesignPageChangeDescription" => _devDesignChangeDescription,
                "DevDesignPageChangeDesignId" => _devDesignChangeDesignId,
                "DevDesignPageChangeDeparts" => _devDesignChangeDeparts,
                "DevDesignPageChangeRequirement" => _devDesignChangeRequirement,
                "DevDesignPageDecisionId" => _devDesignDecisionId,
                "DevDesignPageDecision" => _devDesignDecision,
                "DevDesignPageDependentWork" => _devDesignDependentWork,
                "CanDevDesignSelectProposal" => !_devDesignBusy && ResolveDevDesignService() is not null &&
                    !string.IsNullOrWhiteSpace(_devDesignProposalId) &&
                    !string.IsNullOrWhiteSpace(_devDesignProposalTitle) &&
                    !string.IsNullOrWhiteSpace(_devDesignProposalContent) &&
                    !string.IsNullOrWhiteSpace(_devDesignProposalRevision),
                "CanDevDesignRecordInDepth" => !_devDesignBusy && ResolveDevDesignService() is not null &&
                    !string.IsNullOrWhiteSpace(_devDesignSpecId) && !string.IsNullOrWhiteSpace(_devDesignSpecRev) &&
                    !string.IsNullOrWhiteSpace(_devDesignSpecification) && !string.IsNullOrWhiteSpace(_devDesignPlanId) &&
                    !string.IsNullOrWhiteSpace(_devDesignPlanRev) && !string.IsNullOrWhiteSpace(_devDesignPlan),
                "CanDevDesignAccept" => !_devDesignBusy && ResolveDevDesignService() is not null &&
                    !string.IsNullOrWhiteSpace(_devDesignAcceptedId) && !string.IsNullOrWhiteSpace(_devDesignAcceptedRev) &&
                    !string.IsNullOrWhiteSpace(_devDesignAcceptedSummary) &&
                    SplitDevDesignValues(_devDesignAcceptedRequirements).Length > 0,
                "CanDevDesignRecordChange" => !_devDesignBusy && ResolveDevDesignService() is not null &&
                    !string.IsNullOrWhiteSpace(_devDesignChangeId) &&
                    !string.IsNullOrWhiteSpace(_devDesignChangeDescription),
                "CanDevDesignOpen" => !_devDesignBusy && ResolveDevDesignService() is not null,
                "CanDevDesignOpenVisualDetail" => !_devDesignBusy && ResolveDevDesignService() is not null && inputs is not null,
                "DevDesignChangesSummary" => inputs is null || inputs.ImplementationChanges.Count == 0
                    ? "No implementation changes recorded." :
                    string.Join("\n", inputs.ImplementationChanges.Select(change =>
                        change.ChangeId + " · " + change.Description +
                        (change.DepartsFromAcceptedDesign ? $" · departs from {change.AcceptedDesignId}@{change.AcceptedDesignRevision}" : " · within accepted design") +
                        (string.IsNullOrWhiteSpace(change.AffectedRequirementId) ? string.Empty : " · requirement " + change.AffectedRequirementId) +
                        (string.IsNullOrWhiteSpace(change.UnresolvedDecisionId) ? string.Empty : " · decision " + change.UnresolvedDecisionId) +
                        $" · dependent work {string.Join(", ", change.DependentWork)}: {change.DependentWorkState}" +
                        (string.IsNullOrWhiteSpace(change.DecisionResolution) ? string.Empty : " · resolution: " + change.DecisionResolution))),
                "DevDesignBlockedSummary" => inputs is null || inputs.BlockedDependentWork.Count == 0
                    ? "No dependent work blocked." :
                    "Blocked dependent work: " + string.Join(", ", inputs.BlockedDependentWork),
                _ => null
            };
            return value is not null;
        }
    }

    private bool TrySetDevelopmentDesignValue(string path, object? value)
    {
        if (path is not ("DevDesignPageProposalId" or "DevDesignPageProposalTitle" or
            "DevDesignPageProposal" or "DevDesignPageProposalRevision" or
            "DevDesignPageProposalChangeNote" or "DevDesignPageProposalThumbnailKind" or
            "DevDesignPageProposalThumbnailRef" or "DevDesignPagePlanningNotes" or
            "DevDesignPageSpecId" or "DevDesignPageSpecRevision" or "DevDesignPageSpecification" or
            "DevDesignPagePlanId" or "DevDesignPagePlanRevision" or "DevDesignPagePlan" or
            "DevDesignPagePingPongSourceId" or "DevDesignPagePingPongSourceKind" or
            "DevDesignPagePingPongSourceContent" or "DevDesignPagePingPongSourceRevision" or
            "DevDesignPagePingPongContributionId" or "DevDesignPagePingPongContribution" or
            "DevDesignPagePingPongAuthor" or "DevDesignPageAcceptedId" or
            "DevDesignPageAcceptedRevision" or "DevDesignPageAcceptedSummary" or
            "DevDesignPageAcceptedRequirements" or "DevDesignPageChangeId" or
            "DevDesignPageChangeDescription" or "DevDesignPageChangeDesignId" or
            "DevDesignPageChangeDeparts" or "DevDesignPageChangeRequirement" or
            "DevDesignPageDecisionId" or "DevDesignPageDecision" or
            "DevDesignPageDependentWork")) return false;
        var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        lock (_gate)
        {
            switch (path)
            {
                case "DevDesignPageProposalId": _devDesignProposalId = text; break;
                case "DevDesignPageProposalTitle": _devDesignProposalTitle = text; break;
                case "DevDesignPageProposal": _devDesignProposalContent = text; break;
                case "DevDesignPageProposalRevision": _devDesignProposalRevision = text; break;
                case "DevDesignPageProposalChangeNote": _devDesignProposalChangeNote = text; break;
                case "DevDesignPageProposalThumbnailKind": _devDesignProposalThumbnailKind = text; break;
                case "DevDesignPageProposalThumbnailRef": _devDesignProposalThumbnailRef = text; break;
                case "DevDesignPagePlanningNotes": _devDesignPlanningNotes = text; break;
                case "DevDesignPageSpecId": _devDesignSpecId = text; break;
                case "DevDesignPageSpecRevision": _devDesignSpecRev = text; break;
                case "DevDesignPageSpecification": _devDesignSpecification = text; break;
                case "DevDesignPagePlanId": _devDesignPlanId = text; break;
                case "DevDesignPagePlanRevision": _devDesignPlanRev = text; break;
                case "DevDesignPagePlan": _devDesignPlan = text; break;
                case "DevDesignPagePingPongSourceId": _devDesignPingPongSourceId = text; break;
                case "DevDesignPagePingPongSourceKind": _devDesignPingPongSourceKind = text; break;
                case "DevDesignPagePingPongSourceContent": _devDesignPingPongSourceContent = text; break;
                case "DevDesignPagePingPongSourceRevision": _devDesignPingPongSourceRevision = text; break;
                case "DevDesignPagePingPongContributionId": _devDesignPingPongContributionId = text; break;
                case "DevDesignPagePingPongContribution": _devDesignPingPongContribution = text; break;
                case "DevDesignPagePingPongAuthor": _devDesignPingPongAuthor = text; break;
                case "DevDesignPageAcceptedId": _devDesignAcceptedId = text; break;
                case "DevDesignPageAcceptedRevision": _devDesignAcceptedRev = text; break;
                case "DevDesignPageAcceptedSummary": _devDesignAcceptedSummary = text; break;
                case "DevDesignPageAcceptedRequirements": _devDesignAcceptedRequirements = text; break;
                case "DevDesignPageChangeId": _devDesignChangeId = text; break;
                case "DevDesignPageChangeDescription": _devDesignChangeDescription = text; break;
                case "DevDesignPageChangeDesignId": _devDesignChangeDesignId = text; break;
                case "DevDesignPageChangeDeparts": _devDesignChangeDeparts = text; break;
                case "DevDesignPageChangeRequirement": _devDesignChangeRequirement = text; break;
                case "DevDesignPageDecisionId": _devDesignDecisionId = text; break;
                case "DevDesignPageDecision": _devDesignDecision = text; break;
                default: _devDesignDependentWork = text; break;
            }
        }
        return true;
    }

    private bool TryGetDevDesignItemValue(object item, string path, out object? value)
    {
        value = null;
        if (item is DevDesignProposalItem proposal)
        {
            value = path switch
            {
                "ProposalId" => proposal.ProposalId,
                "Title" => proposal.Title,
                "Revision" => proposal.Revision,
                "Label" => proposal.Label,
                "Selected" => proposal.Selected,
                "AccentOutline" => proposal.AccentOutline,
                "ChangeNote" => proposal.ChangeNote,
                "ThumbnailReference" => proposal.ThumbnailReference,
                "AccessibleName" => proposal.AccessibleName,
                _ => null
            };
            return value is not null;
        }
        if (item is DevDesignPingPongItem ping)
        {
            value = path switch
            {
                "ContributionId" => ping.ContributionId,
                "AuthorLine" => ping.AuthorLine,
                "Text" => ping.Text,
                "TimeLine" => ping.TimeLine,
                "FromRetainedSource" => ping.FromRetainedSource,
                "Sequence" => ping.Sequence,
                "AccessibleName" => ping.AccessibleName,
                _ => null
            };
            return value is not null;
        }
        return false;
    }

    private static bool IsDevelopmentDesignCommand(string command) => command is
        "dev.design.toggle" or "dev.design.close" or "dev.design.open" or
        "dev.design.select-proposal" or "dev.design.open-visual-detail" or
        "dev.design.save-notes" or "dev.design.open-study" or
        "dev.design.record-in-depth" or "dev.design.retain-source" or
        "dev.design.handover" or "dev.design.accept-design" or
        "dev.design.record-change" or "dev.design.resolve-decision";

    private bool? IsDevelopmentDesignActionAvailable(string command)
    {
        if (ResolveDevDesignService() is null) return false;
        return command switch
        {
            "dev.design.toggle" => true,
            "dev.design.close" => _devDesignPanelOpen,
            "dev.design.open" => !_devDesignBusy,
            "dev.design.select-proposal" => !_devDesignBusy,
            "dev.design.open-visual-detail" => !_devDesignBusy && _devDesignInputs is not null,
            "dev.design.save-notes" => !_devDesignBusy && _devDesignVisualDetail is not null,
            "dev.design.open-study" => !_devDesignBusy && _devDesignVisualDetail is { SelectedProposalId.Length: > 0 },
            "dev.design.record-in-depth" => !_devDesignBusy && _devDesignInputs is not null,
            "dev.design.retain-source" => !_devDesignBusy &&
                !string.IsNullOrWhiteSpace(_devDesignPingPongSourceId) &&
                !string.IsNullOrWhiteSpace(_devDesignPingPongSourceContent),
            "dev.design.handover" => !_devDesignBusy && _devDesignPingPong is not null &&
                !string.IsNullOrWhiteSpace(_devDesignPingPongContribution),
            "dev.design.accept-design" => !_devDesignBusy &&
                !string.IsNullOrWhiteSpace(_devDesignAcceptedId) &&
                !string.IsNullOrWhiteSpace(_devDesignAcceptedSummary) &&
                SplitDevDesignValues(_devDesignAcceptedRequirements).Length > 0,
            "dev.design.record-change" => !_devDesignBusy &&
                !string.IsNullOrWhiteSpace(_devDesignChangeId) &&
                !string.IsNullOrWhiteSpace(_devDesignChangeDescription),
            "dev.design.resolve-decision" => !_devDesignBusy &&
                _devDesignInputs?.ImplementationChanges.Any(change => change.DepartsFromAcceptedDesign &&
                    !change.UnresolvedDecisionResolved) == true,
            _ => false
        };
    }

    private ValueTask DispatchDevelopmentDesignAsync(string command, object? parameter,
        CancellationToken cancellationToken)
    {
        if (command == "dev.design.toggle")
        {
            long generation;
            lock (_gate) generation = _generation;
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                original.DemandPublication();
                lock (_gate)
                {
                    _devDesignPanelOpen = !_devDesignPanelOpen;
                    if (_devDesignPanelOpen)
                    {
                        _devContextPanelOpen = false;
                        _devReviewPanelOpen = false;
                    }
                    _devDesignStatus = _devDesignPanelOpen
                        ? _devDesignInputs?.Message ?? "Open the design view to read Visual Planning, In-Depth Plan and Ping Pong inputs."
                        : "Design inputs panel closed; the conversation remains beside the active project.";
                }
                NotifyOriginal(original);
            });
            return ValueTask.CompletedTask;
        }
        if (command == "dev.design.close")
        {
            long generation;
            lock (_gate) generation = _generation;
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                original.DemandPublication();
                lock (_gate)
                {
                    _devDesignPanelOpen = false;
                    _devDesignStatus = "Design inputs panel closed; the conversation remains beside the active project.";
                }
                NotifyOriginal(original);
            });
            return ValueTask.CompletedTask;
        }
        return new(RunDevelopmentDesignActionAsync(command, parameter as string, cancellationToken));
    }

    private Task RunDevelopmentDesignActionAsync(string command, string? parameter, CancellationToken token) =>
        _work.RunAsync(async original =>
        {
            var service = ResolveDevDesignService()
                ?? throw new InvalidOperationException("The V10 development-design-inputs owner is unavailable.");
            original.BindPublicationGuard(() => IsCurrent(_generation));
            original.DemandPublication();
            lock (_gate) _devDesignBusy = true;
            var succeeded = false;
            try
            {
                var contextId = DevDesignContextId();
                if (command == "dev.design.open")
                {
                    var opened = await original.AwaitAsync(service.OpenDesignViewAsync(contextId, token)).ConfigureAwait(false);
                    var ping = await original.AwaitAsync(service.OpenPingPongDetailAsync(contextId, token)).ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devDesignInputs = opened;
                        _devDesignPingPong = ping;
                        _devDesignStatus = opened.Message;
                    }
                }
                else if (command == "dev.design.select-proposal")
                {
                    string id, title, proposal, revision, note, kind, thumb;
                    lock (_gate)
                    {
                        id = parameter ?? _devDesignProposalId.Trim();
                        title = _devDesignProposalTitle.Trim();
                        proposal = _devDesignProposalContent.Trim();
                        revision = _devDesignProposalRevision.Trim();
                        note = _devDesignProposalChangeNote.Trim();
                        kind = string.IsNullOrWhiteSpace(_devDesignProposalThumbnailKind) ? "layout" : _devDesignProposalThumbnailKind.Trim();
                        thumb = string.IsNullOrWhiteSpace(_devDesignProposalThumbnailRef)
                            ? "visual-planning://" + id + "/" + revision + "/thumbnail" : _devDesignProposalThumbnailRef.Trim();
                    }
                    var updated = await original.AwaitAsync(service.SelectVisualInterfaceProposalAsync(contextId,
                        new DevelopmentVisualInterfaceProposalRequest(id, title, proposal, revision,
                            string.IsNullOrWhiteSpace(note) ? null : note, kind, thumb), token)).ConfigureAwait(false);
                    var detail = await original.AwaitAsync(service.OpenVisualPlanningDetailAsync(contextId, token)).ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devDesignInputs = updated;
                        _devDesignVisualDetail = detail;
                        _devDesignStudy = null;
                        _devDesignStatus = updated.Message ?? detail.Message;
                    }
                }
                else if (command == "dev.design.open-visual-detail")
                {
                    var detail = await original.AwaitAsync(service.OpenVisualPlanningDetailAsync(contextId, token)).ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devDesignVisualDetail = detail;
                        _devDesignStatus = detail.Message;
                    }
                }
                else if (command == "dev.design.save-notes")
                {
                    string notes, proposalId;
                    lock (_gate)
                    {
                        notes = _devDesignPlanningNotes;
                        proposalId = string.IsNullOrWhiteSpace(_devDesignProposalId)
                            ? _devDesignVisualDetail?.SelectedProposalId ?? string.Empty : _devDesignProposalId.Trim();
                    }
                    var detail = await original.AwaitAsync(service.SaveVisualPlanningNotesAsync(contextId,
                        new DevelopmentVisualPlanningNotesRequest(notes,
                            string.IsNullOrWhiteSpace(proposalId) ? null : proposalId), token)).ConfigureAwait(false);
                    var inputs = await original.AwaitAsync(service.OpenDesignViewAsync(contextId, token)).ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devDesignVisualDetail = detail;
                        _devDesignInputs = inputs;
                        _devDesignStatus = detail.Message;
                    }
                }
                else if (command == "dev.design.open-study")
                {
                    var study = await original.AwaitAsync(service.OpenGenerativeUiStudyAsync(contextId, token)).ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devDesignStudy = study;
                        _devDesignStatus = study.Message;
                    }
                }
                else if (command == "dev.design.record-in-depth")
                {
                    string specId, specRev, spec, planId, planRev, plan;
                    lock (_gate)
                    {
                        specId = _devDesignSpecId.Trim();
                        specRev = _devDesignSpecRev.Trim();
                        spec = _devDesignSpecification;
                        planId = _devDesignPlanId.Trim();
                        planRev = _devDesignPlanRev.Trim();
                        plan = _devDesignPlan;
                    }
                    var inputs = await original.AwaitAsync(service.RecordInDepthPlanAsync(contextId,
                        new DevelopmentInDepthPlanRequest(specId, specRev, spec, planId, planRev, plan), token))
                        .ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devDesignInputs = inputs;
                        _devDesignStatus = inputs.Message;
                    }
                }
                else if (command == "dev.design.retain-source")
                {
                    string sourceId, kind, content, revision;
                    lock (_gate)
                    {
                        sourceId = _devDesignPingPongSourceId.Trim();
                        kind = _devDesignPingPongSourceKind.Trim().ToLowerInvariant();
                        content = _devDesignPingPongSourceContent;
                        revision = _devDesignPingPongSourceRevision.Trim();
                    }
                    var inputs = await original.AwaitAsync(service.RetainPingPongSourceAsync(contextId,
                        new DevelopmentPingPongSourceRequest(sourceId, kind, content, revision), token))
                        .ConfigureAwait(false);
                    var ping = await original.AwaitAsync(service.OpenPingPongDetailAsync(contextId, token)).ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devDesignInputs = inputs;
                        _devDesignPingPong = ping;
                        _devDesignStatus = inputs.Message;
                    }
                }
                else if (command == "dev.design.handover")
                {
                    string contribution, id, author;
                    lock (_gate)
                    {
                        contribution = _devDesignPingPongContribution;
                        id = _devDesignPingPongContributionId.Trim();
                        author = _devDesignPingPongAuthor.Trim();
                    }
                    var handover = await original.AwaitAsync(service.HandOverToAgentAsync(contextId,
                        new DevelopmentPingPongHandoverRequest(contribution, id,
                            string.IsNullOrWhiteSpace(author) ? null : author), token)).ConfigureAwait(false);
                    var ping = await original.AwaitAsync(service.OpenPingPongDetailAsync(contextId, token)).ConfigureAwait(false);
                    var inputs = await original.AwaitAsync(service.OpenDesignViewAsync(contextId, token)).ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devDesignPingPong = ping;
                        _devDesignInputs = inputs;
                        _devDesignStatus = handover.Message;
                    }
                }
                else if (command == "dev.design.accept-design")
                {
                    string designId, designRev, summary, requirements;
                    lock (_gate)
                    {
                        designId = _devDesignAcceptedId.Trim();
                        designRev = _devDesignAcceptedRev.Trim();
                        summary = _devDesignAcceptedSummary.Trim();
                        requirements = _devDesignAcceptedRequirements;
                    }
                    var inputs = await original.AwaitAsync(service.AcceptDesignAsync(contextId,
                        new DevelopmentDesignAcceptanceRequest(designId, designRev, summary,
                            SplitDevDesignValues(requirements)), token)).ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devDesignInputs = inputs;
                        _devDesignStatus = inputs.Message;
                    }
                }
                else if (command == "dev.design.record-change")
                {
                    string changeId, description, designId, departsText, requirement, decisionId, decision, dependentText;
                    lock (_gate)
                    {
                        changeId = _devDesignChangeId.Trim();
                        description = _devDesignChangeDescription.Trim();
                        designId = _devDesignChangeDesignId.Trim();
                        departsText = _devDesignChangeDeparts;
                        requirement = _devDesignChangeRequirement.Trim();
                        decisionId = _devDesignDecisionId.Trim();
                        decision = _devDesignDecision.Trim();
                        dependentText = _devDesignDependentWork;
                    }
                    var change = await original.AwaitAsync(service.RecordImplementationChangeAsync(contextId,
                        new DevelopmentImplementationChangeRequest(changeId, description,
                            string.IsNullOrWhiteSpace(designId) ? null : designId,
                            IsDevDesignTrue(departsText),
                            string.IsNullOrWhiteSpace(requirement) ? null : requirement,
                            string.IsNullOrWhiteSpace(decisionId) ? null : decisionId,
                            string.IsNullOrWhiteSpace(decision) ? null : decision,
                            SplitDevDesignValues(dependentText)), token)).ConfigureAwait(false);
                    var inputs = await original.AwaitAsync(service.OpenDesignViewAsync(contextId, token)).ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devDesignInputs = inputs;
                        _devDesignStatus = change.Message;
                    }
                }
                else if (command == "dev.design.resolve-decision")
                {
                    string changeId, resolution;
                    lock (_gate)
                    {
                        changeId = _devDesignInputs?.ImplementationChanges.FirstOrDefault(change =>
                            change.DepartsFromAcceptedDesign && !change.UnresolvedDecisionResolved)?.ChangeId ?? string.Empty;
                        resolution = _devDesignDecision.Trim();
                    }
                    if (string.IsNullOrWhiteSpace(changeId))
                        throw new InvalidOperationException("No open departing implementation change requires a decision.");
                    var inputs = await original.AwaitAsync(service.ResolveDesignDecisionAsync(contextId, changeId,
                        resolution, token)).ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devDesignInputs = inputs;
                        _devDesignStatus = inputs.Message;
                    }
                }
                succeeded = true;
                original.BindPublicationGuard(() => IsCurrent(_generation));
                original.DemandPublication();
                lock (_gate) _devDesignBusy = false;
                NotifyOriginal(original);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                lock (_gate)
                {
                    _devDesignBusy = false;
                    _devDesignStatus = "Design inputs did not complete the request: " + failure.Message;
                }
                original.BindPublicationGuard(() => IsCurrent(_generation));
                original.DemandPublication();
                NotifyOriginal(original);
            }
            finally
            {
                if (!succeeded) lock (_gate) _devDesignBusy = false;
            }
        });
}
