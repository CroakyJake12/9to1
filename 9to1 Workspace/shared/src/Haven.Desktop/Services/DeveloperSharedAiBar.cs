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
internal sealed class DeveloperSharedAiBarBinding(FloatingAiBarState state) : ICuiBindingContext,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged, IDisposable
{
    private readonly FloatingAiBarState _state = state ?? throw new ArgumentNullException(nameof(state));
    private bool _disposed;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Attach()
    {
        _state.Changed += OnStateChanged;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _state.Changed -= OnStateChanged;
    }

    private void OnStateChanged(object? sender, EventArgs args) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    public bool TryGetValue(string path, out object? value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        value = path switch
        {
            "AccessModeLabel" => _state.AccessModeLabel,
            "ModelPickerLabel" => _state.ModelPickerLabel,
            "ModelPickerAvailable" => _state.ModelPickerAvailable,
            "IsCollapsed" => _state.Mode == FloatingAiBarMode.Collapsed,
            "IsExpanded" => _state.Mode != FloatingAiBarMode.Collapsed,
            "ContextLabel" => _state.ContextLabel,
            "Prompt" => _state.Prompt,
            "RequestStateLabel" => _state.RequestStateLabel,
            "Response" => _state.Response,
            "Error" => _state.Error,
            "IsStreaming" => _state.RequestState is AppAiRequestState.CapturingContext or AppAiRequestState.Generating
                or AppAiRequestState.WaitingForApproval or AppAiRequestState.ExecutingAction,
            "HasError" => !string.IsNullOrWhiteSpace(_state.Error),
            "HasPendingActionAudit" => _state.HasPendingActionAudit,
            "HasUnconfirmedActionAudit" => _state.HasUnconfirmedActionAudit,
            _ => null
        };
        return value is not null || path is "ContextLabel" or "Error";
    }

    public bool TrySetValue(string path, object? value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (path != "Prompt" || value is not string text) return false;
        _state.Prompt = text;
        return true;
    }

    public bool? IsActionAvailable(string command)
    {
        if (_disposed) return false;
        return command switch
        {
            "SetReadOnly" => !_state.IsReadOnly,
            "SetWriteMode" => !_state.IsWriteMode,
            "SelectNextModel" => _state.ModelPickerAvailable,
            "Expand" => _state.Mode == FloatingAiBarMode.Collapsed,
            "Collapse" => _state.Mode != FloatingAiBarMode.Collapsed,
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
        if (IsActionAvailable(command) != true)
            throw new InvalidOperationException("This shared AI bar action is unavailable.");
        switch (command)
        {
            case "SetReadOnly": _state.SetReadOnly(); break;
            case "SetWriteMode": _state.SetWriteMode(); break;
            case "SelectNextModel": await _state.SelectNextModelAsync(cancellationToken).ConfigureAwait(false); break;
            case "Expand":
                _state.Expand();
                await _state.RefreshModelsAsync(cancellationToken).ConfigureAwait(false);
                await _state.RefreshContextAsync(cancellationToken).ConfigureAwait(false);
                break;
            case "Collapse": _state.Collapse(); break;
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
        ReadOnly("build.refreshPreview", "Refresh CUI draft preview",
            "Recompile and show the current CUI draft preview without saving or running the app.",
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
