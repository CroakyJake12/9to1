using System.ComponentModel;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using HavenOS.Apps.Spaces.Atlas;

namespace HavenOS.Apps.Spaces.UI.Atlas;

internal sealed class MapRepeatItem
{
    private readonly IReadOnlyDictionary<string, object?> _values;
    public MapRepeatItem(IReadOnlyDictionary<string, object?> values) => _values = values;
    public bool TryGetValue(string path, out object? value) => _values.TryGetValue(path, out value);
}

public abstract class SpacesAtlasCuiBindingsBase : ICuiBindingContext, ICuiRepeatItemBindingContext, ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged
{
    private readonly Func<string, object?, CancellationToken, ValueTask>? _dispatch;

    protected SpacesAtlasCuiBindingsBase(Func<string, object?, CancellationToken, ValueTask>? dispatch) =>
        _dispatch = dispatch;

    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    public abstract bool TryGetValue(string path, out object? value);

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (item is MapRepeatItem map) return map.TryGetValue(path, out value);
        value = null;
        return false;
    }

    public bool TrySetItemValue(object item, string path, object? value) => false;
    public abstract bool? IsActionAvailable(string command);

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (_dispatch is null || IsActionAvailable(command) != true)
            throw new InvalidOperationException($"Spaces Atlas command '{command}' is unavailable.");
        await _dispatch(command, parameter, cancellationToken);
    }

    protected bool HasDispatcher => _dispatch is not null;
}

public sealed class SpacesSubagentsCuiBindings : SpacesAtlasCuiBindingsBase
{
    private readonly Func<SpacesSubagentsState> _state;
    public SpacesSubagentsCuiBindings(Func<SpacesSubagentsState> state, Func<string, object?, CancellationToken, ValueTask>? dispatch = null)
        : base(dispatch) => _state = state ?? throw new ArgumentNullException(nameof(state));

    public override bool TryGetValue(string path, out object? value)
    {
        var s = _state();
        value = path switch
        {
            "subagents.title" => s.Title,
            "subagents.summary" => s.Summary,
            "subagents.hasItems" => s.Items.Count > 0,
            "subagents.items" => s.Items.Select(a => new MapRepeatItem(new Dictionary<string, object?>
            {
                ["id"] = a.Id,
                ["name"] = a.Name,
                ["responsibility"] = a.Responsibility,
                ["scopeSummary"] = a.ScopeSummary,
                ["outputSummary"] = a.OutputSummary,
                ["state"] = a.State,
                ["canStop"] = HasDispatcher && a.CanStop
            })).ToArray(),
            _ => null
        };
        return value is not null;
    }

    public override bool? IsActionAvailable(string command) => command switch
    {
        "subagents.open-detail" or "subagents.stop" or "subagents.refresh" => HasDispatcher,
        _ => null
    };
}

public sealed class SpacesSubagentDetailCuiBindings : SpacesAtlasCuiBindingsBase
{
    private readonly Func<SpacesSubagentDetailState> _state;
    public SpacesSubagentDetailCuiBindings(Func<SpacesSubagentDetailState> state, Func<string, object?, CancellationToken, ValueTask>? dispatch = null)
        : base(dispatch) => _state = state ?? throw new ArgumentNullException(nameof(state));

    public override bool TryGetValue(string path, out object? value)
    {
        var s = _state();
        value = path switch
        {
            "detail.id" => s.Id,
            "detail.name" => s.Name,
            "detail.state" => s.State,
            "detail.brief" => s.Brief,
            "detail.grantedInputs" => s.GrantedInputs,
            "detail.allowedOutputs" => s.AllowedOutputs,
            "detail.budgetSummary" => s.BudgetSummary,
            "detail.canStop" => HasDispatcher && s.CanStop,
            "detail.canRetry" => HasDispatcher && s.CanRetry,
            "detail.events" => s.Events.Select(e => new MapRepeatItem(new Dictionary<string, object?>
            {
                ["id"] = e.Id,
                ["summary"] = e.Summary,
                ["timestamp"] = e.Timestamp
            })).ToArray(),
            _ => null
        };
        return value is not null;
    }

    public override bool? IsActionAvailable(string command) => command switch
    {
        "subagent-detail.stop" => HasDispatcher && _state().CanStop,
        "subagent-detail.retry" => HasDispatcher && _state().CanRetry,
        "subagent-detail.back" => HasDispatcher,
        _ => null
    };
}

// SpacesAssumptionsCuiBindings intentionally omitted: the canonical
// Assumptions Bank lives in the task-record widget
// (SpaceTaskWidgetPage.Assumptions.cs). See SpacesAtlasSurfaceCuiDocuments.

public sealed class SpacesWorkLogCuiBindings : SpacesAtlasCuiBindingsBase
{
    private readonly Func<string> _summary;
    private readonly Func<IReadOnlyList<SpacesWorkLogEntry>> _entries;
    public SpacesWorkLogCuiBindings(Func<string> summary, Func<IReadOnlyList<SpacesWorkLogEntry>> entries, Func<string, object?, CancellationToken, ValueTask>? dispatch = null)
        : base(dispatch)
    {
        _summary = summary ?? throw new ArgumentNullException(nameof(summary));
        _entries = entries ?? throw new ArgumentNullException(nameof(entries));
    }

    public override bool TryGetValue(string path, out object? value)
    {
        var list = _entries();
        value = path switch
        {
            "worklog.summary" => _summary(),
            "worklog.hasItems" => list.Count > 0,
            "worklog.items" => list.Select(e => new MapRepeatItem(new Dictionary<string, object?>
            {
                ["id"] = e.Id,
                ["title"] = e.Title,
                ["meta"] = e.Meta,
                ["status"] = e.Status
            })).ToArray(),
            _ => null
        };
        return value is not null;
    }

    public override bool? IsActionAvailable(string command) => command switch
    {
        "work-log.inspect" => HasDispatcher,
        _ => null
    };
}

public sealed class SpacesGeneratedFilesCuiBindings : SpacesAtlasCuiBindingsBase
{
    private readonly Func<IReadOnlyList<SpacesGeneratedFileReceipt>> _files;
    public SpacesGeneratedFilesCuiBindings(Func<IReadOnlyList<SpacesGeneratedFileReceipt>> files, Func<string, object?, CancellationToken, ValueTask>? dispatch = null)
        : base(dispatch) => _files = files ?? throw new ArgumentNullException(nameof(files));

    public override bool TryGetValue(string path, out object? value)
    {
        var list = _files();
        value = path switch
        {
            "files.hasItems" => list.Count > 0,
            "files.items" => list.Select(f => new MapRepeatItem(new Dictionary<string, object?>
            {
                ["id"] = f.Id,
                ["title"] = f.Title,
                ["meta"] = f.Meta,
                ["canOpen"] = HasDispatcher && f.CanOpen,
                ["canDownload"] = HasDispatcher && f.CanDownload
            })).ToArray(),
            _ => null
        };
        return value is not null;
    }

    public override bool? IsActionAvailable(string command) => command switch
    {
        "generated-files.open" or "generated-files.download" => HasDispatcher,
        _ => null
    };
}

public sealed class SpacesExportRecoveryCuiBindings : SpacesAtlasCuiBindingsBase
{
    private readonly Func<SpacesExportFailureRecord> _record;
    public SpacesExportRecoveryCuiBindings(Func<SpacesExportFailureRecord> record, Func<string, object?, CancellationToken, ValueTask>? dispatch = null)
        : base(dispatch) => _record = record ?? throw new ArgumentNullException(nameof(record));

    public override bool TryGetValue(string path, out object? value)
    {
        var r = _record();
        value = path switch
        {
            "recovery.artifactId" => r.ArtifactId,
            "recovery.title" => r.Title,
            "recovery.errorSummary" => $"{r.Format} export failed: {r.ErrorMessage}",
            "recovery.targetSummary" => $"Target: {r.TargetPath} · Source revision r{r.SourceRevision}",
            "recovery.preservationNote" => r.NativeArtifactPreserved
                ? "The saved native artifact remains intact and unchanged. Retry operates on the same document revision."
                : "Native artifact availability has not been confirmed.",
            "recovery.canRetry" => HasDispatcher && r.CanRetry,
            "recovery.canSaveCopy" => HasDispatcher && r.CanSaveCopy,
            "recovery.canOpenNative" => HasDispatcher && r.CanOpenNative && r.NativeArtifactPreserved,
            _ => null
        };
        return value is not null;
    }

    public override bool? IsActionAvailable(string command) => command switch
    {
        "export-recovery.retry" => HasDispatcher && _record().CanRetry,
        "export-recovery.save-copy" => HasDispatcher && _record().CanSaveCopy,
        "export-recovery.open-native" => HasDispatcher && _record().CanOpenNative && _record().NativeArtifactPreserved,
        _ => null
    };
}

public sealed class SpacesLiveArtifactWorkingCuiBindings : SpacesAtlasCuiBindingsBase
{
    private readonly Func<SpacesLiveArtifactWorkingState> _state;
    private readonly string _prefix;
    public SpacesLiveArtifactWorkingCuiBindings(string prefix, Func<SpacesLiveArtifactWorkingState> state, Func<string, object?, CancellationToken, ValueTask>? dispatch = null)
        : base(dispatch)
    {
        _prefix = prefix;
        _state = state ?? throw new ArgumentNullException(nameof(state));
    }

    public override bool TryGetValue(string path, out object? value)
    {
        var s = _state();
        value = path switch
        {
            "working.artifactId" => s.ArtifactId,
            "working.title" => s.Title,
            "working.statusSummary" => s.StatusSummary,
            "working.activeCursorSummary" => s.ActiveCursorSummary,
            "working.canSteer" => HasDispatcher && s.CanSteer,
            "working.canOpen" => HasDispatcher && s.CanOpen,
            "working.items" => s.Items.Select(i => new MapRepeatItem(new Dictionary<string, object?>
            {
                ["id"] = i.Id,
                ["label"] = i.Label,
                ["detail"] = i.Detail
            })).ToArray(),
            _ => null
        };
        return value is not null;
    }

    public override bool? IsActionAvailable(string command)
    {
        if (command == $"{_prefix}.steer") return HasDispatcher && _state().CanSteer;
        if (command == $"{_prefix}.open") return HasDispatcher && _state().CanOpen;
        return null;
    }
}
