using System.ComponentModel;
using System.Text.Json;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using NineToOne.Cui.AI;

namespace Haven.Desktop.Services;

/// <summary>
/// BUI-11/BUI-13 bridge between the shared CUI floating AI bar state
/// (<see cref="FloatingAiBarState"/>) and a Build workbench scene. The bar itself is the
/// single authored shared scene; this adapter only projects its typed state onto CUI
/// bindings/actions. No Build-specific copy of the bar markup or composer exists.
/// </summary>
internal sealed class DeveloperSharedAiBarBinding(FloatingAiBarState state, DeveloperWorkforceSession? team,
    Func<string>? contextLabel = null) : ICuiBindingContext,
    ICuiWritableBindingContext, ICuiRepeatItemBindingContext, ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged, IDisposable
{
    private readonly FloatingAiBarState _state = state ?? throw new ArgumentNullException(nameof(state));
    // Some hosts only offer local questions. They must not construct a
    // Workforce session, expose its switches or register an edit handler.
    private readonly DeveloperWorkforceSession? _team = team;
    internal DeveloperWorkforceSession Team => _team ?? throw new InvalidOperationException("This bar is read-only.");
    private bool ActiveTeam => _team?.Active == true;
    private IEnumerable<AppAiModelOption> Options => ActiveTeam ? Team.Options : _state.Models.Where(m => m.IsAvailable);
    internal void NotifyTeam() => OnStateChanged(this, EventArgs.Empty);
    internal void ClearDocument()
    {
        _showOptions = _choosing = false;
        Team.ResetDocument();
        _state.Collapse();
        _state.MarkPromoted();
    }
    private volatile bool _disposed;
    private bool _choosing, _showOptions;
    private bool Simple => contextLabel is not null;
    private bool CanShowMore => _team is { Locked: false, Busy: false } && Simple && !Streaming;
    private bool NeedsModel => CanShowMore && !ActiveTeam && !_showOptions && !_choosing &&
        (_state.ModelSelection is not { } selected || !_state.Models.Any(m => m.IsAvailable && m.Id == selected.ModelId));
    internal AppAiModelOption? ChosenModel { get; private set; }
    private int _refreshQueued;
    private bool Streaming => _state.RequestState is AppAiRequestState.CapturingContext or AppAiRequestState.Generating
        or AppAiRequestState.WaitingForApproval or AppAiRequestState.ExecutingAction;

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        value = _team?.Item(item, path);
        if (value != null) return true;
        if (item is not AppAiModelOption model || !Options.Any(m => ReferenceEquals(m, model)) || !model.IsAvailable) return false;
        value = path switch
        {
            "Id" => model.Id,
            "Label" => model.DisplayName + (model.IsLocal ? " · local" : " · cloud"),
            "Selected" => ActiveTeam ? Team.Selected(model) : model.Id == _state.ModelSelection?.ModelId,
            _ => null
        };
        return value != null;
    }
    public bool TrySetItemValue(object item, string path, object? value) => false;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Attach()
    {
        _state.Changed += OnStateChanged;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _team?.Stop();
        _state.Changed -= OnStateChanged;
    }

    private void OnStateChanged(object? sender, EventArgs args)
    {
        if (_disposed || Interlocked.Exchange(ref _refreshQueued, 1) != 0) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            if (!_disposed) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        });
    }

    public bool TryGetValue(string path, out object? value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_team is null && path.StartsWith("Workforce", StringComparison.Ordinal))
        {
            value = path is "WorkforceSeats" or "WorkforceReports" ? Array.Empty<object>() : false;
            return true;
        }
        value = path switch
        {
            "CanShowMore" => CanShowMore,
            "ShowOptions" => _team is not null && (!Simple || _showOptions && CanShowMore),
            "NeedsModel" => _team is null ? !Streaming : NeedsModel,
            "ReadLabel" => Simple ? "Ask" : "Read-only",
            "EditLabel" => Simple ? "Suggest edit" : "Edit",
            "SingleAi" => !ActiveTeam,
            "ShowAiComposer" => !ActiveTeam || Team.Value("WorkforceComposer") is true,
            "AccessModeLabel" => _state.AccessModeLabel,
            "IsReadOnly" => !ActiveTeam && _state.IsReadOnly,
            "IsWriteMode" => _state.IsWriteMode,
            "CanRequestWrite" => IsActionAvailable("SetWriteMode") == true,
            "HasResponse" => !ActiveTeam && !string.IsNullOrEmpty(_state.Response),
            "IsIdle" => !Streaming && _team?.Busy != true,
            "ChoosingModel" => ActiveTeam ? Team.Choosing : _choosing,
            "AvailableModels" => Options.ToArray(),
            "NoModels" => !Options.Any(),
            "ModelPickerLabel" => _state.ModelSelection is { } selection &&
                _state.Models.FirstOrDefault(m => m.IsAvailable && m.Id == selection.ModelId) is { } active
                ? active.DisplayName : "Choose model",
            "ModelPickerAvailable" => _state.ModelPickerAvailable,
            "IsCollapsed" => _state.Mode == FloatingAiBarMode.Collapsed,
            "IsExpanded" => _state.Mode != FloatingAiBarMode.Collapsed,
            "ContextLabel" when Simple && _team?.QuickEdit == true => Team.Locked && !Team.Busy ? "Review edit" : "Suggest an edit",
            "ContextLabel" when ActiveTeam => Team.Caption,
            "ContextLabel" when contextLabel is not null => contextLabel(),
            "ContextLabel" => string.IsNullOrWhiteSpace(_state.ContextLabel) ? "Ask AI" : _state.ContextLabel,
            "Prompt" => _state.Prompt,
            "RequestStateLabel" => _state.RequestStateLabel,
            "Response" => _state.Response,
            "Error" => _state.Error,
            "IsStreaming" => _state.RequestState is AppAiRequestState.CapturingContext or AppAiRequestState.Generating
                or AppAiRequestState.WaitingForApproval or AppAiRequestState.ExecutingAction,
            "HasError" => !ActiveTeam && !string.IsNullOrWhiteSpace(_state.Error),
            "HasPendingActionAudit" => _state.HasPendingActionAudit,
            "HasUnconfirmedActionAudit" => _state.HasUnconfirmedActionAudit,
            _ => _team?.Value(path)
        };
        return value is not null || path is "ContextLabel" or "Error";
    }

    public bool TrySetValue(string path, object? value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (path != "Prompt" || value is not string text || ActiveTeam && Team.Locked) return false;
        _state.Prompt = text;
        return true;
    }

    public bool? IsActionAvailable(string command)
    {
        if (_disposed) return false;
        if (command.StartsWith("Team", StringComparison.Ordinal)) return !Streaming && _team?.Allowed(command) == true;
        if (ActiveTeam && command == "SetReadOnly") return !Streaming && Team.Allowed("TeamReadOnly");
        if (ActiveTeam && command is "Submit" or "ToggleModels" or "SelectNextModel") return false;
        if (ActiveTeam && Team.Locked && command is "ChooseModel" or "RefreshModels") return false;
        return command switch
        {
            "MoreOptions" => CanShowMore,
            "SetWriteMode" => false, // These three actions do not include an edit owner.
            "SetReadOnly" or "ChooseModel" or "ToggleModels" or "RefreshModels" => !Streaming,
            "SelectNextModel" => _state.ModelPickerAvailable,
            "Expand" => _state.Mode == FloatingAiBarMode.Collapsed,
            "Collapse" => _state.Mode != FloatingAiBarMode.Collapsed && !Streaming && _team?.Busy != true,
            "Submit" => !string.IsNullOrWhiteSpace(_state.Prompt),
            "Cancel" => _state.RequestState is AppAiRequestState.CapturingContext or AppAiRequestState.Generating
                or AppAiRequestState.WaitingForApproval or AppAiRequestState.ExecutingAction,
            "FinishActionAudit" => _state.HasPendingActionAudit,
            _ => false
        };
    }

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (command.StartsWith("Team", StringComparison.Ordinal))
        {
            if (IsActionAvailable(command) != true) return;
            _choosing = false;
            if (Simple && command is "TeamEdit" or "TeamToggle" or "TeamEditPicker" or "TeamReset") _showOptions = false;
            await Team.DispatchAsync(command, parameter, cancellationToken);
            OnStateChanged(this, EventArgs.Empty);
            return;
        }
        if (IsActionAvailable(command) != true)
            throw new InvalidOperationException("This shared AI bar action is unavailable.");
        switch (command)
        {
            case "MoreOptions":
                _showOptions = !_showOptions;
                _choosing = false;
                OnStateChanged(this, EventArgs.Empty);
                break;
            case "SetReadOnly":
                _showOptions = false;
                _choosing = false;
                if (ActiveTeam) await Team.DispatchAsync("TeamReadOnly", null, cancellationToken);
                _state.SetReadOnly();
                OnStateChanged(this, EventArgs.Empty);
                break;
            case "SetWriteMode": _state.SetWriteMode(); break;
            case "SelectNextModel": await _state.SelectNextModelAsync(cancellationToken).ConfigureAwait(false); break;
            case "Expand":
                await _state.ExpandAsync(cancellationToken).ConfigureAwait(false);
                break;
            case "Collapse": _showOptions = _choosing = false; _state.Minimise(); break;
            case "ToggleModels":
                _showOptions = false;
                _choosing = !_choosing;
                OnStateChanged(this, EventArgs.Empty);
                break;
            case "RefreshModels":
                if (ActiveTeam) await Team.RefreshCloudAsync(cancellationToken);
                await _state.RefreshModelsAsync(cancellationToken).ConfigureAwait(false);
                break;
            case "ChooseModel" when ActiveTeam:
                if (parameter is AppAiModelOption item && Options.Any(m => ReferenceEquals(m, item))) Team.Select(item);
                break;
            case "ChooseModel":
                if (!_choosing || parameter is not AppAiModelOption choice || !choice.IsAvailable ||
                    !_state.Models.Any(m => ReferenceEquals(m, choice))) return;
                if (await _state.SelectModelAsync(choice.Id, cancellationToken))
                {
                    ChosenModel = choice;
                    _choosing = false;
                    OnStateChanged(this, EventArgs.Empty);
                }
                break;
            case "Submit": await _state.SubmitAsync(cancellationToken).ConfigureAwait(false); break;
            case "Cancel": _state.Cancel(); break;
            case "FinishActionAudit": await _state.FinishActionAuditAsync(cancellationToken).ConfigureAwait(false); break;
            default: throw new InvalidOperationException("Unknown shared AI bar action.");
        }
    }
}

/// <summary>
/// BUI-13 context for the shared bar in Build: exact project, open file, selected CUI
/// element and diagnostics of the CURRENT draft. Captured fresh per request by the page;
/// carries no secrets and no unrelated production state.
/// </summary>
internal sealed class DeveloperAppAiContext(Func<AppAiContextSnapshot> capture) : IAppAiContext
{
    public ValueTask<AppAiContextSnapshot> CaptureAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new(capture());
    }
}

/// <summary>
/// Typed Build actions offered to the shared bar. Every action executes through the
/// workbench's real dispatch paths (authorized source open / draft preview / inspect);
/// there is no direct file write and no simulated success. Write-mode source changes
/// remain available only through the workbench's existing reviewed edit owners, never
/// through this read/navigation surface.
/// </summary>
internal sealed class DeveloperAppAiActions(
    Func<string, CancellationToken, Task<AppAiActionResult>> openFile,
    Func<JsonElement> inspect,
    Func<CancellationToken, Task<AppAiActionResult>> refreshPreview) : IAppAiActions
{
    private static AppAiActionDescriptor ReadOnly(string id, string name, string description, string schema) => new(
        id, name, description, AppAiActionRisk.ReadOnly, RequiresReview: false, schema,
        RequiresPermission: false, IsMutation: false, IsReversible: true, HasExternalSideEffects: false,
        ImpactUnknown: false);

    public IReadOnlyList<AppAiActionDescriptor> Actions { get; } =
    [
        ReadOnly("build.inspect", "Inspect current Build draft",
            "Return the exact open project file, selected element and current diagnostics.",
            """{"type":"object","properties":{}}"""),
        ReadOnly("build.openFile", "Open source file in Build",
            "Open a registered source file inside the current project in its Haven Build tab.",
            """{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}"""),
        ReadOnly("build.refreshPreview", "Refresh 9UI draft preview",
            "Recompile and show the current 9UI draft preview without saving or running the app.",
            """{"type":"object","properties":{}}""")
    ];

    public async ValueTask<AppAiActionResult> ExecuteAsync(AppAiActionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            return request.ActionId switch
            {
                "build.inspect" => AppAiActionResult.Success("Current Build draft inspected.", inspect()),
                "build.openFile" => await openFile(ReadPath(request.Arguments), cancellationToken).ConfigureAwait(false),
                "build.refreshPreview" => await refreshPreview(cancellationToken).ConfigureAwait(false),
                _ => AppAiActionResult.Rejected("Unknown Build action.", "unknown-action")
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            return AppAiActionResult.Rejected("The Build action could not complete: " + error.Message, "build-action-failed", canRetry: true);
        }
    }

    private static string ReadPath(JsonElement arguments)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty("path", out var path) ||
            path.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(path.GetString()))
            throw new InvalidOperationException("A project-relative source path is required.");
        return path.GetString()!;
    }
}
