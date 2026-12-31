using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using NineToOne.Cui.AI;

namespace Haven.Desktop.Views.Pages.Development;

/// <summary>
/// BUI-11/BUI-12: hosts the single shared CUI floating AI bar scene
/// (<see cref="FloatingAiBarScene"/>) in this workbench. The session owns the
/// <see cref="FloatingAiBarState"/> (one conversation/composer/model across placements);
/// this page owns only its scene host and overlay placement. Floating is the initial
/// placement; Sidebar docks it at the right; Hidden removes the overlay without ending
/// the session or losing the composer draft. When no shared factory is composed the
/// page binds nothing and the existing autonomous mission panel remains the agent path.
/// </summary>
public sealed partial class DeveloperProjectWorkbenchPage
{
    private FloatingAiBarState? _aiBarState;
    private ChatComposerCuiView? _aiComposer;
    private DeveloperSharedAiBarBinding? _aiBarBridge;
    private CuiSceneHost? _aiBarHost;
    private CuiDocument? _aiBarDocument;
    private CuiMaterialBorder? _aiBarOverlay;
    private CuiContainerControl? _aiBarWrapper;
    private Task? _aiBarClose;
    private string _aiBarPlacement = "floating";

    internal bool HasSharedAiBar { get { lock (_gate) return _aiBarState is not null; } }

    internal void BindSharedAiBar(FloatingAiBarState state, IAppAiCoordinatorFactory factory, IAppAiContext context, DesktopCloudModels? cloud = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate)
        {
            _work.DemandAdmission();
            if (_active || _aiBarState is not null)
                throw new InvalidOperationException("Bind the shared AI bar once, before workbench activation.");
            _aiBarState = state;
            var team = new DeveloperWorkforceSession(state, factory, context, CaptureTeamTarget,
                ApplyTeamProposalAsync, RunTeamAsync, () => _aiBarBridge?.NotifyTeam(), cloud);
            _aiBarBridge = new DeveloperSharedAiBarBinding(state, team);
            _aiBarBridge.Attach();
            var controls = DeveloperBuildCuiControls.Create();
            _aiComposer = ChatComposerCuiView.CreateDeferred(new EditorAssistantComposer(state, team,
                () => (_generation, CurrentSourceTab()?.Id),
                () => _work.IsRetiring || _businessToken.IsCancellationRequested || !_active || !ReferenceEquals(state, _aiBarState),
                CheckEditorRequest, () => _inspectorDraft = null, _businessToken, "file"), "dev", _interfaceTheme);
            controls.BindAuthoredControl("ai-shared-composer", _ => _aiComposer);
            _aiBarBridge.PropertyChanged += RefreshAiBar;
            _aiBarHost = new CuiSceneHost(controls);
            var parser = new CuiRichParser();
            _aiBarDocument = parser.Parse(FloatingAiBarScene.ReadSource(), "FloatingAiBar.cui");
            if (parser.Diagnostics.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
                throw new InvalidDataException("The shared floating AI bar document is invalid: " + string.Join("; ",
                    parser.Diagnostics.Diagnostics.Where(item => item.Severity == CuiDiagnosticSeverity.Error)
                        .Select(item => item.Code + " " + item.Message)));
            _aiBarOverlay = new CuiMaterialBorder { Child = _aiBarHost, CornerRadius = new CornerRadius(12), ClipToBounds = true };
            AutomationProperties.SetAutomationId(_aiBarOverlay, "dev-shared-ai-bar-overlay");
            AutomationProperties.SetName(_aiBarOverlay, "Shared AI assistant");
            // Switch Content BEFORE adding the host to the wrapper: Avalonia
            // only sets a logical parent when it is null, so adding the host
            // to the wrapper while it is still this page's logical child and
            // then switching Content would clear its parent (removal from the
            // old parent) and leave the wrapper's child parentless — which
            // throws on logical attach when the page is published.
            _aiBarWrapper = new CuiContainerControl("Overlay");
            AutomationProperties.SetAutomationId(_aiBarWrapper, "dev-workbench-with-ai-bar");
            Content = _aiBarWrapper;
            _aiBarWrapper.AddChild(_host);
            _aiBarWrapper.AddChild(_aiBarOverlay);
            ApplyAiBarPlacementLocked();
        }
    }

    private DeveloperWorkforceSession.Target? CaptureTeamTarget()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_active || _work.IsRetiring || _pending || !IsEffectivelyVisible || !InspectorDraftIsCurrent()) return null;
        var current = CaptureSharedAiTarget();
        var tab = CurrentSourceTab();
        var editable = _manual && tab != null && _sourcePath == tab.Path && !HasLargeSectionDraft &&
            !HasUnadoptedRecoveryMerge() && !IsAutonomousMissionActive &&
            (HasCuiDesignerSource() || tab.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) &&
            CurrentEditorText().Length <= 32000;
        return new(tab?.Id, current.ProjectId.ToString(), current.MetadataScope().Revision,
            editable ? tab!.Path : null, editable ? CurrentEditorText() : null);
    }

    private Task RunTeamAsync(Func<CancellationToken, Task> body, CancellationToken caller)
    {
        var generation = _generation;
        return _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            using var linked = original.CreateOwnedLinkedScope(caller, _businessToken);
            original.DemandPublication();
            await original.AwaitAsync(InvokeOriginalSource(() => body(linked.Token)));
        });
    }

    private async Task<(bool Changed, string Message)> ApplyTeamProposalAsync(DeveloperWorkforceSession.Target expected,
        HavenOS.Apps.Dev.Autonomous.DeveloperWorkforcePlan.Proposal proposal, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        if (expected.TabId is not { } tab || expected.Text == null || CaptureTeamTarget() != expected ||
            _aiBarBridge?.Team.Active != true)
            return (false, "Reopen the original draft and review the proposed changes.");
        _inspectorDraft = null;
        return await CommitVerifiedDraftAsync(tab, proposal.Text,
            () => _active && !_work.IsRetiring && !_businessToken.IsCancellationRequested, token);
    }

    private bool CheckEditorRequest()
    {
        if (InspectorDraftIsCurrent()) return true;
        lock (_gate) _status = "The preview changed. Clear the old request and annotate the current preview.";
        _work.RunSynchronous(original => NotifyOriginal(original));
        return false;
    }

    private void RefreshAiBar(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (_work.IsRetiring || _aiBarBridge == null || !_active) return;
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate) ApplyAiBarPlacementLocked();
        _aiComposer?.RefreshSurface();
    }

    private void ApplyAiBarPlacementLocked()
    {
        if (_aiBarOverlay is null) return;
        var collapsed = _aiBarState?.Mode == FloatingAiBarMode.Collapsed;
        _host.Margin = _aiBarPlacement == "sidebar" && !collapsed && Bounds.Width > 820
            ? new Thickness(0, 0, 328, 0) : default;
        if (collapsed && _aiBarPlacement != "hidden")
        {
            _aiBarOverlay.IsVisible = true;
            _aiBarOverlay.HorizontalAlignment = HorizontalAlignment.Right;
            _aiBarOverlay.VerticalAlignment = VerticalAlignment.Bottom;
            _aiBarOverlay.Width = double.NaN; _aiBarOverlay.MinWidth = 0;
            _aiBarOverlay.MaxWidth = 170;
            _aiBarOverlay.Height = double.NaN; _aiBarOverlay.MaxHeight = 46;
            _aiBarOverlay.Margin = new Thickness(10, 10, 22, 38);
            return;
        }
        switch (_aiBarPlacement)
        {
            case "sidebar":
                _aiBarOverlay.IsVisible = true;
                _aiBarOverlay.HorizontalAlignment = HorizontalAlignment.Right;
                _aiBarOverlay.VerticalAlignment = VerticalAlignment.Stretch;
                _aiBarOverlay.Width = 315;
                _aiBarOverlay.MinWidth = 0;
                _aiBarOverlay.MaxWidth = double.PositiveInfinity;
                _aiBarOverlay.Height = double.NaN;
                _aiBarOverlay.MaxHeight = double.PositiveInfinity;
                _aiBarOverlay.Margin = new Thickness(0, 60, 8, 36);
                break;
            case "hidden":
                _aiBarOverlay.IsVisible = false;
                break;
            default: // floating (initial default, BUI-12)
                _aiBarOverlay.IsVisible = true;
                _aiBarOverlay.HorizontalAlignment = HorizontalAlignment.Stretch;
                _aiBarOverlay.VerticalAlignment = VerticalAlignment.Bottom;
                _aiBarOverlay.Width = double.NaN;
                _aiBarOverlay.MinWidth = 0;
                _aiBarOverlay.MaxWidth = 640;
                _aiBarOverlay.Height = double.NaN;
                _aiBarOverlay.MaxHeight = _aiBarBridge?.Team.Active == true ? 642 : 460;
                _aiBarOverlay.Margin = new Thickness(16, 14, 16, 44);
                break;
        }
    }

    private ValueTask DispatchAiBarPlacementAsync(string command, CancellationToken token)
    {
        var placement = command switch
        {
            "dev.ai-bar.floating" => "floating",
            "dev.ai-bar.sidebar" => "sidebar",
            "dev.ai-bar.hidden" => "hidden",
            _ => throw new InvalidOperationException("Unknown shared AI bar placement action.")
        };
        long generation; lock (_gate) generation = _generation;
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            original.DemandPublication();
            token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_aiBarState is null) throw new InvalidOperationException("The shared AI bar is not composed in this host.");
                _aiBarPlacement = placement;
                ApplyAiBarPlacementLocked();
            }
            NotifyOriginal(original);
        });
        return ValueTask.CompletedTask;
    }

    private bool TryGetSharedAiBarValue(string path, out object? value)
    {
        lock (_gate)
        {
            value = path switch
            {
                "AiBarAvailable" => _aiBarState is not null,
                "AiBarFloatingSelected" => _aiBarPlacement == "floating",
                "AiBarSidebarSelected" => _aiBarPlacement == "sidebar",
                "AiBarHiddenSelected" => _aiBarPlacement == "hidden",
                _ => null
            };
        }
        return value is not null;
    }

    /// <summary>Fresh BUI-13 context snapshot for the shared bar: exact project, open
    /// file, selected CUI element and current diagnostics. No secrets, no other apps.</summary>
    internal AppAiContextSnapshot CaptureSharedAiContext()
    {
        lock (_gate)
        {
            var file = CurrentSourceTab()?.Path;
            var inspection = CurrentCuiPropertyInspection();
            var selection = inspection is null ? null
                : new AppAiSelection("cui-element", inspection.AuthoredId,
                    JsonSerializer.SerializeToElement(new { element = inspection.AuthoredId, file = inspection.RelativePath }));
            var diagnostics = CurrentBuildProblems()?.Report.Diagnostics.Count ?? 0;
            var summary = _project.Project.Name + (file is null ? "" : " · " + file)
                + (inspection is null ? "" : " · " + inspection.AuthoredId);
            return new AppAiContextSnapshot(
                AppId: "dev",
                SurfaceId: "build-workbench",
                DocumentId: file,
                Summary: summary,
                Selection: selection,
                SemanticState: new Dictionary<string, JsonElement>
                {
                    ["project"] = JsonSerializer.SerializeToElement(_project.Project.Name),
                    ["file"] = JsonSerializer.SerializeToElement(file),
                    ["diagnostics"] = JsonSerializer.SerializeToElement(diagnostics),
                    ["unsaved"] = JsonSerializer.SerializeToElement(_editor is { IsDirty: true } ||
                        (_manual && !StringComparer.Ordinal.Equals(_manualDraftText, _manualDraftBaseline)))
                },
                Sensitivity: AppAiDataSensitivity.UserContent,
                CapturedAt: DateTimeOffset.UtcNow);
        }
    }

    /// <summary>Typed current Build target for the shared AI bar: exact project/root identity and
    /// revision, captured by the trusted host (never model arguments). Used by
    /// <see cref="Haven.Application.DeveloperAppAiContext"/>.</summary>
    internal DeveloperAiTarget CaptureSharedAiTarget()
    {
        lock (_gate)
        {
            if (!_active || _work.IsRetiring || _businessToken.IsCancellationRequested)
                throw new InvalidOperationException("The Build project closed.");
            var reference = _project.Reference;
            var file = CurrentSourceTab()?.Path;
            return new DeveloperAiTarget(
                WorkspaceId: reference.WorkspaceId,
                WorkspaceRevision: reference.WorkspaceRevision,
                ProjectId: reference.ProjectId,
                ProjectRevision: reference.ProjectRevision,
                RootId: reference.RootId,
                RepositoryBindingId: reference.RepositoryBindingId,
                CurrentSourcePath: file,
                CurrentSourceRevision: file is null ? null : CurrentDraftRevision().ToString(
                    System.Globalization.CultureInfo.InvariantCulture) + "-" + AnnotationHash(CurrentEditorText()),
                HostAllowsWrites: false) { ProjectName = _project.Project.Name };
        }
    }

    internal JsonElement SharedAiInspectJson()
    {
        lock (_gate)
        {
            var problems = CurrentBuildProblems()?.Report.Diagnostics.Select(diagnostic => new Dictionary<string, object?>
            {
                ["file"] = diagnostic.RelativePath,
                ["line"] = (long)diagnostic.Range.Start.Line + 1,
                ["column"] = (long)diagnostic.Range.Start.Character + 1,
                ["severity"] = diagnostic.Severity.ToString(),
                ["code"] = diagnostic.Code,
                ["message"] = diagnostic.Message
            }).ToArray() ?? [];
            return JsonSerializer.SerializeToElement(new Dictionary<string, object?>
            {
                ["project"] = _project.Project.Name,
                ["file"] = CurrentSourceTab()?.Path,
                ["selectedElement"] = CurrentCuiPropertyInspection()?.AuthoredId,
                ["problems"] = problems
            });
        }
    }

    internal async Task<AppAiActionResult> ExecuteSharedAiOpenFileAsync(string path, CancellationToken token)
    {
        string validated;
        try { validated = BuildBrowseAppContentAddress.ValidateDocumentPath(path); }
        catch (FormatException error) { return AppAiActionResult.Rejected(error.Message, "invalid-path"); }
        var result = await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            token.ThrowIfCancellationRequested();
            if (!TrySetValue("SourcePath", validated))
                return AppAiActionResult.Rejected("The source path could not be prepared.", "source-path-unavailable", canRetry: true);
            await DispatchAsync("dev.open-source", null, token).ConfigureAwait(false);
            return AppAiActionResult.Success("Opened " + validated + " in Build.");
        }).ConfigureAwait(false);
        return result;
    }

    internal async Task<AppAiActionResult> ExecuteSharedAiRefreshPreviewAsync(CancellationToken token)
    {
        var available = await Dispatcher.UIThread.InvokeAsync(() => IsActionAvailable("dev.preview-cui-draft") == true).GetTask().ConfigureAwait(false);
        if (!available)
            return AppAiActionResult.Rejected("No renderable CUI draft is open. Open a supported .cui source first.", "preview-unavailable");
        await Dispatcher.UIThread.InvokeAsync(() => DispatchAsync("dev.preview-cui-draft", null, token).AsTask()).ConfigureAwait(false);
        return AppAiActionResult.Success("CUI draft preview refreshed from the current draft.");
    }

    private async Task ShowSharedAiBarAsync(DesktopOriginalWorkLifetime.Original original, long generation, CancellationToken token)
    {
        if (_aiBarHost is null || _aiBarBridge is null || _aiBarDocument is null) return;
        // Deliberately NOT enrolled in the page lifetime's retained-fault custody:
        // the shared bar is an optional surface, so a show fault hides it honestly
        // instead of failing the whole project open. The show task is still awaited
        // to settlement here, and the host is closed in Detach like the main host.
        try
        {
            Task? show = null;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                original.DemandPublication();
                show = InvokeOriginalSource(() => _aiBarHost!.ShowAsync(new("dev.shared-ai-bar", "Build assistant", "Dev",
                    _aiBarDocument, _aiBarBridge, _aiBarBridge, _readiness) { ThemePreference = _interfaceTheme, IsPublicationCurrent = () => IsCurrent(generation) }, token));
            }).GetTask().ConfigureAwait(false);
            if (show is not null) await show.ConfigureAwait(false);
            if (_aiComposer is { } composer)
            {
                var initialize = await Dispatcher.UIThread.InvokeAsync<Task>(() =>
                    InvokeOriginalSource(() => composer.InitializeAsync(token))).GetTask().ConfigureAwait(false);
                await initialize.ConfigureAwait(false);
            }
            if (!IsCurrent(generation)) return;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                lock (_gate) { if (_aiBarOverlay is not null) _aiBarOverlay.IsVisible = false; }
            }).GetTask().ConfigureAwait(false);
        }
    }
}
