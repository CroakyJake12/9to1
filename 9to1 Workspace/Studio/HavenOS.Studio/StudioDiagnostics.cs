using NineToOne.Dulche.Training;

namespace HavenOS.AIStudio;

// The standalone diagnostics adapter is never linked into the hosted editor.
public sealed partial class StudioCuiBindings
{
    private readonly StudioEngineCheckController? _engine;
    private Task? _engineAction;
    public StudioCuiBindings(AIStudioApi api, StudioEngineCheckController engine, IStudioFileDialogs files,
        Action<Action> publish, bool debugMode = false) : this(api, files, publish)
    {
        _engine = engine;
        _engineEnabled = debugMode;
        if (debugMode) _engine.Changed += EngineChanged;
    }

    private void EngineChanged(StudioEngineCheckState state) => _publish(Notify);

    partial void ReadEngine(string path, ref object? value)
    {
        if (_engine is null) return;
        var engine = _engine.State;
        value = path switch
        {
            "EngineTitle" => StudioEngineCheckState.Title, "EngineDescription" => StudioEngineCheckState.Description,
            "EngineReady" => engine.Ready is null ? "Readiness has not been checked." : engine.Ready.Value ? "Local CPU self-check is available." : "Local CPU self-check is unavailable or awaiting resources.",
            "EngineError" => engine.Error ?? "", "EngineUnknown" => engine.OutcomeUnknown,
            "EngineSummary" => engine.Selected is null ? "Choose a retained attempt or run a self-check."
                : $"{engine.Selected.Status} · updates: {engine.Selected.CompletedUpdates?.ToString() ?? "unknown"} · verified artifacts: {engine.Selected.Artifacts.Count}",
            "EngineReason" => engine.Selected?.Reason ?? "", "EnginePausePending" => engine.PauseRequested,
            "CanEngineRun" => !_closed && engine.CanLaunch, "CanEnginePause" => !_closed && engine.CanPause,
            "CanEngineRecover" => !_closed && engine.CanCheckRecovery, "CanEngineMore" => !_closed && engine.Next is not null,
            "EngineRows" => engine.History.Select(item => new StudioCuiRow(item.Identity.AttemptId.ToString("D"), "attempt",
                item.Status + " · " + item.Identity.AttemptId.ToString("D"),
                $"Updates: {item.CompletedUpdates?.ToString() ?? "unknown"} · artifacts: {item.Artifacts.Count}", item.Identity)).ToArray(),
            _ => null
        };
    }

    partial void RequestEngine(string command, object? parameter, CancellationToken token, ref Task? operation)
    {
        if (_engine is null || !_engineEnabled) return;
        switch (command)
        {
            case "EngineRun" when _engine.State.CanLaunch:
                _engineAction = ObserveEngineAsync(_engine.LaunchAsync(token));
                break;
            case "EngineRecover" when _engine.State.CanCheckRecovery:
                _engineAction = ObserveEngineAsync(_engine.CheckRecoveryAsync(token));
                break;
            case "EngineRefresh": operation = _engine.RefreshAsync(token); break;
            case "EnginePause": operation = _engine.PauseAsync(token); break;
            case "EngineMore": operation = _engine.LoadMoreAsync(token); break;
            case "SelectAttempt" when parameter is StudioCuiRow { Identity: LocalTrainingAttempt attempt }:
                operation = _engine.SelectAsync(attempt, token);
                break;
        }
    }

    private async Task ObserveEngineAsync(Task operation)
    {
        try { await operation.ConfigureAwait(false); }
        catch (Exception error) { _publish(() => Notice("Self-check status unavailable", error.Message)); }
    }

    partial void CloseEngine(ref Task? operation) => operation = CloseDiagnosticsAsync();

    private async Task CloseDiagnosticsAsync()
    {
        if (_engine is null) return;
        _engine.Changed -= EngineChanged;
        await _engine.DisposeAsync();
        if (_engineAction is not null) await _engineAction;
    }
}
