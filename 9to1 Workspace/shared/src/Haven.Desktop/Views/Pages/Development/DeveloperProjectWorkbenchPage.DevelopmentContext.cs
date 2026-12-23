using System.Globalization;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Desktop.Services;
using HavenOS.Apps.Dev;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Development;

/// <summary>
/// Workbench presentation of the canonical development context. The project
/// identity, selected source file, specification and project revision are read
/// from the actual active workbench; context identity, conversation placement,
/// task header, existing instructions/configuration and the proposed-change
/// review queue are owned by the canonical IDevelopmentContextService.
/// </summary>
public sealed partial class DeveloperProjectWorkbenchPage
{
    private sealed record DevContextPillItem(
        string PillId,
        string Kind,
        string Label,
        string Identity,
        string Icon,
        string Revision)
    {
        public string AccessibleName => $"{Kind} context pill · {Label} · {Identity} · revision {Revision}";
    }

    private V10DevelopmentContextService? _devContextService;
    private bool _devContextServiceResolved;
    private DevelopmentContextView? _devContext;
    private bool _devContextRestored;
    private bool _devContextPanelOpen;
    private bool _devContextBusy;
    private string _devContextRequestedChange = string.Empty;
    private string _devContextCompletionConditions = string.Empty;
    private string _devContextSpecification = string.Empty;
    private string _devContextProposalContent = string.Empty;
    private string _devContextAffectedWork = string.Empty;
    private string _devContextStatus = "Open the development context to attach the selected source file, specification and current project revision beside the active project.";

    private V10DevelopmentContextService? ResolveDevContextService()
    {
        if (_devContextServiceResolved) return _devContextService;
        _devContextServiceResolved = true;
        _devContextService = global::Haven.Desktop.App.Services?.GetService(typeof(V10DevelopmentContextService))
            as V10DevelopmentContextService;
        return _devContextService;
    }

    private bool CanConfigureDevContext()
    {
        lock (_gate) return !_devContextBusy && ResolveDevContextService() is not null;
    }

    private bool HasDevContextInputs()
    {
        lock (_gate)
            return !string.IsNullOrWhiteSpace(_devContextRequestedChange) &&
                SplitDevContextValues(_devContextCompletionConditions).Length != 0 &&
                !string.IsNullOrWhiteSpace(_devContextSpecification);
    }

    private bool CanOpenDevContext()
    {
        lock (_gate)
            return !_devContextBusy && ResolveDevContextService() is not null && CurrentSourceTab() is not null &&
                !string.IsNullOrWhiteSpace(_devContextRequestedChange) &&
                SplitDevContextValues(_devContextCompletionConditions).Length != 0 &&
                !string.IsNullOrWhiteSpace(_devContextSpecification);
    }

    private bool CanProposeDevContext()
    {
        lock (_gate)
            return !_devContextBusy && _devContext is not null && ResolveDevContextService() is not null &&
                !string.IsNullOrWhiteSpace(_devContextProposalContent) &&
                SplitDevContextValues(_devContextAffectedWork).Length != 0;
    }

    private static string[] SplitDevContextValues(string values) =>
        values.Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToArray();

    private bool TryGetDevelopmentContextValue(string path, out object? value)
    {
        if (!path.StartsWith("DevContext", StringComparison.Ordinal) && !path.StartsWith("ShowDevContext", StringComparison.Ordinal))
        {
            value = null;
            return false;
        }
        lock (_gate)
        {
            var context = _devContext;
            var service = ResolveDevContextService();
            var review = context?.Review;
            value = path switch
            {
                "DevContextAvailable" => service is not null,
                "DevContextPanelOpen" => _devContextPanelOpen,
                "DevContextRequestedChange" => _devContextRequestedChange,
                "DevContextCompletionConditions" => _devContextCompletionConditions,
                "DevContextSpecification" => _devContextSpecification,
                "DevContextProposalContent" => _devContextProposalContent,
                "DevContextAffectedWork" => _devContextAffectedWork,
                "DevContextStatus" => _devContextStatus,
                "CanConfigureDevContext" => CanConfigureDevContext(),
                "CanOpenDevContext" => CanOpenDevContext(),
                "CanProposeDevInstructions" or "CanProposeDevConfiguration" => CanProposeDevContext(),
                "ShowDevContextPills" => context is { ContextPills.Count: > 0 },
                "DevContextPills" => context?.ContextPills.Select(pill => new DevContextPillItem(
                    pill.PillId, pill.Kind, pill.Label, pill.Identity, DevContextIcon(pill.Kind), pill.Revision))
                    .ToArray() ?? [],
                "ShowDevContextTaskHeader" => context is not null,
                "DevContextTaskTitle" => context?.TaskHeader.Title ?? string.Empty,
                "DevContextRequestedChangeValue" => "Requested change: " + (context?.TaskHeader.RequestedChange ?? string.Empty),
                "DevContextCompletionConditionsLabel" => context is null ? string.Empty :
                    $"{context.TaskHeader.CompletionConditionsLabel} ({context.TaskHeader.CompletionConditionCount})",
                "DevContextCompletionConditionsText" => context is null ? string.Empty :
                    "• " + string.Join("\n• ", context.TaskHeader.CompletionConditions),
                "DevContextExistingInstructions" => "Instructions: " + (context?.ExistingInstructions ?? string.Empty),
                "DevContextExistingConfiguration" => "Configuration: " + (context?.ExistingConfiguration ?? string.Empty),
                "DevContextSourcesLine" => context is null ? string.Empty :
                    $"Sources: {context.InstructionsSource} / {context.ConfigurationSource} (existing project inputs remain active until reviewed)",
                "DevContextReviewSummary" => review is null ? string.Empty :
                    $"Review {review.ReviewId} · same review: {review.SameReview} · queue {review.QueueEntryId} · {review.ProposedChanges.Count} proposed change(s)",
                "DevContextReviewDetail" => context is null ? string.Empty :
                    ReviewDetail(context),
                _ => null
            };
            return value is not null;
        }
    }

    private static string ReviewDetail(DevelopmentContextView context)
    {
        if (context.ProposedChanges.Count == 0)
            return "No proposed instruction or configuration change. " +
                (context.Message ?? "Existing project instructions and configuration remain in use.");
        return string.Join("\n\n", context.ProposedChanges.Select(change =>
            $"{char.ToUpperInvariant(change.Kind[0])}{change.Kind[1..]} change · {change.State}\n" +
            $"Current: {change.CurrentContent}\n" +
            $"Proposed: {change.ProposedContent}\n" +
            $"Affected work: {string.Join(", ", change.AffectedWork)}")) +
            "\nExisting project instructions and configuration remain in use while changes are proposed.";
    }

    private static string DevContextIcon(string kind) => kind switch
    {
        "file" => "▤",
        "specification" => "◈",
        "project-revision" => "⑂",
        _ => "•"
    };

    private bool TryGetDevContextItemValue(object item, string path, out object? value)
    {
        if (item is not DevContextPillItem pill)
        {
            value = null;
            return false;
        }
        value = path switch
        {
            "PillId" => pill.PillId,
            "Kind" => pill.Kind,
            "Label" => pill.Label,
            "Identity" => pill.Identity,
            "Icon" => pill.Icon,
            "Revision" => pill.Revision,
            "AccessibleName" => pill.AccessibleName,
            _ => null
        };
        return value is not null;
    }

    private bool TrySetDevelopmentContextValue(string path, object? value)
    {
        if (path is not ("DevContextRequestedChange" or "DevContextCompletionConditions" or
            "DevContextSpecification" or "DevContextProposalContent" or "DevContextAffectedWork")) return false;
        var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        lock (_gate)
        {
            switch (path)
            {
                case "DevContextRequestedChange": _devContextRequestedChange = text; break;
                case "DevContextCompletionConditions": _devContextCompletionConditions = text; break;
                case "DevContextSpecification": _devContextSpecification = text; break;
                case "DevContextProposalContent": _devContextProposalContent = text; break;
                default: _devContextAffectedWork = text; break;
            }
        }
        return true;
    }

    private bool IsDevelopmentContextCommand(string command) => command is
        "dev.context.start" or "dev.context.propose-instructions" or "dev.context.propose-configuration" or
        "dev.context.toggle" or "dev.context.close";

    private bool? IsDevelopmentContextActionAvailable(string command)
    {
        if (ResolveDevContextService() is null) return false;
        return command switch
        {
            "dev.context.toggle" => true,
            "dev.context.close" => _devContextPanelOpen,
            "dev.context.start" => CanOpenDevContext(),
            "dev.context.propose-instructions" or "dev.context.propose-configuration" => CanProposeDevContext(),
            _ => false
        };
    }

    private ValueTask DispatchDevelopmentContextAsync(string command, CancellationToken cancellationToken)
    {
        if (command == "dev.context.toggle")
        {
            long generation;
            lock (_gate) generation = _generation;
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                original.DemandPublication();
                lock (_gate)
                {
                    _devContextPanelOpen = !_devContextPanelOpen;
                    if (_devContextPanelOpen)
                    {
                        _devReviewPanelOpen = false;
                        _devDesignPanelOpen = false;
                    }
                    _devContextStatus = _devContextPanelOpen
                        ? _devContext is { } existing
                            ? existing.Message ?? "Development context is open beside the active project."
                            : "Enter the requested change, completion conditions and specification, then open the context beside the active project."
                        : "Development context panel closed; the conversation remains beside the active project.";
                }
                NotifyOriginal(original);
            });
            return ValueTask.CompletedTask;
        }
        if (command == "dev.context.close")
        {
            long generation;
            lock (_gate) generation = _generation;
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                original.DemandPublication();
                lock (_gate)
                {
                    _devContextPanelOpen = false;
                    _devContextStatus = "Development context panel closed; the conversation remains beside the active project.";
                }
                NotifyOriginal(original);
            });
            return ValueTask.CompletedTask;
        }
        return new(_work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(_generation));
            original.DemandPublication();
            if (command == "dev.context.start")
            {
                string contextId, projectId, surface, requested, spec, revision, instructions, configuration;
                string[] conditions;
                Guid fileId;
                string path;
                lock (_gate)
                {
                    var service = ResolveDevContextService()
                        ?? throw new InvalidOperationException("The development context service is unavailable.");
                    var tab = CurrentSourceTab()
                        ?? throw new InvalidOperationException("Open an existing project source file before opening the development context.");
                    if (!CanOpenDevContext())
                        throw new InvalidOperationException("Enter the requested change, completion conditions and specification, and keep a current source file.");
                    _devContextBusy = true;
                    contextId = "devctx-" + _project.Reference.ProjectId.ToString("N");
                    projectId = _project.Reference.ProjectId.ToString();
                    surface = DevContextEntrySurface();
                    requested = _devContextRequestedChange.Trim();
                    conditions = SplitDevContextValues(_devContextCompletionConditions);
                    spec = _devContextSpecification.Trim();
                    revision = DevContextFileRevision(tab);
                    fileId = tab.Id;
                    path = tab.Path;
                    instructions = _project.Project.Name + " project instructions";
                    configuration = DevContextConfiguration();
                }
                try
                {
                    var service = ResolveDevContextService()!;
                    var contextView = await service.TryInspectAsync(contextId, cancellationToken).ConfigureAwait(false);
                    if (contextView is null)
                    {
                        var targets = _project.Project.TargetPlatforms.Count > 0
                            ? _project.Project.TargetPlatforms
                            : [_project.Root.EnvironmentId];
                        var binding = await service.BindDevelopmentProjectAsync(
                            _project.Reference.ProjectId.ToString("N"),
                            _project.Reference.ProjectRevision.ToString(CultureInfo.InvariantCulture),
                            _project.Workspace.Revision.ToString(CultureInfo.InvariantCulture),
                            _project.Project.Name, _project.Project.ProjectTypeId,
                            _project.Root.RootId.ToString("N"), _project.Root.Location, targets,
                            cancellationToken).ConfigureAwait(false);
                        projectId = binding.ProjectId;
                        contextView = await service.StartAsync(new DevelopmentContextStartRequest(
                            contextId, projectId, surface, requested, conditions,
                            [new DevelopmentContextFile(fileId.ToString("N"), path, revision)],
                            spec, _project.Reference.ProjectRevision.ToString(CultureInfo.InvariantCulture),
                            instructions, configuration), cancellationToken).ConfigureAwait(false);
                    }
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devContext = contextView;
                        _devContextPanelOpen = true;
                        _devContextStatus = contextView.Message ?? "Development context opened beside the active project with its context pills and task header.";
                    }
                    original.DemandPublication();
                    NotifyOriginal(original);
                }
                finally
                {
                    lock (_gate) _devContextBusy = false;
                }
                return;
            }

            string contextKey, kind, proposed;
            string[] affected;
            lock (_gate)
            {
                var existing = _devContext
                    ?? throw new InvalidOperationException("Open the development context before proposing an instruction or configuration change.");
                if (!CanProposeDevContext())
                {
                    _devContextStatus = "Enter proposed content and affected work for the instruction/configuration change.";
                    NotifyOriginal(original);
                    return;
                }
                _devContextBusy = true;
                contextKey = existing.ContextId;
                kind = command == "dev.context.propose-instructions" ? "instructions" : "configuration";
                proposed = _devContextProposalContent.Trim();
                affected = SplitDevContextValues(_devContextAffectedWork);
            }
            try
            {
                var service = ResolveDevContextService()!;
                var updated = await service.ProposeChangeAsync(contextKey,
                    new DevelopmentConfigChangeRequest(kind, proposed, affected), cancellationToken).ConfigureAwait(false);
                original.BindPublicationGuard(() => IsCurrent(_generation));
                lock (_gate)
                {
                    _devContext = updated;
                    _devContextStatus = updated.Message ?? "Proposed change recorded in the same review as affected work.";
                }
                original.DemandPublication();
                NotifyOriginal(original);
            }
            finally
            {
                lock (_gate) _devContextBusy = false;
            }
        }));
    }

    /// <summary>Restores the single canonical development context beside a restored
    /// workspace after the application reopens. The context is read from the
    /// canonical owner; this page only reattaches the existing panel, never
    /// creating another context, proposal or project binding.</summary>
    private async Task RestoreDevelopmentContextAsync(DesktopOriginalWorkLifetime.Original original,
        DeveloperResolvedProject project, CancellationToken token)
    {
        lock (_gate)
        {
            if (_devContextRestored) return;
            _devContextRestored = true;
        }
        if (ResolveDevContextService() is not { } service) return;
        var projectId = project.Reference.ProjectId.ToString("N");
        var contextId = "devctx-" + projectId;
        var existing = await original.AwaitAsync(InvokeOriginalSource(() =>
            service.TryInspectAsync(contextId, token))).ConfigureAwait(false);
        if (existing is null ||
            !StringComparer.OrdinalIgnoreCase.Equals(existing.ProjectId.Replace("-", string.Empty), projectId)) return;
        await PublishAsync(original, () =>
        {
            if (_devContext is not null || _devContextPanelOpen) return;
            _devContext = existing;
            _devContextPanelOpen = true;
            _devReviewPanelOpen = false;
            _devDesignPanelOpen = false;
            _devContextStatus = $"Restored the existing development context from {existing.EntrySurfaceLabel} beside {project.Project.Name}. " +
                (existing.Message ?? "The conversation remains beside the active project.");
        }).ConfigureAwait(false);
    }

    private string DevContextEntrySurface()
    {
        var type = _project.Project.ProjectTypeId.ToLowerInvariant();
        if (type.Contains("site", StringComparison.Ordinal)) return "sites";
        if (type.Contains("stack", StringComparison.Ordinal)) return "stacks";
        var path = (CurrentSourceTab()?.Path ?? string.Empty).Replace('\\', '/');
        // A Stacks project's manifest, roots and domain documents are authored
        // from the Stacks surface of the same Build project.
        if (path.StartsWith(".branches/", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(".roots/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/.branches/", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("stack.manifest.json", StringComparison.OrdinalIgnoreCase))
            return "stacks";
        var extension = Path.GetExtension(path).ToLowerInvariant();
        // Websites open their pages and stylesheets from the Sites surface.
        if (extension is ".html" or ".htm" or ".xhtml" or ".css" or ".scss" or ".less") return "sites";
        // Source and project descriptors are the Code surface. A project opened
        // from Build start without a recognised source keeps the Build start
        // entry so the context is not mislabelled as Code.
        if (extension is ".cs" or ".csproj" or ".cui" or ".py" or ".pyproj" or ".js" or ".mjs" or ".ts" or
            ".jsx" or ".tsx" or ".json" or ".xml" or ".xaml" or ".yaml" or ".yml" or ".toml" or ".md" or
            ".sh" or ".bash" or ".ps1" or ".java" or ".class" or ".c" or ".cc" or ".cpp" or ".h" or ".hpp" or
            ".go" or ".rs" or ".rb" or ".php" or ".swift" or ".kt" or ".kts" or ".sln" or ".slnx" or ".fs" or
            ".fsproj" or ".vb" or ".vbproj" or ".gd" or ".tscn" or ".sql") return "code";
        return "build-start";
    }

    private string DevContextFileRevision(SourceTab tab)
    {
        if (tab.Editor is { } editor) return "draft-r" + editor.DraftRevision.ToString(CultureInfo.InvariantCulture);
        if (tab.Manual is { } manual) return "draft-r" + manual.DraftRevision.ToString(CultureInfo.InvariantCulture);
        return "project-r" + _project.Reference.ProjectRevision.ToString(CultureInfo.InvariantCulture);
    }

    private string DevContextConfiguration()
    {
        var project = _project.Project;
        var configuration = project.BuildSystem + " build · " + project.Language;
        if (!string.IsNullOrWhiteSpace(project.Framework)) configuration += " · " + project.Framework;
        return configuration;
    }
}
