using System.Runtime.ExceptionServices;
using System.Text.Json;
using Haven.Application;
using Haven.Application.Automations;
using Haven.Application.NodeGraph;
using Haven.Core;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using Xunit;

namespace Haven.Infrastructure.Tests;

public sealed partial class CanonicalProjectContextStoreReadOwnerTests
{
    [LinuxOriginalStoreFact]
    public Task Maintained_thirteen_column_graph_publication_reopens_the_exact_reviewed_disabled_draft() => Run(rig =>
        WithMaintainedGraphSchemaPublisher(rig, async (graph, repository) =>
        {
            var before = await CreateMaintainedSchemaAutomation(rig, graph, "Current schema publication");
            var session = await EditMaintainedSchemaDraft(rig, graph, before, "Reviewed current-schema value");
            var reviewed = session.CurrentDraft;
            var publication = await rig.Keep(graph.Writer.StartOriginalGraphPublicationWithinSourceAsync(session,
                session.LocalRevision, GraphPublicationKind.SaveDraft, rig.Scope, rig.Retain, rig.Token));
            Assert.True(graph.Writer.IsIssuedOriginalGraphPublicationObservation(publication));
            var completion = rig.Keep(publication.WaitOriginalCompletionAsync(rig.Token));
            var graphRequest = await graph.Accept(completion, "automations.graph.save-draft");
            var bindingRequest = await graph.Wait(completion, HomeCanonicalAutomationDefinitionWriteSource.BindGraphDraftAction);
            Assert.NotEqual(graphRequest, bindingRequest.RequestId);

            // The actual Home publication alone cannot change the SQL binding.
            var awaitingApproval = await graph.Select(before.Row.Value.Id);
            AssertSameMaintainedSchemaRow(before.Row, awaitingApproval.Row);
            Assert.True((await rig.Keep(graph.Permissions.DecideAsync(bindingRequest.RequestId,
                HomeApprovalChoice.Accept, cancellationToken: rig.Token))).Succeeded);
            var completed = await completion;
            Assert.True(publication.IsIssuedOriginalCompletion(completed));
            Assert.Equal(CanonicalAutomationGraphPublicationCompletionKind.SavedDisabled, completed.Kind);
            await rig.Keep(publication.CloseAndDrainOriginalAsync());

            var after = await graph.Select(before.Row.Value.Id);
            AssertMaintainedAutomationColumns(after.Row);
            Assert.Equal(new AutomationDefinitionGraphBinding(reviewed.GraphId, 2, null), after.Row.Value.GraphBinding);
            Assert.Equal(2, after.Row.Value.Revision);
            Assert.False(after.Row.Value.IsEnabled); Assert.Null(after.Row.Value.NextRunAt);
            Assert.Null(after.Row.Value.ArchivedAt);
            Assert.Equal(AutomationScheduleKind.Unscheduled, after.Row.Value.ScheduleKind);
            Assert.Equal(AutomationOperationalState.Disabled, after.Row.Value.OperationalState);
            var receipt = after.Row.Value.LastOwnerCommit ?? throw new InvalidOperationException("The real SQL owner receipt is missing.");
            Assert.Equal(publication.OperationId, receipt.OperationId);
            Assert.Equal(rig.Identity.StoreId, receipt.StoreId); Assert.Equal(before.Row.Value.Id, receipt.EntityId);
            Assert.Equal(rig.Actor.ProfileId, receipt.ObservedOwner.ProfileId);
            Assert.Equal(rig.Actor.ActorId, receipt.ObservedOwner.ActorId);
            Assert.Equal(1, receipt.ExpectedRevision); Assert.Equal(2, receipt.CommittedRevision);
            Assert.Equal(before.Row.RetainedProtectedDescriptors.Keys.OrderBy(key => key, StringComparer.Ordinal),
                after.Row.RetainedProtectedDescriptors.Keys.OrderBy(key => key, StringComparer.Ordinal));
            foreach (var field in before.Row.RetainedProtectedDescriptors.Where(field => field.Key is not ("instruction" or "updated_at")))
                Assert.Equal(field.Value, after.Row.RetainedProtectedDescriptors[field.Key]);

            var reopened = await rig.Keep(graph.Writer.ReadOriginalSavedGraphWithinSourceAsync(after.Page, after.Row,
                rig.Scope, rig.Retain, rig.Token)) ?? throw new InvalidOperationException("The genuine reviewed graph was not reopened.");
            Assert.Equal(JsonSerializer.Serialize(reviewed with { Revision = 2 }), JsonSerializer.Serialize(reopened));
            var reopenedEditor = await rig.Keep(graph.Writer.OpenOriginalGraphEditWithinSourceAsync(after.Page, after.Row,
                rig.Scope, rig.Retain, rig.Token));
            Assert.True(graph.Writer.IsIssuedOriginalGraphEditSession(reopenedEditor)); Assert.True(reopenedEditor.CanEdit);
            Assert.False(reopenedEditor.HasUnsubmittedChanges);
            Assert.Equal(JsonSerializer.Serialize(reopened), JsonSerializer.Serialize(reopenedEditor.CurrentDraft));
            Assert.Empty(await rig.Keep(repository.GetRunsAsync(before.Row.Value.Id, 8, rig.Token)));
            Assert.Empty((await rig.Keep(graph.Permissions.GetSnapshotAsync(cancellationToken: rig.Token))).PendingRequests);
        }));

    [LinuxOriginalStoreFact]
    public Task Maintained_thirteen_column_binding_decline_keeps_the_row_and_recovers_without_republishing() => Run(rig =>
        WithMaintainedGraphSchemaPublisher(rig, async (graph, repository) =>
        {
            var before = await CreateMaintainedSchemaAutomation(rig, graph, "Current schema pending binding");
            var session = await EditMaintainedSchemaDraft(rig, graph, before, "Preserved published value");
            var reviewed = session.CurrentDraft;
            var publication = await rig.Keep(graph.Writer.StartOriginalGraphPublicationWithinSourceAsync(session,
                session.LocalRevision, GraphPublicationKind.SaveDraft, rig.Scope, rig.Retain, rig.Token));
            var completion = rig.Keep(publication.WaitOriginalCompletionAsync(rig.Token));
            var graphRequest = await graph.Accept(completion, "automations.graph.save-draft");
            var refusedBinding = await graph.Wait(completion, HomeCanonicalAutomationDefinitionWriteSource.BindGraphDraftAction);
            Assert.NotEqual(graphRequest, refusedBinding.RequestId);
            AssertSameMaintainedSchemaRow(before.Row, (await graph.Select(before.Row.Value.Id)).Row);
            Assert.True((await rig.Keep(graph.Permissions.DecideAsync(refusedBinding.RequestId,
                HomeApprovalChoice.Decline, cancellationToken: rig.Token))).Succeeded);
            var declined = await completion;
            Assert.True(publication.IsIssuedOriginalCompletion(declined));
            Assert.Equal(CanonicalAutomationGraphPublicationCompletionKind.GraphPublishedBindingPending, declined.Kind);
            await rig.Keep(publication.CloseAndDrainOriginalAsync());
            var unbound = await graph.Select(before.Row.Value.Id);
            AssertSameMaintainedSchemaRow(before.Row, unbound.Row);
            Assert.Empty(await rig.Keep(repository.GetRunsAsync(before.Row.Value.Id, 8, rig.Token)));
            Assert.Empty((await rig.Keep(graph.Permissions.GetSnapshotAsync(cancellationToken: rig.Token))).PendingRequests);

            // Read the SAME Home's actual stored graph only as independent
            // evidence. This observer neither publishes nor grants anything.
            var homeGraphs = new HomeVersionedNodeGraphRepository(rig.Home, CanonicalAutomationCoreNodes.CreateRegistry());
            var published = await rig.Keep(homeGraphs.GetAsync(reviewed.GraphId, rig.Token))
                ?? throw new InvalidOperationException("The original Home publication was not retained.");
            Assert.Equal(JsonSerializer.Serialize(reviewed with { Revision = 2 }), JsonSerializer.Serialize(published.Draft));
            Assert.Null(published.Active);
            Assert.Equal(publication.GraphOperationId, published.LastPublication!.OperationId);
            var publishedBytes = JsonSerializer.Serialize(published);
            var recovery = await rig.Keep(graph.Writer.ReadOriginalGraphPublicationRecoveryWithinSourceAsync(
                unbound.Page, unbound.Row, rig.Scope, rig.Retain, rig.Token))
                ?? throw new InvalidOperationException("The original pending binding was not available for explicit recovery.");
            Assert.True(graph.Writer.IsIssuedOriginalGraphPublicationRecovery(recovery));
            Assert.Equal(before.Row.Value.Id, recovery.AutomationId); Assert.Equal(reviewed.GraphId, recovery.GraphId);
            Assert.Equal(2, recovery.PublishedGraphRevision); Assert.Equal(GraphPublicationKind.SaveDraft, recovery.Kind);
            Assert.Equal(JsonSerializer.Serialize(published.Draft), JsonSerializer.Serialize(recovery.PublishedGraph));
            var recovering = rig.Keep(graph.Writer.RecoverOriginalGraphPublicationWithinSourceAsync(unbound.Page, unbound.Row,
                recovery, rig.Scope, rig.Retain, rig.Token));
            var recoveryRequest = await graph.Wait(recovering, HomeCanonicalAutomationDefinitionWriteSource.BindGraphDraftAction);
            Assert.NotEqual(refusedBinding.RequestId, recoveryRequest.RequestId);
            Assert.Equal(publishedBytes, JsonSerializer.Serialize(await rig.Keep(homeGraphs.GetAsync(reviewed.GraphId, rig.Token))));
            AssertSameMaintainedSchemaRow(before.Row, (await graph.Select(before.Row.Value.Id)).Row);
            Assert.True((await rig.Keep(graph.Permissions.DecideAsync(recoveryRequest.RequestId,
                HomeApprovalChoice.Accept, cancellationToken: rig.Token))).Succeeded);
            var acknowledged = await recovering;
            Assert.Equal(new AutomationDefinitionGraphBinding(reviewed.GraphId, 2, null), acknowledged.Definition.GraphBinding);
            Assert.False(acknowledged.Definition.IsEnabled); Assert.Null(acknowledged.Definition.NextRunAt);
            Assert.NotEqual(publication.OperationId, acknowledged.Definition.LastOwnerCommit!.OperationId);

            var after = await graph.Select(before.Row.Value.Id);
            AssertMaintainedAutomationColumns(after.Row);
            Assert.Equal(2, after.Row.Value.Revision);
            Assert.Equal(acknowledged.Definition.LastOwnerCommit, after.Row.Value.LastOwnerCommit);
            Assert.Equal(new AutomationDefinitionGraphBinding(reviewed.GraphId, 2, null), after.Row.Value.GraphBinding);
            foreach (var field in before.Row.RetainedProtectedDescriptors.Where(field => field.Key is not ("instruction" or "updated_at")))
                Assert.Equal(field.Value, after.Row.RetainedProtectedDescriptors[field.Key]);
            var reopened = await rig.Keep(graph.Writer.ReadOriginalSavedGraphWithinSourceAsync(after.Page, after.Row,
                rig.Scope, rig.Retain, rig.Token));
            Assert.Equal(JsonSerializer.Serialize(published.Draft), JsonSerializer.Serialize(reopened));
            Assert.Equal(publishedBytes, JsonSerializer.Serialize(await rig.Keep(homeGraphs.GetAsync(reviewed.GraphId, rig.Token))));
            Assert.Empty(await rig.Keep(repository.GetRunsAsync(before.Row.Value.Id, 8, rig.Token)));
            Assert.Empty((await rig.Keep(graph.Permissions.GetSnapshotAsync(cancellationToken: rig.Token))).PendingRequests);
        }));

    private static async Task WithMaintainedGraphSchemaPublisher(Rig rig,
        Func<ActualSavedGraphPublisher, AutomationRepository, Task> body)
    {
        // Use the maintained migration and the real original import. There is
        // deliberately no test-only ALTER, synthetic descriptor or graph seed.
        var repository = new AutomationRepository(rig.Database);
        await rig.Import("canonical.sqlite");
        var graph = new ActualSavedGraphPublisher(rig, repository);
        var failures = new List<Exception>();
        try { await body(graph, repository); } catch (Exception cause) { failures.Add(cause); }
        foreach (var close in new Func<Task>[] { graph.Writer.CloseAndDrainOriginalAsync, graph.Writes.CloseAndDrainOriginalAsync })
            try { await rig.Keep(close()); } catch (Exception cause) { failures.Add(cause); }
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count != 0) throw new AggregateException("Actual maintained-schema graph operation and close failed; original causes retained.", failures);
    }

    private static async Task<(ICanonicalAutomationLibraryOriginalObservation Page, AutomationOwnerRead<AutomationDefinition> Row)>
        CreateMaintainedSchemaAutomation(Rig rig, ActualSavedGraphPublisher graph, string name)
    {
        var reservation = await rig.Keep(graph.Writer.CaptureOriginalCreationWithinSourceAsync(await graph.Page(), name,
            rig.Scope, rig.Retain, rig.Token));
        var creation = await rig.Keep(graph.Writer.StartOriginalCreationWithinSourceAsync(reservation,
            rig.Scope, rig.Retain, rig.Token));
        var completion = rig.Keep(creation.WaitOriginalCompletionAsync(rig.Token));
        var graphRequest = await graph.Accept(completion, "automations.graph.save-draft");
        var definitionRequest = await graph.Accept(completion, HomeCanonicalAutomationDefinitionWriteSource.CreateAction);
        Assert.NotEqual(graphRequest, definitionRequest);
        Assert.Equal(CanonicalAutomationCreationCompletionKind.CreatedDisabled, (await completion).Kind);
        await rig.Keep(creation.CloseAndDrainOriginalAsync());
        var created = await graph.Select(reservation.AutomationId);
        AssertMaintainedAutomationColumns(created.Row);
        Assert.Equal(reservation.AutomationId, created.Row.Value.Id);
        Assert.Equal(new AutomationDefinitionGraphBinding(reservation.GraphId, 1, null), created.Row.Value.GraphBinding);
        Assert.Equal(1, created.Row.Value.Revision); Assert.False(created.Row.Value.IsEnabled);
        Assert.Null(created.Row.Value.NextRunAt); Assert.Null(created.Row.Value.ArchivedAt);
        return created;
    }

    private static async Task<ICanonicalAutomationOriginalGraphEditSession> EditMaintainedSchemaDraft(Rig rig,
        ActualSavedGraphPublisher graph,
        (ICanonicalAutomationLibraryOriginalObservation Page, AutomationOwnerRead<AutomationDefinition> Row) selected,
        string value)
    {
        var session = await rig.Keep(graph.Writer.OpenOriginalGraphEditWithinSourceAsync(selected.Page, selected.Row,
            rig.Scope, rig.Retain, rig.Token));
        Assert.True(graph.Writer.IsIssuedOriginalGraphEditSession(session)); Assert.True(session.CanEdit);
        foreach (var type in new[] { CanonicalAutomationCoreNodes.ManualType, CanonicalAutomationCoreNodes.EmitType })
            Assert.True((await rig.Keep(graph.Writer.EditOriginalGraphWithinSourceAsync(session, session.LocalRevision,
                new(CanonicalAutomationGraphEditKind.AddNode, type), rig.Scope, rig.Retain, rig.Token))).Succeeded);
        var manual = Assert.Single(session.CurrentDraft.Nodes, node => node.TypeId == CanonicalAutomationCoreNodes.ManualType);
        var emit = Assert.Single(session.CurrentDraft.Nodes, node => node.TypeId == CanonicalAutomationCoreNodes.EmitType);
        Assert.True((await rig.Keep(graph.Writer.EditOriginalGraphWithinSourceAsync(session, session.LocalRevision,
            new(CanonicalAutomationGraphEditKind.SetValue, NodeId: emit.NodeId, Value: value),
            rig.Scope, rig.Retain, rig.Token))).Succeeded);
        Assert.True((await rig.Keep(graph.Writer.EditOriginalGraphWithinSourceAsync(session, session.LocalRevision,
            new(CanonicalAutomationGraphEditKind.Connect, OutputPortId: Assert.Single(manual.Ports).PortId,
                InputPortId: Assert.Single(emit.Ports, port => port.Direction == GraphPortDirection.Input).PortId),
            rig.Scope, rig.Retain, rig.Token))).Succeeded);
        Assert.Equal(2, session.CurrentDraft.Nodes.Count); Assert.Single(session.CurrentDraft.Connections);
        Assert.True(session.HasUnsubmittedChanges);
        return session;
    }

    private static void AssertMaintainedAutomationColumns(AutomationOwnerRead<AutomationDefinition> row)
    {
        string[] expected = ["id", "name", "mode", "instruction", "schedule_kind", "schedule_json", "next_run_at", "container_id",
            "is_enabled", "created_at", "updated_at", "lease_token", "lease_until"];
        Assert.Equal(expected.OrderBy(key => key, StringComparer.Ordinal),
            row.RetainedProtectedDescriptors.Keys.OrderBy(key => key, StringComparer.Ordinal));
        Assert.DoesNotContain("archived_at", row.RetainedProtectedDescriptors.Keys);
        Assert.Null(row.RetainedProtectedDescriptors["lease_token"]);
        Assert.Null(row.RetainedProtectedDescriptors["lease_until"]);
    }

    private static void AssertSameMaintainedSchemaRow(AutomationOwnerRead<AutomationDefinition> expected,
        AutomationOwnerRead<AutomationDefinition> observed)
    {
        AssertMaintainedAutomationColumns(observed);
        Assert.Equal(JsonSerializer.Serialize(expected.Value), JsonSerializer.Serialize(observed.Value));
        foreach (var field in expected.RetainedProtectedDescriptors)
            Assert.Equal(field.Value, observed.RetainedProtectedDescriptors[field.Key]);
    }
}
