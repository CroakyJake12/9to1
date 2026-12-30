using System.ComponentModel;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Core;
using HavenOS.Apps.Assistants.Contracts;
using HavenOS.Apps.Assistants.Core;

namespace HavenOS.Apps.Assistants.NativeUI;

/// <summary>Portable product projection. The host supplies actual dispatch/publication ownership.</summary>
public sealed partial class AssistantsCuiBindings : ICuiWritableBindingContext, ICuiActionDispatcher,
    ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged
{
    private readonly CuiViewModel _values = new();
    private readonly Func<string, object?, CancellationToken, ValueTask> _dispatch;
    private readonly Action<Action> _publish;
    private readonly Func<bool> _isCurrent;
    private AssistantsWorkspaceSnapshot _snapshot = AssistantsWorkspaceSnapshot.Empty;
    private readonly HashSet<AssistantIdentity> _openAssistantWorkspaces = [];
    private AssistantConfigurationDraft? _draft;
    private AssistantModelChoice? _selectedModel;
    private Func<ModelProviderIdentity?>? _toolbarModel;
    private ModelProviderIdentity? _appliedToolbarModel;

    public void BindToolbarSelection(Func<ModelProviderIdentity?> read)
    {
        if (_toolbarModel is not null) throw new InvalidOperationException("The toolbar is already bound.");
        _toolbarModel = read ?? throw new ArgumentNullException(nameof(read));
    }

    // Only future turns follow a changed Home default. The model that owns
    // an active response keeps its original permissions and continuation.
    public void RefreshToolbarSelection()
    {
        if (!Current || _streaming || _toolbarModel is null) return;
        var selected = _toolbarModel();
        if (selected == _appliedToolbarModel) return;
        _appliedToolbarModel = selected;
        if (!string.IsNullOrWhiteSpace(_snapshot.SelectedAssistant?.Configuration.Model.ModelId)) return;
        var next = ChooseConfiguredModel(_snapshot);
        if (next == _selectedModel) return;
        _selectedModel = next;
        _buildReview = null;
        Refresh();
    }
    private string _prompt = "";
    private Guid? _promptConversation;
    private string _route = "home";
    private bool _showDeviceDetails;
    private bool _extraIdentityFields;
    private bool _unavailable;
    private bool _streaming;
    private AssistantOriginalConversationObservation? _originalChatStopObservation;
    private bool _replyStopPending;
    private string _replyStopStatus = "";
    private readonly bool _hasDevelopmentRoute;
    private bool _projectChooserVisible;
    private bool _projectBusy;
    private bool _hasPendingProjectSubmission;
    private bool _hasSettledProjectRefusal;
    private bool _canRetryProjectSubmission;
    private string _pendingProjectSubmissionTitle = "";
    private bool _projectOpensDevelopment;
    private string _projectStatus = "";
    private string? _projectLibraryAction;
    private IReadOnlyList<OriginalProjectRow> _projectRows = [];
    private IReadOnlyList<AssistantCompatibleConversationCheckpoint> _compatiblePending = [];
    private IReadOnlyList<CompatiblePendingRow> _compatiblePendingRows = [];
    private IReadOnlyList<ConfiguredProjectPreferenceRow> _configurationProjectRows = [];
    private readonly AssistantConfigurationCapabilityPreferences _configurationCapabilities = new();
    private AssistantConfigurationDraft? _configurationProjectDraft;
    private IReadOnlyList<HavenOS.Apps.Dev.DeveloperProjectReference>? _configurationProjectReferences;
    private bool _hasMoreProjects;
    private string _projectSearch = "";
    private long _projectSearchRevision;
    private long _publishedProjectSearchRevision = -1;
    private volatile bool _revoked;
    private readonly IAssistantsV10ContractSource? _v10Contract;

    public AssistantsCuiBindings(Func<string, object?, CancellationToken, ValueTask> dispatch,
        Action<Action> publish, Func<bool> isCurrent, bool hasOriginalDevelopmentRoute = false,
        IAssistantsV10ContractSource? v10Contract = null)
    {
        _dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
        _publish = publish ?? throw new ArgumentNullException(nameof(publish));
        _isCurrent = isCurrent ?? throw new ArgumentNullException(nameof(isCurrent));
        _hasDevelopmentRoute = hasOriginalDevelopmentRoute;
        _v10Contract = v10Contract;
        _values.PropertyChanged += (_, args) => { if (Current) PropertyChanged?.Invoke(this, args); };
        Refresh();
    }

    /// <summary>Read-only setup state with no controller, actor, store or executable action.</summary>
    public static AssistantsCuiBindings CreateUnavailable(string reason)
    {
        var bindings = new AssistantsCuiBindings(
            (_, _, _) => ValueTask.FromException(new UnauthorizedAccessException(reason)), action => action(), () => true);
        bindings._unavailable = true;
        bindings.Refresh();
        bindings.Set("Status", reason); bindings.Set("DependencyStatus", reason);
        bindings.Set("HasDependencyStatus", true);
        return bindings;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? PromptChanged;
    public event Action? ComposerChanged;
    public IReadOnlyList<AttachmentRow> ComposerAttachments => Current ? _attachmentRows : [];
    public bool IsResponding => Current && _streaming;
    public TaskExecutionSnapshot? CurrentTask => HasAssistantWorkRoute ? _taskProgressSnapshot : null;
    public AssistantConfigurationDraft? Draft => Current ? _draft : null;
    public string Prompt => Current ? ProfileVisible ? _profilePrompt : _prompt : "";
    public AssistantModelChoice? SelectedModel => Current ? _selectedModel : null;
    public AssistantsWorkspaceSnapshot Snapshot => Current ? _snapshot : AssistantsWorkspaceSnapshot.Empty;
    internal AssistantConfigurationDraft? OriginalDraft => _draft;
    internal string OriginalPrompt => _prompt;
    public bool IsProjectSelectionVisible => Current && _projectChooserVisible;
    internal string OriginalProjectSearch => _projectSearch;
    internal long ProjectSearchRevision => _projectSearchRevision;
    internal bool IsMemoryVisible => Current && _route == "memory";
    internal bool IsLegacyMigrationVisible => Current && _route == "migration";
    private bool Current => !_revoked && _isCurrent();
    public void Revoke() => _revoked = true;

    public void ApplySnapshot(AssistantsWorkspaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!Current || snapshot.Revision < _snapshot.Revision) return;
        var previous = _snapshot.SelectedAssistant;
        var selectionChanged = previous?.Identity != snapshot.SelectedAssistant?.Identity ||
            previous?.Configuration.Model != snapshot.SelectedAssistant?.Configuration.Model;
        if (selectionChanged || previous?.Revision != snapshot.SelectedAssistant?.Revision ||
            !ReferenceEquals(_snapshot.ConversationBinding, snapshot.ConversationBinding))
            _buildReview = null;
        _snapshot = snapshot;
        if (previous?.Identity != snapshot.SelectedAssistant?.Identity || previous?.Revision != snapshot.SelectedAssistant?.Revision ||
            !ReferenceEquals(_compatiblePending, snapshot.DeclinedPendingConversations))
            SetCompatiblePendingRows(snapshot.DeclinedPendingConversations);
        // Discovery can replace a descriptor's metadata without changing the user's
        // selected model. Rebind to the SAME current owner-returned provider/name.
        var currentChoice = !selectionChanged && _selectedModel is { } selected
            ? Unique(snapshot.Models.Where(choice => SameModelIdentity(choice, selected))) : null;
        if (!_streaming)
        {
            var toolbar = _toolbarModel?.Invoke();
            if (toolbar != _appliedToolbarModel && string.IsNullOrWhiteSpace(snapshot.SelectedAssistant?.Configuration.Model.ModelId))
                currentChoice = null;
            _appliedToolbarModel = toolbar;
        }
        _selectedModel = currentChoice ?? ChooseConfiguredModel(snapshot);
        if (snapshot.Conversation is { } data && _promptConversation != data.Conversation.Id)
        {
            _promptConversation = data.Conversation.Id;
            _prompt = data.Draft?.Content ?? "";
            RestorePromptItems(data);
        }
        Refresh();
    }

    public void ShowHome() { _route = "home"; Refresh(); }

    internal void SetOverviewWidth(double logicalWidth)
    {
        if (!Current || logicalWidth <= 0) return;
        // Reserve the content padding and scrollbar, then fill one to three columns.
        var available = Math.Clamp(logicalWidth - 84, 108, 928);
        var columns = available >= 802 ? 3 : available >= 530 ? 2 : 1;
        var width = Math.Floor((available - (columns - 1) * 14) / columns);
        if (width == _overviewCardWidth) return;
        _overviewCardWidth = width;
        Set("OverviewCardWidth", width);
    }

    private double _overviewCardWidth = 270;

    private string OverviewStatus(AssistantDefinitionSnapshot definition)
    {
        if (_snapshot.Activity.TryGetValue(definition.Identity, out var activity))
        {
            var state = activity.State switch
            {
                TaskExecutionLifecycle.Running => "Working",
                TaskExecutionLifecycle.WaitingSafeBoundary => "Pausing",
                TaskExecutionLifecycle.Blocked => "Needs attention",
                TaskExecutionLifecycle.Suspended => "Paused",
                TaskExecutionLifecycle.Failed => "Task failed",
                TaskExecutionLifecycle.Completed => "Completed",
                TaskExecutionLifecycle.Cancelled => "Stopped",
                _ => "Last chat"
            };
            if (activity.ActiveCount > 0)
                return activity.ActiveCount == 1 ? state : $"{state} · {activity.ActiveCount} open tasks";
            if (definition.Configuration.Enabled && !definition.Configuration.Archived)
                return $"{state} · {activity.Updated.ToLocalTime():g}";
        }
        return definition.Configuration.Archived ? "Archived" : definition.Configuration.Enabled ? "No activity yet" : "Disabled";
    }
    public void ShowMemory() { _route = "memory"; Refresh(); }
    public void ShowLegacyMigration() { _route = "migration"; Refresh(); }
    public void ShowWork() { _showProfile = false; _route = "work"; Refresh(); }
    internal void ReturnToConfiguration() { _route = "configuration"; Refresh(); }
    internal void BeginConfigurationCapabilityReview(AssistantConfigurationDraft.Submission submitted)
    { _configurationCapabilities.Begin(submitted); Refresh(); }
    internal bool PublishConfigurationCapabilityCatalogue(AssistantConfigurationDraft.Submission submitted,
        AssistantOriginalConfigurationCapabilityCatalogue catalogue)
    { var accepted = _configurationCapabilities.PublishCatalogue(_draft, submitted, catalogue); Refresh(); return accepted; }
    internal AssistantConfigurationCapabilityPreferences.Row? FindConfigurationCapabilityRow(object? parameter) =>
        _configurationCapabilities.FindCurrentRow(_draft, parameter);
    internal bool ApplyOriginalConfigurationCapabilityChoice(AssistantConfigurationDraft.Submission submitted,
        AssistantOriginalConfigurationCapabilityChoice choice)
    { var accepted = _configurationCapabilities.ApplyChoice(_draft, submitted, choice); Refresh(); return accepted; }
    internal AssistantConfigurationDraft.Submission? ActiveIntegrationSubmission =>
        _configurationCapabilities.HasCurrentRows(_draft) ? _configurationCapabilities.CurrentSubmission : null;
    internal void SetConfigurationCapabilityBusy(bool busy)
    { _configurationCapabilities.Busy = busy; Refresh(); }
    internal void SetConfigurationCapabilityStatus(string detail)
    { _configurationCapabilities.Detail = detail; Refresh(); }

    internal void ApplyOriginalProjectPreference(AssistantConfigurationDraft.Submission submitted,
        AssistantOriginalProjectChoice actualChoice)
    {
        var draft = _draft;
        if (!Current || draft is null || !ReferenceEquals(draft, submitted.Owner) ||
            draft.Identity != submitted.Identity || draft.ExpectedRevision != submitted.ExpectedRevision ||
            draft.OriginalGeneration != submitted.Generation)
            return; // A newer form owns its edits; accepted READ still joins at its actual source.
        var reference = actualChoice.Project.Reference; // SAME producer-issued choice, saved preference only.
        if (!draft.Configuration.ProjectReferences.Contains(reference))
            draft.SetConfiguration(draft.Configuration with
            { ProjectReferences = draft.Configuration.ProjectReferences.Append(reference).ToArray() });
        Refresh();
    }
    internal HavenOS.Apps.Dev.DeveloperProjectReference DemandConfiguredProjectPreference(object? parameter)
    {
        if (parameter is not ConfiguredProjectPreferenceRow row || !_configurationProjectRows.Any(actual => ReferenceEquals(actual, row)))
            throw new InvalidOperationException("Review a development project from this same current configuration draft.");
        return row.Original;
    }
    public void EditConfiguration(AssistantDefinitionSnapshot? definition)
    {
        _draft = new(definition);
        _libraryBusy = false; _libraryReview = null; _libraryDraft = null;
        _configurationInitializationIntent = null; _configurationInitializationSubmission = null;
        _configurationInitializationDetail = _configurationInitializationConfigured
            ? "Check which built-in tools are available on this device." : "Tool setup is unavailable on this device.";
        ResetGuide();
        _sections.Clear();
        _sections.Add("Instructions");
        _extraIdentityFields = false;
        _route = "configuration";
        Refresh();
    }
    public void ConfigurationSaved(AssistantConfigurationDraft.Submission submitted, AssistantDefinitionSnapshot saved)
    { (_draft ?? throw new InvalidOperationException("The form is unavailable.")).Acknowledge(submitted, saved); Refresh(); }
    public void DiscardConfiguration() { _draft?.DiscardChanges(); ResetGuide(); Refresh(); }
    public void ChooseConfiguredModel(AssistantModelChoice choice)
    {
        if (_draft is null || !_snapshot.Models.Contains(choice))
            throw new InvalidOperationException("Choose a currently available model for this configuration.");
        _draft.SetConfiguration(_draft.Configuration with
        { Model = _draft.Configuration.Model with { ProviderId = choice.ProviderId, ModelId = choice.Model.Name } });
        Refresh();
    }
    public void ChooseConfiguredEffort(EffortLevel effort)
    {
        if (_draft is null || !Enum.IsDefined(effort)) throw new InvalidOperationException("Choose a supported reasoning level.");
        _draft.SetConfiguration(_draft.Configuration with { Model = _draft.Configuration.Model with { Effort = effort } });
        Refresh();
    }
    public void SelectModel(AssistantModelChoice choice)
    {
        if (!_snapshot.Models.Contains(choice)) throw new InvalidOperationException("Choose a currently available model.");
        if (_selectedModel != choice) _buildReview = null;
        _selectedModel = choice; Refresh();
    }

    private static bool SameModelIdentity(AssistantModelChoice left, AssistantModelChoice right) =>
        left.ProviderId == right.ProviderId && left.Model.ProviderIdentity == right.Model.ProviderIdentity &&
        left.Model.Name == right.Model.Name;

    private static AssistantModelChoice? Unique(IEnumerable<AssistantModelChoice> candidates) =>
        candidates.Take(2).ToArray() is [var choice] ? choice : null;

    internal static string DisplayModel(AssistantModelChoice choice)
    {
        if (!string.IsNullOrWhiteSpace(choice.Model.DisplayName)) return choice.Model.DisplayName;
        var name = choice.Model.Name;
        if (name.StartsWith("dulche-local:local-", StringComparison.Ordinal)) return "On this device";
        return name.StartsWith(choice.ProviderId + ":", StringComparison.Ordinal) ? name[(choice.ProviderId.Length + 1)..] : name;
    }

    private AssistantModelChoice? ChooseConfiguredModel(AssistantsWorkspaceSnapshot snapshot)
    {
        var preference = snapshot.SelectedAssistant?.Configuration.Model;
        var provider = preference?.ProviderId;
        var name = preference?.ModelId;
        var candidates = snapshot.Models.Where(choice => choice.Model.Supports(ToolCapability.Text) &&
            (string.IsNullOrWhiteSpace(provider) || choice.ProviderId == provider));
        if (!string.IsNullOrWhiteSpace(name))
            return Unique(candidates.Where(choice => choice.Model.Name == name || choice.Model.ProviderIdentity?.ModelId == name));
        if (_appliedToolbarModel is { } toolbar)
            return Unique(candidates.Where(choice => choice.ProviderId == toolbar.ProviderId &&
                choice.Model.ProviderIdentity == toolbar));
        // With no toolbar preference yet, only an available local model is
        // eligible. Never silently fall back from a missing named selection.
        return candidates.FirstOrDefault(choice => choice.Model.ProviderIdentity?.IsLocal == true);
    }

    internal void BeginProjectSelection(bool openDevelopment)
    { _projectChooserVisible = true; _projectOpensDevelopment = openDevelopment; _projectRows = []; _projectLibraryAction = null; _projectStatus = "Reading saved projects…"; SetConversationStatus(""); _hasMoreProjects = false; Refresh(); }
    internal void SetProjectSubmission(bool pending, bool canRetry, string title, bool settledPreEffectRefusal = false)
    { _hasPendingProjectSubmission = pending; _hasSettledProjectRefusal = settledPreEffectRefusal; _canRetryProjectSubmission = canRetry; _pendingProjectSubmissionTitle = title; Refresh(); }
    internal void RequireProjectLibrary(AssistantLibraryReview state)
    {
        _projectRows = [];
        _projectStatus = state.Message;
        _projectLibraryAction = state.Action;
        Refresh();
    }
    internal void SetProjectBusy(bool busy) { _projectBusy = busy; Refresh(); }
    internal void SetProjectStatus(string message) { _projectStatus = message; Refresh(); }
    internal void SetProjectCatalogue(AssistantOriginalProjectCatalogue actual) => SetProjectCatalogue(actual, _projectSearchRevision);
    internal void SetProjectCatalogue(AssistantOriginalProjectCatalogue actual, long actualSearchRevision)
    {
        if (actualSearchRevision != _projectSearchRevision) return;
        _projectRows = actual.Candidates.Select((candidate, index) => new OriginalProjectRow(candidate, index)).ToArray();
        _hasMoreProjects = actual.NextContinuation is not null; _publishedProjectSearchRevision = actualSearchRevision;
        _projectLibraryAction = null;
        _projectStatus = _projectRows.Count == 0
            ? "No matching saved projects. Create a project in Build or try another search."
            : "Choose a saved project to review access. Creating a task requires a separate decision.";
        SetConversationStatus("");
        Refresh();
    }
    internal void CloseProjectSelection() { _projectChooserVisible = false; _projectRows = []; _projectStatus = ""; Refresh(); }
    internal AssistantOriginalProjectCandidate DemandOriginalProjectCandidate(object? parameter)
    { if (!_projectChooserVisible || _publishedProjectSearchRevision != _projectSearchRevision ||
        parameter is not OriginalProjectRow row || !_projectRows.Any(actual => ReferenceEquals(actual, row)))
        throw new InvalidOperationException("Choose a project from this current original source catalogue."); return row.Original; }

    private void SetCompatiblePendingRows(IReadOnlyList<AssistantCompatibleConversationCheckpoint> actual)
    {
        _compatiblePending = actual;
        var selected = _snapshot.SelectedAssistant;
        _compatiblePendingRows = selected is null ? [] : actual.Where(value => value.Identity == selected.Identity &&
            value.DefinitionRevision == selected.Revision)
            .Select((checkpoint, index) => new CompatiblePendingRow(checkpoint, index)).ToArray();
    }
    internal void SetCompatiblePending(IReadOnlyList<AssistantCompatibleConversationCheckpoint> actual)
    { SetCompatiblePendingRows(actual); Refresh(); }
    internal AssistantCompatibleConversationCheckpoint DemandCompatiblePending(object? parameter)
    {
        var selected = _snapshot.SelectedAssistant;
        if (selected is null || parameter is not CompatiblePendingRow row || !_compatiblePendingRows.Any(actual => ReferenceEquals(actual, row)) ||
            row.Original.Identity != selected.Identity || row.Original.DefinitionRevision != selected.Revision)
            throw new InvalidOperationException("Read the current source-issued pending creation and select its actual row.");
        return row.Original;
    }

    public void SetStreaming(bool streaming)
    {
        _streaming = streaming;
        if (!streaming) RefreshToolbarSelection();
        Refresh();
    }
    internal void SetOriginalChatStopObservation(AssistantOriginalConversationObservation? actual)
    { _originalChatStopObservation = actual; _replyStopPending = false; _replyStopStatus = ""; Refresh(); }
    internal void SetOriginalChatStopRequest(AssistantOriginalConversationObservation actual, bool pending, string status)
    {
        if (!ReferenceEquals(_originalChatStopObservation, actual))
            throw new InvalidOperationException("The actual reply observation changed before Stop presentation.");
        _replyStopPending = pending; _replyStopStatus = status; Refresh();
    }
    public void SetMessages(IReadOnlyList<AssistantMessagePresentation> messages)
    {
        Set("Messages", messages);
        Set("HasConversationMessages", messages.Count != 0);
        Set("ShowEmptyConversation", messages.Count == 0 && _snapshot.ConversationBinding is not null);
        RefreshConversationSearch();
    }
    public void SetConversationStatus(string status) => Set("ConversationStatus", status);
    public bool ClearSubmittedPrompt(string original)
    {
        if (_prompt != original) return false;
        _prompt = "";
        _directedReads = [];
        _positions = _positions.Where(item => item.Kind == "attachment").Select(item => item with { Offset = 0 }).ToArray();
        InlineDirty = true;
        Refresh();
        return true;
    }

    public bool TryGetValue(string path, out object? value)
    {
        if (Current) return _values.TryGetValue(path, out value);
        value = path.StartsWith("Can", StringComparison.Ordinal) || path.StartsWith("Has", StringComparison.Ordinal) ||
            path.StartsWith("Show", StringComparison.Ordinal) ? false : null;
        return true;
    }
    public bool TrySetValue(string path, object? value)
    {
        if (!Current || _unavailable || _snapshot.IsRetiring || _branchBusy) return false;
        var accepted = false;
        _publish(() =>
        {
            if (!Current || _branchBusy) return;
            if (path == "BuildGoal" && value is string goal && !_buildBusy && _buildReview is { Disclosure: not null })
            { BuildGoal = goal; Set("BuildGoal", goal); accepted = true; }
            else if (path == "Prompt" && ProfileVisible && value is string input)
            {
                if (_startingProfile) return;
                _profilePrompt = input;
                accepted = true;
                Set("Prompt", input);
            }
            else if (path == "ConversationSearchQuery") accepted = SetOriginalConversationSearchQuery(value);
            else if (path == "ProjectSearchText" && value is string search && search.Length <= 256 &&
                !_hasPendingProjectSubmission && _projectChooserVisible && !_projectBusy && !Busy)
            {
                if (_projectSearch != search)
                { _projectSearch = search; _projectSearchRevision = checked(_projectSearchRevision + 1); }
                accepted = true; Refresh();
            }
            else if (path == "Prompt" && !ProfileVisible && !_attachmentBusy && value is PromptEdit edit)
            { EditPrompt(edit.Text, edit.Positions); accepted = true; }
            else if (path == "Prompt" && !_attachmentBusy && value is string prompt)
            { EditPrompt(prompt, null); accepted = true; }
            else if (_draft is not null && !_snapshot.IsSaving && value is int option)
                accepted = SelectEditorOption(path, option);
            else if (_draft is not null && !_snapshot.IsSaving && value is string text)
            { accepted = _draft.TrySetText(path, text); if (accepted) Refresh(); }
            else if (_draft is not null && !_snapshot.IsSaving && value is bool choice)
            { accepted = _draft.TrySetBoolean(path, choice); if (accepted) Refresh(); }
        });
        return accepted;
    }

    private bool CanChooseOriginalConfigurationProject()
    {
        var draft = _draft; var selected = _snapshot.SelectedAssistant;
        return draft?.Identity is not null && selected is not null && selected.Identity == draft.Identity &&
            selected.Revision == draft.ExpectedRevision && !_hasPendingProjectSubmission && !_projectBusy && !Busy;
    }

    public bool? IsActionAvailable(string command) => !_unavailable && Current && !_snapshot.IsRetiring && (command switch
    {
        "assistants.conversation.archive.toggle" => _route == "work" && _snapshot.SelectedAssistant is { } activeAssistant &&
            (_showProfile || _openAssistantWorkspaces.Contains(activeAssistant.Identity)) && !Busy && !_streaming && HasSecondaryConversationArchiveOwner,
        "assistants.profile.open" => !Busy && !_streaming,
        "assistants.profile.send" or "assistants.profile.task" => ProfileVisible && HasProfileDraft && CanNewConversation && _selectedModel is not null,
        "assistants.profile.attach" => ProfileVisible && CanNewConversation && _hasAttachmentPicker,
        "assistants.profile.current" => HasAssistantWorkRoute && _snapshot.SelectedAssistant is not null && !Busy && !_streaming,
        "assistants.profile.chat" or "assistants.profile.activity" or "assistants.profile.outputs" or
        "assistants.profile.resume" or "assistants.profile.trash" or "assistants.profile.activity-filter" =>
            ProfileVisible && !Busy && !_streaming,
        "assistants.profile.primary" or "assistants.profile.output" => ProfileVisible && !Busy && !_streaming,
        "assistants.workspace.close" => VisibleWorkspaceIdentity is not null,
        "assistants.navigation.open" => _compactWork && CurrentNavigationTarget is not null && !IsAssistantNavigationOpen,
        "assistants.spaces.browse" => _spaceNavigationTarget?.CanBrowse == true,
        "assistants.navigation.close" => IsAssistantNavigationOpen,
        "assistants.workspace.toggle" => _route == "work" && _snapshot.SelectedAssistant is not null,
        "assistants.build.inspect" => _hasBuildTools && CanNewConversation && _snapshot.ConversationBinding != null && _selectedModel != null,
        "assistants.build.run" => _hasBuildTools && CanNewConversation && _buildReview is { Disclosure: not null, Proposal: null },
        "assistants.build.save" => _hasBuildTools && CanNewConversation && _buildReview?.Proposal != null,
        "assistants.build.stop" => _buildBusy,
        "assistants.build.close" => !_buildBusy && _buildReview != null,
        "assistants.project.library" => _hasProjectOwner && _projectChooserVisible && _projectLibraryAction != null &&
            !_projectBusy && !Busy,
        "assistants.project.newtask" => _hasProjectOwner && CanNewConversation && !_projectBusy,
        "assistants.development.open" => _hasDevelopmentRoute && _snapshot.ConversationBinding is not null && _snapshot.Work?.Controls?.CanonicalTaskContext is not null && !Busy && !_projectBusy,
        "assistants.project.choose" => !_hasPendingProjectSubmission && _projectChooserVisible && _projectRows.Count != 0 &&
            _publishedProjectSearchRevision == _projectSearchRevision && !_projectBusy && !Busy,
        "assistants.resources.add" => CanChooseOriginalConfigurationProject(),
        "assistant.library.advance" => !_libraryBusy && !_configurationCapabilities.Busy && !_configurationInitializationBusy &&
            CanChooseOriginalConfigurationProject() && ReviewedLibrary is { Ready: false, Action: not null },
        "assistants.configuration.capabilities.read" => !_libraryBusy && CanChooseOriginalConfigurationProject() && !_configurationCapabilities.Busy,
        "assistants.configuration.capabilities.setup.review" => CanReviewOriginalCapabilityInitialization(),
        "assistants.configuration.capabilities.setup.start" => CanStartOriginalCapabilityInitialization(),
        "assistants.configuration.capability.choose" => CanChooseOriginalConfigurationProject() &&
            _configurationCapabilities.CanSelect(_draft),
        "assistants.configuration.project.review" => _configurationProjectRows.Count != 0 &&
            IsActionAvailable("assistants.resources.add") == true,
        "assistants.project.pending.read" => _snapshot.SelectedAssistant is not null && !_hasPendingProjectSubmission && !_projectBusy && !Busy,
        "assistants.project.pending.resume" => _compatiblePendingRows.Count != 0 && !_hasPendingProjectSubmission && !_projectBusy && !Busy,
        "assistants.project.retry" => _projectChooserVisible && (_hasPendingProjectSubmission || _hasSettledProjectRefusal) && _canRetryProjectSubmission && !_projectBusy && !Busy,
        "assistants.project.refresh" or "assistants.project.search" => !_hasPendingProjectSubmission && _projectChooserVisible && !_projectBusy && !Busy,
        "assistants.project.older" => !_hasPendingProjectSubmission && _projectChooserVisible && _hasMoreProjects &&
            _publishedProjectSearchRevision == _projectSearchRevision && !_projectBusy && !Busy,
        "assistants.project.cancel" => _projectChooserVisible && !_projectBusy && !Busy,
        "assistants.details" => _route == "home",
        _ when command.StartsWith("assistant.setup.", StringComparison.Ordinal) => EditorCommand(command),
        "assistants.configuration.more" => _route == "configuration" && !Busy,
        "assistants.create.start" => !Busy && !_streaming,
        "assistants.avatar.choose" or "assistants.avatar.image" or "assistants.avatar.flat" => CanChooseAvatar,
        "assistants.avatar.select" => HasCurrentAvatarRows,
        "assistants.avatar.photo" => CanChooseAvatar && CanImportPhoto,
        "assistants.configuration.save" => _draft is { CanSubmit: true, IsDirty: true } && !Busy && !_guideBusy && !_libraryBusy,
        "assistants.configuration.discard" => _draft?.IsDirty == true && !Busy,
        "assistants.configuration.model.choose" => CanChooseConfigurationModel,
        "assistants.configuration.models.read" => CanReadConfigurationModels,
        "assistants.configuration.effort.choose" => _draft is not null && !Busy,
        "assistants.attachment.pick" => CanChangeAttachments && _hasAttachmentPicker && AssistantDraftAttachmentProjection.TryRead(_snapshot.Conversation, out _),
        "assistants.attachment.detach" => CanChangeAttachments && _attachmentRows.Count != 0,
        "assistants.conversation.find" => CanFindOriginalConversation && _conversationSearchQuery.Trim().Length != 0,
        "assistants.conversation.find.open" or "assistants.conversation.find.clear" or "assistants.conversation.find.show" => CanFindOriginalConversation,
        "assistants.branch.create" or "assistants.branch.switch" => CanChangeConversationBranch,
        "assistants.conversation.stop" => CanStopOriginalReply,
        "assistants.send" => CanSend,
        "assistants.task.details" => CurrentTask != null,
        "assistants.task.primary" => CanOpenPrimaryFromTask,
        "assistants.task.start" => CanStartTask,
        "assistants.task.stop" => _snapshot.Work?.Controls?.CanStop == true && !Busy,
        "assistants.pause" => _snapshot.Work?.Controls?.CanPause == true && !Busy,
        "assistants.resume" => CanResume && !Busy,
        "assistants.task.recovery.review" => CanReviewOriginalColdTask,
        "assistants.task.recovery.resume" => CanRequestOriginalColdTask,
        "assistants.task.steer" or "assistants.task.queue" => CanSteer,
        "assistants.draft.save" => _snapshot.ConversationBinding is not null && !Busy,
        "assistants.configuration.open" => _snapshot.SelectedAssistant is not null && !Busy,
        "assistants.disable" or "assistants.enable" or "assistants.archive" or "assistants.restore" => CanChangeIdentityAvailability(command),
        "assistants.conversation.new" or "assistants.task.new" => CanNewConversation,
        "assistants.open" or "assistants.conversation.open" or "assistants.refresh" or "assistants.work.refresh" => !Busy,
        "assistants.home" or "assistants.legacy.open" => !Busy && !_streaming,
        "assistants.configuration.back" => _draft?.IsDirty != true && !Busy,
        "assistants.v10.refresh" => _v10Contract is not null && !Busy,
        "assistants.model.refresh" => CanRefreshConversationModels,
        "assistants.model.choose" => !_streaming && !Busy && _snapshot.Models.Count != 0,
        "assistants.computer.open" => _snapshot.ConversationBinding is not null && !Busy && !_streaming,
        "assistants.memory.open" => _snapshot.ConversationBinding is not null && !Busy && !_streaming,
        "assistants.resources.open" => _snapshot.SelectedAssistant is not null && !Busy,
        _ => false
    });

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (!IsCurrentOriginalRepeatAction(command, parameter)) return ValueTask.CompletedTask;
        if (IsActionAvailable(command) != true)
        {
            if (Current && !_unavailable && !_snapshot.IsRetiring)
                SetConversationStatus(_streaming
                    ? "Wait for the current reply to finish before using this action."
                    : "This Assistant action is currently unavailable.");
            return ValueTask.CompletedTask;
        }
        if (command.StartsWith("assistant.setup.", StringComparison.Ordinal))
        {
            _publish(() => { if (!cancellationToken.IsCancellationRequested) RunEditorCommand(command); });
            return ValueTask.CompletedTask;
        }
        if (command == "assistants.task.details")
        {
            var original = CurrentTask;
            _publish(() =>
            {
                if (cancellationToken.IsCancellationRequested || original == null ||
                    CurrentTask is not { } current || !SameTask(original, current)) return;
                _showTaskDetails = !_showTaskDetails;
                RefreshTaskProgress();
            });
            return ValueTask.CompletedTask;
        }
        if (command is "assistants.details" or "assistants.configuration.more")
        {
            _publish(() =>
            {
                if (command == "assistants.details") _showDeviceDetails = !_showDeviceDetails;
                else _extraIdentityFields = !_extraIdentityFields;
                Refresh();
            });
            return ValueTask.CompletedTask;
        }
        if (command == "assistants.v10.refresh")
            return RefreshV10ContractAsync(cancellationToken);
        if (command == "assistants.spaces.browse" && !ReferenceEquals(parameter, _spaceNavigationTarget))
            return ValueTask.CompletedTask;
        if (command is "assistants.workspace.toggle" or "assistants.workspace.close"
            or "assistants.navigation.open" or "assistants.navigation.close")
        {
            var target = CurrentNavigationTarget;
            var navigationCommand = command is "assistants.navigation.open" or "assistants.navigation.close";
            var identity = WorkRouteIdentity;
            if (target is not null && (navigationCommand ? ReferenceEquals(parameter, target) :
                parameter is AssistantIdentity actual && actual == identity))
                _publish(() =>
                {
                    if (cancellationToken.IsCancellationRequested || IsActionAvailable(command) != true ||
                        !ReferenceEquals(CurrentNavigationTarget, target) ||
                        !navigationCommand && WorkRouteIdentity != identity) return;
                    var focus = AssistantWorkFocus.WorkspaceToggle;
                    switch (command)
                    {
                        case "assistants.workspace.toggle":
                            _compactNavigationTarget = null;
                            if (identity is not { } workspaceIdentity) return;
                            if (_openAssistantWorkspaces.Add(workspaceIdentity)) focus = AssistantWorkFocus.WorkspaceClose;
                            else _openAssistantWorkspaces.Remove(workspaceIdentity);
                            break;
                        case "assistants.workspace.close":
                            if (identity is { } closedIdentity) _openAssistantWorkspaces.Remove(closedIdentity);
                            break;
                        case "assistants.navigation.open":
                            if (identity is { } navigationIdentity) _openAssistantWorkspaces.Remove(navigationIdentity);
                            _compactNavigationTarget = target;
                            focus = AssistantWorkFocus.NavigationClose;
                            break;
                        case "assistants.navigation.close":
                            _compactNavigationTarget = null;
                            focus = AssistantWorkFocus.NavigationToggle;
                            break;
                    }
                    PublishAssistantWorkspace();
                    WorkDisclosureChanged?.Invoke(target, focus);
                });
            return ValueTask.CompletedTask;
        }
        return _dispatch(command, parameter, cancellationToken);
    }

    private async ValueTask RefreshV10ContractAsync(CancellationToken cancellationToken)
    {
        if (_v10Contract is null) return;
        try
        {
            var projection = await _v10Contract.RefreshAsync("RefreshAssistantHome", cancellationToken);
            PublishV10Projection(projection);
        }
        catch (OperationCanceledException)
        {
            _publish(() => Refresh());
        }
        catch (Exception failure)
        {
            _publish(() =>
            {
                Set("V10AssistantAvailable", true);
                Set("V10AssistantStatus", "V10 Assistant contract refresh failed: " + failure.Message);
                Set("V10AssistantOutcome", "Previous Assistant UI remains available; retry refresh after resolving the failure.");
                Set("CanRefreshV10Assistant", true);
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            });
        }
    }

    private void PublishV10Projection(AssistantsV10ContractProjection? projection)
    {
        _publish(() =>
        {
            if (projection is { Available: true })
            {
                Set("V10AssistantAvailable", true);
                Set("V10AssistantStatus", projection.Status);
                Set("V10AssistantCatalogue", projection.Catalogue);
                Set("V10AssistantConversation", projection.Conversation);
                Set("V10AssistantConfiguration", projection.Configuration);
                Set("V10AssistantProactivity", projection.Proactivity);
                Set("V10AssistantLifecycle", projection.Lifecycle);
                Set("V10AssistantSecondaryConversations", projection.SecondaryConversations);
                Set("V10AssistantOutcome", projection.Outcome);
            }
            else
            {
                Set("V10AssistantAvailable", _v10Contract is not null);
                Set("V10AssistantStatus", "V10 Assistant contract owner is unavailable in this session.");
                Set("V10AssistantCatalogue", string.Empty);
                Set("V10AssistantConversation", string.Empty);
                Set("V10AssistantConfiguration", string.Empty);
                Set("V10AssistantProactivity", string.Empty);
                Set("V10AssistantLifecycle", string.Empty);
                Set("V10AssistantSecondaryConversations", string.Empty);
                Set("V10AssistantOutcome", string.Empty);
            }
            Set("CanRefreshV10Assistant", _v10Contract is not null && !Busy);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        });
    }

    private bool Busy => _buildBusy || _libraryBusy || _startingProfile || _conversationSearchBusy || _branchBusy || _attachmentBusy || _snapshot.IsLoading || _snapshot.IsSaving || _configurationInitializationBusy || _configurationModelsBusy;
    private bool CanNewConversation => _snapshot.SelectedAssistant is { Configuration.Enabled: true, Configuration.Archived: false } && !Busy && !_streaming;
    private bool CanStopOriginalReply => _streaming && !_replyStopPending && !Busy &&
        _originalChatStopObservation is { } actual && _snapshot.ConversationBinding is { } current &&
        current.Conversation.Id == actual.Binding.Conversation.Id && current.Definition.Identity == actual.Binding.Definition.Identity;
    private bool CanSend => !Busy && !_streaming && _selectedModel is not null && _prompt.Trim().Length != 0 &&
        _snapshot.Conversation?.Conversation.Kind == ConversationKind.Chat && IsIdentityEnabled;
    private bool CanStartTask => IsIdentityEnabled && !Busy && !_streaming && _selectedModel is not null && _prompt.Trim().Length != 0 &&
        _snapshot.Conversation?.Conversation.Kind == ConversationKind.Task && _snapshot.Conversation.CanonicalTask is null &&
        _snapshot.Work?.CanonicalTask is null;
    private bool CanResume => _snapshot.Work?.Controls is { } control &&
        (control.CanResumeUnstartedOriginal || control.CanResumeOriginalToolCheckpoint);
    private bool CanSteer => !_taskFollowUpBusy && !Busy && _prompt.Trim().Length != 0 && _snapshot.Work?.Controls is not null &&
        _snapshot.Work.CanonicalTask?.State is TaskExecutionLifecycle.Running or TaskExecutionLifecycle.WaitingSafeBoundary;

    private void Set(string key, object? value)
    {
        _publish(() => { if (Current) _values.Set(key, value); });
    }

    internal bool HasSecondaryConversationArchiveOwner { get; set; }

    internal enum AssistantWorkFocus { WorkspaceToggle, WorkspaceClose, NavigationToggle, NavigationClose, Home }
    private bool _compactWork;
    private NavigationTarget? _navigationTarget;
    private NavigationTarget? _compactNavigationTarget;
    private ISpaceNavigationTarget? _spaceNavigationTarget;
    private string _spaceHeadingName = "Assistant", _spaceHeadingIcon = "space-assistant";
    internal event Action<NavigationTarget, AssistantWorkFocus>? WorkDisclosureChanged;

    // A disclosure belongs to this exact route/identity presentation, including Home
    // before any Assistant is selected. It grants no conversation or resource authority.
    internal sealed record NavigationTarget(string Route, AssistantIdentity? Identity);
    internal NavigationTarget? CurrentNavigationTarget => HasAssistantNavigationRoute && _navigationTarget is { } target &&
        target.Route == _route && target.Identity == _snapshot.SelectedAssistant?.Identity ? target : null;
    internal bool HasAssistantNavigationRoute => Current && !_unavailable && !_snapshot.IsRetiring;
    internal interface ISpaceNavigationTarget { bool CanBrowse { get; } }
    internal void SetSpaceNavigationTarget(ISpaceNavigationTarget? target)
    {
        if (ReferenceEquals(_spaceNavigationTarget, target)) return;
        _spaceNavigationTarget = target;
        if (target is null) { _spaceHeadingName = "Assistant"; _spaceHeadingIcon = "space-assistant"; }
        PublishAssistantWorkspace();
    }

    internal void SetSpaceNavigationPresentation(ISpaceNavigationTarget target, string name, string iconKey)
    {
        if (!ReferenceEquals(_spaceNavigationTarget, target)) return;
        _spaceHeadingName = name; _spaceHeadingIcon = iconKey;
        Set("SpaceHeadingName", name);
        Set("SpaceHeadingIcon", iconKey);
        Set("SpaceHeadingAccessibleName", $"{name} · Browse Spaces");
        Set("HasSpaceNavigation", target.CanBrowse);
        Set("CanBrowseSpaces", target.CanBrowse);
    }

    internal bool IsAssistantNavigationOpen => _compactWork && CurrentNavigationTarget is { } target &&
        ReferenceEquals(_compactNavigationTarget, target);
    internal AssistantIdentity? VisibleWorkspaceIdentity => WorkRouteIdentity is { } identity &&
        _openAssistantWorkspaces.Contains(identity) ? identity : null;
    internal bool HasAssistantWorkRoute => _route == "work" && Current && !_unavailable && !_snapshot.IsRetiring;
    internal AssistantIdentity? WorkRouteIdentity => HasAssistantWorkRoute ? _snapshot.SelectedAssistant?.Identity : null;

    internal void SetAssistantWorkCompact(bool compact)
    {
        if (_compactWork == compact) return;
        _compactWork = compact;
        if (!compact) _compactNavigationTarget = null;
        // The retained native layout restores focus only if the old focused control becomes hidden.
        PublishAssistantWorkspace();
    }

    internal void DismissAssistantNavigationAfterOpen()
    {
        if (_compactNavigationTarget is not null)
        {
            _compactNavigationTarget = null;
            PublishAssistantWorkspace();
        }
        // A successful original open may first publish a null selection, which already hides the drawer.
        // Restore focus for the newly acknowledged identity through the same disclosure owner.
        if (_compactWork && CurrentNavigationTarget is { } target)
            WorkDisclosureChanged?.Invoke(target, VisibleWorkspaceIdentity is not null
                ? AssistantWorkFocus.WorkspaceClose : AssistantWorkFocus.NavigationToggle);
    }

    private void PublishAssistantWorkspace()
    {
        var closedOldNavigation = false;
        if (_navigationTarget is not { } current || current.Route != _route ||
            current.Identity != _snapshot.SelectedAssistant?.Identity)
        {
            closedOldNavigation = _compactNavigationTarget is not null;
            _navigationTarget = new(_route, _snapshot.SelectedAssistant?.Identity);
            _compactNavigationTarget = null;
        }
        var identity = WorkRouteIdentity;
        var canToggle = IsActionAvailable("assistants.workspace.toggle") == true;
        var open = VisibleWorkspaceIdentity is not null;
        var navigation = IsAssistantNavigationOpen;
        Set("WorkspaceAssistantIdentity", identity);
        Set("AssistantNavigationTarget", CurrentNavigationTarget);
        Set("SpaceNavigationTarget", _spaceNavigationTarget);
        Set("HasSpaceNavigation", _spaceNavigationTarget?.CanBrowse == true);
        Set("SpaceHeadingName", _spaceHeadingName);
        Set("SpaceHeadingIcon", _spaceHeadingIcon);
        Set("SpaceHeadingAccessibleName", $"{_spaceHeadingName} · Browse Spaces");
        Set("CanBrowseSpaces", IsActionAvailable("assistants.spaces.browse") == true);
        Set("CanToggleAssistantWorkspace", canToggle);
        Set("CanOpenAssistantNavigation", IsActionAvailable("assistants.navigation.open") == true);
        Set("CanOpenAssistantHome", IsActionAvailable("assistants.home") == true);
        Set("ShowAssistantNavigationToggle", _compactWork && HasAssistantWorkRoute);
        Set("ShowShellNavigationToggle", _compactWork && HasAssistantNavigationRoute && !HasAssistantWorkRoute);
        Set("ShowAssistantNavigationClose", _compactWork && navigation);
        Set("AssistantHomeSelected", _route == "home");
        Set("AssistantHomeNavigationWeight", _route == "home" ? "800" : "700");
        // The left list persists on wide layouts; only an explicitly open compact drawer replaces Workspace.
        // Publish the old panel inactive before publishing the replacement active.
        if (navigation)
        {
            Set("ShowAssistantWorkspace", false);
            Set("ShowAssistantWorkPane", false);
        }
        Set("ShowAssistantNavigation", HasAssistantNavigationRoute && (!_compactWork || navigation));
        if (!navigation)
        {
            Set("ShowAssistantWorkspace", open);
            Set("ShowAssistantWorkPane", open);
        }
        Set("AssistantWorkspaceToggleLabel", open ? "Hide details" : "Details");
        if (closedOldNavigation && _compactWork && CurrentNavigationTarget is { } next)
            WorkDisclosureChanged?.Invoke(next, open ? AssistantWorkFocus.WorkspaceClose : AssistantWorkFocus.NavigationToggle);
    }

    // Editing the draft changes only composer scalars. Keep unrelated source-issued rows
    // intact instead of sorting/reprojecting their Repeats on every character.
    private void RefreshPromptProjection()
    {
        var usable = !_unavailable && Current && !_snapshot.IsRetiring;
        Set("Prompt", Prompt);
        RefreshPromptActions(usable);
        RefreshConversationAvailability(usable);
        // The identity owner's archived/disabled guidance has the same final precedence
        // as a full snapshot refresh.
        RefreshIdentityAvailability();
    }

    private void RefreshPromptActions(bool usable)
    {
        Set("CanSend", usable && CanSend); Set("CanStartTask", usable && CanStartTask); Set("CanSteer", usable && CanSteer);
    }

    private void Refresh()
    {
        RefreshTaskProgress();
        RefreshAttachments();
        RefreshBuild();
        var selected = _snapshot.SelectedAssistant;
        var configuration = _draft?.Configuration;
        var usable = !_unavailable && Current && !_snapshot.IsRetiring;
        var v10 = _v10Contract?.Projection;
        Set("V10AssistantAvailable", _v10Contract is not null && (v10 is null || v10.Available));
        Set("V10AssistantStatus", v10?.Status ?? (_v10Contract is null ? string.Empty : "Canonical V10 Assistant contract has not loaded yet. Open or refresh this page."));
        Set("V10AssistantCatalogue", v10?.Catalogue ?? string.Empty);
        Set("V10AssistantConversation", v10?.Conversation ?? string.Empty);
        Set("V10AssistantConfiguration", v10?.Configuration ?? string.Empty);
        Set("V10AssistantProactivity", v10?.Proactivity ?? string.Empty);
        Set("V10AssistantLifecycle", v10?.Lifecycle ?? string.Empty);
        Set("V10AssistantSecondaryConversations", v10?.SecondaryConversations ?? string.Empty);
        Set("V10AssistantOutcome", v10?.Outcome ?? string.Empty);
        Set("CanRefreshV10Assistant", _v10Contract is not null && usable && !Busy);
        Set("CanReviewLegacy", IsActionAvailable("assistants.legacy.open") == true);
        Set("CanInspectMemory", IsActionAvailable("assistants.memory.open") == true); Set("ShowMemory", _route == "memory"); Set("ShowMiniComputer", _route == "mini-computer");
        Set("ShowLegacyMigration", _route == "migration");
        Set("ShowHome", _route == "home"); Set("ShowConfiguration", _route == "configuration"); Set("ShowWork", _route == "work");
        PublishAssistantWorkspace();
        Set("OverviewCardWidth", _overviewCardWidth);
        Set("Assistants", _snapshot.Assistants.Select(definition => new AssistantRow(definition.Identity,
            $"{Uri.EscapeDataString(definition.Identity.DenId)}/{Uri.EscapeDataString(definition.Identity.NamespaceId)}/{Uri.EscapeDataString(definition.Identity.DefinitionId)}", definition.Configuration.Name, definition.Configuration.Description,
            OverviewStatus(definition), usable && !Busy, definition.Configuration.IconResourceId)
            { CanViewProfile = usable && !Busy && !_streaming }).ToArray());
        Set("HasAssistants", _snapshot.Assistants.Count != 0);
        var primary = EffectivePrimary();
        Set("RecentConversations", _snapshot.Conversations.Where(conversation => !conversation.IsArchived || conversation.IsMain).OrderByDescending(conversation => conversation.IsMain).ThenByDescending(conversation => conversation.UpdatedAt).Take(8).Select(conversation => new ConversationRow(
            conversation.ConversationId, conversation.IsMain ? "Main conversation" : conversation.Title, selected?.Configuration.Name ?? "",
            conversation.UpdatedAt.ToLocalTime().ToString("g"), usable && !Busy, conversation.IsMain)).ToArray());
        Set("HasRecentConversations", _snapshot.Conversations.Any(conversation => !conversation.IsArchived || conversation.IsMain));
        Set("SelectedConversations", _snapshot.Conversations.OrderByDescending(conversation => conversation.IsMain)
            .ThenBy(conversation => conversation.IsArchived).ThenByDescending(conversation => conversation.UpdatedAt)
            .Select(conversation => new ConversationRow(
                conversation.ConversationId, conversation.IsMain ? "Main conversation" :
                    conversation.Title,
                selected?.Configuration.Name ?? "", conversation.UpdatedAt.ToLocalTime().ToString("g"),
                usable && !Busy && (!conversation.IsArchived || conversation.IsMain), conversation.IsMain)
            {
                IsPrimary = conversation.ConversationId == primary,
                CanSetPrimary = !conversation.IsArchived && (conversation.IsMain || conversation.IsOrdinarySecondary) &&
                    conversation.ConversationId != primary && !Busy && !_streaming,
                ArchiveIdentity = selected?.Identity,
                IsArchived = conversation.IsArchived,
                CanToggleArchive = HasSecondaryConversationArchiveOwner && usable && !Busy && !_streaming &&
                    !conversation.IsMain && conversation.IsOrdinarySecondary &&
                    (conversation.IsArchived || conversation.ConversationId != primary) &&
                    (_showProfile || _snapshot.ConversationBinding?.Conversation.Id != conversation.ConversationId)
            }).ToArray());
        Set("HasSelectedConversations", _snapshot.Conversations.Count != 0);
        RefreshProfile();
        var work = _snapshot.Work?.CanonicalTask;
        var active = work?.State is TaskExecutionLifecycle.Running or TaskExecutionLifecycle.WaitingSafeBoundary or TaskExecutionLifecycle.Blocked or TaskExecutionLifecycle.Suspended;
        Set("ActiveWork", active && work is not null ? new[] { new WorkRow(work.TaskId, work.PromptSummary, work.State.ToString(), false) } : Array.Empty<WorkRow>());
        Set("HasActiveWork", active);
        Set("SelectedWork", work is null ? Array.Empty<WorkRow>() : new[] { new WorkRow(work.TaskId, work.PromptSummary, work.State.ToString(), false) });
        Set("HasSelectedWork", work is not null);
        Set("Status", _snapshot.IsSaving ? "Saving…" : _snapshot.IsLoading ? "Loading…" : "");
        Set("HasWorkspaceStatus", _snapshot.IsSaving || _snapshot.IsLoading || _snapshot.Error is not null);
        Set("Error", _snapshot.Error ?? ""); Set("HasError", _snapshot.Error is not null);
        Set("DependencyStatus", string.Join(" · ", _snapshot.HostCapabilities.Where(capability => capability.State != AssistantSupportState.Available).Select(capability => capability.Reason)));
        Set("HasDependencyStatus", _snapshot.HostCapabilities.Any(capability => capability.State != AssistantSupportState.Available));
        RefreshHomeReadiness();
        Set("CanCreate", usable && !Busy && !_streaming); Set("CanRefresh", usable && !Busy);
        Set("SelectedAssistantName", selected?.Configuration.Name ?? "Assistant");
        Set("SelectedAssistantDescription", selected?.Configuration.Description ?? "");
        Set("SelectedAssistantActivity", work?.State.ToString() ?? "No current task selected.");
        Set("CanConfigure", usable && selected is not null && !Busy);
        Set("ShowProjectSelection", _projectChooserVisible); Set("ProjectChoices", _projectChooserVisible && _publishedProjectSearchRevision == _projectSearchRevision ? _projectRows : []); Set("HasProjectChoices", _projectRows.Count != 0);
        Set("ProjectSelectionTitle", _projectOpensDevelopment ? "Open this Task in Dev" : "Start a Task in a saved project");
        Set("ShowProjectLibrary", _projectChooserVisible && _projectLibraryAction != null);
        Set("ProjectLibraryAction", _projectLibraryAction ?? "");
        Set("CanAdvanceProjectLibrary", IsActionAvailable("assistants.project.library") == true);
        Set("ProjectSelectionStatus", _projectStatus); Set("ProjectSelectionMore", _hasMoreProjects ? "Older saved contexts are available." : "");
        Set("CompatiblePendingCreations", _compatiblePendingRows);
        Set("HasCompatiblePendingCreations", _compatiblePendingRows.Count != 0);
        Set("CanReadCompatiblePending", IsActionAvailable("assistants.project.pending.read") == true);
        Set("CanResumeCompatiblePending", IsActionAvailable("assistants.project.pending.resume") == true);
        Set("ProjectSearchText", _projectSearch); Set("CanSearchProjects", IsActionAvailable("assistants.project.search") == true);
        Set("CanReadOlderProjects", IsActionAvailable("assistants.project.older") == true);
        Set("CanNewProjectTask", IsActionAvailable("assistants.project.newtask") == true);
        Set("CanOpenDevelopment", IsActionAvailable("assistants.development.open") == true);
        Set("DevelopmentRouteStatus", _hasDevelopmentRoute ? "Dev opens only after the canonical owner confirms the SAME Task and project." : "The genuine native Dev route is unavailable here.");
        Set("CanChooseProject", IsActionAvailable("assistants.project.choose") == true); Set("CanCloseProjectSelection", IsActionAvailable("assistants.project.cancel") == true);
        Set("CanRefreshProjects", IsActionAvailable("assistants.project.refresh") == true);
        Set("HasPendingProjectCreation", _hasPendingProjectSubmission);
        Set("HasDeclinedProjectCreation", _hasSettledProjectRefusal);
        Set("PendingProjectCreationTitle", _pendingProjectSubmissionTitle);
        Set("CanRetryProjectCreation", IsActionAvailable("assistants.project.retry") == true);
        Set("CanNewConversation", usable && CanNewConversation); Set("CanRefreshWork", usable && _snapshot.ConversationBinding is not null && !Busy);
        Set("CanInspectResources", usable && selected is not null && !Busy);
        Set("CanPause", usable && _snapshot.Work?.Controls?.CanPause == true && !Busy);
        Set("CanResume", usable && CanResume && !Busy); Set("CanStop", usable && _snapshot.Work?.Controls?.CanStop == true && !Busy);
        Set("CanDelete", false);
        var creating = _draft?.Identity is null;
        Set("ShowDeviceDetails", _showDeviceDetails);
        Set("DeviceDetailsAction", _showDeviceDetails ? "Hide device details" : "Device details");
        Set("ShowIdentityFields", _extraIdentityFields);
        Set("IdentityAction", _extraIdentityFields ? "Hide details" : "Purpose and role");
        Set("ShowSavedSettings", !creating);
        Set("CreatingAssistant", creating);
        Set("ConfigurationTitle", creating ? "New assistant" : "Assistant settings");
        Set("ConfigurationIdentityLabel", creating
            ? "Start with a name. You can change the instructions and manage access later."
            : "Choose how this assistant works and what it can use.");
        Set("ShowDiscardDraft", _draft?.IsDirty == true);
        Set("DraftName", configuration?.Name ?? ""); Set("DraftDescription", configuration?.Description ?? "");
        Set("DraftPurpose", configuration?.Purpose ?? ""); Set("DraftInstructions", configuration?.Instructions ?? "");
        Set("DraftRole", configuration?.Role ?? "");
        Set("DraftAllowCloud", configuration?.Model.AllowCloud == true);
        Set("DraftAllowFallback", configuration?.Model.AllowFallback == true);
        RefreshMemoryConfiguration(configuration, usable);
        Set("ConfiguredModelLabel", string.IsNullOrWhiteSpace(configuration?.Model.ModelId)
            ? "Use the model selected in the toolbar."
            : _snapshot.Models.FirstOrDefault(model => model.Model.Name == configuration.Model.ModelId &&
                model.ProviderId == configuration.Model.ProviderId) is { } preferred
                ? "Preferred model · " + DisplayModel(preferred) : "Your preferred model is unavailable.");
        RefreshConfigurationModels(usable);
        Set("EffortChoices", Enum.GetValues<EffortLevel>().Select(effort => new EffortRow(effort.ToString(), effort,
            configuration?.Model.Effort == effort ? $"{effort} · selected" : effort.ToString(), usable && _draft is not null && !Busy)).ToArray());
        Set("CanEditConfiguration", usable && !Busy && _draft is not null); Set("CanLeaveConfiguration", _draft?.IsDirty != true && !Busy);
        Set("CanSaveConfiguration", usable && _draft is { CanSubmit: true, IsDirty: true } && !Busy && !_guideBusy && !_libraryBusy);
        RefreshEditor();
        Set("CanDiscardConfiguration", usable && _draft?.IsDirty == true && !Busy);
        Set("SaveConfigurationLabel", _snapshot.IsSaving ? "Saving…" : _draft?.Identity is null ? "Create Assistant" : "Save changes");
        Set("ConfigurationStatus", _draft?.IsDirty == true ? "Unsaved changes" : "");
        Set("ConfigurationError", _snapshot.Error switch
        {
            null => "",
            var reason when reason.Contains("model catalogue", StringComparison.OrdinalIgnoreCase)
                => "Couldn’t refresh the model list. Your saved choice is unchanged.",
            var reason when reason.Contains("SQLite", StringComparison.OrdinalIgnoreCase) ||
                reason.Contains("capability", StringComparison.OrdinalIgnoreCase)
                => "Couldn’t read your local library. Reopen Integrations and check access.",
            _ => "Couldn’t finish that change. Review the form and try again."
        });
        Set("HasConfigurationError", _snapshot.Error is not null);
        RefreshAvatarConfiguration();
        Set("EffectivePolicyLabel", string.Join(" · ", selected?.Capabilities.Select(capability => $"{capability.Feature}: {capability.State}") ?? []));
        Set("ConfigurationSettings", (selected?.Capabilities ?? []).Where(capability => capability.Feature != "Own Assistant memory").Select(capability => new SettingRow(capability.Feature, capability.Feature,
            $"{capability.Feature}: {capability.State}", capability.Reason, false)).ToArray());
        Set("Resources", (configuration?.KnowledgeResourceIds ?? selected?.Configuration.KnowledgeResourceIds ?? [])
            .Select(resource => new ResourceRow(resource, resource, "Configured reference; effective access is checked by Home.", false)).ToArray());
        if (!ReferenceEquals(_configurationProjectDraft, _draft) ||
            !ReferenceEquals(_configurationProjectReferences, configuration?.ProjectReferences))
        {
            _configurationProjectDraft = _draft; _configurationProjectReferences = configuration?.ProjectReferences;
            _configurationProjectRows = (configuration?.ProjectReferences ?? [])
                .Select((reference, index) => new ConfiguredProjectPreferenceRow(reference, index)).ToArray();
        }
        Set("ConfiguredDevelopmentProjects", _configurationProjectRows);
        Set("ConfigurationCapabilityRows", _configurationCapabilities.HasCurrentRows(_draft) ? _configurationCapabilities.Rows : []);
        Set("CanReadConfigurationCapabilities", IsActionAvailable("assistants.configuration.capabilities.read") == true);
        Set("CanChooseConfigurationCapability", IsActionAvailable("assistants.configuration.capability.choose") == true);
        Set("ConfigurationCapabilityStatus", _configurationCapabilities.Busy ? "Checking integrations…" :
            _configurationCapabilities.HasCurrentRows(_draft) ? !_configurationCapabilities.Rows.Any(row => row.CanChoose)
                ? "There are no integrations to select yet." : "Select any integration to toggle it."
            : "Review the tools and connected apps available to this assistant.");
        DisplayLibrary();
        RefreshConfigurationInitialization();
        Set("ConfiguredToolPreferences", (configuration?.ToolIds.Count ?? 0) + " saved tool preferences");
        Set("ConfiguredAppPreferences", (configuration?.ConnectedAppIds.Count ?? 0) + " saved connected App preferences");
        Set("CanReviewConfiguredProject", IsActionAvailable("assistants.configuration.project.review") == true);
        Set("ConfigurationProjectStatus", _draft?.Identity is null ? "Save the Assistant first, then choose development projects through their current source."
            : "Saved project references are preferences. Home rechecks current access for every use.");
        Set("CanAddResource", IsActionAvailable("assistants.resources.add") == true); Set("CanConfigureProactivity", false); Set("CanOpenMiniComputer", IsActionAvailable("assistants.computer.open") == true);
        RefreshProactivityConfiguration(configuration, usable);
        Set("ConversationTitle", _snapshot.Conversation?.Conversation.Title ?? "Start a conversation");
        Set("ConversationAvailability", _snapshot.ConversationBinding is null ? "Create or open a conversation for this Assistant." : "");
        Set("Models", _snapshot.Models.Select(model => new ModelRow($"{model.ProviderId}/{model.Model.Name}",
            DisplayModel(model), model)).ToArray());
        Set("HasModels", _snapshot.Models.Count != 0); Set("CanChooseModel", usable && !Busy && !_streaming);
        Set("SelectedModelLabel", _selectedModel is null
            ? !string.IsNullOrWhiteSpace(selected?.Configuration.Model.ModelId)
                ? $"Configured model unavailable: {selected.Configuration.Model.ModelId}. Choose an available model explicitly."
                : _appliedToolbarModel is not null
                    ? "The toolbar model is unavailable to this assistant. Choose an authorised model."
                    : "No authorised model is currently available."
            : DisplayModel(_selectedModel));
        Set("Prompt", Prompt); Set("CanEditPrompt", usable && _snapshot.ConversationBinding is not null && !_branchBusy && !_attachmentBusy);
        Set("OriginalChatStopInput", _originalChatStopObservation);
        Set("CanStopReply", usable && CanStopOriginalReply);
        Set("ShowStopReply", _streaming && _originalChatStopObservation is not null);
        Set("ReplyStopStatus", _replyStopStatus); Set("HasReplyStopStatus", _replyStopStatus.Length != 0);
        RefreshPromptActions(usable);
        Set("CanSaveDraft", usable && _snapshot.ConversationBinding is not null && !Busy);
        Set("SendLabel", _streaming ? "Responding…" : "Send");
        RefreshConversationAvailability(usable);
        RefreshIdentityAvailability();
        RefreshConversationBranches();
        RefreshConversationSearch();
        Set("AttachmentSummary", string.Join(" · ", _attachmentRows.Select(attachment => attachment.Name)));
        if (Current) ComposerChanged?.Invoke();
    }

    public sealed class ConfiguredProjectPreferenceRow
    {
        internal ConfiguredProjectPreferenceRow(HavenOS.Apps.Dev.DeveloperProjectReference original, int rowId)
        { Original = original; Id = rowId; }
        internal HavenOS.Apps.Dev.DeveloperProjectReference Original { get; }
        public int Id { get; }
        public string Name => "Saved development project " + (Id + 1);
        public string AvailabilityLabel => "Configured preference; review through its canonical project source and fresh Home READ.";
    }

    public sealed class CompatiblePendingRow
    {
        internal CompatiblePendingRow(AssistantCompatibleConversationCheckpoint original, int rowId)
        { Original = original; Id = rowId; }
        internal AssistantCompatibleConversationCheckpoint Original { get; }
        public int Id { get; }
        public string Title => Original.Title;
        public string Reason => Original.Reason;
    }

    public sealed class OriginalProjectRow
    {
        internal OriginalProjectRow(AssistantOriginalProjectCandidate original, int rowId) { Original = original; Id = rowId; }
        internal AssistantOriginalProjectCandidate Original { get; }
        public int Id { get; } // Per-catalogue display key only; candidate reference remains the original command input.
        public string Title => Original.Title;
    }

    public sealed record AssistantRow(AssistantIdentity Identity, string Id, string Name, string Description, string ActivityLabel, bool CanOpen,
        string? IconResourceId = null)
    {
        public bool CanViewProfile { get; init; } = CanOpen;
        public string AvatarKey => AssistantAvatarCatalogue.DisplayKey(IconResourceId, Name);
        public string AvatarLabel => "Assistant icon: " + AssistantAvatarCatalogue.Label(AvatarKey);
    }
    public sealed record ConversationRow(Guid Id, string Title, string AssistantName, string UpdatedLabel, bool CanOpen, bool IsMain = false)
    {
        internal bool IsPrimary { get; init; }
        internal bool CanSetPrimary { get; init; }
        public bool CanRemove => !IsArchived && CanToggleArchive;
        public bool IsProtected => IsMain;
        internal AssistantIdentity? ArchiveIdentity { get; init; }
        internal bool IsArchived { get; init; }
        internal bool CanToggleArchive { get; init; }
        internal string ArchiveLabel => IsArchived ? "Restore" : "Move to Trash";
    }
    public sealed record WorkRow(Guid Id, string Title, string StatusLabel, bool CanOpen);
    public sealed record SettingRow(string Id, string Category, string ChoiceLabel, string AvailabilityLabel, bool CanChoose);
    public sealed record ResourceRow(string Id, string Name, string AvailabilityLabel, bool CanReview);
    public sealed record ModelRow(string Id, string Label, AssistantModelChoice Original);
    public sealed record EffortRow(string Id, EffortLevel Original, string Label, bool CanChoose);
}
