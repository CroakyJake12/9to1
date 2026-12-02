using System.Text.Json;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using Haven.Application;
using Haven.Application.Automations;
using Haven.Application.NodeGraph;
using Haven.Core;
using Xunit;

namespace Haven.Infrastructure.Tests;

// Actual source and projection controls use the existing deterministic engine only;
// they do not activate providers or create a persisted AutomationRun.
public sealed partial class CanonicalProjectContextStoreReadOwnerTests
{
    [Fact]
    public async Task Registered_core_graph_simulates_all_2049_connections_and_keeps_schema_cycle_and_cancellation_refusals()
    {
        // The existing canonical profile has one single-connection input per
        // Emit and no Manual input. A connected 2,049-edge DAG therefore needs
        // at least 2,050 nodes. These are the real registered types, not a wider
        // test schema or a claim of Home publication admission at this size.
        var schemas = CanonicalAutomationCoreNodes.CreateRegistry();
        var manual = CanonicalAutomationCoreNodes.CreateNode(schemas, CanonicalAutomationCoreNodes.ManualType);
        var values = Enumerable.Range(1, 2049).Select(index =>
            CanonicalAutomationCoreNodes.CreateNode(schemas, CanonicalAutomationCoreNodes.EmitType) with
            { Configuration = JsonSerializer.SerializeToElement(new { value = "original value " + index }) }).ToArray();
        var output = Assert.Single(manual.Ports).PortId;
        var connections = values.Select(node => new GraphConnection(Guid.NewGuid(), output,
            Assert.Single(node.Ports, port => port.Direction == GraphPortDirection.Input).PortId)).ToArray();
        var graph = new GraphDocument(GraphDocument.CurrentSchemaVersion, Guid.NewGuid(), 7,
            CanonicalAutomationCoreNodes.ProfileId, GraphRevisionState.Draft, [manual, .. values], connections);
        Assert.Equal(2050, graph.Nodes.Count); Assert.Equal(2049, graph.Connections.Count);
        Assert.Empty(schemas.Validate(graph));
        var originalBytes = JsonSerializer.SerializeToUtf8Bytes(graph);
        var adapter = new NodeGraphAutomationAdapter(schemas, CanonicalAutomationCoreNodes.Bindings());
        var projection = adapter.Compile(graph);
        Assert.Equal(graph.GraphId, projection.GraphId); Assert.Equal(graph.Revision, projection.SourceRevision);
        Assert.Equal(graph.Nodes.Select(node => node.NodeId), projection.Definition.Nodes.Select(node => node.Id));
        Assert.Equal(connections.Select(edge => edge.ConnectionId), projection.Definition.Edges.Select(edge => edge.Id));
        Assert.All(projection.Definition.Edges, edge =>
        {
            Assert.Equal(manual.NodeId, edge.FromNodeId); Assert.Equal("out", edge.FromPortId);
            Assert.Equal("in", edge.ToPortId);
        });
        Assert.Equal(values.Select(node => node.NodeId), projection.Definition.Edges.Select(edge => edge.ToNodeId));
        var projectedBytes = AutomationGraphCodec.Serialize(projection.Definition);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var run = AutomationGraphTestRunner.RunAsync(projection.Definition, timeout.Token);
        var result = await run;
        Assert.True(run.IsCompletedSuccessfully); Assert.True(result.Succeeded, result.FailureMessage);
        Assert.Equal(AutomationGraphRunMode.Test, result.Mode); Assert.Empty(result.ValidationIssues);
        Assert.Equal(graph.Nodes.Select(node => node.NodeId), result.Trace.Select(trace => trace.NodeId));
        Assert.All(result.Trace, trace => Assert.Equal(AutomationGraphTraceStatus.Succeeded, trace.Status));
        var byId = result.Trace.ToDictionary(trace => trace.NodeId);
        foreach (var node in values)
        {
            var trace = byId[node.NodeId];
            Assert.Equal(node.Configuration.GetProperty("value").GetString(), trace.Output);
            Assert.NotNull(trace.Inputs); Assert.Equal(manual.NodeId, Assert.Single(trace.Inputs!).Key);
        }
        Assert.Equal("original value 2049", byId[values[^1].NodeId].Output);

        var wrongOwner = graph with { Nodes = graph.Nodes.Select(node => node.NodeId == values[0].NodeId
            ? node with { AppId = "unregistered-owner" } : node).ToArray() };
        Assert.Contains(schemas.Validate(wrongOwner), issue => issue.Code == "graph.node.authority.invalid");
        Assert.Throws<InvalidDataException>(() => adapter.Compile(wrongOwner));
        var repeatedInput = graph with { Connections = [.. connections, connections[0] with { ConnectionId = Guid.NewGuid() }] };
        Assert.Contains(schemas.Validate(repeatedInput), issue => issue.Code == "graph.connection.cardinality.invalid");
        Assert.Throws<InvalidDataException>(() => adapter.Compile(repeatedInput));

        // A cycle still conforms to these port types, but the actual executor
        // must refuse it before producing any node trace or side effect.
        var cycleConnections = connections.ToArray();
        cycleConnections[0] = cycleConnections[0] with
        { OutputPortId = Assert.Single(values[1].Ports, port => port.Direction == GraphPortDirection.Output).PortId };
        cycleConnections[1] = cycleConnections[1] with
        { OutputPortId = Assert.Single(values[0].Ports, port => port.Direction == GraphPortDirection.Output).PortId };
        var cycle = graph with { Connections = cycleConnections };
        Assert.Empty(schemas.Validate(cycle));
        var refused = await AutomationGraphTestRunner.RunAsync(adapter.Compile(cycle).Definition, timeout.Token);
        Assert.False(refused.Succeeded); Assert.Equal(AutomationGraphRunMode.Test, refused.Mode);
        Assert.Contains(refused.ValidationIssues, issue => issue.Code == "graph.cycle"); Assert.Empty(refused.Trace);

        // Cancellation is checked by the existing runner before executing a
        // node; this does not assert preemptible JSON parsing or validation.
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        var interrupted = AutomationGraphTestRunner.RunAsync(projection.Definition, cancelled.Token);
        var cancellation = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => interrupted);
        Assert.Equal(cancelled.Token, cancellation.CancellationToken); Assert.True(interrupted.IsCanceled);
        Assert.Equal(originalBytes, JsonSerializer.SerializeToUtf8Bytes(graph));
        Assert.Equal(projectedBytes, AutomationGraphCodec.Serialize(projection.Definition));
    }

    [Fact]
    public async Task Versioned_core_nodes_project_into_existing_engine_without_another_graph_runtime()
    {
        var schemas = CanonicalAutomationCoreNodes.CreateRegistry();
        Assert.True(CanonicalAutomationCoreNodes.IsRegistered(schemas));
        var graph = new GraphDocument(GraphDocument.CurrentSchemaVersion, Guid.NewGuid(), 1,
            CanonicalAutomationCoreNodes.ProfileId, GraphRevisionState.Draft, [], []);
        var editor = new NodeGraphDraftEditor(graph, schemas);
        var trigger = CanonicalAutomationCoreNodes.CreateNode(schemas, CanonicalAutomationCoreNodes.ManualType);
        var emit = CanonicalAutomationCoreNodes.CreateNode(schemas, CanonicalAutomationCoreNodes.EmitType);
        Assert.True(editor.AddNode(1, trigger).Succeeded);
        Assert.True(editor.AddNode(2, emit).Succeeded);
        Assert.True(editor.SetConfiguration(3, emit.NodeId, JsonSerializer.SerializeToElement(new { value = "a genuine deterministic output" })).Succeeded);
        var edge = new GraphConnection(Guid.NewGuid(), trigger.Ports.Single().PortId,
            emit.Ports.Single(port => port.Key == "in").PortId);
        Assert.True(editor.Connect(4, edge).Succeeded);
        var projection = new NodeGraphAutomationAdapter(schemas, CanonicalAutomationCoreNodes.Bindings()).Compile(editor.Current);
        Assert.Equal(graph.GraphId, projection.GraphId); Assert.Equal(5L, projection.SourceRevision);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var actual = await new AutomationGraphRunner([new BuiltInAutomationActionNodeExecutor()]).RunAsync(
            projection.Definition, AutomationGraphRunMode.Real, timeout.Token);
        Assert.True(actual.Succeeded, actual.FailureMessage);
        Assert.Contains(actual.Trace, value => value.NodeId == emit.NodeId && value.Output == "a genuine deterministic output");
        Assert.True(editor.Disconnect(5, edge.ConnectionId).Succeeded);
        Assert.Equal(2, editor.Current.Nodes.Count); Assert.Empty(editor.Current.Connections);
    }
    [Fact]
    public void Empty_profile_is_not_widened_and_core_nodes_require_the_exact_owner_schema()
    {
        var schemas = CanonicalAutomationCoreNodes.CreateRegistry();
        Assert.Empty(schemas.ListNodeTypes(CanonicalAutomationCoreNodes.EmptyProfileId));
        var node = CanonicalAutomationCoreNodes.CreateNode(schemas, CanonicalAutomationCoreNodes.EmitType);
        var graph = new GraphDocument(1, Guid.NewGuid(), 1, CanonicalAutomationCoreNodes.ProfileId,
            GraphRevisionState.Draft, [node], []);
        Assert.Empty(schemas.Validate(graph));
        Assert.NotEmpty(schemas.Validate(graph with { CapabilityProfileId = CanonicalAutomationCoreNodes.EmptyProfileId }));
        Assert.NotEmpty(schemas.Validate(graph with { Nodes = [node with { AppId = "unregistered-other-owner" }] }));
        Assert.NotEmpty(schemas.Validate(graph with { Nodes = [node with { TypeVersion = 2 }] }));
        Assert.NotEmpty(schemas.Validate(graph with { Nodes = [node with { Configuration = JsonSerializer.SerializeToElement(new { value = "{{input}}" }) }] }));
    }
    [LinuxOriginalStoreFact]
    public Task Caller_implemented_graph_session_is_refused_before_its_fields_or_sources_are_touched() => Run(async rig =>
    {
        var repository = new AutomationRepository(rig.Database);
        await WithAutomationWriter(rig, repository, graph =>
        {
            var caller = new CallerGraphSession();
            Assert.False(graph.Writer.IsIssuedOriginalGraphEditSession(caller));
            Assert.Throws<UnauthorizedAccessException>(() =>
            {
                _ = graph.Writer.EditOriginalGraphWithinSourceAsync(caller, 1,
                    new(CanonicalAutomationGraphEditKind.AddNode, CanonicalAutomationCoreNodes.ManualType), rig.Scope, graph.Retain, rig.Token);
            });
            Assert.Throws<UnauthorizedAccessException>(() =>
            {
                _ = graph.Writer.StartOriginalGraphPublicationWithinSourceAsync(caller, 1, GraphPublicationKind.SaveDraft,
                    rig.Scope, graph.Retain, rig.Token);
            });
            Assert.Throws<UnauthorizedAccessException>(() =>
            {
                _ = graph.Writer.TestOriginalGraphDraftWithinSourceAsync(caller, 1, rig.Scope, graph.Retain, rig.Token);
            });
            var copiedResult = new CallerGraphTestObservation();
            Assert.False(graph.Writer.IsIssuedOriginalGraphTestObservation(copiedResult));
            Assert.Throws<UnauthorizedAccessException>(() =>
            {
                _ = graph.Writer.RevalidateOriginalGraphTestWithinSourceAsync(copiedResult, rig.Scope, graph.Retain, rig.Token);
            });
            Assert.Equal(0, caller.FieldsRead);
            Assert.Equal(0, copiedResult.FieldsRead);
            return Task.CompletedTask;
        });
    });
    [LinuxOriginalStoreFact]
    public Task Original_saved_graph_simulation_keeps_exact_local_revision_and_saved_state_and_refuses_stale_results() => Run(async rig =>
    {
        var repository = new AutomationRepository(rig.Database);
        await rig.Import("canonical.sqlite");
        var graph = new ActualSavedGraphPublisher(rig, repository);
        var failures = new List<Exception>();
        try
        {
            var first = await graph.Page();
            var reservation = await rig.Keep(graph.Writer.CaptureOriginalCreationWithinSourceAsync(first,
                "Actual local draft simulation", rig.Scope, rig.Retain, rig.Token));
            var creation = await rig.Keep(graph.Writer.StartOriginalCreationWithinSourceAsync(reservation, rig.Scope, rig.Retain, rig.Token));
            var created = rig.Keep(creation.WaitOriginalCompletionAsync(rig.Token));
            await graph.Accept(created, "automations.graph.save-draft");
            await graph.Accept(created, HomeCanonicalAutomationDefinitionWriteSource.CreateAction);
            Assert.Equal(CanonicalAutomationCreationCompletionKind.CreatedDisabled, (await created).Kind);
            await rig.Keep(creation.CloseAndDrainOriginalAsync());
            var selected = await graph.Select(reservation.AutomationId);
            var session = await rig.Keep(graph.Writer.OpenOriginalGraphEditWithinSourceAsync(selected.Page, selected.Row,
                rig.Scope, rig.Retain, rig.Token));
            var homeBefore = await File.ReadAllBytesAsync(Path.Combine(rig.Root, "home.json"), rig.Token);
            var savedBefore = JsonSerializer.Serialize(session.SavedDraft);
            var runHistoryBefore = JsonSerializer.Serialize(await rig.Keep(repository.GetRunsAsync(reservation.AutomationId, 8, rig.Token)));

            var empty = await rig.Keep(graph.Writer.TestOriginalGraphDraftWithinSourceAsync(session, session.LocalRevision,
                rig.Scope, rig.Retain, rig.Token));
            Assert.True(graph.Writer.IsIssuedOriginalGraphTestObservation(empty));
            Assert.Equal(AutomationGraphRunMode.Test, empty.Result.Mode);
            Assert.False(empty.Result.Succeeded);
            Assert.Contains(empty.Result.ValidationIssues, issue => issue.Code == "graph.empty");
            Assert.Empty(empty.Result.Trace);
            foreach (var type in new[] { CanonicalAutomationCoreNodes.ManualType, CanonicalAutomationCoreNodes.EmitType })
                Assert.True((await rig.Keep(graph.Writer.EditOriginalGraphWithinSourceAsync(session, session.LocalRevision,
                    new(CanonicalAutomationGraphEditKind.AddNode, type), rig.Scope, rig.Retain, rig.Token))).Succeeded);
            var manual = session.CurrentDraft.Nodes.Single(node => node.TypeId == CanonicalAutomationCoreNodes.ManualType);
            var emit = session.CurrentDraft.Nodes.Single(node => node.TypeId == CanonicalAutomationCoreNodes.EmitType);
            Assert.True((await rig.Keep(graph.Writer.EditOriginalGraphWithinSourceAsync(session, session.LocalRevision,
                new(CanonicalAutomationGraphEditKind.Connect, OutputPortId: manual.Ports.Single().PortId,
                    InputPortId: emit.Ports.Single(port => port.Key == "in").PortId), rig.Scope, rig.Retain, rig.Token))).Succeeded);
            Assert.True((await rig.Keep(graph.Writer.EditOriginalGraphWithinSourceAsync(session, session.LocalRevision,
                new(CanonicalAutomationGraphEditKind.SetValue, NodeId: emit.NodeId, Value: "current local sample"),
                rig.Scope, rig.Retain, rig.Token))).Succeeded);
            var draftBefore = JsonSerializer.Serialize(session.CurrentDraft);
            var observed = await rig.Keep(graph.Writer.TestOriginalGraphDraftWithinSourceAsync(session, session.LocalRevision,
                rig.Scope, rig.Retain, rig.Token));
            Assert.Same(session, observed.OriginalSession);
            Assert.True(graph.Writer.IsIssuedOriginalGraphTestObservation(observed));
            Assert.Equal(rig.Actor, observed.Actor); Assert.Equal(reservation.AutomationId, observed.AutomationId);
            Assert.Equal(reservation.GraphId, observed.GraphId);
            Assert.Equal(session.SavedDraft.Revision, observed.SavedDraftRevision);
            Assert.Equal(session.LocalRevision, observed.LocalRevision); Assert.Equal(64, observed.SourceDigest.Length);
            Assert.True(observed.Result.Succeeded, observed.Result.FailureMessage);
            Assert.Equal(AutomationGraphRunMode.Test, observed.Result.Mode);
            Assert.Contains(observed.Result.Trace, trace => trace.NodeId == emit.NodeId && trace.Output == "current local sample");
            Assert.Equal(draftBefore, JsonSerializer.Serialize(session.CurrentDraft));
            Assert.Equal(savedBefore, JsonSerializer.Serialize(session.SavedDraft));
            await rig.Keep(graph.Writer.RevalidateOriginalGraphTestWithinSourceAsync(observed, rig.Scope, rig.Retain, rig.Token));

            // Consumers receive a detached existing engine result, not mutable
            // authority over the privately issued trace or later publication.
            var resultBefore = JsonSerializer.Serialize(observed.Result);
            var detached = observed.Result.Trace.Single(trace => trace.NodeId == emit.NodeId);
            Assert.NotNull(detached.Inputs); detached.Inputs![manual.NodeId] = "caller changed its own result";
            Assert.Equal(resultBefore, JsonSerializer.Serialize(observed.Result));
            var otherOwner = new CanonicalAutomationDefinitionOriginalWriteOwner(graph.Library);
            Assert.False(otherOwner.IsIssuedOriginalGraphTestObservation(observed));
            Assert.Throws<UnauthorizedAccessException>(() =>
            {
                _ = otherOwner.TestOriginalGraphDraftWithinSourceAsync(session, session.LocalRevision, rig.Scope, rig.Retain, rig.Token);
            });
            await rig.Keep(otherOwner.CloseAndDrainOriginalAsync());

            Assert.True((await rig.Keep(graph.Writer.EditOriginalGraphWithinSourceAsync(session, session.LocalRevision,
                new(CanonicalAutomationGraphEditKind.SetValue, NodeId: emit.NodeId, Value: "newer local sample"),
                rig.Scope, rig.Retain, rig.Token))).Succeeded);
            var stale = rig.Keep(graph.Writer.RevalidateOriginalGraphTestWithinSourceAsync(observed, rig.Scope, rig.Retain, rig.Token));
            var staleFailure = await Assert.ThrowsAnyAsync<Exception>(() => stale); rig.Expect(staleFailure);
            Assert.Contains("local graph draft changed", staleFailure.ToString(), StringComparison.OrdinalIgnoreCase);
            var current = await rig.Keep(graph.Writer.TestOriginalGraphDraftWithinSourceAsync(session, session.LocalRevision,
                rig.Scope, rig.Retain, rig.Token));
            Assert.Contains(current.Result.Trace, trace => trace.NodeId == emit.NodeId && trace.Output == "newer local sample");
            Assert.NotEqual(observed.SourceDigest, current.SourceDigest);

            // Cancel after the SAME finite engine Task is retained. The source
            // must join it and refuse to issue a result despite completed work.
            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(rig.Token);
            var retainedSimulation = 0;
            void CancelAfterSimulation(Task actual)
            {
                rig.Retain(actual);
                if (actual is Task<AutomationGraphRunResult> && Interlocked.CompareExchange(ref retainedSimulation, 1, 0) == 0)
                    cancelled.Cancel();
            }
            var interrupted = rig.Keep(graph.Writer.TestOriginalGraphDraftWithinSourceAsync(session, session.LocalRevision,
                rig.Scope, CancelAfterSimulation, cancelled.Token));
            var interruptedFailure = await Assert.ThrowsAnyAsync<Exception>(() => interrupted); rig.Expect(interruptedFailure);
            Assert.Equal(1, retainedSimulation); Assert.True(cancelled.IsCancellationRequested);
            Assert.Contains("Canceled", interruptedFailure.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(savedBefore, JsonSerializer.Serialize(session.SavedDraft));
            var stillSaved = await graph.Select(reservation.AutomationId);
            Assert.False(stillSaved.Row.Value.IsEnabled); Assert.Null(stillSaved.Row.Value.NextRunAt);
            foreach (var pair in selected.Row.RetainedProtectedDescriptors)
                Assert.Equal(pair.Value, stillSaved.Row.RetainedProtectedDescriptors[pair.Key]);
            Assert.Equal(runHistoryBefore, JsonSerializer.Serialize(await rig.Keep(repository.GetRunsAsync(reservation.AutomationId, 8, rig.Token))));
            Assert.Empty((await rig.Keep(graph.Permissions.GetSnapshotAsync(cancellationToken: rig.Token))).PendingRequests);
            Assert.Equal(homeBefore, await File.ReadAllBytesAsync(Path.Combine(rig.Root, "home.json"), rig.Token));

            // Change the real temporary saved row after issuance. Current local
            // revision alone cannot authorise the now-stale owner observation.
            await using (var connection = await rig.Keep(rig.Database.OpenAsync(rig.Token)))
            await using (var update = connection.CreateCommand())
            {
                update.CommandText = "UPDATE automations SET name='changed saved definition' WHERE id=$id;";
                update.Parameters.AddWithValue("$id", reservation.AutomationId.ToString("D"));
                Assert.Equal(1, await rig.Keep(update.ExecuteNonQueryAsync(rig.Token)));
            }
            var changedOwner = rig.Keep(graph.Writer.RevalidateOriginalGraphTestWithinSourceAsync(current, rig.Scope, rig.Retain, rig.Token));
            var ownerFailure = await Assert.ThrowsAnyAsync<Exception>(() => changedOwner); rig.Expect(ownerFailure);
            Assert.Contains("saved definition/owner revision changed", ownerFailure.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal("changed saved definition", (await rig.Keep(repository.GetAllAsync(rig.Token))).Single(row => row.Id == reservation.AutomationId).Name);
        }
        catch (Exception cause) { failures.Add(cause); }
        foreach (var acquire in new Func<Task>[] { graph.Writer.CloseAndDrainOriginalAsync, graph.Writes.CloseAndDrainOriginalAsync })
        {
            Task? close = null;
            try { close = acquire(); await rig.Keep(close); }
            catch (Exception cause) { rig.AddUnexpected(close?.Exception ?? cause, failures); }
        }
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count != 0) throw new AggregateException("Actual graph simulation/control/owner close failed; original fixtures retained.", failures);
    });
    [LinuxOriginalStoreFact]
    public Task Original_graph_simulation_refuses_a_profile_change_after_the_actual_final_Home_read() => Run(async rig =>
    {
        var repository = new AutomationRepository(rig.Database);
        await rig.Import("canonical.sqlite");
        var graph = new ActualSavedGraphPublisher(rig, repository);
        var failures = new List<Exception>();
        try
        {
            var reservation = await rig.Keep(graph.Writer.CaptureOriginalCreationWithinSourceAsync(await graph.Page(),
                "Actual held simulation profile", rig.Scope, rig.Retain, rig.Token));
            var creation = await rig.Keep(graph.Writer.StartOriginalCreationWithinSourceAsync(reservation, rig.Scope, rig.Retain, rig.Token));
            var created = rig.Keep(creation.WaitOriginalCompletionAsync(rig.Token));
            await graph.Accept(created, "automations.graph.save-draft");
            await graph.Accept(created, HomeCanonicalAutomationDefinitionWriteSource.CreateAction);
            Assert.Equal(CanonicalAutomationCreationCompletionKind.CreatedDisabled, (await created).Kind);
            await rig.Keep(creation.CloseAndDrainOriginalAsync());
            var selected = await graph.Select(reservation.AutomationId);
            var session = await rig.Keep(graph.Writer.OpenOriginalGraphEditWithinSourceAsync(selected.Page, selected.Row,
                rig.Scope, rig.Retain, rig.Token));
            Assert.True((await rig.Keep(graph.Writer.EditOriginalGraphWithinSourceAsync(session, session.LocalRevision,
                new(CanonicalAutomationGraphEditKind.AddNode, CanonicalAutomationCoreNodes.EmitType),
                rig.Scope, rig.Retain, rig.Token))).Succeeded);
            var emit = Assert.Single(session.CurrentDraft.Nodes);
            Assert.True((await rig.Keep(graph.Writer.EditOriginalGraphWithinSourceAsync(session, session.LocalRevision,
                new(CanonicalAutomationGraphEditKind.SetValue, NodeId: emit.NodeId, Value: "private original profile value"),
                rig.Scope, rig.Retain, rig.Token))).Succeeded);
            var previous = await rig.Keep(graph.Writer.TestOriginalGraphDraftWithinSourceAsync(session, session.LocalRevision,
                rig.Scope, rig.Retain, rig.Token));
            Assert.Contains(previous.Result.Trace, row => row.Output == "private original profile value");
            var localBefore = JsonSerializer.Serialize(session.CurrentDraft);
            var definitionsBefore = JsonSerializer.Serialize(await rig.Keep(repository.GetAllAsync(rig.Token)));
            var stateBefore = (await rig.Keep(rig.Home.ReadAsync(rig.Token))).State!;
            var otherRecordsBefore = JsonSerializer.Serialize(stateBefore.Records.Where(row => row.RecordId != "home.local-profile"));

            // Hold the retainer of the SAME Home source Task. The real Home/SQL
            // checks finish while that callback remains held; no result or store
            // is substituted. Change only this disposable fixture's actual profile
            // before allowing the original source to continue toward publication.
            foreach (var revalidate in new[] { false, true })
            {
                using var hold = new OriginalGraphHomeReadPause(rig, requireSimulation: !revalidate);
                Task actual = rig.Keep(revalidate
                    ? graph.Writer.RevalidateOriginalGraphTestWithinSourceAsync(previous, rig.Scope, hold.Retain, rig.Token)
                    : graph.Writer.TestOriginalGraphDraftWithinSourceAsync(session, session.LocalRevision,
                        rig.Scope, hold.Retain, rig.Token));
                HomeCoreStateRecord? originalProfile = null, changedProfile = null;
                var switched = false; var joined = false;
                try
                {
                    var sameHomeRead = await hold.Captured.Task.WaitAsync(TimeSpan.FromSeconds(15), rig.Token);
                    Assert.True(await sameHomeRead.WaitAsync(TimeSpan.FromSeconds(15), rig.Token));
                    Assert.False(actual.IsCompleted);
                    var state = (await rig.Keep(rig.Home.ReadAsync(rig.Token))).State!;
                    originalProfile = Assert.Single(state.Records, row => row.RecordId == "home.local-profile");
                    var profile = originalProfile.Payload.Deserialize<HomeLocalProfile>()!;
                    changedProfile = originalProfile with
                    {
                        Revision = originalProfile.Revision + 1,
                        Payload = JsonSerializer.SerializeToElement(profile with { ProfileId = Guid.NewGuid() })
                    };
                    var changed = await rig.Keep(rig.Home.WriteAsync(changedProfile, originalProfile.Revision, rig.Token));
                    switched = changed.IsSuccess; Assert.True(switched);
                    Assert.NotEqual(rig.Actor, await rig.Keep(rig.Profiles.GetCurrentAsync(rig.Token).AsTask()));
                    hold.Release();
                    var refusal = await Assert.ThrowsAnyAsync<Exception>(() => actual);
                    joined = true; rig.Expect(refusal);
                    Assert.Contains(References(refusal), cause => cause is UnauthorizedAccessException);
                    Assert.Equal(localBefore, JsonSerializer.Serialize(session.CurrentDraft));
                }
                finally
                {
                    hold.Release();
                    if (!joined)
                        try { await actual; } catch (Exception cause) { rig.AddUnexpected(actual.Exception ?? cause, failures); }
                    if (switched)
                        Assert.True((await rig.Keep(rig.Home.WriteAsync(originalProfile! with { Revision = changedProfile!.Revision + 1 },
                            changedProfile.Revision, CancellationToken.None))).IsSuccess);
                }
                Assert.Equal(rig.Actor, await rig.Keep(rig.Profiles.GetCurrentAsync(rig.Token).AsTask()));
            }

            await rig.Keep(graph.Writer.RevalidateOriginalGraphTestWithinSourceAsync(previous, rig.Scope, rig.Retain, rig.Token));
            Assert.Equal(definitionsBefore, JsonSerializer.Serialize(await rig.Keep(repository.GetAllAsync(rig.Token))));
            Assert.Empty(await rig.Keep(repository.GetRunsAsync(reservation.AutomationId, 8, rig.Token)));
            var stateAfter = (await rig.Keep(rig.Home.ReadAsync(rig.Token))).State!;
            Assert.Equal(otherRecordsBefore, JsonSerializer.Serialize(stateAfter.Records.Where(row => row.RecordId != "home.local-profile")));
            Assert.Empty((await rig.Keep(graph.Permissions.GetSnapshotAsync(cancellationToken: rig.Token))).PendingRequests);
        }
        catch (Exception cause) { failures.Add(cause); }
        foreach (var acquire in new Func<Task>[] { graph.Writer.CloseAndDrainOriginalAsync, graph.Writes.CloseAndDrainOriginalAsync })
        {
            Task? close = null;
            try { close = acquire(); await rig.Keep(close); }
            catch (Exception cause) { rig.AddUnexpected(close?.Exception ?? cause, failures); }
        }
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count != 0) throw new AggregateException("Actual graph simulation profile/owner custody failed; originals retained.", failures);
    });

    private sealed class OriginalGraphHomeReadPause(Rig rig, bool requireSimulation) : IDisposable
    {
        private readonly ManualResetEventSlim _release = new(false);
        private int _simulationRetained, _captured;
        internal readonly TaskCompletionSource<Task<bool>> Captured = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void Retain(Task actual)
        {
            rig.Retain(actual);
            if (actual is Task<AutomationGraphRunResult>) Interlocked.Exchange(ref _simulationRetained, 1);
            if (requireSimulation && Volatile.Read(ref _simulationRetained) == 0) return;
            // Observe the real compiler-issued Home async Task, not a replacement
            // bool Task or a matching public result. The concrete source is sealed
            // and requires the same real FileHomeCoreStateStore composition.
            if (actual is not Task<bool> homeRead || !actual.GetType().GenericTypeArguments.Any(type =>
                    type.DeclaringType == typeof(HomeGraphCreationAssociationSource) &&
                    type.Name.StartsWith("<" + nameof(HomeGraphCreationAssociationSource.IsSavedCurrentAsync) + ">", StringComparison.Ordinal)) ||
                Interlocked.CompareExchange(ref _captured, 1, 0) != 0) return;
            Captured.TrySetResult(homeRead);
            if (!_release.Wait(TimeSpan.FromSeconds(30), rig.Token))
                throw new TimeoutException("The actual held Home simulation read was not externally released.");
        }
        internal void Release() => _release.Set();
        public void Dispose() { _release.Set(); _release.Dispose(); }
    }

    [LinuxOriginalStoreFact]
    public Task Actual_saved_graph_publication_reviews_graph_and_binding_separately_preserving_identity_history_and_source_guards() => Run(async rig =>
    {
        var repository = new AutomationRepository(rig.Database); await SeedAutomationReadRows(rig, repository);
        await rig.Import("canonical.sqlite"); var graph = new ActualSavedGraphPublisher(rig, repository);
        var failures = new List<Exception>();
        try
        {
            var first = await graph.Page();
            var reservation = await rig.Keep(graph.Writer.CaptureOriginalCreationWithinSourceAsync(first,
                "Genuine saved graph publication", rig.Scope, rig.Retain, rig.Token));
            var creation = await rig.Keep(graph.Writer.StartOriginalCreationWithinSourceAsync(reservation, rig.Scope, rig.Retain, rig.Token));
            var created = rig.Keep(creation.WaitOriginalCompletionAsync(rig.Token));
            await graph.Accept(created, "automations.graph.save-draft");
            await graph.Accept(created, HomeCanonicalAutomationDefinitionWriteSource.CreateAction);
            Assert.Equal(CanonicalAutomationCreationCompletionKind.CreatedDisabled, (await created).Kind);
            await rig.Keep(creation.CloseAndDrainOriginalAsync());
            var before = await graph.Select(reservation.AutomationId);
            var session = await rig.Keep(graph.Writer.OpenOriginalGraphEditWithinSourceAsync(before.Page, before.Row,
                rig.Scope, rig.Retain, rig.Token));
            foreach (var type in new[] { CanonicalAutomationCoreNodes.ManualType, CanonicalAutomationCoreNodes.EmitType })
                Assert.True((await rig.Keep(graph.Writer.EditOriginalGraphWithinSourceAsync(session, session.LocalRevision,
                    new(CanonicalAutomationGraphEditKind.AddNode, type), rig.Scope, rig.Retain, rig.Token))).Succeeded);
            var manual = session.CurrentDraft.Nodes.Single(node => node.TypeId == CanonicalAutomationCoreNodes.ManualType);
            var emit = session.CurrentDraft.Nodes.Single(node => node.TypeId == CanonicalAutomationCoreNodes.EmitType);
            Assert.True((await rig.Keep(graph.Writer.EditOriginalGraphWithinSourceAsync(session, session.LocalRevision,
                new(CanonicalAutomationGraphEditKind.Connect, OutputPortId: manual.Ports.Single().PortId,
                    InputPortId: emit.Ports.Single(port => port.Key == "in").PortId), rig.Scope, rig.Retain, rig.Token))).Succeeded);
            var delivery = await rig.Keep(graph.Writer.StartOriginalGraphPublicationWithinSourceAsync(session, session.LocalRevision,
                GraphPublicationKind.SaveDraft, rig.Scope, rig.Retain, rig.Token));
            Assert.True(graph.Writer.IsIssuedOriginalGraphPublicationObservation(delivery));
            var declinedCompletion = rig.Keep(delivery.WaitOriginalCompletionAsync(rig.Token));
            var declinedReview = await graph.Wait(declinedCompletion, "automations.graph.save-draft");
            Assert.True((await rig.Keep(graph.Permissions.DecideAsync(declinedReview.RequestId, HomeApprovalChoice.Decline,
                cancellationToken: rig.Token))).Succeeded);
            Assert.Equal(CanonicalAutomationGraphPublicationCompletionKind.DeclinedBeforeEffect, (await declinedCompletion).Kind);
            await rig.Keep(delivery.CloseAndDrainOriginalAsync());

            // A definitive no-effect refusal may be explicitly retried against
            // the same editor draft, but it receives new operation and Home
            // review identities. Uncertain/in-flight outcomes remain pinned.
            var retry = await rig.Keep(graph.Writer.StartOriginalGraphPublicationWithinSourceAsync(session, session.LocalRevision,
                GraphPublicationKind.SaveDraft, rig.Scope, rig.Retain, rig.Token));
            Assert.NotEqual(delivery.OperationId, retry.OperationId);
            Assert.NotEqual(delivery.GraphOperationId, retry.GraphOperationId);
            var completion = rig.Keep(retry.WaitOriginalCompletionAsync(rig.Token));
            var graphReview = await graph.Accept(completion, "automations.graph.save-draft");
            Assert.NotEqual(declinedReview.RequestId, graphReview);
            var bindingReview = await graph.Wait(completion, HomeCanonicalAutomationDefinitionWriteSource.BindGraphDraftAction);
            Assert.NotEqual(graphReview, bindingReview.RequestId);
            // Home graph publication alone has not rebound or rewritten the SQL row.
            var intermediate = await graph.Select(reservation.AutomationId);
            Assert.Equal(before.Row.RetainedProtectedDescriptors.Count, intermediate.Row.RetainedProtectedDescriptors.Count);
            foreach (var pair in before.Row.RetainedProtectedDescriptors) Assert.Equal(pair.Value, intermediate.Row.RetainedProtectedDescriptors[pair.Key]);
            Assert.Equal(before.Row.Value.GraphBinding, intermediate.Row.Value.GraphBinding);
            var originalHomeReads = new List<Task<IReadOnlyList<HomeGraphCreationAssociationSource.Observation>>>();
            void RetainCreationRecovery(Task actual)
            {
                rig.Retain(actual);
                if (actual is Task<IReadOnlyList<HomeGraphCreationAssociationSource.Observation>> homeRead)
                    lock (originalHomeReads) originalHomeReads.Add(homeRead);
            }
            var creationRecoveryScan = rig.Keep(graph.Writer.ReadOriginalCreationRecoveryWithinSourceAsync(
                intermediate.Page, rig.Scope, RetainCreationRecovery, rig.Token));
            var scanFailure = await Assert.ThrowsAsync<AggregateException>(() => creationRecoveryScan);
            Assert.True(creationRecoveryScan.IsFaulted);
            Task<IReadOnlyList<HomeGraphCreationAssociationSource.Observation>> originalHomeRead;
            lock (originalHomeReads)
                originalHomeRead = Assert.Single(originalHomeReads.Distinct<Task<IReadOnlyList<HomeGraphCreationAssociationSource.Observation>>>(ReferenceEqualityComparer.Instance));
            var originalCreationRefusal = await Assert.ThrowsAsync<InvalidDataException>(() => originalHomeRead);
            Assert.Equal("A stored creation publication is superseded or inconsistent. Preserve it for explicit recovery; no creation replay was admitted.",
                originalCreationRefusal.Message);
            Assert.Same(originalCreationRefusal, Assert.Single(originalHomeRead.Exception!.InnerExceptions));
            AssertOnlyOriginalCreationRefusal(scanFailure, originalCreationRefusal);
            AssertOnlyOriginalCreationRefusal(creationRecoveryScan.Exception!, originalCreationRefusal);
            // This exact failed source remains owned. No exception category or
            // later unrelated cleanup failure is acknowledged by this fixture.
            rig.Expect(originalCreationRefusal);
            Assert.True((await rig.Keep(graph.Permissions.DecideAsync(bindingReview.RequestId, HomeApprovalChoice.Decline,
                cancellationToken: rig.Token))).Succeeded);
            var unbound = await completion;
            Assert.True(retry.IsIssuedOriginalCompletion(unbound));
            Assert.Equal(CanonicalAutomationGraphPublicationCompletionKind.GraphPublishedBindingPending, unbound.Kind);
            await rig.Keep(retry.CloseAndDrainOriginalAsync());

            // Simulate a cold owner after Home publication/audit completed but
            // the independently reviewed SQL binding was declined. Recovery
            // reads the durable receipt and creates a fresh binding request;
            // it never replays the graph publication.
            var originalWriterClose = rig.Keep(graph.Writer.CloseAndDrainOriginalAsync());
            Assert.Same(originalWriterClose, graph.Writer.CloseAndDrainOriginalAsync());
            var closeFailure = await Record.ExceptionAsync(() => originalWriterClose);
            Assert.NotNull(closeFailure); Assert.True(originalWriterClose.IsFaulted);
            AssertOnlyOriginalCreationRefusal(closeFailure!, originalCreationRefusal);
            AssertOnlyOriginalCreationRefusal(originalWriterClose.Exception!, originalCreationRefusal);
            await rig.Keep(graph.Writes.CloseAndDrainOriginalAsync());
            graph = new ActualSavedGraphPublisher(rig, repository);
            var cold = await graph.Select(reservation.AutomationId);
            var recovery = await rig.Keep(graph.Writer.ReadOriginalGraphPublicationRecoveryWithinSourceAsync(
                cold.Page, cold.Row, rig.Scope, rig.Retain, rig.Token));
            Assert.NotNull(recovery);
            Assert.Equal(reservation.AutomationId, recovery!.AutomationId);
            Assert.Equal(reservation.GraphId, recovery.GraphId);
            Assert.Equal(GraphPublicationKind.SaveDraft, recovery.Kind);
            Assert.Equal(2, recovery.PublishedGraphRevision);
            var recovering = graph.Writer.RecoverOriginalGraphPublicationWithinSourceAsync(cold.Page, cold.Row,
                recovery, rig.Scope, rig.Retain, rig.Token);
            var recoveryReview = await graph.Wait(recovering, HomeCanonicalAutomationDefinitionWriteSource.BindGraphDraftAction);
            Assert.NotEqual(bindingReview.RequestId, recoveryReview.RequestId);
            Assert.True((await rig.Keep(graph.Permissions.DecideAsync(recoveryReview.RequestId, HomeApprovalChoice.Accept,
                cancellationToken: rig.Token))).Succeeded);
            var recovered = await rig.Keep(recovering);
            Assert.Equal(new AutomationDefinitionGraphBinding(reservation.GraphId, 2, null), recovered.Definition.GraphBinding);
            Assert.False(recovered.Definition.IsEnabled); Assert.Null(recovered.Definition.NextRunAt);

            var saved = await graph.Select(reservation.AutomationId);
            Assert.Equal(reservation.AutomationId, saved.Row.Value.Id);
            Assert.Equal(new AutomationDefinitionGraphBinding(reservation.GraphId, 2, null), saved.Row.Value.GraphBinding);
            Assert.False(saved.Row.Value.IsEnabled); Assert.Null(saved.Row.Value.NextRunAt);
            var linkedGraph = await rig.Keep(graph.Writer.ReadOriginalCanonicalGraphWithinSourceAsync(
                saved.Page, saved.Row, rig.Scope, rig.Retain, rig.Token));
            Assert.Equal(JsonSerializer.Serialize(recovery.PublishedGraph), JsonSerializer.Serialize(linkedGraph));
            foreach (var pair in before.Row.RetainedProtectedDescriptors.Where(pair => pair.Key is not ("instruction" or "updated_at")))
                Assert.Equal(pair.Value, saved.Row.RetainedProtectedDescriptors[pair.Key]);
            var reopened = await rig.Keep(graph.Writer.ReadOriginalSavedGraphWithinSourceAsync(saved.Page, saved.Row,
                rig.Scope, rig.Retain, rig.Token));
            Assert.NotNull(reopened); Assert.Equal(reservation.GraphId, reopened.GraphId); Assert.Equal(2, reopened.Nodes.Count);
            // A later, genuinely SQL-bound revision must not poison unrelated
            // inception-recovery scans, nor be offered as creation replay.
            Assert.Empty(await rig.Keep(graph.Writer.ReadOriginalCreationRecoveryWithinSourceAsync(saved.Page, rig.Scope, rig.Retain, rig.Token)));
            var activateSession = await rig.Keep(graph.Writer.OpenOriginalGraphEditWithinSourceAsync(saved.Page, saved.Row,
                rig.Scope, rig.Retain, rig.Token));
            var activate = await rig.Keep(graph.Writer.StartOriginalGraphPublicationWithinSourceAsync(activateSession,
                activateSession.LocalRevision, GraphPublicationKind.Activate, rig.Scope, rig.Retain, rig.Token));
            var active = rig.Keep(activate.WaitOriginalCompletionAsync(rig.Token));
            await graph.Accept(active, "automations.activate");
            await graph.Accept(active, HomeCanonicalAutomationDefinitionWriteSource.BindGraphActiveAction);
            Assert.Equal(CanonicalAutomationGraphPublicationCompletionKind.ActiveGraphDisabled, (await active).Kind);
            await rig.Keep(activate.CloseAndDrainOriginalAsync());
            var bound = await graph.Select(reservation.AutomationId);
            Assert.Equal(new AutomationDefinitionGraphBinding(reservation.GraphId, 2, 2), bound.Row.Value.GraphBinding);
            Assert.False(bound.Row.Value.IsEnabled); Assert.Null(bound.Row.Value.NextRunAt);
            Assert.Empty(await rig.Keep(repository.GetRunsAsync(reservation.AutomationId, 8, rig.Token)));
            Assert.Empty((await rig.Keep(graph.Permissions.GetSnapshotAsync(cancellationToken: rig.Token))).PendingRequests);
        }
        catch (Exception cause) { failures.Add(cause); }
        foreach (var acquire in new Func<Task>[] { graph.Writer.CloseAndDrainOriginalAsync, graph.Writes.CloseAndDrainOriginalAsync })
        {
            Task? close = null;
            try { close = acquire(); rig.Retain(close); await close; }
            catch (Exception cause) { rig.AddUnexpected(close?.Exception ?? cause, failures); }
        }
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count != 0) throw new AggregateException("Actual graph publication/control/owner close failed; original fixtures retained.", failures);

        static void AssertOnlyOriginalCreationRefusal(Exception observed, InvalidDataException original)
        {
            if (observed is AggregateException group)
            {
                Assert.NotEmpty(group.InnerExceptions);
                foreach (var cause in group.InnerExceptions) AssertOnlyOriginalCreationRefusal(cause, original);
            }
            else Assert.Same(original, observed);
        }
    });
    private sealed class ActualSavedGraphPublisher
    {
        private readonly Rig _rig;
        internal readonly CanonicalAutomationLibraryOriginalReadOwner Library;
        internal readonly CanonicalAutomationDefinitionOriginalWriteOwner Writer;
        internal readonly HomeCanonicalAutomationDefinitionWriteSource Writes;
        internal readonly HomePermissionTrustService Permissions;
        internal ActualSavedGraphPublisher(Rig rig, AutomationRepository repository)
        {
            _rig = rig; Library = ActualAutomationReadSource(rig, repository); Writer = new(Library);
            var sqlPolicy = new HomeCanonicalAutomationDefinitionActionPolicySource();
            var graphPolicy = new HomeAutomationCreationGraphActionPolicySource();
            Permissions = new(rig.Home, (app, action) => sqlPolicy.TryGet(app, action) ?? graphPolicy.TryGet(app, action));
            HomeCanonicalAutomationDefinitionWriteSource? writes = null;
            var registry = new HomeGraphPublicationResourceRegistry();
            var resources = new ResourceAuthorizationService(rig.Profiles,
                [new HomeCanonicalAutomationDefinitionResourceResolver(() => writes ?? throw new InvalidOperationException("Actual SQL owner unavailable.")), registry]);
            var broker = new HomeResourceOperationBroker(resources, Permissions);
            Writes = writes = new(rig.Home, rig.Profiles, resources, broker, Permissions, Writer); Writer.BindOriginalHomeWriteSource(Writes);
            var schemas = CanonicalAutomationCoreNodes.CreateRegistry(); var graphs = new HomeVersionedNodeGraphRepository(rig.Home, schemas);
            var ownership = new HomeResourceStoreOwnershipAuthority(rig.Ownership, rig.Profiles);
            var publisher = new HomeGraphPublicationOwner(rig.Home, rig.Profiles, ownership, graphs, broker, Permissions, [Writer], registry);
            var association = new HomeGraphCreationAssociationSource(rig.Home, rig.Profiles, ownership, graphs, publisher, broker, Writes, Writer);
            Writer.BindOriginalCreationGraphSource(association, schemas);
        }
        internal Task<ICanonicalAutomationLibraryOriginalObservation> Page() => _rig.Keep(((ICanonicalAutomationLibraryOriginalReadSource)Library)
            .ReadOriginalLibraryWithinSourceAsync(_rig.Actor, new(Limit: 8), _rig.Scope, _rig.Retain, _rig.Token));
        internal async Task<(ICanonicalAutomationLibraryOriginalObservation Page, AutomationOwnerRead<AutomationDefinition> Row)> Select(Guid id)
        { var page = await Page(); return (page, Assert.Single(page.Definitions, row => row.Value.Id == id)); }
        internal async Task<HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequest> Wait(Task actual, string action)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromSeconds(15))
            {
                var matches = (await _rig.Keep(Permissions.GetSnapshotAsync(cancellationToken: _rig.Token))).PendingRequests
                    .Where(request => request.Scope.ActionName == action).ToArray();
                if (matches.Length != 0) { var request = Assert.Single(matches); Assert.True(request.Policy.RequiresPerActionApproval); return request; }
                if (actual.IsCompleted) { await actual; throw new InvalidOperationException("The original operation completed before its expected review."); }
                await Task.Delay(10, _rig.Token);
            }
            throw new TimeoutException("No genuine graph/definition review arrived.");
        }
        internal async Task<string> Accept(Task actual, string action)
        {
            var request = await Wait(actual, action);
            Assert.True((await _rig.Keep(Permissions.DecideAsync(request.RequestId, HomeApprovalChoice.Accept, cancellationToken: _rig.Token))).Succeeded);
            return request.RequestId;
        }
    }
    private sealed class CallerGraphSession : ICanonicalAutomationOriginalGraphEditSession
    {
        internal int FieldsRead;
        private T Refuse<T>() { FieldsRead++; throw new InvalidOperationException("Caller metadata must not be inspected before private issuance."); }
        public Guid AutomationId => Refuse<Guid>();
        public AuthenticatedResourceActor Actor => Refuse<AuthenticatedResourceActor>();
        public GraphDocument SavedDraft => Refuse<GraphDocument>();
        public GraphDocument CurrentDraft => Refuse<GraphDocument>();
        public long LocalRevision => Refuse<long>();
        public bool CanEdit => Refuse<bool>();
        public bool HasUnsubmittedChanges => Refuse<bool>();
        public IReadOnlyList<GraphNodeType> RegisteredNodeTypes => Refuse<IReadOnlyList<GraphNodeType>>();
    }
    private sealed class CallerGraphTestObservation : ICanonicalAutomationOriginalGraphTestObservation
    {
        internal int FieldsRead;
        private T Refuse<T>() { FieldsRead++; throw new InvalidOperationException("Caller result metadata is not owner-issued authority."); }
        public ICanonicalAutomationOriginalGraphEditSession OriginalSession => Refuse<ICanonicalAutomationOriginalGraphEditSession>();
        public AuthenticatedResourceActor Actor => Refuse<AuthenticatedResourceActor>();
        public Guid AutomationId => Refuse<Guid>();
        public Guid GraphId => Refuse<Guid>();
        public long SavedDraftRevision => Refuse<long>();
        public long LocalRevision => Refuse<long>();
        public string SourceDigest => Refuse<string>();
        public AutomationGraphRunResult Result => Refuse<AutomationGraphRunResult>();
    }
}
