#if !ANDROID
using Avalonia.Threading;
using Haven.Application.Automations;

namespace Haven.Desktop.Views.Pages.Automations;

internal sealed partial class OriginalAutomationLibraryBindings
{
    private sealed record GraphTestTarget(RowTarget Row, ICanonicalAutomationOriginalGraphEditSession Session,
        long Epoch, long LocalRevision, Guid GraphId);
    private sealed record GraphTestRow(string Key, string Title, string Detail);
    private ICanonicalAutomationOriginalGraphTestSource? _graphTests => _writer as ICanonicalAutomationOriginalGraphTestSource;
    private GraphTestTarget? _graphTestTarget;
    private ICanonicalAutomationOriginalGraphTestObservation? _graphTestObservation;
    private IReadOnlyList<GraphTestRow> _graphTestRows = [];
    private string _graphTestStatus = "Test the current local draft with simulated actions. No external inputs are read.";

    private bool GraphTestTargetIsCurrent(GraphTestTarget target) => !_retiring && !_work.IsRetiring &&
        ReferenceEquals(_graphTestTarget, target) && target.Epoch == _epoch &&
        ReferenceEquals(_selectedTarget, target.Row) && ReferenceEquals(_graphEditRow, target.Row) &&
        ReferenceEquals(_graphEditSession, target.Session) && HasCurrentGraphEditor && !GraphValueChanged &&
        target.Session.CanEdit && target.Session.LocalRevision == target.LocalRevision &&
        target.Session.CurrentDraft.GraphId == target.GraphId;
    private bool HasCurrentGraphTest => _graphTestTarget is { } target && GraphTestTargetIsCurrent(target) &&
        _graphTestObservation is { } observation && _graphTests?.IsIssuedOriginalGraphTestObservation(observation) == true;
    private bool GraphTestActionAvailable(string action) => action == "test-graph-draft" &&
        CanMutateGraphDraft && !GraphValueChanged && _graphTests is not null;
    private object? GraphTestValue(string path) => path switch
    {
        "CanTestGraphDraft" => IsActionAvailable("test-graph-draft") == true,
        "HasGraphTestResult" => HasCurrentGraphTest,
        "GraphTestRows" => HasCurrentGraphTest ? _graphTestRows : Array.Empty<GraphTestRow>(),
        "GraphTestIdentity" => HasCurrentGraphTest && _graphTestObservation is { } observation
            ? $"Simulated · saved Draft {observation.SavedDraftRevision} · local edit {observation.LocalRevision} · Graph {observation.GraphId:D}" : "",
        "GraphTestStatus" => GraphValueChanged ? "Apply the edited value to the local draft before testing it." :
            _graphTestObservation is not null && !HasCurrentGraphTest ? "The draft changed. Test the current draft again." : _graphTestStatus,
        _ => null
    };
    private bool TryGetGraphTestItemValue(object item, string path, out object? value)
    {
        value = HasCurrentGraphTest && item is GraphTestRow row && _graphTestRows.Any(current => ReferenceEquals(current, row))
            ? path switch { "Key" => row.Key, "Title" => row.Title, "Detail" => row.Detail, _ => null } : null;
        return value is not null;
    }

    private Task StartGraphTest(object? parameter, CancellationToken caller)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (parameter is not null || IsActionAvailable("test-graph-draft") != true ||
            _graphEditSession is not { } session || _graphTests is not { } source)
            throw new InvalidOperationException("Open the current original graph editor and apply its pending value before testing.");
        var target = new GraphTestTarget(DemandRow(_selectedTarget), session, _epoch,
            session.LocalRevision, session.CurrentDraft.GraphId);
        var command = new Command(this);
        lock (_gate)
        {
            _commands.RemoveAll(actual => actual.Driver?.IsCompletedSuccessfully == true && actual.IsIndependentlyJoined);
            if (_commands.Count >= 128) throw new InvalidOperationException("Retain unresolved draft simulations for inspection before more work.");
            _commands.Add(command);
        }
        _graphTestTarget = target; _graphTestObservation = null; _graphTestRows = [];
        _graphTestStatus = "Checking this draft and simulating its registered nodes…"; _busy = true;
        try
        {
            return _work.RunAsync(async original =>
            {
                command.Bind(original);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, original.Token);
                try
                {
                    if (!_work.IsRetiring) Changed();
                    var actor = await ReadActorAsync(command, linked.Token) ?? throw new UnauthorizedAccessException("Your current Home profile is unavailable.");
                    command.Run(() =>
                    {
                        DemandActualRow(target.Row, actor);
                        if (!GraphTestTargetIsCurrent(target) || session.Actor != actor)
                            throw new UnauthorizedAccessException("This draft test belongs to another editor or Home profile.");
                    });
                    var observed = await command.Read(() => source.TestOriginalGraphDraftWithinSourceAsync(session,
                        target.LocalRevision, command.Run, command.Retain, linked.Token));
                    command.Run(() =>
                    {
                        if (!source.IsIssuedOriginalGraphTestObservation(observed) ||
                            !ReferenceEquals(observed.OriginalSession, session) || observed.Actor != actor ||
                            observed.AutomationId != target.Row.Row.Value.Id || observed.GraphId != target.GraphId ||
                            observed.LocalRevision != target.LocalRevision || observed.SavedDraftRevision != session.SavedDraft.Revision)
                            throw new UnauthorizedAccessException("The original owner must issue this exact local draft's simulation.");
                    });
                    await command.Read(() => source.RevalidateOriginalGraphTestWithinSourceAsync(observed,
                        command.Run, command.Retain, linked.Token));
                    var current = await ReadActorAsync(command, linked.Token);
                    if (current != actor) throw new UnauthorizedAccessException("Your Home profile changed during draft simulation.");
                    await command.Join();
                    linked.Token.ThrowIfCancellationRequested();
                    Dispatcher.UIThread.VerifyAccess();
                    if (GraphTestTargetIsCurrent(target)) command.Run(() =>
                    {
                        linked.Token.ThrowIfCancellationRequested();
                        DemandActualRow(target.Row, actor);
                        var result = observed.Result;
                        if (result.Mode != AutomationGraphRunMode.Test)
                            throw new InvalidOperationException("Only a simulated draft result can be presented here.");
                        _graphTestObservation = observed;
                        _graphTestRows = Array.AsReadOnly(result.ValidationIssues.Select((issue, index) => new GraphTestRow(
                            "issue-" + index, issue.Code + (issue.NodeId is { } node ? " · Node " + node.ToString("D") : "") +
                                (issue.EdgeId is { } edge ? " · Connection " + edge.ToString("D") : ""), issue.Message))
                            .Concat(result.Trace.Select(trace => new GraphTestRow("trace-" + trace.NodeId.ToString("N"),
                                trace.Status + " · Node " + trace.NodeId.ToString("D"), trace.Message +
                                    (trace.Output is null ? "" : " · Simulated output: " + trace.Output)))).ToArray());
                        _graphTestStatus = result.Succeeded
                            ? $"Simulation completed with {result.Trace.Count} node(s). The draft, activation and saved run history are unchanged."
                            : "Simulation did not complete: " + (result.FailureMessage ?? "Review the validation and node details below.");
                    });
                }
                catch (Exception cause)
                {
                    original.Retain(cause);
                    if (GraphTestTargetIsCurrent(target))
                        _graphTestStatus = linked.IsCancellationRequested
                            ? "The draft simulation stopped before a result was published. Your local edits were preserved."
                            : "The draft could not be tested. Its local edits were preserved: " + cause.Message;
                    throw;
                }
                finally
                {
                    try { await command.Join(); }
                    finally { _busy = false; if (!_work.IsRetiring) Changed(); }
                }
            }, actual => { command.Driver = actual; OriginalCommand = actual; });
        }
        catch
        {
            if (command.Driver is null) { lock (_gate) _commands.Remove(command); _busy = false; }
            throw;
        }
    }
}
#endif
