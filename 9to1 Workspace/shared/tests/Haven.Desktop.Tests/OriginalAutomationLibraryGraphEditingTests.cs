#if !ANDROID
using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Application.Automations;
using Haven.Application.NodeGraph;
using Haven.Core;
using Haven.Desktop.Views.Pages.Automations;
using Haven.Infrastructure;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;

namespace Haven.Desktop.Tests;

// Authored controls only. Uses the maintained actual Linux Home/SQLite rig and
// real original creator, schema catalogue and editor; no mock successful writer.
public sealed partial class CanonicalCompatibleTaskContextCompositionTests
{
    [AvaloniaFact(SkipUnless = nameof(LinuxLibraryFixtureSupported), Skip = "Actual Linux native custody fixture; installed platform acceptance remains separate.")]
    public Task Canonical_graph_CUI_reopens_edits_and_simulates_all_513_genuinely_saved_nodes() => Run(async rig =>
    {
        // These are supported individual edits and three separately reviewed
        // saves. No private session, Home receipt or graph record is fabricated.
        rig.AllowGraphCapacityFixtureSetup();
        var (source, repository) = rig.CreateOriginalAutomationLibrary();
        var graph = new ActualGraphEditingLibrary(rig, Assert.IsType<CanonicalAutomationLibraryOriginalReadOwner>(source));
        var failures = new List<Exception>();
        try
        {
            var saved = await CreateCapacityGraphThroughOriginalOwner(rig, graph);
            Assert.Equal(513, saved.Draft.Nodes.Count); Assert.Single(saved.Draft.Connections);
            Assert.Equal(4, saved.Draft.Revision); Assert.False(saved.Definition.IsEnabled);
            Assert.Null(saved.Definition.NextRunAt); Assert.Null(saved.Definition.GraphBinding!.ActiveRevision);
            var homeBefore = await File.ReadAllBytesAsync(Path.Combine(rig.Root, "Home", "state.json"), rig.Token);
            var sqliteBefore = await rig.ReadOriginalAutomationDescriptors(source);
            var savedBefore = JsonSerializer.Serialize(saved.Draft);
            var runsBefore = JsonSerializer.Serialize(await rig.Keep(repository.GetRunsAsync(saved.Definition.Id, 8, rig.Token)));
            using var app = new CancellationTokenSource(); using var native = new CancellationTokenSource();
            var window = new Window { Width = 1200, Height = 1000 }; window.Show();
            OriginalAutomationLibraryDesktopPage? page = null; var closedHealthy = false;
            try
            {
                page = OriginalAutomationLibraryDesktopPage.BindOriginal(graph.Library, rig.Home.Profiles, window,
                    app.Token, native.Token, actual => page = actual, graph.Writer);
                window.Content = page; await rig.Keep(page.InitializeAsync(rig.Token));
                var selected = Assert.Single(SavedLibraryRows(page));
                await rig.Keep(page.Bindings.DispatchAsync("select", selected.Target, rig.Token).AsTask());
                Assert.True(BindingValue<bool>(page, "HasStoredGraph"), BindingValue<string>(page, "GraphStatus"));
                Assert.Contains("513 nodes", BindingValue<string>(page, "GraphStatus"));
                Assert.True(BindingValue<bool>(page, "CanOpenGraphEditor"), BindingValue<string>(page, "GraphStatus"));
                await rig.Keep(page.Bindings.DispatchAsync("open-graph-editor", null, rig.Token).AsTask());
                Assert.True(BindingValue<bool>(page, "HasGraphEditor"), BindingValue<string>(page, "GraphEditorStatus"));
                Assert.Contains(saved.Draft.GraphId.ToString("D"), BindingValue<string>(page, "GraphEditorIdentity"));
                Assert.Contains("saved Draft 4", BindingValue<string>(page, "GraphEditorIdentity"));

                var shownIds = new List<string>();
                while (true)
                {
                    var rows = DraftRows(page, "GraphEditorNodes"); Assert.NotEmpty(rows);
                    shownIds.AddRange(rows.Select(row => CapacityItemText(page, row, "Key")));
                    if (!BindingValue<bool>(page, "CanNextGraphDraftPage")) break;
                    Assert.True(shownIds.Count < saved.Draft.Nodes.Count, "The actual editor pagination must advance.");
                    await rig.Keep(page.Bindings.DispatchAsync("draft-graph-next", null, rig.Token).AsTask());
                }
                Assert.Equal(saved.Draft.Nodes.Select(node => "draft-node-" + node.NodeId.ToString("N")), shownIds);
                Assert.Contains("of 513", BindingValue<string>(page, "GraphEditorPageLabel"));
                var lastNode = saved.Draft.Nodes[^1];
                var last = Assert.Single(DraftRows(page, "GraphEditorNodes"),
                    row => CapacityItemText(page, row, "Key") == "draft-node-" + lastNode.NodeId.ToString("N"));
                await rig.Keep(page.Bindings.DispatchAsync("select-edit-node", DraftTarget(page, last), rig.Token).AsTask());
                Assert.Equal("saved final node", BindingValue<string>(page, "GraphEditorValue"));
                Assert.Single(DraftRows(page, "GraphEditorConnections"));
                Assert.True(page.Bindings.TrySetValue("GraphEditorValue", "latest local value beyond node 512"));
                await rig.Keep(page.Bindings.DispatchAsync("apply-graph-value", null, rig.Token).AsTask());
                Assert.True(BindingValue<bool>(page, "CanSaveGraphDraft"));
                var localIdentity = BindingValue<string>(page, "GraphEditorIdentity");
                Assert.Contains("local edit 5", localIdentity);
                await PumpSavedLibrary(window);
                var testButton = Assert.Single(page.GetVisualDescendants().OfType<Button>(),
                    button => Label(button) == "Test current draft · simulated");
                Assert.True(testButton.IsEnabled); Assert.True(BindingValue<bool>(page, "CanTestGraphDraft"));
                var previous = page.Bindings.OriginalCommand;
                testButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var simulation = page.Bindings.OriginalCommand ?? throw new InvalidOperationException("The authored Test action did not retain its original command.");
                Assert.NotSame(previous, simulation); await rig.Keep(simulation); await PumpSavedLibrary(window);
                Assert.True(BindingValue<bool>(page, "HasGraphTestResult"));
                Assert.Contains("Simulation completed with 513 node(s)", BindingValue<string>(page, "GraphTestStatus"));
                Assert.Contains("saved Draft 4 · local edit 5", BindingValue<string>(page, "GraphTestIdentity"));
                Assert.Equal(localIdentity, BindingValue<string>(page, "GraphEditorIdentity"));
                var trace = DraftRows(page, "GraphTestRows");
                Assert.Equal(saved.Draft.Nodes.Select(node => "trace-" + node.NodeId.ToString("N")),
                    trace.Select(row => CapacityItemText(page, row, "Key")));
                Assert.All(trace, row => Assert.StartsWith("Succeeded · Node ", CapacityItemText(page, row, "Title")));
                var finalTrace = Assert.Single(trace, row => CapacityItemText(page, row, "Key") == "trace-" + lastNode.NodeId.ToString("N"));
                Assert.Contains("Simulated output: latest local value beyond node 512", CapacityItemText(page, finalTrace, "Detail"));
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), text =>
                    text.Text?.Contains("Simulated output: latest local value beyond node 512", StringComparison.Ordinal) == true);

                // Removing the count ceiling must not widen the registered
                // literal-value schema or let un-applied text enter simulation.
                Assert.True(page.Bindings.TrySetValue("GraphEditorValue", "{{input}}"));
                Assert.False(BindingValue<bool>(page, "CanTestGraphDraft"));
                await rig.Keep(page.Bindings.DispatchAsync("apply-graph-value", null, rig.Token).AsTask());
                Assert.Contains("graph.validation.failed", BindingValue<string>(page, "GraphEditorStatus"));
                Assert.Equal(localIdentity, BindingValue<string>(page, "GraphEditorIdentity"));
                Assert.True(page.Bindings.TrySetValue("GraphEditorValue", "latest local value beyond node 512"));
                Assert.True(BindingValue<bool>(page, "HasGraphTestResult"));
                Assert.Equal(homeBefore, await File.ReadAllBytesAsync(Path.Combine(rig.Root, "Home", "state.json"), rig.Token));
                Assert.Equal(sqliteBefore, await rig.ReadOriginalAutomationDescriptors(source));
                Assert.Equal(runsBefore, JsonSerializer.Serialize(await rig.Keep(repository.GetRunsAsync(saved.Definition.Id, 8, rig.Token))));
                Assert.Empty((await rig.Keep(graph.Permissions.GetSnapshotAsync(cancellationToken: rig.Token))).PendingRequests);
                var current = await ReadCapacitySavedSelection(rig, graph, saved.Definition.Id);
                Assert.False(current.Row.Value.IsEnabled); Assert.Null(current.Row.Value.NextRunAt);
                Assert.Null(current.Row.Value.GraphBinding!.ActiveRevision);
                var reopened = await rig.Keep(graph.Writer.ReadOriginalSavedGraphWithinSourceAsync(current.Page, current.Row,
                    rig.Scope, rig.Retain, rig.Token));
                Assert.Equal(savedBefore, JsonSerializer.Serialize(reopened));
                await rig.Keep(page.Bindings.DispatchAsync("discard-graph-edits", null, rig.Token).AsTask());
                Assert.False(BindingValue<bool>(page, "HasGraphEditor"));
                Assert.False(BindingValue<bool>(page, "HasGraphTestResult"));
            }
            catch (Exception cause) { failures.Add(cause); }
            finally
            {
                if (page is not null)
                {
                    Task? close = null;
                    try
                    {
                        close = rig.Keep(page.CloseAndDrainAsync());
                        Assert.Same(close, page.OriginalClose); Assert.Same(close, page.CloseAndDrainAsync());
                        await close; Assert.Null(page.Content); closedHealthy = true;
                    }
                    catch (Exception cause) { failures.Add(close?.Exception ?? cause); }
                }
                else closedHealthy = true;
                if (closedHealthy) window.Close();
            }
        }
        catch (Exception cause) { failures.Add(cause); }
        foreach (var acquire in new Func<Task>[] { graph.Writer.CloseAndDrainOriginalAsync, graph.Writes.CloseAndDrainOriginalAsync })
        {
            Task? close = null;
            try { close = rig.Keep(acquire()); await close; }
            catch (Exception cause) { failures.Add(close?.Exception ?? cause); }
        }
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count != 0) throw new AggregateException("Actual 513-node graph journey and original owner cleanup failed; evidence retained.", failures);
    });

    [AvaloniaFact(SkipUnless = nameof(LinuxLibraryFixtureSupported), Skip = "Actual Linux native custody fixture; installed platform acceptance remains separate.")]
    public Task Saved_embedded_graph_inspector_pages_through_all_513_original_node_identities_without_rewriting()
        => Run(async rig =>
    {
        var (source, repository) = rig.CreateOriginalAutomationLibrary();
        var ids = Enumerable.Range(0, 513).Select(_ => Guid.NewGuid()).ToArray();
        // This is the supported compact stored Automation format. Missing
        // presentation fields/ports retain the existing legacy codec defaults;
        // it is not a canonical Home publication or a synthetic read source.
        var storedJson = JsonSerializer.Serialize(new
        {
            version = AutomationGraphDefinition.CurrentVersion,
            nodes = ids.Select((id, index) => new
            {
                id, category = index == ids.Length - 1 ? BuiltInAutomationNodeCategory.Action : "Trigger",
                parameters = index != ids.Length - 1 ? new Dictionary<string, string>() : new Dictionary<string, string>
                    { ["action"] = "emit", ["value"] = "stored value " + index }
            }).ToArray(),
            edges = Array.Empty<AutomationGraphEdgeDefinition>()
        });
        Assert.True(AutomationGraphCodec.TryDeserialize(storedJson, out var storedGraph));
        Assert.Equal(ids, storedGraph.Nodes.Select(node => node.Id));
        Assert.Empty(AutomationGraphRunner.ValidateStructure(storedGraph));
        Assert.Empty(AutomationGraphEditorAdapter.ValidateConfiguration(storedGraph));
        var automationId = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        var payload = ScheduledGraphAutomationPayloadCodec.Serialize(automationId, ids[0], "Saved 513-node inspection", storedJson, null);
        var definition = new AutomationDefinition(automationId, "Saved 513-node inspection", HavenMode.Chat, payload,
            AutomationScheduleKind.Once, "{\"at\":\"2030-01-02T03:04:05Z\"}", null, null, false, now, now);
        // Fixture initialization uses the actual repository before any READ.
        await rig.Keep(repository.UpsertAsync(definition, rig.Token));
        var homeBefore = await File.ReadAllBytesAsync(Path.Combine(rig.Root, "Home", "state.json"), rig.Token);
        var sqliteBefore = await rig.ReadOriginalAutomationDescriptors(source);
        await WithActualSavedLibrary(rig, source, async (window, page) =>
        {
            var row = Assert.Single(SavedLibraryRows(page));
            await rig.Keep(page.Bindings.DispatchAsync("select", row.Target, rig.Token).AsTask());
            Assert.True(BindingValue<bool>(page, "HasStoredGraph"), BindingValue<string>(page, "GraphStatus"));
            Assert.True(BindingValue<bool>(page, "CanInspectGraph"), BindingValue<string>(page, "GraphStatus"));
            Assert.Contains("513 nodes · 0 connections · 0 structure/configuration diagnostic(s)", BindingValue<string>(page, "GraphStatus"));
            Assert.Empty(DraftRows(page, "GraphDiagnostics"));
            Assert.False(BindingValue<bool>(page, "CanOpenGraphEditor"));
            Assert.False(BindingValue<bool>(page, "CanTestGraphDraft"));
            var shownIds = new List<string>();
            while (true)
            {
                var nodes = DraftRows(page, "GraphNodes"); Assert.NotEmpty(nodes);
                shownIds.AddRange(nodes.Select(node => CapacityItemText(page, node, "Key")));
                if (!BindingValue<bool>(page, "CanGraphNext")) break;
                Assert.True(shownIds.Count < ids.Length, "The actual saved inspector pagination must advance.");
                await rig.Keep(page.Bindings.DispatchAsync("graph-next", null, rig.Token).AsTask());
            }
            Assert.Equal(ids.Select(value => value.ToString("N")), shownIds);
            Assert.Contains("of 513", BindingValue<string>(page, "GraphPageLabel"));
            var last = Assert.Single(DraftRows(page, "GraphNodes"),
                node => CapacityItemText(page, node, "Key") == ids[^1].ToString("N"));
            await rig.Keep(page.Bindings.DispatchAsync("graph-node", DraftTarget(page, last), rig.Token).AsTask());
            Assert.Equal(ids[^1].ToString("D"), BindingValue<string>(page, "GraphNodeIdentity"));
            Assert.Contains(DraftRows(page, "GraphParameters"), parameter =>
                CapacityItemText(page, parameter, "Title") == "value" && CapacityItemText(page, parameter, "Detail") == "stored value 512");
            await PumpSavedLibrary(window);
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "stored value 512");
            Assert.Equal(homeBefore, await File.ReadAllBytesAsync(Path.Combine(rig.Root, "Home", "state.json"), rig.Token));
            Assert.Equal(sqliteBefore, await rig.ReadOriginalAutomationDescriptors(source));
            var unchanged = Assert.Single(await rig.Keep(repository.GetAllAsync(rig.Token)));
            Assert.Equal(payload, unchanged.Instruction); Assert.False(unchanged.IsEnabled); Assert.Null(unchanged.NextRunAt);
            Assert.Empty(await rig.Keep(repository.GetRunsAsync(automationId, 8, rig.Token)));
            Assert.Empty((await rig.Keep(rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token))).PendingRequests);
        });
    });

    private static string CapacityItemText(OriginalAutomationLibraryDesktopPage page, object row, string key)
    { Assert.True(page.Bindings.TryGetItemValue(row, key, out var value)); return Assert.IsType<string>(value); }

    private static async Task<(ICanonicalAutomationLibraryOriginalObservation Page, AutomationOwnerRead<AutomationDefinition> Row)>
        ReadCapacitySavedSelection(Rig rig, ActualGraphEditingLibrary graph, Guid id)
    {
        var page = await rig.Keep(((ICanonicalAutomationLibraryOriginalReadSource)graph.Library)
            .ReadOriginalLibraryWithinSourceAsync(rig.Actor, new(Limit: 8), rig.Scope, rig.Retain, rig.Token));
        Assert.True(((ICanonicalAutomationLibraryOriginalReadSource)graph.Library).IsIssuedOriginalObservation(page));
        return (page, Assert.Single(page.Definitions, row => row.Value.Id == id));
    }

    private static async Task<(AutomationDefinition Definition, GraphDocument Draft)> CreateCapacityGraphThroughOriginalOwner(
        Rig rig, ActualGraphEditingLibrary graph)
    {
        var first = await rig.Keep(((ICanonicalAutomationLibraryOriginalReadSource)graph.Library)
            .ReadOriginalLibraryWithinSourceAsync(rig.Actor, new(Limit: 8), rig.Scope, rig.Retain, rig.Token));
        var reservation = await rig.Keep(graph.Writer.CaptureOriginalCreationWithinSourceAsync(first,
            "Genuine saved 513-node graph", rig.Scope, rig.Retain, rig.Token));
        var creation = await rig.Keep(graph.Writer.StartOriginalCreationWithinSourceAsync(reservation,
            rig.Scope, rig.Retain, rig.Token));
        var created = rig.Keep(creation.WaitOriginalCompletionAsync(rig.Token));
        await graph.AcceptNext(created, "automations.graph.save-draft");
        await graph.AcceptNext(created, HomeCanonicalAutomationDefinitionWriteSource.CreateAction);
        Assert.Equal(CanonicalAutomationCreationCompletionKind.CreatedDisabled, (await created).Kind);
        await rig.Keep(creation.CloseAndDrainOriginalAsync());
        var count = 0;
        while (count < 513)
        {
            var selected = await ReadCapacitySavedSelection(rig, graph, reservation.AutomationId);
            var session = await rig.Keep(graph.Writer.OpenOriginalGraphEditWithinSourceAsync(selected.Page, selected.Row,
                rig.Scope, rig.Retain, rig.Token));
            Assert.True(graph.Writer.IsIssuedOriginalGraphEditSession(session)); Assert.True(session.CanEdit);
            var next = Math.Min(513, count + 200);
            while (count < next)
            {
                var type = count == 0 ? CanonicalAutomationCoreNodes.ManualType : CanonicalAutomationCoreNodes.EmitType;
                var edited = await rig.Keep(graph.Writer.EditOriginalGraphWithinSourceAsync(session, session.LocalRevision,
                    new(CanonicalAutomationGraphEditKind.AddNode, type), rig.Scope, rig.Retain, rig.Token));
                Assert.True(edited.Succeeded, edited.Code); count++;
                Assert.Equal(count, edited.Document.Nodes.Count);
            }
            if (count == 513)
            {
                var draft = session.CurrentDraft;
                var manual = Assert.Single(draft.Nodes, node => node.TypeId == CanonicalAutomationCoreNodes.ManualType);
                var last = draft.Nodes[^1];
                Assert.True((await rig.Keep(graph.Writer.EditOriginalGraphWithinSourceAsync(session, session.LocalRevision,
                    new(CanonicalAutomationGraphEditKind.SetValue, NodeId: last.NodeId, Value: "saved final node"),
                    rig.Scope, rig.Retain, rig.Token))).Succeeded);
                Assert.True((await rig.Keep(graph.Writer.EditOriginalGraphWithinSourceAsync(session, session.LocalRevision,
                    new(CanonicalAutomationGraphEditKind.Connect, OutputPortId: Assert.Single(manual.Ports).PortId,
                        InputPortId: Assert.Single(last.Ports, port => port.Direction == GraphPortDirection.Input).PortId),
                    rig.Scope, rig.Retain, rig.Token))).Succeeded);
            }
            var publication = await rig.Keep(graph.Writer.StartOriginalGraphPublicationWithinSourceAsync(session,
                session.LocalRevision, GraphPublicationKind.SaveDraft, rig.Scope, rig.Retain, rig.Token));
            var completion = rig.Keep(publication.WaitOriginalCompletionAsync(rig.Token));
            await graph.AcceptNext(completion, "automations.graph.save-draft");
            await graph.AcceptNext(completion, HomeCanonicalAutomationDefinitionWriteSource.BindGraphDraftAction);
            Assert.Equal(CanonicalAutomationGraphPublicationCompletionKind.SavedDisabled, (await completion).Kind);
            await rig.Keep(publication.CloseAndDrainOriginalAsync());
        }
        var final = await ReadCapacitySavedSelection(rig, graph, reservation.AutomationId);
        var saved = await rig.Keep(graph.Writer.ReadOriginalSavedGraphWithinSourceAsync(final.Page, final.Row,
            rig.Scope, rig.Retain, rig.Token)) ?? throw new InvalidOperationException("The original saved graph was not reopened.");
        Assert.Equal(reservation.GraphId, saved.GraphId);
        Assert.Empty(CanonicalAutomationCoreNodes.CreateRegistry().Validate(saved));
        return (final.Row.Value, saved);
    }

    private sealed partial class Rig
    {
        // Test-operation timeout only: this fixture deliberately uses the real
        // per-edit/read and per-publication owners instead of bulk state injection.
        internal void AllowGraphCapacityFixtureSetup() => _active.CancelAfter(TimeSpan.FromMinutes(3));
    }

    [AvaloniaFact(SkipUnless = nameof(LinuxLibraryFixtureSupported), Skip = "Actual Linux native custody fixture; installed platform acceptance remains separate.")]
    public Task Canonical_graph_CUI_edits_and_simulates_same_draft_preserving_saved_state_and_navigation_guards() => Run(async rig =>
    {
        var (source, repository) = rig.CreateOriginalAutomationLibrary();
        var graph = new ActualGraphEditingLibrary(rig, Assert.IsType<CanonicalAutomationLibraryOriginalReadOwner>(source));
        var failures = new List<Exception>();
        try
        {
            using var app = new CancellationTokenSource(); using var native = new CancellationTokenSource();
            var window = new Window { Width = 1200, Height = 1000 }; window.Show();
            OriginalAutomationLibraryDesktopPage? page = null; var healthy = false;
            try
            {
                page = OriginalAutomationLibraryDesktopPage.BindOriginal(graph.Library, rig.Home.Profiles, window,
                    app.Token, native.Token, actual => page = actual, graph.Writer, expectedActor: rig.Actor);
                window.Content = page; await rig.Keep(page.InitializeAsync(rig.Token));
                Assert.True(page.CanPrepareOriginalBrowseClose());
                Assert.True(page.Bindings.TrySetValue("NewAutomationName", "Unsaved name"));
                Assert.False(page.CanPrepareOriginalBrowseClose());
                await page.Bindings.DispatchAsync("discard-new", null, rig.Token);
                Assert.True(page.CanPrepareOriginalBrowseClose());
                Assert.True(page.Bindings.TrySetValue("NewAutomationName", "Actual typed graph editor"));
                var creation = rig.Keep(page.Bindings.DispatchAsync("create-draft", null, rig.Token).AsTask());
                await graph.AcceptNext(creation, "automations.graph.save-draft");
                await graph.AcceptNext(creation, HomeCanonicalAutomationDefinitionWriteSource.CreateAction);
                await creation;
                await rig.Keep(page.Bindings.DispatchAsync("refresh", null, rig.Token).AsTask());
                var saved = Assert.Single(SavedLibraryRows(page));
                await rig.Keep(page.Bindings.DispatchAsync("select", saved.Target, rig.Token).AsTask());
                var homeBefore = await File.ReadAllBytesAsync(Path.Combine(rig.Root, "Home", "state.json"), rig.Token);
                var sqliteBefore = await rig.ReadOriginalAutomationDescriptors(source);
                Assert.False(BindingValue<bool>(page, "CanTestGraphDraft"));
                await rig.Keep(page.Bindings.DispatchAsync("open-graph-editor", null, rig.Token).AsTask());
                Assert.True(BindingValue<bool>(page, "HasGraphEditor"));
                async Task ClickCurrentDraftTest()
                {
                    await PumpSavedLibrary(window);
                    var button = page.GetVisualDescendants().OfType<Button>()
                        .Single(value => Label(value) == "Test current draft · simulated");
                    Assert.True(button.IsEnabled);
                    var previous = page.Bindings.OriginalCommand;
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var actual = page.Bindings.OriginalCommand ?? throw new InvalidOperationException("The actual CUI did not dispatch its current draft simulation.");
                    Assert.NotSame(previous, actual); await rig.Keep(actual); await PumpSavedLibrary(window);
                }
                await ClickCurrentDraftTest();
                Assert.True(BindingValue<bool>(page, "HasGraphTestResult"));
                Assert.Contains("Simulated · saved Draft 1 · local edit 1", BindingValue<string>(page, "GraphTestIdentity"));
                Assert.Contains(DraftRows(page, "GraphTestRows"), row => page.Bindings.TryGetItemValue(row, "Title", out var value) && Equals(value, "graph.empty"));
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "graph.empty");
                Assert.Contains("Simulation did not complete", BindingValue<string>(page, "GraphTestStatus"));
                var emptyResultRow = Assert.Single(DraftRows(page, "GraphTestRows"));
                var trigger = DraftRow(page, "GraphEditorTypes", "Title", CanonicalAutomationCoreNodes.ManualType);
                var staleAdd = DraftTarget(page, trigger);
                await rig.Keep(page.Bindings.DispatchAsync("add-graph-node", staleAdd, rig.Token).AsTask());
                Assert.False(BindingValue<bool>(page, "HasGraphTestResult"));
                Assert.Empty(DraftRows(page, "GraphTestRows"));
                Assert.False(page.Bindings.TryGetItemValue(emptyResultRow, "Title", out _));
                Assert.Throws<InvalidOperationException>(() => { _ = page.Bindings.DispatchAsync("add-graph-node", staleAdd, rig.Token); });
                var emit = DraftRow(page, "GraphEditorTypes", "Title", CanonicalAutomationCoreNodes.EmitType);
                await rig.Keep(page.Bindings.DispatchAsync("add-graph-node", DraftTarget(page, emit), rig.Token).AsTask());
                Assert.Equal(2, DraftRows(page, "GraphEditorNodes").Length);
                Assert.False(page.Bindings.IsActionAvailable("refresh"));
                Assert.False(page.Bindings.IsActionAvailable("archives"));
                Assert.False(page.Bindings.IsActionAvailable("select"));
                Assert.False(page.Bindings.IsActionAvailable("create-draft"));
                Assert.False(page.CanPrepareOriginalBrowseClose());
                Assert.False(page.Bindings.TrySetValue("EditName", "Must not invalidate dirty graph"));
                Assert.False(page.Bindings.TrySetValue("Search", "Do not lose draft"));
                var manualNode = DraftRow(page, "GraphEditorNodes", "Title", CanonicalAutomationCoreNodes.ManualType);
                await page.Bindings.DispatchAsync("select-edit-node", DraftTarget(page, manualNode), rig.Token);
                var output = DraftRow(page, "GraphEditorPorts", "Title", "Output: out");
                await page.Bindings.DispatchAsync("select-graph-port", DraftTarget(page, output), rig.Token);
                var emitNode = DraftRow(page, "GraphEditorNodes", "Title", CanonicalAutomationCoreNodes.EmitType);
                await page.Bindings.DispatchAsync("select-edit-node", DraftTarget(page, emitNode), rig.Token);
                var input = DraftRow(page, "GraphEditorPorts", "Title", "Input: in");
                await page.Bindings.DispatchAsync("select-graph-port", DraftTarget(page, input), rig.Token);
                Assert.True(page.Bindings.IsActionAvailable("connect-graph-ports"));
                await rig.Keep(page.Bindings.DispatchAsync("connect-graph-ports", null, rig.Token).AsTask());
                Assert.Single(DraftRows(page, "GraphEditorConnections"));
                Assert.True(page.Bindings.TrySetValue("GraphEditorValue", "literal local value"));
                await rig.Keep(page.Bindings.DispatchAsync("apply-graph-value", null, rig.Token).AsTask());
                var draftIdentityBefore = BindingValue<string>(page, "GraphEditorIdentity");
                await ClickCurrentDraftTest();
                Assert.True(BindingValue<bool>(page, "HasGraphTestResult"));
                Assert.Equal(draftIdentityBefore, BindingValue<string>(page, "GraphEditorIdentity"));
                Assert.Contains("Simulation completed with 2 node(s)", BindingValue<string>(page, "GraphTestStatus"));
                Assert.Equal(2, DraftRows(page, "GraphTestRows").Length);
                var simulatedEmit = Assert.Single(DraftRows(page, "GraphTestRows"), row =>
                    page.Bindings.TryGetItemValue(row, "Detail", out var value) && value is string detail &&
                    detail.Contains("Simulated output: literal local value", StringComparison.Ordinal));
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), text =>
                    text.Text?.Contains("Simulated output: literal local value", StringComparison.Ordinal) == true);
                Assert.True(page.Bindings.IsActionAvailable("save-graph-draft"));
                Assert.False(page.Bindings.IsActionAvailable("activate-graph-draft"));
                Assert.True(page.Bindings.TrySetValue("GraphEditorValue", "{{input}}"));
                Assert.False(BindingValue<bool>(page, "CanTestGraphDraft"));
                Assert.False(BindingValue<bool>(page, "HasGraphTestResult"));
                Assert.False(page.Bindings.TryGetItemValue(simulatedEmit, "Detail", out _));
                Assert.Contains("Apply the edited value", BindingValue<string>(page, "GraphTestStatus"));
                Assert.Throws<InvalidOperationException>(() => { _ = page.Bindings.DispatchAsync("test-graph-draft", null, rig.Token); });
                await rig.Keep(page.Bindings.DispatchAsync("apply-graph-value", null, rig.Token).AsTask());
                Assert.Equal("{{input}}", BindingValue<string>(page, "GraphEditorValue"));
                Assert.Contains("graph.validation.failed", BindingValue<string>(page, "GraphEditorStatus"));
                Assert.True(page.Bindings.TrySetValue("GraphEditorValue", "literal local value"));
                Assert.True(BindingValue<bool>(page, "HasGraphTestResult"));
                Assert.True(BindingValue<bool>(page, "CanTestGraphDraft"));
                var connection = Assert.Single(DraftRows(page, "GraphEditorConnections"));
                await rig.Keep(page.Bindings.DispatchAsync("disconnect-graph-link", DraftTarget(page, connection), rig.Token).AsTask());
                Assert.False(BindingValue<bool>(page, "HasGraphTestResult"));
                Assert.False(page.Bindings.TryGetItemValue(simulatedEmit, "Detail", out _));
                Assert.Empty(DraftRows(page, "GraphEditorConnections"));
                await rig.Keep(page.Bindings.DispatchAsync("undo-graph-edit", null, rig.Token).AsTask());
                Assert.Single(DraftRows(page, "GraphEditorConnections"));
                Assert.False(BindingValue<bool>(page, "HasGraphTestResult"));
                await rig.Keep(page.Bindings.DispatchAsync("redo-graph-edit", null, rig.Token).AsTask());
                Assert.Empty(DraftRows(page, "GraphEditorConnections"));
                Assert.False(page.Bindings.TryGetItemValue(new object(), "Target", out _));
                Assert.Equal(homeBefore, await File.ReadAllBytesAsync(Path.Combine(rig.Root, "Home", "state.json"), rig.Token));
                Assert.Equal(sqliteBefore, await rig.ReadOriginalAutomationDescriptors(source));
                Assert.Empty(await rig.Keep(repository.GetRunsAsync(Assert.Single(await rig.Keep(repository.GetAllAsync(rig.Token))).Id, 8, rig.Token)));
                Assert.Empty((await rig.Keep(graph.Permissions.GetSnapshotAsync(cancellationToken: rig.Token))).PendingRequests);
                await page.Bindings.DispatchAsync("discard-graph-edits", null, rig.Token);
                Assert.False(BindingValue<bool>(page, "HasGraphEditor"));
                Assert.False(BindingValue<bool>(page, "HasGraphTestResult"));
                Assert.False(BindingValue<bool>(page, "CanTestGraphDraft"));
                Assert.True(page.Bindings.IsActionAvailable("refresh"));
                await PumpSavedLibrary(window);
            }
            catch (Exception cause) { failures.Add(cause); }
            finally
            {
                if (page is not null) try { await rig.Keep(page.CloseAndDrainAsync()); healthy = true; }
                    catch (Exception cause) { failures.Add(cause); }
                else healthy = true;
                if (healthy) window.Close();
            }
        }
        catch (Exception cause) { failures.Add(cause); }
        foreach (var close in new Func<Task>[] { graph.Writer.CloseAndDrainOriginalAsync, graph.Writes.CloseAndDrainOriginalAsync })
            try { await rig.Keep(close()); } catch (Exception cause) { failures.Add(cause); }
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count != 0) throw new AggregateException("Actual graph UI/body/owner close failed; original evidence retained.", failures);
    });
    [AvaloniaFact(SkipUnless = nameof(LinuxLibraryFixtureSupported), Skip = "Actual Linux native custody fixture; installed platform acceptance remains separate.")]
    public Task Canonical_graph_CUI_held_simulation_refuses_selection_and_joins_retirement_without_publishing() => Run(async rig =>
    {
        var (source, repository) = rig.CreateOriginalAutomationLibrary();
        var graph = new ActualGraphEditingLibrary(rig, Assert.IsType<CanonicalAutomationLibraryOriginalReadOwner>(source));
        var failures = new List<Exception>();
        using var app = new CancellationTokenSource(); using var native = new CancellationTokenSource();
        var window = new Window { Width = 1200, Height = 1000 }; window.Show();
        OriginalAutomationLibraryDesktopPage? page = null;
        Task? simulation = null, close = null;
        SemaphoreSlim? sameHomeGate = null; var gateHeld = false;
        var simulationJoined = false; var closeJoined = false;
        try
        {
            page = OriginalAutomationLibraryDesktopPage.BindOriginal(graph.Library, rig.Home.Profiles, window,
                app.Token, native.Token, actual => page = actual, graph.Writer);
            window.Content = page; await rig.Keep(page.InitializeAsync(rig.Token));
            Assert.True(page.Bindings.TrySetValue("NewAutomationName", "Actual held CUI simulation"));
            var creation = rig.Keep(page.Bindings.DispatchAsync("create-draft", null, rig.Token).AsTask());
            await graph.AcceptNext(creation, "automations.graph.save-draft");
            await graph.AcceptNext(creation, HomeCanonicalAutomationDefinitionWriteSource.CreateAction);
            await creation;
            await rig.Keep(page.Bindings.DispatchAsync("refresh", null, rig.Token).AsTask());
            var selected = Assert.Single(SavedLibraryRows(page));
            await rig.Keep(page.Bindings.DispatchAsync("select", selected.Target, rig.Token).AsTask());
            await rig.Keep(page.Bindings.DispatchAsync("open-graph-editor", null, rig.Token).AsTask());
            Assert.True(page.Bindings.IsActionAvailable("select")); // A clean draft permits navigation before Test.
            Assert.True(BindingValue<bool>(page, "CanTestGraphDraft"));
            await PumpSavedLibrary(window);
            var button = page.GetVisualDescendants().OfType<Button>()
                .Single(value => Label(value) == "Test current draft · simulated");
            Assert.True(button.IsEnabled);
            var tree = page.Content; Assert.NotNull(tree);
            var homeBefore = await File.ReadAllBytesAsync(Path.Combine(rig.Root, "Home", "state.json"), rig.Token);
            var sqliteBefore = await rig.ReadOriginalAutomationDescriptors(source);

            // The actual sealed file store uses this per-path gate for its reads.
            // Holding that existing gate does not substitute a graph/profile source
            // or manufacture a successful simulation result.
            var field = typeof(FileHomeCoreStateStore).GetField("_gate", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            sameHomeGate = Assert.IsType<SemaphoreSlim>(field.GetValue(rig.Home.StateStore));
            await sameHomeGate.WaitAsync(rig.Token); gateHeld = true;
            var previous = page.Bindings.OriginalCommand;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            simulation = page.Bindings.OriginalCommand ?? throw new InvalidOperationException("The real Test control did not retain its original command.");
            rig.Retain(simulation); Assert.NotSame(previous, simulation);
            Assert.False(simulation.IsCompleted); Assert.True(BindingValue<bool>(page, "Busy"));
            Assert.False(page.Bindings.IsActionAvailable("select"));
            Assert.False(page.Bindings.IsActionAvailable("refresh"));
            Assert.False(page.Bindings.IsActionAvailable("discard-graph-edits"));
            Assert.False(page.Bindings.TrySetValue("Search", "must not replace the held editor"));
            Assert.Throws<InvalidOperationException>(() => { _ = page.Bindings.DispatchAsync("select", selected.Target, rig.Token); });
            Assert.Throws<InvalidOperationException>(() => { _ = page.Bindings.DispatchAsync("test-graph-draft", null, rig.Token); });
            Assert.Same(simulation, page.Bindings.OriginalCommand);
            Assert.False(BindingValue<bool>(page, "HasGraphTestResult")); Assert.Empty(DraftRows(page, "GraphTestRows"));

            close = rig.Keep(page.CloseAndDrainAsync());
            Assert.Same(close, page.OriginalClose); Assert.Same(close, page.CloseAndDrainAsync());
            // Still on the UI thread, before the accepted command's continuation
            // can settle. Retirement must retain that command and its actual tree.
            Assert.False(simulation.IsCompleted); Assert.False(close.IsCompleted); Assert.Same(tree, page.Content);
            sameHomeGate.Release(); gateHeld = false;
            await JoinSimulationCancellation(simulation, requireCancellation: true); simulationJoined = true;
            await JoinSimulationCancellation(close, requireCancellation: true); closeJoined = true;
            Assert.True(simulation.IsCompleted); Assert.True(close.IsFaulted);
            Assert.True(page.OriginalBindingsClose?.IsFaulted);
            foreach (var actual in new[] { page.OriginalLoaderIdle, page.OriginalLoaderTerminal })
            {
                Assert.NotNull(actual); Assert.True(actual.IsCompleted);
                rig.Retain(actual); await JoinSimulationCancellation(actual, requireCancellation: false);
            }
            if (page.OriginalLoaderDispose is { } dispose)
            { rig.Retain(dispose); await JoinSimulationCancellation(dispose, requireCancellation: false); }
            // An observed cancellation remains an original failed occurrence.
            // The page keeps that evidence/tree instead of claiming clean release.
            Assert.Same(tree, page.Content); Assert.True(window.IsVisible);
            Assert.False(BindingValue<bool>(page, "HasGraphTestResult")); Assert.Empty(DraftRows(page, "GraphTestRows"));
            Assert.False(BindingValue<bool>(page, "CanTestGraphDraft"));
            Assert.Equal(homeBefore, await File.ReadAllBytesAsync(Path.Combine(rig.Root, "Home", "state.json"), rig.Token));
            Assert.Equal(sqliteBefore, await rig.ReadOriginalAutomationDescriptors(source));
            var saved = Assert.Single(await rig.Keep(repository.GetAllAsync(rig.Token)));
            Assert.False(saved.IsEnabled);
            Assert.Empty(await rig.Keep(repository.GetRunsAsync(saved.Id, 8, rig.Token)));
            Assert.Empty((await rig.Keep(graph.Permissions.GetSnapshotAsync(cancellationToken: rig.Token))).PendingRequests);
        }
        catch (Exception cause) { failures.Add(cause); }
        finally
        {
            if (gateHeld) { sameHomeGate!.Release(); gateHeld = false; }
            if (page is not null)
            {
                try { close ??= rig.Keep(page.CloseAndDrainAsync()); }
                catch (Exception cause) { failures.Add(cause); }
            }
            if (simulation is not null && !simulationJoined)
                try { await JoinSimulationCancellation(simulation, requireCancellation: false); }
                catch (Exception cause) { failures.Add(cause); }
            if (close is not null && !closeJoined)
                try { await JoinSimulationCancellation(close, requireCancellation: false); }
                catch (Exception cause) { failures.Add(cause); }
            if (page is null || close?.IsCompletedSuccessfully == true) window.Close();
        }
        foreach (var acquire in new Func<Task>[] { graph.Writer.CloseAndDrainOriginalAsync, graph.Writes.CloseAndDrainOriginalAsync })
            try { await rig.Keep(acquire()); } catch (Exception cause) { failures.Add(cause); }
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count != 0) throw new AggregateException("Actual held graph CUI/retirement custody failed; originals retained.", failures);

        async Task JoinSimulationCancellation(Task actual, bool requireCancellation)
        {
            var observed = await Record.ExceptionAsync(() => actual);
            if (observed is null) { Assert.False(requireCancellation); return; }
            AssertOnlyGraphSimulationCancellation(actual.Exception ?? observed);
            rig.KeepExpected(actual, observed);
        }
    });

    private static void AssertOnlyGraphSimulationCancellation(Exception actual)
    {
        if (actual is AggregateException group)
        {
            Assert.NotEmpty(group.InnerExceptions);
            foreach (var cause in group.InnerExceptions) AssertOnlyGraphSimulationCancellation(cause);
        }
        else Assert.IsAssignableFrom<OperationCanceledException>(actual);
    }

    private static object[] DraftRows(OriginalAutomationLibraryDesktopPage page, string path)
    { Assert.True(page.Bindings.TryGetValue(path, out var value)); return Assert.IsAssignableFrom<IEnumerable>(value).Cast<object>().ToArray(); }
    private static object DraftRow(OriginalAutomationLibraryDesktopPage page, string collection, string field, string text) =>
        Assert.Single(DraftRows(page, collection), row => page.Bindings.TryGetItemValue(row, field, out var value) && Equals(value, text));
    private static object DraftTarget(OriginalAutomationLibraryDesktopPage page, object row)
    { Assert.True(page.Bindings.TryGetItemValue(row, "Target", out var value)); Assert.NotNull(value); return value; }
    private sealed class ActualGraphEditingLibrary
    {
        private readonly Rig _rig;
        internal readonly CanonicalAutomationLibraryOriginalReadOwner Library;
        internal readonly CanonicalAutomationDefinitionOriginalWriteOwner Writer;
        internal readonly HomeCanonicalAutomationDefinitionWriteSource Writes;
        internal readonly HomePermissionTrustService Permissions;
        internal ActualGraphEditingLibrary(Rig rig, CanonicalAutomationLibraryOriginalReadOwner library)
        {
            _rig = rig; Library = library; Writer = new(library);
            var sqlPolicy = new HomeCanonicalAutomationDefinitionActionPolicySource();
            var graphPolicy = new HomeAutomationCreationGraphActionPolicySource();
            Permissions = new(rig.Home.StateStore, (app, action) => sqlPolicy.TryGet(app, action) ?? graphPolicy.TryGet(app, action));
            HomeCanonicalAutomationDefinitionWriteSource? writes = null;
            var sqlResources = new HomeCanonicalAutomationDefinitionResourceResolver(() => writes ?? throw new InvalidOperationException("Actual SQL review owner unavailable."));
            var graphResources = new HomeGraphPublicationResourceRegistry();
            var resources = new ResourceAuthorizationService(rig.Home.Profiles, [sqlResources, graphResources]);
            var broker = new HomeResourceOperationBroker(resources, Permissions);
            Writes = writes = new(rig.Home.StateStore, rig.Home.Profiles, resources, broker, Permissions, Writer);
            Writer.BindOriginalHomeWriteSource(Writes);
            var schemas = CanonicalAutomationCoreNodes.CreateRegistry();
            var repository = new HomeVersionedNodeGraphRepository(rig.Home.StateStore, schemas);
            var publisher = new HomeGraphPublicationOwner(rig.Home.StateStore, rig.Home.Profiles, rig.Home.Ownership,
                repository, broker, Permissions, [Writer], graphResources);
            var association = new HomeGraphCreationAssociationSource(rig.Home.StateStore, rig.Home.Profiles,
                rig.Home.Ownership, repository, publisher, broker, Writes, Writer);
            Writer.BindOriginalCreationGraphSource(association, schemas);
        }
        internal async Task AcceptNext(Task sameActual, string action)
        {
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(15))
            {
                var all = (await _rig.Keep(Permissions.GetSnapshotAsync(cancellationToken: _rig.Token))).PendingRequests;
                var matching = all.Where(request => request.Scope.ActionName == action).ToArray();
                if (matching.Length != 0)
                {
                    var request = Assert.Single(matching); Assert.True(request.Policy.RequiresPerActionApproval);
                    Assert.True((await _rig.Keep(Permissions.DecideAsync(request.RequestId, HomeApprovalChoice.Accept,
                        cancellationToken: _rig.Token))).Succeeded); return;
                }
                if (sameActual.IsCompleted) { await sameActual; throw new InvalidOperationException("The genuine creation completed without its next Home review."); }
                await Task.Delay(10, _rig.Token);
            }
            throw new TimeoutException("No actual original graph/definition review arrived.");
        }
    }
}
#endif
