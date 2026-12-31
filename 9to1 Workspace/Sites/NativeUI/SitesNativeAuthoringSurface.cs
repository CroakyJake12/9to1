using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using HavenOS.Apps.Sites.Application;
using HavenOS.Apps.Sites.Domain;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Apps.Sites.NativeUI;

/// <summary>Thin native CUI owner of the actual original Sites page and staged Home review.
/// Root supplies its same authenticated composition; this surface creates no Home/Files store.</summary>
public sealed partial class SitesNativeAuthoringSurface : UserControl, IAsyncDisposable, IDisposable,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged
{
    private readonly SiteNativeAuthoringSession _session;
    private readonly AuthenticatedResourceActor _actor;
    private readonly ICuiSceneReadiness _readiness;
    private readonly CancellationTokenSource _stop;
    private readonly CancellationToken _hostLifetime;
    private CancellationTokenRegistration _hostRetirement;
    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly object _tasksGate = new();
    private readonly HashSet<Task> _tasks = [];
    private readonly List<Exception> _failures = [];
    private string _name = "", _path = "", _text = "", _maximumWidth = "", _html = "", _route = "";
    private SiteProject? Project { get; set; }
    private SitePage? SelectedPage { get; set; }
    private SitesComponentOutlineRow? _selected;
    private SiteComponent? Component => _selected?.Component;
    private readonly string _reviewSession = Guid.NewGuid().ToString("N");
    private SiteNativeAuthoringPage? _page;
    private SiteNativeAuthoringSession.PreparedEdit? _pending;
    private CuiSceneHost? _scene;
    private bool _busy;
    private bool _initialized;
    private bool _closing;
    private Task? _close;
    private string _status = "Opening Sites";
    private string? _responsiveEvidence, _responsiveBreakpoint;
    public new event PropertyChangedEventHandler? PropertyChanged;
    public CuiThemePreferenceContext? ThemePreference { get; init; }
    public bool RequiresFilesSetup { get; init; }
    public Func<string, CancellationToken, Task<HomePermissionRequestState>>? ReviewInHome { get; init; }
    public bool CanClose => !_busy && _pending is null && _textDrafts.Count == 0 && !NewBlockPending;

    public SitesNativeAuthoringSurface(SiteNativeAuthoringSession session, AuthenticatedResourceActor originalActor,
        ICuiSceneReadiness readiness, CancellationToken hostLifetime)
    {
        _session = session; _actor = originalActor; _readiness = readiness; _hostLifetime = hostLifetime;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(hostLifetime);
        SizeChanged += (_, args) =>
        {
            var narrow = args.NewSize.Width < 870;
            var space = Math.Max(240, Math.Floor(args.NewSize.Width) - (narrow ? 36 : 544));
            if (narrow == _narrow && _canvasSpace == space) return;
            PublishNativeChange(() => { _narrow = narrow; _canvasSpace = space; Changed(); });
        };
        BindOutlineDrag();
    }

    public Task InitializeAsync(CancellationToken token = default) => TrackAsync(async () =>
    {
        if (_initialized) throw new InvalidOperationException("The original Sites view is already mounted.");
        _initialized = true;
        _hostRetirement = _hostLifetime.Register(static state => _ = ((SitesNativeAuthoringSurface)state!).CloseAndDrainAsync(), this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        await RequireReadyAsync(linked.Token);
        var page = RequiresFilesSetup ? null : await _session.ReadAsync(_actor, linked.Token);
        _scene = new CuiSceneHost();
        var available = await _scene.ShowAsync(new("sites", "Sites", "Authoring", Load(), this, this, _readiness) { ThemePreference = this.ThemePreference }, linked.Token);
        if (available.State != CuiSceneAvailabilityState.Ready) throw new UnauthorizedAccessException(available.Message);
        if (page is not null) await _session.RevalidateAsync(page, _actor, linked.Token);
        await RequireReadyAsync(linked.Token);
        _page = page; _view++; RequireAlive(linked.Token); Content = _scene;
        _status = page is null ? "Open Files to check your workspace, then reopen Sites." :
            page.Projects.Count == 1 ? "1 project" : $"{page.Projects.Count} projects";
        Changed(); RequireAlive(linked.Token);
    });

    // Native host protocol only: the original privately issued page and source
    // still own all resource/revision checks; these methods confer no authority.
    public Task RevalidateOriginalOwnerAsync(CancellationToken token = default) => TrackAsync(async () =>
    {
        if (RequiresFilesSetup)
        {
            await RequireReadyAsync(token);
            CheckOriginalPublicationAlive();
            return;
        }
        var originalPage = _page ?? throw new InvalidOperationException("The original Sites page is unavailable.");
        await RequireReadyAsync(token);
        await _session.RevalidateAsync(originalPage, _actor, token);
        await RequireReadyAsync(token);
        if (!ReferenceEquals(originalPage, _page))
            throw new UnauthorizedAccessException("The original Sites observation changed before publication.");
        CheckOriginalPublicationAlive();
    });
    public void CheckOriginalPublicationAlive()
    {
        Dispatcher.UIThread.VerifyAccess(); RequireAlive(CancellationToken.None);
    }
    public void DemandExternalOriginalRetirementJoin() =>
        CloudflareOriginalExecutionGuard.DemandExternalJoin(this);

    private bool Available => !RequiresFilesSetup && Alive() && !_busy && _scene is not null;
    private bool Editing => Available && _pending is null && _page is not null;
    public bool? IsActionAvailable(string action) => action switch
    {
        "9to1.Sites.Drafts" or "9to1.Sites.OpenDraft" or "9to1.Sites.DiscardDraft" => Editing && !NewBlockPending && _textDrafts.Count > 0,
        "9to1.Sites.NewBlock" => Editing && SelectedPage is not null && !AddingBlock,
        "9to1.Sites.DiscardBlock" => Editing && NewBlockPending,
        "9to1.Sites.SelectProject" or "9to1.Sites.SelectPage" or "9to1.Sites.SelectComponent" => Editing,
        "9to1.Sites.MoveUp" => Editing && Position > 0,
        "9to1.Sites.MoveDown" => Editing && Position >= 0 && Position + 1 < SelectedPage!.RootComponentIds.Count,
        "9to1.Sites.Move" => Editing && Position >= 0 && _destination >= 0 && _destination != Position,
        "9to1.Sites.Route" => Editing && !NewBlockPending && DraftRoute is { } route && _route.Trim() != route.Pattern && _route.Trim().Length > 0,
        "9to1.Sites.ActualSize" => Editing && SelectedPage is not null,
        "9to1.Sites.Refresh" => Editing && !NewBlockPending,
        "9to1.Sites.CreateProject" => Editing && !NewBlockPending && !string.IsNullOrWhiteSpace(_name) && !string.IsNullOrWhiteSpace(_path),
        "9to1.Sites.CreatePage" => Editing && !NewBlockPending && Project is not null && !string.IsNullOrWhiteSpace(_name) && !string.IsNullOrWhiteSpace(_path),
        "9to1.Sites.AddHeading" or "9to1.Sites.AddText" => Editing && AddingBlock && !string.IsNullOrWhiteSpace(_text),
        "9to1.Sites.SaveText" => Editing && TryTextDraftKey(out var key) && _textDrafts.ContainsKey(key) && SavedTextForReview().Length == 0,
        "9to1.Sites.Preview" => Editing && Project is not null && SelectedPage is not null,
        "9to1.Sites.InspectDesktop" => Editing && Project is not null && SelectedPage is not null,
        "9to1.Sites.InspectTablet" => CanInspectBreakpoint("tablet"),
        "9to1.Sites.InspectMobile" => CanInspectBreakpoint("mobile"),
        "9to1.Sites.SetMaximumWidth" => CanEditResponsiveWidth && HasWidthPreview,
        "9to1.Sites.ResetMaximumWidth" => CanEditResponsiveWidth &&
            Component!.Layout.BreakpointOverrides.TryGetValue(_responsiveBreakpoint!, out var rule) &&
            rule.ChangedProperties.ContainsKey("max-width"),
        "9to1.Sites.Apply" => Available && PendingSelectionIsCurrent && _pending is { HasAuditRecovery: false } pending
            && (pending.Approval.IsAllowed || pending.Approval.State == HomePermissionRequestState.PendingApproval),
        "9to1.Sites.CancelReview" => Available && _pending is { HasAuditRecovery: false, ObservedResult: null },
        "9to1.Sites.RetryAudit" => Available && _pending is { HasAuditRecovery: true },
        _ => false
    };
    private bool CanInspectBreakpoint(string name) =>
        Editing && SelectedPage is not null && Project is { } project &&
        project.DesignSystem.Breakpoints.TryGetValue(name, out var width) && width > 0;

    private bool CanEditResponsiveWidth => Component is not null && _responsiveBreakpoint is { } named && CanInspectBreakpoint(named);

    public bool TryGetValue(string path, out object? value)
    {
        if (TryCanvasValue(path, out value)) return true;
        value = path switch
        {
            "RequiresFilesSetup" => RequiresFilesSetup,
            "WorkspaceReady" => !RequiresFilesSetup,
            "Selection" => RequiresFilesSetup ? "Workspace unavailable" : Project is { } project ? $"{project.Name} · {SelectedPage?.Name ?? "Select a page"} · saved revision {project.Revision}" : "Select a project",
            "SelectedComponent" => DescribeSelectedComponent(), "ComponentSource" => DescribeComponentSource(),
            "TextDraftStatus" => DescribeTextDraft(), "SavedTextForReview" => SavedTextForReview(),
            "OutlineStatus" => _outlineStatus,
            "PendingChange" => _pending is null ? "" : $"{_pendingTarget?.Description} · {_pending.Description}", "Status" => _status,
            "CanEdit" => Editing, "CanEditResponsiveWidth" => CanEditResponsiveWidth,
            "CanRefresh" => IsActionAvailable("9to1.Sites.Refresh"), "CanCreateProject" => IsActionAvailable("9to1.Sites.CreateProject"),
            "CanCreatePage" => IsActionAvailable("9to1.Sites.CreatePage"), "CanAdd" => IsActionAvailable("9to1.Sites.AddText"),
            "CanSaveText" => IsActionAvailable("9to1.Sites.SaveText"), "CanPreview" => IsActionAvailable("9to1.Sites.Preview"),
            "ResponsiveLayout" => _responsiveEvidence ?? "Select a component to inspect its saved layout at a named breakpoint. Nothing is edited or published.",
            "CanInspectDesktop" => IsActionAvailable("9to1.Sites.InspectDesktop"),
            "CanInspectTablet" => IsActionAvailable("9to1.Sites.InspectTablet"),
            "CanInspectMobile" => IsActionAvailable("9to1.Sites.InspectMobile"),
            "CanSetMaximumWidth" => IsActionAvailable("9to1.Sites.SetMaximumWidth"),
            "CanResetMaximumWidth" => IsActionAvailable("9to1.Sites.ResetMaximumWidth"),
            "CanApply" => IsActionAvailable("9to1.Sites.Apply"), "CanCancel" => IsActionAvailable("9to1.Sites.CancelReview"),
            "CanRetryAudit" => IsActionAvailable("9to1.Sites.RetryAudit"), _ => null
        };
        return path is "RequiresFilesSetup" or "WorkspaceReady" or "Selection" or "SelectedComponent" or "ComponentSource" or "TextDraftStatus" or "SavedTextForReview" or "OutlineStatus" or "PendingChange" or "Status" or "CanEdit" or "CanEditResponsiveWidth" or "CanRefresh" or "CanCreateProject" or "CanCreatePage"
            or "CanAdd" or "CanSaveText" or "CanPreview" or "CanApply" or "CanCancel" or "CanRetryAudit"
            or "ResponsiveLayout" or "CanInspectDesktop" or "CanInspectTablet" or "CanInspectMobile"
            or "CanSetMaximumWidth" or "CanResetMaximumWidth";
    }
    public ValueTask DispatchAsync(string action, object? parameter, CancellationToken token = default)
    {
        if (action is "9to1.Sites.NewBlock" or "9to1.Sites.DiscardBlock")
        {
            token.ThrowIfCancellationRequested();
            if (parameter is not null || IsActionAvailable(action) != true) return ValueTask.CompletedTask;
            PublishNativeChange(() =>
            {
                if (action == "9to1.Sites.DiscardBlock" && !_discardBlock) _discardBlock = true;
                else
                {
                    _discardBlock = false;
                    _selected = null;
                    _unavailableTextTarget = null;
                    _text = "";
                    _maximumWidth = "";
                    _responsiveEvidence = null;
                    _status = action == "9to1.Sites.DiscardBlock" ? "New text discarded." : "Enter your new block in Content.";
                }
                Changed();
            });
            return ValueTask.CompletedTask;
        }
        if (action == "9to1.Sites.ActualSize" && parameter is null)
        {
            token.ThrowIfCancellationRequested();
            if (Editing) PublishNativeChange(() => { _actualSize = !_actualSize; Changed(); });
            return ValueTask.CompletedTask;
        }
        if (action is "9to1.Sites.Drafts" or "9to1.Sites.OpenDraft" or "9to1.Sites.DiscardDraft")
        {
            token.ThrowIfCancellationRequested();
            if (IsActionAvailable(action) == true) PublishNativeChange(() => ManageDraft(action, parameter));
            return ValueTask.CompletedTask;
        }
        if (action is "9to1.Sites.SelectProject" or "9to1.Sites.SelectPage" or "9to1.Sites.SelectComponent")
        {
            token.ThrowIfCancellationRequested();
            if (Editing && parameter is string key)
                PublishNativeChange(() => SelectRow(action, key));
            return ValueTask.CompletedTask;
        }
        if (parameter is not null) throw new ArgumentException("Sites actions use the original native selection, not caller identity or paths.");
        return new(TrackAsync(() => InvokeAsync(action, token)));
    }
    private async Task InvokeAsync(string action, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess(); if (IsActionAvailable(action) != true) return;
        var originalPage = _page; var project = Project; var selectedPage = SelectedPage; var component = Component;
        var name = _name; var path = _path; var text = _text;
        if (action == "9to1.Sites.Route") path = _route;
        if (action is "9to1.Sites.MoveUp" or "9to1.Sites.MoveDown" or "9to1.Sites.Move")
            name = (action == "9to1.Sites.Move" ? _destination : Position + (action == "9to1.Sites.MoveUp" ? -1 : 1)).ToString();
        var responsiveBreakpoint = _responsiveBreakpoint;
        var retainResponsive = _responsiveEvidence is not null;
        var selection = CaptureSelection();
        var originalPending = _pending;
        var maximumWidth = _maximumWidth;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        await _operations.WaitAsync(linked.Token);
        List<Exception> terminal = [];
        try { await ExecuteOwnedAsync(); }
        catch (ArgumentException error) when (action == "9to1.Sites.SetMaximumWidth" && _pending is null && originalPending is null)
        {
            _status = error.Message;
        }
        catch (Exception error)
        {
            lock (_tasksGate) Add(_failures, error);
            _status = error.Message;
            IEnumerable<Exception> causes = error is AggregateException group ? group.Flatten().InnerExceptions : [error];
            if (causes.Any(cause => cause is UnauthorizedAccessException or ObjectDisposedException) || !Alive())
            { lock (_tasksGate) _closing = true; Add(terminal, error); }
            // Keep the SAME original failed edit available for its exact audit recovery.
            // Unknown effects never cause a replacement mutation.
        }
        finally
        {
            _busy = false;
            try { Changed(); } catch (Exception error) { Add(terminal, error); }
            try { _operations.Release(); } catch (Exception error) { Add(terminal, error); }
        }
        if (terminal.Count != 0) throw new AggregateException("Original Sites action and publication retained failures.", terminal);
        async Task ExecuteOwnedAsync()
        {
            if (IsActionAvailable(action) != true) return;
            _busy = true; Changed(); await RequireReadyAsync(linked.Token); Retained();
            if (action is "9to1.Sites.CancelReview")
            {
                _session.RetireReview(_pending!);
                _pending = null;
                _pendingTarget = null;
                if (!NewBlockPending) SyncComponentText();
                _status = "Change cancelled. Your draft is unchanged.";
                return;
            }
            if (action == "9to1.Sites.Preview")
            {
                var rendered = await _session.PreviewAsync(originalPage!, project!, selectedPage!, _actor, linked.Token);
                Retained();
                if (!rendered.Diagnostics.Any(item => item.IsError)) _html = rendered.Document;
                _status = rendered.Diagnostics.Any(item => item.IsError)
                    ? string.Join("; ", rendered.Diagnostics.Select(item => item.Message))
                    : "Saved page preview ready."; return;
            }
            if (action is "9to1.Sites.InspectDesktop" or "9to1.Sites.InspectTablet" or "9to1.Sites.InspectMobile")
            {
                var breakpoint = action == "9to1.Sites.InspectDesktop" ? null :
                    action == "9to1.Sites.InspectTablet" ? "tablet" : "mobile";
                if (component is null)
                {
                    await _session.RevalidateAsync(originalPage!, _actor, linked.Token);
                    Retained();
                    ClearResponsive();
                    _responsiveBreakpoint = breakpoint;
                    return;
                }
                var observed = await _session.InspectResponsiveAsync(originalPage!, project!, selectedPage!, component,
                    breakpoint, _actor, linked.Token);
                Retained();
                ShowResponsiveObservation(observed);
                return;
            }
            var operation = action switch { "9to1.Sites.CreateProject" => "create", "9to1.Sites.CreatePage" => "page",
                "9to1.Sites.MoveUp" or "9to1.Sites.MoveDown" or "9to1.Sites.Move" => "move",
                "9to1.Sites.Route" => "route",
                "9to1.Sites.AddHeading" => "heading", "9to1.Sites.AddText" => "text", "9to1.Sites.SaveText" => "save-text",
                "9to1.Sites.SetMaximumWidth" => "responsive-width", "9to1.Sites.ResetMaximumWidth" => "responsive-width-reset", _ => null };
            if (operation is not null)
            {
                var isResponsive = operation is "responsive-width" or "responsive-width-reset";
                if (isResponsive && (responsiveBreakpoint is null || responsiveBreakpoint != _responsiveBreakpoint))
                    throw new InvalidOperationException("Select the same responsive breakpoint before reviewing.");
                _pending = await _session.PrepareAsync(originalPage!, project, selectedPage, component, _actor,
                    operation, isResponsive ? responsiveBreakpoint! : name, path,
                    isResponsive ? maximumWidth : text, Alive, _reviewSession, linked.Token);
                _pendingTarget = selection;
                Retained(); _status = _pending.Approval.IsAllowed ? "Ready to apply this edit."
                    : _pending.Approval.State == HomePermissionRequestState.PendingApproval
                        ? ReviewInHome is null ? "Review this edit in Home, then choose Apply."
                            : "Choose Apply to review this change in Home."
                        : _pending.Approval.Message;
                return;
            }
            Guid? retain = project?.SiteId;
            SiteProject? receipt = null;
            if (action == "9to1.Sites.Apply")
            {
                if (originalPending!.Approval.State == HomePermissionRequestState.PendingApproval && ReviewInHome is { } review)
                {
                    var decision = await review(originalPending.Approval.RequestId, linked.Token);
                    Retained();
                    if (!ReferenceEquals(_pending, originalPending)) return;
                    if (decision != HomePermissionRequestState.Approved)
                    {
                        if (decision is HomePermissionRequestState.Denied or HomePermissionRequestState.Cancelled or HomePermissionRequestState.Blocked)
                        {
                            _session.RetireReview(originalPending);
                            _pending = null;
                            _pendingTarget = null;
                            _status = "Change declined. Your draft is unchanged.";
                        }
                        else _status = "The review has not finished. No change was applied.";
                        return;
                    }
                }
                // A decision is not execution authority. The original writer still
                // verifies the actor, revision and exact resource capability.
                var outcome = await _session.ApplyAsync(originalPending, linked.Token);
                // Settle the SAME completed receipt before any presentation-currentness check.
                // A late selection callback cannot keep an already executed edit available to replay.
                _status = outcome.Message;
                if (outcome.AwaitingHomeReview) return;
                if (outcome.AuditRecorded && ReferenceEquals(_pending, originalPending)) { _pending = null; _pendingTarget = null; }
                if (outcome.Result is { IsSuccess: true, Value: { } saved }) { retain = saved.SiteId; receipt = saved; }
            }
            if (action == "9to1.Sites.RetryAudit")
            {
                var result = await _session.RetryAuditAsync(originalPending!, linked.Token);
                if (result is { IsSuccess: true, Value: { } saved }) { retain = saved.SiteId; receipt = saved; }
                if (ReferenceEquals(_pending, originalPending)) { _pending = null; _pendingTarget = null; }
                _status = "Home audit recorded.";
            }
            var fresh = await _session.ReadAsync(_actor, linked.Token);
            await _session.RevalidateAsync(fresh, _actor, linked.Token); await RequireReadyAsync(linked.Token);
            // This is a read-only refresh after the receipt was settled. Preserve the latest
            // visible selection by resolving its IDs back to fresh privately issued originals.
            var latestSelection = CaptureSelection();
            if (!SameSelection(selection, latestSelection))
            {
                selection = latestSelection; retain = selection.Project?.SiteId;
                retainResponsive = _responsiveEvidence is not null; responsiveBreakpoint = _responsiveBreakpoint;
            }
            else if (receipt is not null && receipt.SiteId != project?.SiteId)
            {
                _name = _path = "";
                selection = selection with { Page = null, Component = null, OutlinePath = null };
            }
            else if (receipt is not null && project is not null && receipt.SiteId == project.SiteId)
            {
                // Resolve only IDs confirmed by the actual write receipt against the
                // freshly authorised page. Never promote a receipt into an editable row.
                var pageIds = project.Pages.Select(item => item.PageId).ToHashSet();
                var componentIds = project.Components.Select(item => item.ComponentId).ToHashSet();
                var addedPage = receipt.Pages.FirstOrDefault(item => !pageIds.Contains(item.PageId));
                var addedComponent = receipt.Components.FirstOrDefault(item => !componentIds.Contains(item.ComponentId));
                if (addedPage is not null)
                {
                    selection = selection with { Page = addedPage, Component = null, OutlinePath = null };
                    _name = _path = "";
                }
                else if (addedComponent is not null)
                    selection = selection with { Component = addedComponent, OutlinePath = null };
            }
            var unsavedBlock = receipt is null && NewBlockPending ? _text : null;
            RestoreSelection(fresh, selection, retain);
            if (unsavedBlock is not null && AddingBlock && SelectedPage?.PageId == selectedPage?.PageId)
                _text = unsavedBlock;
            _discardBlock = false;
            RequireAlive(linked.Token);
            if (retainResponsive && Project is { } current && SelectedPage is { } currentPage && Component is { } currentComponent)
            {
                if (responsiveBreakpoint is null || current.DesignSystem.Breakpoints.ContainsKey(responsiveBreakpoint))
                {
                    var observed = await _session.InspectResponsiveAsync(fresh, current, currentPage, currentComponent,
                        responsiveBreakpoint, _actor, linked.Token);
                    RequireAlive(linked.Token);
                    if (!ReferenceEquals(_page, fresh) || !ReferenceEquals(Project, current) || !ReferenceEquals(SelectedPage, currentPage)
                        || !ReferenceEquals(Component, currentComponent))
                        throw new InvalidOperationException("The selected Sites component changed before responsive inspection completed.");
                    ShowResponsiveObservation(observed);
                }
            }
            if (selection.Component is not null && Component is null)
                _status = "The previously selected component is no longer on this page. Select a component from the current outline.";
            else if (action == "9to1.Sites.Refresh") _status = $"{fresh.Projects.Count} projects · selected source retained";
        }
        void Retained()
        {
            RequireAlive(linked.Token);
            if (!ReferenceEquals(_page, originalPage) || !ReferenceEquals(Project, project)
                || !ReferenceEquals(SelectedPage, selectedPage) || !ReferenceEquals(Component, component))
                throw new InvalidOperationException("The original Sites selection changed before publication.");
        }
    }
    private void PublishNativeChange(Action change)
    {
        Dispatcher.UIThread.VerifyAccess();
        using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
        TaskCompletionSource original;
        lock (_tasksGate)
        {
            if (!Alive()) return;
            _tasks.RemoveWhere(task => task.IsCompletedSuccessfully);
            if (_tasks.Count >= 256) throw new InvalidOperationException("Drain original Sites publications before admitting more changes.");
            original = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _tasks.Add(original.Task);
        }
        try { CloudflareOriginalExecutionGuard.InvokeOriginal(this, () => { change(); return true; }); original.SetResult(); }
        catch (Exception error)
        {
            lock (_tasksGate) { Add(_failures, error); _closing = true; }
            original.SetException(error); throw;
        }
    }
    private void ClearRenderedPreview() { _html = ""; }
    private void ClearPreview() { ClearRenderedPreview(); ClearResponsive(); }
    private void ClearResponsive() { _responsiveEvidence = null; _responsiveBreakpoint = null; _maximumWidth = ""; }
    private void Changed()
    {
        CloudflareOriginalExecutionGuard.InvokeOriginal(this, () => { PropertyChanged?.Invoke(this, new(null)); return true; });
    }
    private bool Alive() { lock (_tasksGate) return !_closing && !_stop.IsCancellationRequested && !_hostLifetime.IsCancellationRequested; }
    private void RequireAlive(CancellationToken token) { token.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(!Alive(), this); }
    private async Task RequireReadyAsync(CancellationToken token)
    { RequireAlive(token); if ((await CloudflareOriginalExecutionGuard.InvokeOriginal(this, () => _readiness.CheckAsync(token))).State != CuiSceneAvailabilityState.Ready) throw new UnauthorizedAccessException("The original Home owner cannot admit this Sites view."); RequireAlive(token); }
    private Task TrackAsync(Func<Task> operation)
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_tasksGate)
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            _tasks.RemoveWhere(task => task.IsCompletedSuccessfully);
            if (_tasks.Count >= 256) throw new InvalidOperationException("Drain original Sites work before admitting more actions.");
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var actual = RunAsync(start.Task, operation); _tasks.Add(actual); start.SetResult(); return actual;
        }
        async Task RunAsync(Task start, Func<Task> original)
        {
            await start;
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            Task? actual = null;
            try { actual = CloudflareOriginalExecutionGuard.InvokeOriginal(this, original); await actual; }
            catch (Exception originalFailure)
            {
                Exception error = actual?.IsFaulted == true ? actual.Exception! : originalFailure;
                lock (_tasksGate) { Add(_failures, error); _closing = true; }
                throw error;
            }
        }
    }
    public Task CloseAndDrainAsync()
    {
        DemandExternalOriginalRetirementJoin();
        lock (_tasksGate)
        {
            if (_close is not null) return _close;
            _closing = true; var originals = _tasks.ToArray();
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _close = CloseAsync(start.Task, originals); start.SetResult(); return _close;
        }
    }
    private async Task CloseAsync(Task start, Task[] originals)
    {
        await start;
        using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
        List<Exception> failures = [];
        try { _stop.Cancel(); } catch (Exception error) { Add(failures, error); }
        foreach (var actual in originals)
            try { await actual; } catch (Exception error) { Add(failures, actual.IsFaulted ? actual.Exception! : error); }
        lock (_tasksGate) foreach (var error in _failures) Add(failures, error);
        async Task OnUi(Action action)
        {
            void Original() => CloudflareOriginalExecutionGuard.InvokeOriginal(this, () => { action(); return true; });
            if (Dispatcher.UIThread.CheckAccess()) Original(); else await Dispatcher.UIThread.InvokeAsync(Original);
        }
        try { await OnUi(() => { _page = null; Project = null; SelectedPage = null; _selected = null; _outline = []; ClearPreview(); Content = null; Changed(); }); }
        catch (Exception error) { Add(failures, error); }
        try { await OnUi(() => _scene?.Dispose()); } catch (Exception error) { Add(failures, error); }
        try { _hostRetirement.Dispose(); } catch (Exception error) { Add(failures, error); }
        try { _operations.Dispose(); } catch (Exception error) { Add(failures, error); }
        try { _stop.Dispose(); } catch (Exception error) { Add(failures, error); }
        if (failures.Count != 0) throw new AggregateException("Original Sites work and close retained failures.", failures);
    }
    private static void Add(List<Exception> rows, Exception error) { if (!rows.Any(item => ReferenceEquals(item, error))) rows.Add(error); }
    public void Dispose() => _ = CloseAndDrainAsync();
    public ValueTask DisposeAsync() => new(CloseAndDrainAsync());
    private static string Text(SiteComponent component) => component.Properties.TryGetValue("text", out var value)
        && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() ?? "" : "";
    private static CuiDocument Load()
    {
        const string name = "HavenOS.Sites.NativeUI.UI.SitesAuthoring.cui";
        using var stream = typeof(SitesNativeAuthoringSurface).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException("The owning Sites CUI source is missing.");
        using var reader = new StreamReader(stream); var parser = new CuiRichParser(); var document = parser.Parse(reader.ReadToEnd(), name);
        if (parser.Diagnostics.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException(string.Join(Environment.NewLine, parser.Diagnostics.Diagnostics));
        return document;
    }
}
