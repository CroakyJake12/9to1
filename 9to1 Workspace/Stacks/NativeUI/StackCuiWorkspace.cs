using System.Collections.Frozen;
using System.ComponentModel;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;

namespace HavenOS.Apps.Stacks.NativeUI;

/// <summary>Only the trusted Home composition supplies engines and current actors. This tuple issues no authority.</summary>
public sealed record StackNativeProject(StackEngine Engine, StackActor Actor);

/// <summary>Native Stacks presentation over the existing engine/store. Every accepted write uses that engine.</summary>
public sealed partial class StackCuiWorkspace : ICuiWritableBindingContext, ICuiActionDispatcher,
    ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged, IAsyncDisposable
{
    private sealed class ProjectTab(StackNativeProject source)
    {
        internal StackNativeProject Source { get; } = source;
        internal StackProjectSummary? Summary;
        internal IReadOnlyList<StackPersistedDomainInfo> Domains = [];
        internal StackPersistedSourceObservation? Observation;
        internal StackDomainSnapshot? Domain;
        internal StackEffectiveTreeSnapshot? Tree;
        internal StackDomainChanges? Changes;
        internal IReadOnlyList<StackConflict> Conflicts = [];
        internal IReadOnlyList<StackConflictProposal> PendingProposals = [];
        internal int ProposalPage;
        internal readonly List<Guid> Navigation = [];
        internal int NavigationIndex = -1;
        internal string? SelectedPath;
        internal int FilePage, DiffPage, DomainPage;
    }
    private readonly ProjectTab[] _projects;
    private readonly Dictionary<string, string> _fields = new(StringComparer.Ordinal)
    { ["DomainName"] = "", ["SourcePath"] = "", ["SourceText"] = "", ["CommitMessage"] = "", ["FileFilter"] = "" };
    private ProjectTab? _tab;
    private readonly CancellationToken _borrowedAuthority;
    private readonly Func<CancellationToken, Task>? _demandBorrowedAuthority;
    private readonly Guid? _registeredProjectId;
    private Func<StackBorrowedSourceSelection, CancellationToken, Task<string>>? _openSelectedInBuild;

    internal void BindOriginalBuildHandoff(Func<StackBorrowedSourceSelection, CancellationToken, Task<string>>? open)
        => _openSelectedInBuild = open;
    private bool IsRetiring => _retiring || _borrowedAuthority.IsCancellationRequested;
    internal bool CanPublishOriginal => !_borrowedAuthority.IsCancellationRequested && OriginalClose is null;
    private object _snapshot = new();
    private string _loadedText = "", _status = "Open a project supplied by Home.";
    private bool _initialized, _busy, _retiring, _failed;
    private StackNativeSourceDiff? _diff;
    private string _homePage = "Projects";
    public event PropertyChangedEventHandler? PropertyChanged;
    public Task OriginalInitialization { get; }
    public Guid? ProjectId => _borrowedAuthority.IsCancellationRequested ? null : _tab?.Summary?.ProjectId;
    public Guid? DomainId => _borrowedAuthority.IsCancellationRequested ? null : _tab?.Domain?.Id;
    public Guid? ActiveDomainId => _borrowedAuthority.IsCancellationRequested ? null : _tab?.Summary?.ActiveDomainId;
    public bool HasDraft => !string.Equals(_fields["SourceText"], _loadedText, StringComparison.Ordinal);
    public StackCuiWorkspace(IReadOnlyList<StackNativeProject> projects) : this(projects, null, default, null) { }

    /// <summary>
    /// Borrows an already authorised original source. This method cannot grant access.
    /// The original owner must revoke the token when the registered source or actor ceases
    /// to match and unmount and join the scene before releasing the borrowed engine.
    /// Writes require a separate execution-time owner contract and are not admitted here.
    /// </summary>
    public static StackCuiWorkspace FromBorrowedReadOnly(StackNativeProject original,
        Guid registeredProjectId, CancellationToken ownerRevocation, Func<CancellationToken, Task>? demandBorrowedAuthority = null)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (registeredProjectId == Guid.Empty) throw new ArgumentException("A registered project identity is required.", nameof(registeredProjectId));
        if (!ownerRevocation.CanBeCanceled) throw new ArgumentException("An owner revocation lifetime is required.", nameof(ownerRevocation));
        ownerRevocation.ThrowIfCancellationRequested();
        DemandView(original);
        var viewOnly = new StackActor(original.Actor.ActorId, new[] { StackCapability.ViewSource }.ToFrozenSet());
        return new([new(original.Engine, viewOnly)], registeredProjectId, ownerRevocation, demandBorrowedAuthority);
    }

    private StackCuiWorkspace(IReadOnlyList<StackNativeProject> projects, Guid? registeredProjectId, CancellationToken ownerRevocation, Func<CancellationToken, Task>? demandBorrowedAuthority)
    {
        _registeredProjectId = registeredProjectId;
        _borrowedAuthority = ownerRevocation;
        _demandBorrowedAuthority = demandBorrowedAuthority;
        ArgumentNullException.ThrowIfNull(projects);
        if (projects.Count > 64) throw new ArgumentOutOfRangeException(nameof(projects));
        _projects = projects.Select(source =>
        {
            ArgumentNullException.ThrowIfNull(source.Engine); ArgumentNullException.ThrowIfNull(source.Actor);
            DemandView(source); return new ProjectTab(source);
        }).ToArray();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        OriginalInitialization = InitializeOriginalAsync(gate.Task); RetainOriginal(OriginalInitialization); gate.SetResult();
    }
    private static void DemandView(StackNativeProject source)
    {
        if (!source.Actor.Can(StackCapability.ViewSource))
            throw new StackFailureException(StackFailureCode.PermissionDenied, "The current actor cannot view this project.", source.Actor.ActorId);
    }
    private async Task InitializeOriginalAsync(Task gate)
    {
        using var invocation = EnterDriver(); await gate;
        try
        {
        foreach (var tab in _projects)
        {
            DemandView(tab.Source);
            if (_registeredProjectId != null && _demandBorrowedAuthority is { } check)
                await SourceAsync(() => check(_borrowedAuthority));
            var observed = await SourceAsync(() => tab.Source.Engine.ObservePersistedWorkspaceAsync(_registeredProjectId, null, false, tab.Source.Actor, _borrowedAuthority));
            await SourceAsync(() => tab.Source.Engine.RevalidatePersistedSourceAsync(observed.Source, tab.Source.Actor, _borrowedAuthority));
            tab.Summary = observed.Summary;
            DemandView(tab.Source);
            if (_registeredProjectId is { } registered && _projects.Length == 1 && registered == observed.Summary.ProjectId)
            {
                if (_demandBorrowedAuthority is { } stillCurrent)
                    await SourceAsync(() => stillCurrent(_borrowedAuthority));
                _borrowedAuthority.ThrowIfCancellationRequested();
                if (!IsRetiring) ShowObservedWorkspace(tab, observed, null);
            }
        }
        if (_projects.Select(p => p.Summary!.ProjectId).Distinct().Count() != _projects.Length)
            throw new InvalidOperationException("Home supplied the same canonical project more than once.");
        if (IsRetiring) return;
        _initialized = true; PublishRows(); Changed();
        }
        catch { _failed = true; throw; }
    }
    public static CuiDocument LoadDocument()
    {
        using var source = typeof(StackCuiWorkspace).Assembly.GetManifestResourceStream("HavenOS.Stacks.NativeUI.UI.StacksWorkspace.cui")
            ?? throw new InvalidDataException("Stacks CUI document is missing.");
        using var reader = new StreamReader(source); var parser = new CuiRichParser();
        var document = parser.Parse(reader.ReadToEnd(), "StacksWorkspace.cui");
        if (parser.Diagnostics.Diagnostics.Any(d => d.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException(string.Join(Environment.NewLine, parser.Diagnostics.Diagnostics));
        return document;
    }
    private StackPromotionPreview? _promotion;
    private string PromotionSummary()
    {
        if (_promotion is not { } preview || _tab?.Domain?.Id != preview.SourceDomainId ||
            _tab.Summary?.ProjectId != preview.ProjectId)
            return "Compare committed changes with the selected domain’s parent before promotion.";
        var changes = preview.Paths.Select(path => $"{path.Kind}: {path.Path}" +
            (path.RenameTo is { } next ? " → " + next : "") +
            (path.ReviewFlags.Count == 0 ? "" : " · " + string.Join("; ", path.ReviewFlags)));
        return $"{preview.SourceName} → {preview.TargetName}" +
            $" · {preview.TotalCommittedChanges} committed changes · {preview.ExcludedWorkingChanges} uncommitted changes excluded." +
            (preview.TotalCommittedChanges > preview.Paths.Count ? " Showing the first 100 changes." : "") +
            " Comparison only. No merge or push occurred." + Environment.NewLine + string.Join(Environment.NewLine, changes);
    }

    public bool TryGetValue(string path, out object? value)
    {
        if (_borrowedAuthority.IsCancellationRequested) { value = null; return true; }
        if (TryGetReviewValue(path, out value)) return true;
        if (TryGetConflictValue(path, out value)) return true;
        if (_fields.TryGetValue(path, out var field)) { value = field; return true; }
        value = path switch
        {
            "PromotionSummary" => PromotionSummary(),
            "CanPreviewPromotion" => IsActionAvailable("9to1.Stacks.PreviewPromotion"),
            "ReadyForInput" => CanSelectDuringHistory || _initialized && !_busy && !_failed && !IsRetiring,
            "CanSelectFile" => IsActionAvailable("9to1.Stacks.SelectFile"),
            "Status" => _busy ? "Checking project access…" : _status,
            "CanNavigateBack" => IsActionAvailable("9to1.Stacks.Back"),
            "CanNavigateForward" => IsActionAvailable("9to1.Stacks.Forward"),
            "CanReload" => IsActionAvailable("9to1.Stacks.Refresh"),
            "Tabs" => _tabRows, "Projects" => _projectRows, "Domains" => _domainRows,
            "Files" => _fileRows, "DiffLines" => _diffRows, "IsHome" => _tab is null,
            "IsProject" => _tab is not null, "IsProjectsPage" => _homePage == "Projects", "IsAboutPage" => _homePage == "About", "NoProjects" => _projects.Length == 0, "HomePage" => _homePage,
            "ProjectLabel" => _tab?.Summary?.Name ?? _homePage,
            "DomainLabel" => _tab?.Domain is { } domain ? domain.Name.Equals(domain.Kind.ToString(), StringComparison.OrdinalIgnoreCase)
                ? domain.Kind.ToString() : $"{domain.Kind} · {domain.Name}" : "Select a domain",
            "ActiveDomainLabel" => _tab?.Domains.SingleOrDefault(d => d.Id == _tab?.Summary?.ActiveDomainId) is { } active
                ? active.Id == _tab.Domain?.Id ? "Active in Build" : $"Active in Build · {active.Name}" : "No active domain",
            "Counts" => _tab?.Changes is { } changes ? $"{changes.Added} added · {changes.Deleted} deleted · {changes.Modified} modified · {changes.Renamed} renamed" : "",
            "Conflicts" => _tab is null ? "" : $"{_tab.Conflicts.Count(c => !c.IsResolved)} unresolved conflicts",
            "SourceDescription" => _registeredProjectId.HasValue
                ? (_diff is null ? "Select a file to see the registered version. Local edits may differ."
                    : $"{_diff.Description} · Registered version. Local edits may differ.")
                : _diff?.Description ?? "Select a file to view its effective source and owned changes.",
            "IsBorrowedReadOnly" => _registeredProjectId.HasValue,
            "ShowsAuthoring" => CanContribute,
            "CanSetActiveDomain" => IsActionAvailable("9to1.Stacks.SetActive"),
            "CanRenameDomain" => IsActionAvailable("9to1.Stacks.RenameDomain"),
            "CanNewTextFile" => IsActionAvailable("9to1.Stacks.NewTextFile"),
            "CanOfferBuildRead" => HasBuildReadableSource,
            "CanOpenInBuild" => IsActionAvailable("9to1.Stacks.OpenInBuild"),
            "HasSelectedSource" => _tab?.SelectedPath is not null,
            "ShowEditor" => CanEditSelection,
            "HasDraft" => HasDraft, "CanEditText" => CanEditText, "CanApply" => IsActionAvailable("9to1.Stacks.ApplyText"),
            "CanEditSourcePath" => !_busy && !IsRetiring && CanEditSelection &&
                _tab is { SelectedPath: null } sourceTab && sourceTab.Source.Actor.Can(StackCapability.Contribute),
            "CanCreateDomain" => IsActionAvailable("9to1.Stacks.CreateDomain"), "CanCommit" => IsActionAvailable("9to1.Stacks.Commit"),
            "CanNavigate" => !_busy && !IsRetiring && !HasDraft,
            "DomainPages" => _tab?.Domains.Count > PageSize,
            "FilePages" => _filteredCount > PageSize,
            "DiffPages" => _displayLines.Count > PageSize,
            "HasDiff" => _tab?.SelectedPath != null && _diff?.Lines.Count > 0,
            "ShowSourceText" => !CanEditSelection && _tab?.SelectedPath != null,
            "HasParent" => _tab?.Domain?.ParentId != null,
            "HasActions" => CanContribute && _tab?.Domain?.WorkingChanges.Count > 0 || _tab?.Domain?.ParentId != null,
            "HasComparison" => _promotion != null,
            "DomainPageLabel" => $"Domains · page {(_tab?.DomainPage ?? 0) + 1}",
            "FilePageLabel" => $"{_filteredCount} files · page {(_tab?.FilePage ?? 0) + 1}",
            "DiffPageLabel" => $"Page {(_tab?.DiffPage ?? 0) + 1} of {Math.Max(1, (_displayLines.Count + PageSize - 1) / PageSize)}", _ => null
        };
        return value is not null;
    }
    private bool HasBuildReadableSource => _openSelectedInBuild is not null && _diff?.IsText == true &&
        _tab is { Observation: { } observed, SelectedPath: { } path } && observed.ContainsEffectiveFile(path);
    private bool CanEditSelection => CanContribute && _diff?.IsText == true &&
        (_tab?.SelectedPath is not { } path || !ProtectedPath(path) && !RenamedAway(path));
    private bool CanEditText => !_busy && !IsRetiring && CanEditSelection;
    public bool TrySetValue(string path, object? value)
    {
        if (_busy || IsRetiring || _failed || value is not string text || !_fields.ContainsKey(path)) return false;
        if (_registeredProjectId.HasValue && path != "FileFilter") return false;
        if (text.Length > (path == "SourceText" ? StackNativeSourceDiff.MaximumSourceBytes : 2048)) return false;
        if (path == "SourceText" && !CanEditText) return false;
        if (path == "SourcePath" && _tab?.SelectedPath is not null) return false;
        _fields[path] = text;
        if (path == "FileFilter") { if (_tab is not null) _tab.FilePage = 0; PublishFileRows(); }
        Changed(); return true;
    }
    private void Changed()
    {
        using var physical = EnterPhysical();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
    public bool? IsActionAvailable(string command)
    {
        if (command == "9to1.Stacks.SelectFile" && CanSelectDuringHistory) return true;
        if (!_initialized || IsRetiring || _busy || _failed) return false;
        if (_registeredProjectId.HasValue && command is not (
            "9to1.Stacks.Home" or "9to1.Stacks.About" or "9to1.Stacks.OpenProject" or "9to1.Stacks.SelectDomain" or
            "9to1.Stacks.Back" or "9to1.Stacks.Forward" or "9to1.Stacks.Refresh" or "9to1.Stacks.SelectFile" or "9to1.Stacks.OpenInBuild" or
            "9to1.Stacks.FilterChanges" or "9to1.Stacks.FilterDiff" or "9to1.Stacks.History" or
            "9to1.Stacks.PreviewPromotion" or "9to1.Stacks.PreviousDomains" or "9to1.Stacks.NextDomains" or
            "9to1.Stacks.PreviousFiles" or "9to1.Stacks.NextFiles" or "9to1.Stacks.PreviousDiff" or "9to1.Stacks.NextDiff" or
            "9to1.Stacks.ConflictShow" or "9to1.Stacks.ConflictClose" or "9to1.Stacks.ConflictPrevious" or "9to1.Stacks.ConflictNext")) return false;
        if (command.StartsWith("9to1.Stacks.Conflict", StringComparison.Ordinal)) return CanUseConflictCommand(command);
        var navigating = command is "9to1.Stacks.Home" or "9to1.Stacks.OpenProject" or "9to1.Stacks.SelectDomain"
            or "9to1.Stacks.Back" or "9to1.Stacks.Forward" or "9to1.Stacks.SelectFile" or "9to1.Stacks.Refresh";
        if (navigating && HasDraft) return false;
        return command switch
        {
            "9to1.Stacks.Home" or "9to1.Stacks.OpenProject" or "9to1.Stacks.About" => !HasDraft,
            "9to1.Stacks.SelectDomain" or "9to1.Stacks.SelectFile" or "9to1.Stacks.Refresh" => _tab is not null,
            "9to1.Stacks.Back" => _tab?.NavigationIndex > 0,
            "9to1.Stacks.Forward" => _tab is not null && _tab.NavigationIndex + 1 < _tab.Navigation.Count,
            "9to1.Stacks.OpenInBuild" => HasBuildReadableSource,
            "9to1.Stacks.CreateDomain" => !string.IsNullOrWhiteSpace(_fields["DomainName"]) && !HasDraft && _tab?.Source.Actor.Can(StackCapability.CreateDomain) == true && _tab.Domain?.Kind != StackDomainKind.Leaf,
            "9to1.Stacks.RenameDomain" => !string.IsNullOrWhiteSpace(_fields["DomainName"]) && !HasDraft && _tab?.Domain is { Kind: not StackDomainKind.Main } && _tab.Source.Actor.Can(StackCapability.CreateDomain),
            "9to1.Stacks.SetActive" => !HasDraft && _tab?.Domain is { IsDeleted: false } &&
                _tab.Summary?.ActiveDomainId != _tab.Domain.Id && _tab.Source.Actor.Can(StackCapability.ViewSource),
            "9to1.Stacks.NewTextFile" => !HasDraft && _tab?.Source.Actor.Can(StackCapability.Contribute) == true,
            "9to1.Stacks.ApplyText" => CanEditText && ValidTextInput() && (HasDraft || _tab?.SelectedPath is null),
            "9to1.Stacks.DiscardDraft" => HasDraft,
            "9to1.Stacks.PreviewPromotion" => !HasDraft && _tab?.Domain is { ParentId: not null, IsDeleted: false } &&
                _tab.Source.Actor.Can(StackCapability.ViewSource),
            "9to1.Stacks.History" => _tab is not null && _observed?.RecentRevisions.Count > 0,
            "9to1.Stacks.FilterChanges" => _tab is not null,
            "9to1.Stacks.FilterDiff" => _tab is not null && _added + _removed > 0,
            "9to1.Stacks.StageFile" => CanContribute && !HasDraft && WorkingFile is { } selected && Eligible(selected),
            "9to1.Stacks.StageAll" => CanContribute && !HasDraft &&
                _tab?.Domain?.WorkingChanges.Any(item => !_staged.Contains(item.Path) && Eligible(item)) == true,
            "9to1.Stacks.UnstageAll" => CanContribute && _staged.Count > 0,
            "9to1.Stacks.Commit" => _staged.Count > 0 && !string.IsNullOrWhiteSpace(_fields["CommitMessage"]) && !HasDraft && _tab?.Source.Actor.Can(StackCapability.Contribute) == true && _tab.Domain?.WorkingChanges.Count > 0 && !_tab.Conflicts.Any(c => !c.IsResolved),
            "9to1.Stacks.PreviousDomains" => _tab?.DomainPage > 0,
            "9to1.Stacks.NextDomains" => _tab is not null && (_tab.DomainPage + 1) * PageSize < _tab.Domains.Count,
            "9to1.Stacks.PreviousFiles" => _tab?.FilePage > 0,
            "9to1.Stacks.NextFiles" => _tab is not null && (_tab.FilePage + 1) * PageSize < FilteredFiles().Count,
            "9to1.Stacks.PreviousDiff" => _tab?.DiffPage > 0,
            "9to1.Stacks.NextDiff" => _tab is not null && (_tab.DiffPage + 1) * PageSize < _displayLines.Count,
            _ => false
        };
    }
    private bool ValidTextInput()
    {
        try
        {
            var path = StackPath.Normalize(_fields["SourcePath"]);
            if (_tab?.SelectedPath is null && (_tab?.Tree?.Files.ContainsKey(path) == true || _tab?.Domain?.BaseTree.GetValueOrDefault(path) is not null)) return false;
            return !ProtectedPath(path) && StackNativeSourceDiff.CanEncode(_fields["SourceText"]);
        }
        catch (StackFailureException failure) when (failure.Code == StackFailureCode.InvalidPath) { return false; }
        catch (ArgumentException) when (string.IsNullOrWhiteSpace(_fields["SourcePath"])) { return false; }
    }
    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
        => new(AdmitOriginalCommand(command, parameter, cancellationToken));
    private async Task RunCommandAsync(string command, object? parameter, CancellationToken token)
    {
        if (command.StartsWith("9to1.Stacks.Conflict", StringComparison.Ordinal))
        {
            await RunConflictCommandAsync(command, parameter, token);
            return;
        }
        if (command == "9to1.Stacks.OpenInBuild")
        {
            var captured = await (Task<StackBorrowedSourceSelection>)parameter!;
            _status = await _openSelectedInBuild!(captured, token);
            return;
        }
        ClearConflictReview();
        switch (command)
        {
            case "9to1.Stacks.Home":
            case "9to1.Stacks.About":
                _tab = null;
                _observed = null;
                _staged.Clear();
                _showHistory = false;
                _homePage = command == "9to1.Stacks.Home" ? "Projects" : "About";
                ClearSource();
                break;
            case "9to1.Stacks.OpenProject":
                var project = DemandRow<ProjectTarget>(parameter);
                await RefreshAsync(project.Tab, token); break;
            case "9to1.Stacks.SelectDomain":
                var domain = DemandRow<DomainTarget>(parameter);
                await NavigateDomainAsync(domain.Domain.Id, true, token); break;
            case "9to1.Stacks.Back":
            case "9to1.Stacks.Forward":
                var tab = _tab!; var next = tab.NavigationIndex + (command.EndsWith("Back", StringComparison.Ordinal) ? -1 : 1);
                await NavigateDomainAsync(tab.Navigation[next], false, token); tab.NavigationIndex = next; break;
            case "9to1.Stacks.Refresh": await RefreshAsync(_tab!, token); break;
            case "9to1.Stacks.SelectFile":
                var file = DemandRow<FileTarget>(parameter); SelectFile(file.Path); break;
            case "9to1.Stacks.NewTextFile":
                ClearSource(); _diff = StackNativeSourceDiff.Read(null, new StackResource([])); UpdateDiff(); _fields["SourcePath"] = ""; break;
            case "9to1.Stacks.ApplyText":
                var path = StackPath.Normalize(_fields["SourcePath"]);
                var content = StackNativeSourceDiff.Encode(_fields["SourceText"]);
                var selected = _tab!; var current = selected.Tree?.Files.GetValueOrDefault(path);
                await SourceAsync(() => selected.Source.Engine.ApplyObservedChangeAsync(selected.Observation!,
                    new StackMutation(StackMutationKind.Upsert, path, new StackResource(content, current?.Visibility ?? selected.Domain!.BaseTree.GetValueOrDefault(path)?.Visibility ?? StackVisibility.Private)), selected.Source.Actor, token));
                selected.SelectedPath = path; await RefreshAsync(selected, token); _status = "Working change saved."; break;
            case "9to1.Stacks.DiscardDraft": _fields["SourceText"] = _loadedText; break;
            case "9to1.Stacks.CreateDomain":
                var parent = _tab!;
                var created = await SourceAsync(() => parent.Source.Engine.CreateDomainAsync(parent.Domain!.Id, _fields["DomainName"], parent.Source.Actor, token));
                await NavigateDomainAsync(created.Id, true, token); _fields["DomainName"] = ""; _status = "Domain created."; break;
            case "9to1.Stacks.RenameDomain":
                var rename = _tab!;
                await SourceAsync(() => rename.Source.Engine.RenameDomainAsync(rename.Domain!.Id, _fields["DomainName"], rename.Source.Actor, token));
                await RefreshAsync(rename, token); _fields["DomainName"] = ""; _status = "Domain renamed."; break;
            case "9to1.Stacks.SetActive":
                var active = _tab!;
                await SourceAsync(() => active.Source.Engine.SetActiveDomainAsync(active.Domain!.Id, active.Source.Actor, token));
                await RefreshAsync(active, token); _status = "Active development domain updated."; break;
            case "9to1.Stacks.PreviewPromotion":
                var comparing = _tab!;
                var comparedDomain = comparing.Domain!;
                var preview = await SourceAsync(() => comparing.Source.Engine.PreviewPromotionAsync(comparedDomain.Id, comparing.Source.Actor, token));
                DemandView(comparing.Source);
                if (!IsRetiring && ReferenceEquals(_tab, comparing) && ReferenceEquals(comparing.Domain, comparedDomain))
                    _promotion = preview;
                break;
            case "9to1.Stacks.History": _showHistory = !_showHistory; return;
            case "9to1.Stacks.FilterChanges":
                _onlyChanges = !_onlyChanges;
                _tab!.FilePage = 0;
                break;
            case "9to1.Stacks.FilterDiff":
                _onlyDiff = !_onlyDiff;
                UpdateDiff();
                break;
            case "9to1.Stacks.StageFile":
                var selectedPath = WorkingFile!.Path;
                var linked = StackWorkingSelection.Related(_tab!.Domain!.WorkingChanges, [selectedPath]);
                if (_staged.Contains(selectedPath)) _staged.ExceptWith(linked);
                else _staged.UnionWith(linked);
                break;
            case "9to1.Stacks.StageAll":
                _staged.UnionWith(_tab!.Domain!.WorkingChanges.Where(Eligible).Select(item => item.Path));
                break;
            case "9to1.Stacks.UnstageAll": _staged.Clear(); break;
            case "9to1.Stacks.Commit":
                var commit = _tab!;
                var revision = await SourceAsync(() => commit.Source.Engine.CreateObservedSelectionCommitAsync(commit.Observation!,
                    _fields["CommitMessage"], commit.Source.Actor, _staged.ToArray(), token));
                await RefreshAsync(commit, token); _fields["CommitMessage"] = ""; _status = $"Committed · revision {revision.Sequence}."; break;
            case "9to1.Stacks.PreviousDomains": _tab!.DomainPage--; break;
            case "9to1.Stacks.NextDomains": _tab!.DomainPage++; break;
            case "9to1.Stacks.PreviousFiles": _tab!.FilePage--; PublishFileRows(); break;
            case "9to1.Stacks.NextFiles": _tab!.FilePage++; PublishFileRows(); break;
            case "9to1.Stacks.PreviousDiff": _tab!.DiffPage--; PublishDiffRows(); break;
            case "9to1.Stacks.NextDiff": _tab!.DiffPage++; PublishDiffRows(); break;
            default: throw new InvalidOperationException("Unknown Stacks action.");
        }
        PublishRows();
    }
    private async Task NavigateDomainAsync(Guid id, bool addHistory, CancellationToken token)
    {
        var tab = _tab!;
        // Browsing has its own per-tab selection/history. Only SetActive changes the stored
        // default development domain used by editors/builds.
        await RefreshAsync(tab, token, id);
        if (addHistory && !IsRetiring)
        {
            if (tab.NavigationIndex + 1 < tab.Navigation.Count) tab.Navigation.RemoveRange(tab.NavigationIndex + 1, tab.Navigation.Count - tab.NavigationIndex - 1);
            tab.Navigation.Add(id); tab.NavigationIndex = tab.Navigation.Count - 1;
        }
    }
    private async Task RefreshAsync(ProjectTab tab, CancellationToken token, Guid? requestedDomain = null)
    {
        DemandView(tab.Source);
        var observed = await SourceAsync(() => tab.Source.Engine.ObservePersistedWorkspaceAsync(
            tab.Summary!.ProjectId, requestedDomain ?? tab.Domain?.Id, requestedDomain is null, tab.Source.Actor, token));
        await SourceAsync(() => tab.Source.Engine.RevalidatePersistedSourceAsync(observed.Source, tab.Source.Actor, token));
        DemandView(tab.Source);
        token.ThrowIfCancellationRequested();
        if (IsRetiring) return;
        ShowObservedWorkspace(tab, observed, requestedDomain);
    }
    private void ShowObservedWorkspace(ProjectTab tab, StackPersistedWorkspaceObservation observed, Guid? requestedDomain)
    {
        var tree = observed.Source.Tree;
        var domain = observed.Domain;
        var changes = observed.Changes;
        var conflicts = observed.Conflicts;
        var proposals = observed.PendingProposals;
        if (tab.Domain?.Id != domain.Id || requestedDomain is not null) tab.SelectedPath = null;
        if (_observed?.Source.DomainId != domain.Id || !ReferenceEquals(_tab, tab))
        {
            _fields["CommitMessage"] = "";
            _fields["DomainName"] = "";
            _onlyChanges = false;
            _showHistory = false;
        }
        _staged.Clear();
        _observed = observed;
        _tab = tab;
        _promotion = null;
        ClearConflictReview();
        tab.Summary = observed.Summary;
        tab.Observation = observed.Source;
        tab.PendingProposals = proposals;
        tab.Tree = tree; tab.Changes = changes; tab.Domains = observed.Domains; tab.Domain = domain; tab.Conflicts = conflicts;
        ObserveEligibleChanges(domain);
        _snapshot = new();
        if (tab.NavigationIndex < 0) { tab.Navigation.Add(domain.Id); tab.NavigationIndex = 0; }
        if (tab.SelectedPath is { } path && (tree.Files.ContainsKey(path) || domain.BaseTree.ContainsKey(path))) SelectFile(path);
        else ClearSource();
        _status = observed.Source.ParentDiffers
            ? "The parent has changed. These files still reflect the previous base."
            : _registeredProjectId.HasValue ? "Select a file to compare its source." : "Project loaded.";
    }
    private void ClearSource()
    {
        if (_tab is not null) { _tab.SelectedPath = null; _tab.DiffPage = 0; }
        _diff = null; UpdateDiff(); _fields["SourcePath"] = ""; _fields["SourceText"] = _loadedText = "";
    }
    private void SelectFile(string path)
    {
        var tab = _tab!; tab.SelectedPath = path; tab.DiffPage = 0;
        _status = path;
        tab.Domain!.BaseTree.TryGetValue(path, out var before); tab.Tree!.Files.TryGetValue(path, out var current);
        var renamed = tab.Changes!.Changes.Where(edit => edit.Kind == StackMutationKind.Rename &&
            string.Equals(edit.RenameTo, path, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (current is not null && before is null && renamed is [var move] &&
            tab.Domain!.BaseTree.GetValueOrDefault(move.Path) is { } original)
        {
            var comparison = StackNativeSourceDiff.Read(original, current);
            _diff = comparison with { Description = $"Renamed from {move.Path} · {comparison.Description}" };
        }
        else _diff = StackNativeSourceDiff.Read(before, current);
        UpdateDiff();
        _fields["SourcePath"] = path; _fields["SourceText"] = _loadedText = _diff.CurrentText ?? "";
    }
}
