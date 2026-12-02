using System.Runtime.CompilerServices;
using System.Text.Json;
using Haven.Application;
using Haven.Application.Automations;
using Haven.Application.NodeGraph;
using Haven.Core;

namespace Haven.Infrastructure;

public sealed partial class CanonicalAutomationDefinitionOriginalWriteOwner : ICanonicalAutomationOriginalGraphTestSource
{
    private sealed class GraphTestObservation(CanonicalAutomationDefinitionOriginalWriteOwner owner,
        SavedGraphSession session, AutomationGraphProjection projection, AutomationGraphRunResult result)
        : ICanonicalAutomationOriginalGraphTestObservation
    {
        internal readonly CanonicalAutomationDefinitionOriginalWriteOwner Owner = owner;
        internal readonly SavedGraphSession Session = session;
        private readonly byte[] _result = JsonSerializer.SerializeToUtf8Bytes(result);
        public ICanonicalAutomationOriginalGraphEditSession OriginalSession => Session;
        public AuthenticatedResourceActor Actor => Session.Actor;
        public Guid AutomationId => Session.AutomationId;
        public Guid GraphId => projection.GraphId;
        public long SavedDraftRevision => Session.Baseline.Revision;
        public long LocalRevision => projection.SourceRevision;
        public string SourceDigest => projection.SourceDigest;
        public AutomationGraphRunResult Result => JsonSerializer.Deserialize<AutomationGraphRunResult>(_result)!;
    }

    private readonly ConditionalWeakTable<ICanonicalAutomationOriginalGraphTestObservation, GraphTestObservation>
        _graphTestObservations = new();

    public bool IsIssuedOriginalGraphTestObservation(ICanonicalAutomationOriginalGraphTestObservation value) =>
        value is GraphTestObservation actual && ReferenceEquals(actual.Owner, this) &&
        _graphTestObservations.TryGetValue(actual, out var same) && ReferenceEquals(same, actual) &&
        IsIssuedOriginalGraphEditSession(actual.Session);

    public Task<ICanonicalAutomationOriginalGraphTestObservation> TestOriginalGraphDraftWithinSourceAsync(
        ICanonicalAutomationOriginalGraphEditSession value, long expectedLocalRevision,
        Action<Action> scope, Action<Task> retain, CancellationToken token)
    {
        if (!IsIssuedOriginalGraphEditSession(value) || value is not SavedGraphSession actual)
            throw new UnauthorizedAccessException("The SAME original saved-graph editing session is required for simulation.");
        var source = new CanonicalSqliteOriginalSourceScope(_store.OriginalSourceOwner, Scope(scope), retain);
        return Admit(source, () => _store.RetainOriginalReader<ICanonicalAutomationOriginalGraphTestObservation>(source, async () =>
        {
            await DemandGraphTestCurrentAsync(actual, expectedLocalRevision, source, token).ConfigureAwait(false);
            var projection = source.Invoke(() =>
            {
                lock (_gate) lock (actual.Gate)
                {
                    var draft = DemandGraphTestDraft(actual, expectedLocalRevision, token);
                    return new NodeGraphAutomationAdapter(_creationSchemas!, CanonicalAutomationCoreNodes.Bindings()).Compile(draft);
                }
            });
            // Use the existing simulation engine only. No provider, device route,
            // scheduler, real-run ledger or graph publication is acquired here.
            var result = await source.Read(() => AutomationGraphTestRunner.RunAsync(projection.Definition, token)).ConfigureAwait(false);
            if (result.Mode != AutomationGraphRunMode.Test)
                throw new InvalidOperationException("The draft test returned a non-simulated result.");
            await DemandGraphTestCurrentAsync(actual, expectedLocalRevision, source, token).ConfigureAwait(false);
            return source.Invoke<ICanonicalAutomationOriginalGraphTestObservation>(() =>
            {
                lock (_gate) lock (actual.Gate)
                {
                    DemandGraphTestDraft(actual, expectedLocalRevision, token);
                    var observation = new GraphTestObservation(this, actual, projection, result);
                    _graphTestObservations.Add(observation, observation);
                    return observation;
                }
            });
        }));
    }

    public Task RevalidateOriginalGraphTestWithinSourceAsync(ICanonicalAutomationOriginalGraphTestObservation value,
        Action<Action> scope, Action<Task> retain, CancellationToken token)
    {
        if (!IsIssuedOriginalGraphTestObservation(value) || value is not GraphTestObservation actual)
            throw new UnauthorizedAccessException("The SAME privately issued draft simulation is required.");
        var source = new CanonicalSqliteOriginalSourceScope(_store.OriginalSourceOwner, Scope(scope), retain);
        return Admit(source, () => _store.RetainOriginalReader(source, async () =>
        {
            await DemandGraphTestCurrentAsync(actual.Session, actual.LocalRevision, source, token).ConfigureAwait(false);
            return true;
        }));
    }

    private async Task DemandGraphTestCurrentAsync(SavedGraphSession actual, long expectedLocalRevision,
        CanonicalSqliteOriginalSourceScope source, CancellationToken token)
    {
        source.Run(() => { lock (_gate) lock (actual.Gate) DemandGraphTestDraft(actual, expectedLocalRevision, token); });
        await source.Read(() => RevalidateOriginalSavedGraphReadWithinSourceAsync(actual.OriginalRead,
            source.Run, source.Retain, token)).ConfigureAwait(false);
        if (!await source.Read(() => _creationGraphs!.IsSavedCurrentAsync(actual.Observation, token)).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The actual Home graph changed; this draft simulation was not published.");
        await source.JoinAllAsync().ConfigureAwait(false);
        // The Home graph check performs its final store read after checking its
        // profile. Recheck the configured original actor after that await so a
        // profile change during the held Home read cannot issue this result.
        await _store.DemandActorAsync(actual.Actor, source, token).ConfigureAwait(false);
        source.Run(() => { lock (_gate) lock (actual.Gate) DemandGraphTestDraft(actual, expectedLocalRevision, token); });
    }

    private GraphDocument DemandGraphTestDraft(SavedGraphSession actual, long expectedLocalRevision, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsIssuedOriginalGraphEditSession(actual) || !actual.CanEdit || _creationSchemas is null ||
            !CanonicalAutomationCoreNodes.IsRegistered(_creationSchemas))
            throw new UnauthorizedAccessException("The current original graph editor is unavailable for simulation.");
        if (expectedLocalRevision < 1 || actual.Editor.Current.Revision != expectedLocalRevision)
            throw new InvalidOperationException("The local graph draft changed before its simulation could be published.");
        return actual.Editor.Current;
    }
}
