#if !ANDROID
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Application.Automations;
using Haven.Core;
using Haven.Desktop.Services;
using HavenOS.Home.Core;

namespace Haven.Desktop.Views.Pages.Automations;

/// <summary>Read presentation over the configured protected producer. This view
/// owns its finite observations; Home, the store and schedulers remain borrowed.</summary>
internal sealed partial class OriginalAutomationLibraryBindings : ICuiWritableBindingContext,
    ICuiActionDispatcher, ICuiActionAvailability, ICuiRepeatItemBindingContext,
    INotifyPropertyChanged, IDesktopOriginalRetirementParticipant, IDesktopOriginalRetirementJoinGuard
{
    internal sealed record LibraryRow(string Key, string Name, string Status, string Schedule, object Target);
    private sealed record RowTarget(OriginalAutomationLibraryBindings Owner, long Epoch,
        ICanonicalAutomationLibraryOriginalObservation Observation, AutomationOwnerRead<AutomationDefinition> Row);
    private readonly ICanonicalAutomationLibraryOriginalReadSource? _source;
    private readonly HomeLocalProfileIdentity? _profiles;
    private readonly AuthenticatedResourceActor? _expectedActor;
    private readonly DesktopOriginalWorkLifetime _work;
    private readonly object _gate = new();
    private readonly List<Command> _commands = [];
    private readonly HashSet<object> _issued = new(ReferenceEqualityComparer.Instance);
    private IReadOnlyList<LibraryRow> _rows = [];
    private ICanonicalAutomationLibraryOriginalContinuation? _next;
    private string _search = "", _status, _selectedName = "Select a saved automation", _instruction = "",
        _selectedSchedule = "", _selectedState = "", _review = "", _setupDetail = "";
    private long _epoch;
    private bool _busy, _includeArchived, _retiring;
    private int _pageNumber;
    internal Task? OriginalInitialization { get; private set; }
    internal Task? OriginalCommand { get; private set; }
    internal Task? OriginalClose => _work.OriginalClose;
    internal ICanonicalAutomationLibraryOriginalReadSource? OriginalSource => _source;
    internal HomeLocalProfileIdentity? OriginalProfiles => _profiles;
    internal App.ToolLibrarySource? Library { get; init; }
    private bool CanLinkLibrary => Library != null && _currentPage is
        { State: CanonicalAutomationLibraryReadState.SetupRequired, OriginalStoreIdentity: not null,
          NeedsLocalConnection: true,
          Actor: { AccountId: null, OrganisationId: null } } && _currentPage.Actor == _expectedActor;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal OriginalAutomationLibraryBindings(ICanonicalAutomationLibraryOriginalReadSource? actualSource,
        HomeLocalProfileIdentity? actualProfiles, ICanonicalAutomationDefinitionOriginalProcessSource? actualWriter = null,
        AuthenticatedResourceActor? expectedActor = null)
    {
        if ((actualSource is null) != (actualProfiles is null))
            throw new ArgumentException("Retain the configured library source and its actual Home profile together.");
        _source = actualSource; _profiles = actualProfiles; _writer = actualWriter;
        if (expectedActor is not null && actualProfiles is null)
            throw new ArgumentException("A Browse actor requires the actual Home profile source.");
        _expectedActor = expectedActor;
        if (actualWriter is not null && actualSource is null) throw new ArgumentException("The actual writer requires its configured saved library.");
        _status = actualSource is null ? "Open Automations from Home to view your saved library."
            : "Your saved automations will appear here.";
        _work = new(RetireGraphPublicationAndLibraryAsync, JoinGraphPublicationAndLibraryAsync);
    }
    internal bool CanPrepareOriginalBrowseClose => !_retiring && !_busy && !HasUnsubmittedEdits
        && (_creationSubmitted || _newAutomationName.Length == 0);
    private async Task<AuthenticatedResourceActor?> ReadActorAsync(Command command, CancellationToken token)
    {
        // Keep the raw scoped Home observation in the existing Command ledger.
        var actor = await command.Read(() => _profiles!.GetCurrentAsync(command.Run, command.Retain, token).AsTask());
        if (_expectedActor is not null && actor != _expectedActor)
            throw new UnauthorizedAccessException("The actual Automations tab Home actor changed.");
        return actor;
    }
    internal Task InitializeAsync() => OriginalInitialization ??= _source is null ? Task.CompletedTask : Start("refresh", null);

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Search" => _search, "Status" => _status, "Rows" => _rows,
            "HasRows" => _rows.Count != 0, "Empty" => !_busy && _rows.Count == 0,
            "Busy" => _busy, "CanRead" => _source is not null && !_retiring,
            "CanRefresh" => IsActionAvailable("refresh") == true,
            "CanOlder" => IsActionAvailable("older") == true,
            "ArchiveLabel" => _includeArchived ? "Hide archived" : "Show archived",
            "PageLabel" => _pageNumber == 0 ? "Saved library" : "Saved library · page " + _pageNumber,
            "SelectedName" => _selectedName, "Instruction" => _hasStoredGraph ? "Saved graph snapshot. Inspect its nodes and connections below." : _instruction,
            "SelectedSchedule" => _selectedSchedule, "SelectedState" => _selectedState,
            "Review" => _review, "CanRecover" => IsActionAvailable("recover") == true,
            "CanDisable" => IsActionAvailable("disable") == true,
            "CanArchive" => IsActionAvailable("archive") == true,
            "CanRestore" => IsActionAvailable("restore") == true, "ChangeStatus" => _changeStatus,
            "CanLinkLibrary" => CanLinkLibrary,
            "IsSetupRequired" => _currentPage is { State: CanonicalAutomationLibraryReadState.SetupRequired },
            "IsLibraryAvailable" => _currentPage is { State: CanonicalAutomationLibraryReadState.Available },
            "SetupDetail" => string.IsNullOrWhiteSpace(_setupDetail)
                ? "Connect your local automation store in Home before viewing or creating automations. No saved settings have changed."
                : _setupDetail,
            "EditName" => _editName, "EditInstruction" => _editInstruction,
            "EditScheduleValue" => _editScheduleValue, "EditDay" => _editDay,
            "EditScheduleHint" => _editScheduleHint, "EditScheduleKind" => _editScheduleKind,
            "HasEditSelection" => _selectedTarget is not null && _writer?.SupportsOriginalDisabledEdit == true,
            "CanEditName" => CanEditDraft, "CanEditContent" => CanEditDraft && !_editGraph,
            "HasEditDay" => _selectedTarget?.Row.Value.ScheduleKind == AutomationScheduleKind.Weekly,
            "CanSaveEdits" => IsActionAvailable("save-edits") == true,
            "CanDiscardEdits" => IsActionAvailable("discard-edits") == true, _ => CreationValue(path) ?? GraphValue(path) ?? GraphEditingValue(path) ?? GraphTestValue(path) ?? RunsValue(path)
        };
        return value is not null;
    }
    public bool TrySetValue(string path, object? value)
    {
        if (_retiring || _busy || value is not string text) return false;
        if (path == "NewAutomationName") return SetCreationValue(path, text);
        if (path == "GraphNodeSearch") return SetGraphValue(path, text);
        if (path is "GraphEditorSearch" or "GraphEditorValue") return SetGraphEditingValue(path, text);
        if (path != "Search") return SetEditValue(path, text);
        if (HasUnsubmittedEdits || text.Length > 256) return false;
        if (_search == text) return true;
        _work.RunSynchronous(original => CloudflareOriginalExecutionGuard.InvokeOriginal(this, () =>
        {
            _search = text; _epoch++; _issued.Clear(); _rows = []; _next = null; _pageNumber = 0;
            _currentPage = null; _creationRows = []; ClearSelection(); Changed(); return true;
        }));
        return true;
    }
    public bool? IsActionAvailable(string command) => !_retiring && !_busy && _source is not null && (command switch
    {
        "connect-library" => CanLinkLibrary && !HasUnsubmittedEdits,
        "refresh" or "archives" => !HasUnsubmittedEdits,
        "older" => !HasUnsubmittedEdits && _next is not null,
        "select" => !HasUnsubmittedEdits && _rows.Count != 0,
        "recover" or "disable" => !HasUnsubmittedEdits && _writer is not null && IsCurrentSelection,
        "recover-graph-publication" => CanRecoverGraphPublication,
        "archive" => !HasUnsubmittedEdits && _writer?.SupportsOriginalArchiveRestore == true && IsCurrentSelection &&
            _selectedTarget!.Row.RetainedProtectedDescriptors.ContainsKey("archived_at") && _selectedTarget!.Row is { RequiresRecovery: false, Value: { IsEnabled: false, ArchivedAt: null } },
        "restore" => !HasUnsubmittedEdits && _writer?.SupportsOriginalArchiveRestore == true && IsCurrentSelection &&
            _selectedTarget!.Row.RetainedProtectedDescriptors.ContainsKey("archived_at") && _selectedTarget!.Row is { RequiresRecovery: false, Value: { IsEnabled: false, ArchivedAt: not null } },
        "save-edits" => CanEditDraft && EditValuesChanged,
        "discard-edits" => !_editSubmitted && EditValuesChanged,
        _ => CreationActionAvailable(command) || GraphActionAvailable(command) || GraphEditingActionAvailable(command) || GraphTestActionAvailable(command) || RunsActionAvailable(command)
    });
    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (command == "test-graph-draft") return new(StartGraphTest(parameter, cancellationToken));
        if (command is "save-graph-draft" or "activate-graph-draft") return new(StartGraphPublication(command, parameter));
        if (command == "recover-graph-publication") return new(StartGraphPublicationRecovery(command, parameter));
        if (command is "open-graph-editor" or "add-graph-node" or "select-edit-node" or "select-graph-port" or
            "remove-graph-node" or "apply-graph-value" or "connect-graph-ports" or "disconnect-graph-link" or
            "undo-graph-edit" or "redo-graph-edit" or "draft-graph-back" or "draft-graph-next" or "discard-graph-edits")
            return new(StartGraphEditing(command, parameter));
        if (command is "refresh-runs" or "older-runs") return new(StartRuns(command, parameter));
        if (command is "create-draft" or "recover-creation" or "refresh-creations" or "discard-new")
            return new(StartCreationAction(command, parameter));
        if (command is "graph-node" or "graph-back" or "graph-next" or "graph-links-back" or "graph-links-next" or "graph-diagnostics-back" or "graph-diagnostics-next")
        { RunGraphAction(command, parameter); return ValueTask.CompletedTask; }
        if (command == "discard-edits")
        {
            if (parameter is not null || IsActionAvailable(command) != true)
                throw new InvalidOperationException("There are no editable changes to discard.");
            _work.RunSynchronous(original => CloudflareOriginalExecutionGuard.InvokeOriginal(this, () =>
            {
                LoadEditDraft(DemandRow(_selectedTarget).Row.Value);
                _changeStatus = "Your unsaved edits were discarded. Saved settings were kept."; Changed(); return true;
            }));
            return ValueTask.CompletedTask;
        }
        return new(command is "recover" or "disable" or "save-edits" or "archive" or "restore" ? StartChange(command, parameter) : Start(command, parameter));
    }
    private Task Start(string action, object? parameter)
    {
        RowTarget? target = null;
        if (IsActionAvailable(action) != true) throw new InvalidOperationException("This saved-library action is unavailable.");
        if (action == "select") target = DemandRow(parameter);
        else if (parameter is not null) throw new ArgumentException("This library action does not accept a saved row.");
        var search = _search; var archived = action == "archives" ? !_includeArchived : _includeArchived;
        var cursor = action == "older" ? _next : null; var epoch = _epoch;
        var command = new Command(this);
        lock (_gate)
        {
            _commands.RemoveAll(actual => actual.Driver?.IsCompletedSuccessfully == true && actual.IsIndependentlyJoined);
            if (_commands.Count >= 128)
                throw new InvalidOperationException("The saved-library observations require inspection before more work.");
            _commands.Add(command);
        }
        _busy = true;
        try
        {
            return _work.RunAsync(async original =>
            {
                command.Bind(original);
                try
                {
                    if (!_work.IsRetiring) Changed();
                    var actor = await ReadActorAsync(command, CancellationToken.None) ?? throw new UnauthorizedAccessException("Your current Home profile is unavailable.");
                    if (target is not null)
                    {
                        command.Run(() => DemandActualRow(target, actor));
                        await command.Read(() => _source!.RevalidateOriginalObservationWithinSourceAsync(
                            target.Observation, actor, command.Run, command.Retain, CancellationToken.None));
                        var current = await ReadActorAsync(command, CancellationToken.None);
                        if (current != actor) throw new UnauthorizedAccessException("Your Home profile changed while opening this saved automation.");
                        Haven.Application.NodeGraph.GraphDocument? canonical = null;
                        ICanonicalAutomationOriginalGraphPublicationRecovery? graphRecovery = null;
                        var graphRecoveryStatus = "";
                        if (CanonicalAutomationGraphReferenceCodec.IsReference(target.Row.Value.Instruction) && _creationSource is { } creationSource)
                        {
                            try
                            {
                                canonical = await command.Read(() => creationSource.ReadOriginalCanonicalGraphWithinSourceAsync(target.Observation,
                                    target.Row, command.Run, command.Retain, CancellationToken.None));
                            }
                            catch (Exception cause) when (cause is InvalidDataException or UnauthorizedAccessException)
                            {
                                if (_writer is ICanonicalAutomationOriginalGraphPublicationRecoverySource recoverySource)
                                {
                                    try
                                    {
                                        graphRecovery = await command.Read(() => recoverySource.ReadOriginalGraphPublicationRecoveryWithinSourceAsync(
                                            target.Observation, target.Row, command.Run, command.Retain, CancellationToken.None));
                                    }
                                    catch (Exception recoveryCause) when (recoveryCause is InvalidDataException or UnauthorizedAccessException)
                                    { graphRecoveryStatus = "The Home graph and Automation row need recovery inspection: " + recoveryCause.Message; }
                                }
                                if (graphRecovery is null && graphRecoveryStatus.Length == 0)
                                    graphRecoveryStatus = "The current canonical Home graph could not be paired with this saved definition: " + cause.Message;
                            }
                        }
                        await command.Join();
                        if (!_work.IsRetiring && epoch == _epoch)
                        {
                            command.Run(() => DemandActualRow(target, actor));
                            var saved = target.Row.Value;
                            _selectedTarget = target; _selectedName = saved.Name; _instruction = saved.Instruction;
                            _graphPublicationRecovery = graphRecovery; _graphPublicationRecoveryRow = graphRecovery is null ? null : target;
                            _graphPublicationRecoveryStatus = graphRecovery is null ? graphRecoveryStatus :
                                $"An audited Home {graphRecovery.Kind} publication is ready for a fresh Automation binding review.";
                            ClearRunHistory();
                            _selectedSchedule = saved.ScheduleKind + " · " + saved.ScheduleJson;
                            _selectedState = DescribeState(saved); _changeStatus = ""; LoadEditDraft(saved); LoadGraphInspection(target);
                            if (canonical is not null) LoadCanonicalGraphInspection(target, canonical);
                            else if (graphRecovery is not null) LoadCanonicalGraphRecoveryInspection(target, graphRecovery);
                            else if (graphRecoveryStatus.Length != 0) _graphStatus = graphRecoveryStatus;
                            _review = target.Row.RequiresRecovery
                                ? "Recover legacy settings with Home review before saving edits. Each edit is checked against the current protected saved row."
                                : "Saving edits requires its own Home review and keeps this automation disabled.";
                            _status = "Saved automation opened.";
                        }
                    }
                    else
                    {
                        if (action == "connect-library")
                        {
                            var refusal = await LinkLibraryAsync(command, actor);
                            if (refusal != null)
                            {
                                _setupDetail = refusal;
                                return;
                            }
                        }
                        var page = await command.Read(() => _source!.ReadOriginalLibraryWithinSourceAsync(actor,
                            new(IncludeArchived: archived, Search: search, Limit: 32), command.Run, command.Retain,
                            CancellationToken.None, cursor));
                        command.Run(() =>
                        {
                            if (!_source!.IsIssuedOriginalObservation(page) || page.Actor != actor ||
                                page.NextContinuation is { } next && !_source.IsIssuedOriginalContinuation(next))
                                throw new UnauthorizedAccessException("The configured saved library did not issue this page.");
                        });
                        var current = await ReadActorAsync(command, CancellationToken.None);
                        if (current != actor) throw new UnauthorizedAccessException("Your Home profile changed while reading the saved library.");
                        await command.Join();
                        if (!_work.IsRetiring && epoch == _epoch && search == _search)
                        {
                            _epoch++; _issued.Clear(); _currentPage = page; _creationRows = []; _includeArchived = archived; _next = page.NextContinuation;
                            _pageNumber = action == "older" ? _pageNumber + 1 : 1;
                            _rows = Array.AsReadOnly(page.Definitions.Select((row, index) =>
                            {
                                var selected = new RowTarget(this, _epoch, page, row); _issued.Add(selected);
                                return new LibraryRow("saved-" + _epoch + "-" + index, row.Value.Name,
                                    DescribeState(row.Value) + (row.RequiresRecovery ? " · review needed" : ""),
                                    row.Value.ScheduleKind.ToString(), selected);
                            }).ToArray());
                            ClearSelection();
                            _setupDetail = page.State == CanonicalAutomationLibraryReadState.SetupRequired
                                ? page.NeedsLocalConnection ? "Connect the 9to1 library on this device to this profile to view and edit your automations." : FormatSetupDetail(page.Detail)
                                : "";
                            _status = page.State == CanonicalAutomationLibraryReadState.SetupRequired
                                ? "Setup required before viewing saved automations."
                                : _rows.Count == 0 ? "No saved automations match this search."
                                : _rows.Count + " saved automation" + (_rows.Count == 1 ? "" : "s") + ". Select one to view its settings.";
                        }
                    }
                }
                catch (Exception cause)
                {
                    original.Retain(cause);
                    if (!_work.IsRetiring) _status = "The saved library could not be read. Refresh to check the current list.";
                    throw;
                }
                finally
                {
                    try { await command.Join(); } finally
                    { _busy = false; if (!_work.IsRetiring) Changed(); }
                }
            }, actual => { command.Driver = actual; OriginalCommand = actual; });
        }
        catch
        {
            if (command.Driver is null) { lock (_gate) _commands.Remove(command); _busy = false; }
            throw;
        }
    }
    private RowTarget DemandRow(object? value) => value is RowTarget target &&
        ReferenceEquals(target.Owner, this) && target.Epoch == _epoch && _issued.Contains(target)
        ? target : throw new InvalidOperationException("Refresh the saved library before using this older row.");
    private void DemandActualRow(RowTarget target, AuthenticatedResourceActor actor)
    {
        if (!ReferenceEquals(DemandRow(target), target) || !_source!.IsIssuedOriginalObservation(target.Observation) ||
            target.Observation.Actor != actor || !target.Observation.Definitions.Any(row => ReferenceEquals(row, target.Row)))
            throw new UnauthorizedAccessException("The actual source-issued saved row/current profile is required.");
    }
    private static string DescribeState(AutomationDefinition definition) => definition.ArchivedAt is not null
        ? "Archived" : definition.IsEnabled ? "Enabled in saved settings" : "Disabled in saved settings";
    private static string FormatSetupDetail(string? detail) =>
        detail?.Contains("automation table", StringComparison.OrdinalIgnoreCase) == true
            ? "The automation tables are missing. Reopen 9to1 to finish database setup."
            : "The local database is unavailable. Reopen 9to1 and check again. Your saved work is unchanged.";

    private async Task<string?> LinkLibraryAsync(Command command, AuthenticatedResourceActor actor)
    {
        const string stale = "This library or profile changed. Refresh before connecting.";
        var page = _currentPage;
        if (!CanLinkLibrary || Library is not { } library || page?.OriginalStoreIdentity is not { } identity ||
            page.Actor != actor || !_source!.IsIssuedOriginalObservation(page) ||
            !ReferenceEquals(_profiles, library.Home.Profiles) ||
            !library.Session.IsOriginalSource(library.Store, library.Evidence, library.Home.Profiles, library.Home.Ownership))
            return stale;
        var imports = library.Session;
        var id = identity.StoreId;
        // The UI gesture names one existing library. The original Home owner
        // still issues and audits the exact non-transferable ownership request.
        var evidence = await command.Read(() => library.Evidence.ReadWithinOriginalSourceAsync(id.ToString("D"),
            command.Run, command.Retain, CancellationToken.None).AsTask());
        if (evidence is not { ResourceKind: "canonical.sqlite", NewlyCreated: false, AccessibleToCurrentOsPrincipal: true } ||
            evidence.StoreId != id.ToString("D") || _retiring) return stale;
        bool Current(HomeOriginalLocalStoreImportSession.Snapshot value) =>
            !_retiring && ReferenceEquals(page, _currentPage) && imports.IsIssuedOriginalSnapshot(value) && value.StoreId == id;
        var link = await command.Read(() => imports.InspectWithinOriginalSourceAsync(command.Run, command.Retain, CancellationToken.None));
        if (!Current(link)) return stale;
        if (link.CanRequest)
            link = await command.Read(() => imports.RequestImportWithinOriginalSourceAsync(command.Run, command.Retain, CancellationToken.None));
        if (!Current(link)) return stale;
        if (link is { State: HomeOriginalLocalStoreImportState.PendingApproval, RequestId: { } request })
        {
            if (!await command.Read(() => library.Home.LocalStoreOwnership.ConfirmOriginalLibraryLinkAsync(actor,
                request, id, evidence.Revision, command.Run, command.Retain, CancellationToken.None))) return stale;
            link = await command.Read(() => imports.RefreshWithinOriginalSourceAsync(command.Run, command.Retain, CancellationToken.None));
            if (!Current(link) || link.RequestId != request) return stale;
        }
        if (await ReadActorAsync(command, CancellationToken.None) != actor || !Current(link)) return stale;
        if (link.CanComplete)
            link = await command.Read(() => imports.CompleteImportWithinOriginalSourceAsync(command.Run, command.Retain, CancellationToken.None));
        if (Current(link) && link.CanRetryAudit)
            link = await command.Read(() => imports.RetryAuditWithinOriginalSourceAsync(command.Run, command.Retain, CancellationToken.None));
        return Current(link) && link.CanBrowse ? null : "Unable to verify this library for this profile. Check access in Home.";
    }

    private void ClearSelection()
    { _selectedTarget = null; _selectedName = "Select a saved automation"; _instruction = _selectedSchedule = _selectedState = _review = ""; ClearEditDraft(); ClearGraphRecovery(); ClearGraphInspection(); ClearGraphEditor(); ClearRunHistory(); }
    private void Changed() => CloudflareOriginalExecutionGuard.InvokeOriginal(this, () =>
    { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null)); return true; });
    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (TryGetCreationItemValue(item, path, out value) || TryGetGraphItemValue(item, path, out value) ||
            TryGetGraphEditingItemValue(item, path, out value) || TryGetGraphTestItemValue(item, path, out value) || TryGetRunItemValue(item, path, out value)) return true;
        value = item is LibraryRow row && _rows.Any(current => ReferenceEquals(current, row)) ? path switch
        { "Key" => row.Key, "Name" => row.Name, "Status" => row.Status, "Schedule" => row.Schedule, "Target" => row.Target,
          "CanOpen" => !_retiring && !_busy && !HasUnsubmittedEdits && row.Target is RowTarget target &&
              target.Epoch == _epoch && _issued.Contains(target), _ => null } : null;
        return value is not null;
    }
    public bool TrySetItemValue(object item, string path, object? value) => false;
    public void DemandExternalOriginalRetirementJoin()
    { CloudflareOriginalExecutionGuard.DemandExternalJoin(this); _work.DemandExternalClose(); }
    public void RequestRetirement() { _retiring = true; _work.RequestRetirement(); }
    public Task CloseAndDrainAsync() { DemandExternalOriginalRetirementJoin(); _retiring = true; return _work.CloseAndDrainAsync(); }

    private sealed class Command(OriginalAutomationLibraryBindings owner)
    {
        private readonly object _gate = new();
        private readonly Dictionary<Task, Task> _observations = new(ReferenceEqualityComparer.Instance);
        private DesktopOriginalWorkLifetime.Original _original = null!;
        internal Task? Driver;
        private bool _joined;
        internal bool IsIndependentlyJoined { get { lock (_gate) return _joined; } }
        internal void Bind(DesktopOriginalWorkLifetime.Original actual) => _original = actual;
        internal void Run(Action body) => CloudflareOriginalExecutionGuard.InvokeOriginal(owner, () =>
        {
            try { body(); return true; }
            catch (Exception cause) { _original.Retain(cause); throw; }
        });
        internal void Retain(Task actual)
        {
            lock (_gate)
            {
                if (_observations.ContainsKey(actual)) return;
                _joined = false;
                foreach (var successful in _observations.Where(pair => pair.Value.IsCompletedSuccessfully).Select(pair => pair.Key).ToArray())
                    _observations.Remove(successful); // Each observer has independently awaited its SAME raw original.
                _observations.Add(actual, _original.AwaitAsync(actual)); // Enrol before any capacity/postguard refusal.
                if (_observations.Count > 2048)
                {
                    var cause = new InvalidOperationException("Actual saved-library source custody requires inspection.");
                    _original.Retain(cause); throw cause;
                }
            }
        }
        internal async Task<T> Read<T>(Func<Task<T>> factory, Action<T>? captureActual = null)
        {
            Task<T>? actual = null; T result = default!; var causes = new List<Exception>();
            try { Run(() => { actual = factory(); Retain(actual); }); } catch (Exception cause) { causes.Add(cause); }
            if (actual is not null) try { result = await _original.AwaitAsync(actual); }
                catch (Exception cause) { _original.Capture(actual, cause); causes.Add(cause); }
            if (actual is { IsCompletedSuccessfully: true } && captureActual is not null)
                try { captureActual(result); } catch (Exception cause) { _original.Retain(cause); causes.Add(cause); }
            Throw(causes); return actual is null ? throw new InvalidOperationException("No actual library source Task was captured.") : result;
        }
        internal async Task Read(Func<Task> factory)
        {
            Task? actual = null; var causes = new List<Exception>();
            try { Run(() => { actual = factory(); Retain(actual); }); } catch (Exception cause) { causes.Add(cause); }
            if (actual is not null) try { await _original.AwaitAsync(actual); }
                catch (Exception cause) { _original.Capture(actual, cause); causes.Add(cause); }
            Throw(causes);
        }
        internal async Task Join()
        {
            Task[] observations; lock (_gate) observations = _observations.Values.ToArray();
            var failures = new List<Exception>();
            foreach (var actual in observations) try { await actual; } catch (Exception cause) { failures.Add(cause); }
            Throw(failures);
            lock (_gate)
                _joined = _observations.Values.All(actual => observations.Contains(actual, ReferenceEqualityComparer.Instance));
        }
        private static void Throw(List<Exception> causes)
        {
            if (causes.Count == 0) return;
            if (causes.Count == 1) ExceptionDispatchInfo.Capture(causes[0]).Throw();
            throw new AggregateException("Actual library sources and callbacks failed.", causes);
        }
    }
}
#endif
