using Avalonia.Controls;
using Avalonia.Headless;
using CakeOS.Cui.Runtime;
using Haven.Core;
using HavenOS.Apps.Spaces.Atlas;
using HavenOS.Apps.Spaces.Tasks;
using HavenOS.Apps.Spaces.UI.Atlas;
using Xunit;

namespace HavenOS.Apps.Spaces.Tests;

public sealed class SpacesAtlasSurfacesTests
{
    [Fact]
    public async Task All_seven_atlas_spaces_surfaces_compile_and_render_with_zero_diagnostics()
    {
        var now = DateTimeOffset.UtcNow;
        var thread = new TasksThread(
            Guid.NewGuid(), null, "V8 Spaces Parity", TasksThreadState.Running,
            new TasksProjectContext("9to1", "Active repo", "/tmp/proj", WorkspaceAccepted: true),
            [], [],
            [
                new TasksAgentJob(
                    Guid.NewGuid(), Guid.NewGuid(), "Presentation specialist",
                    "Draft slide outline from attached notes", TasksAgentJobState.Running,
                    50, "3 of 6 slides drafted",
                    [
                        new TasksJobOutput(Guid.NewGuid(), TasksOutputKind.Artifact, "Revision Deck", "Editable deck", "present://deck-1", Observed: true, now),
                        new TasksJobOutput(Guid.NewGuid(), TasksOutputKind.File, "Unverified Draft.pdf", "Pending dispatch", "file:///tmp/pending.pdf", Observed: false, now)
                    ],
                    [], Guid.NewGuid(), null, now, now, null)
            ],
            now, now);

        var subagentsState = SpacesAtlasProjections.FromTasksThread(thread);
        Assert.Single(subagentsState.Items);
        Assert.True(subagentsState.Items[0].CanStop);

        // Observed == false outputs must be filtered out fail-closed.
        var generatedFiles = SpacesAtlasProjections.FromObservedOutputs(thread.Jobs[0].Outputs);
        Assert.Single(generatedFiles);
        Assert.Equal("Revision Deck", generatedFiles[0].Title);
        Assert.False(generatedFiles[0].IsExportedFile);

        var detailState = new SpacesSubagentDetailState(
            subagentsState.Items[0].Id, "Presentation specialist", "Running",
            "Draft 6-slide revision deck from attached notes",
            "Granted inputs: 3 attached notes",
            "Allowed outputs: Present artifact",
            "Budget: local CPU lane",
            CanStop: true, CanRetry: false,
            [new SpacesSubagentActivityEvent("ev-1", "Drafted slide 3 of 6", "17:25 GMT")]);

        // No Assumptions case: the canonical bank is the per-task SpaceTaskWidget tab.
        var workLog = new[]
        {
            new SpacesWorkLogEntry("wl-1", "Created Present artifact", "Presentation specialist · 17:25 GMT", "Completed")
        };
        var exportRecovery = new SpacesExportFailureRecord(
            "art-1", "Revision materials PDF", "PDF", "/tmp/export/revision.pdf", 2,
            "Export service unavailable", NativeArtifactPreserved: true,
            CanRetry: true, CanSaveCopy: true, CanOpenNative: true);
        var presentWorking = new SpacesLiveArtifactWorkingState(
            "present://deck-1", "A clearer way to learn", "3 of 6 slides drafted",
            "Active specialist cursor: Slide 3 title block", CanSteer: true, CanOpen: true,
            [new SpacesLiveArtifactElement("s-1", "Slide 1", "Overview")]);
        var canvasWorking = new SpacesLiveArtifactWorkingState(
            "canvas://map-1", "Learning map", "8 objects · 6 connections",
            "Active specialist cursor: Connecting final two nodes", CanSteer: true, CanOpen: true,
            [new SpacesLiveArtifactElement("n-1", "Node A", "Connected to Node B")]);

        var dispatched = new List<string>();
        ValueTask Dispatch(string cmd, object? param, CancellationToken _)
        {
            dispatched.Add($"{cmd}:{param}");
            return ValueTask.CompletedTask;
        }

        await using var session = HeadlessUnitTestSession.StartNew(typeof(SpacesTestApp));
        await session.Dispatch<bool>(() =>
        {
            var cases = new (Func<CakeOS.Cui.CuiDocument> Load, SpacesAtlasCuiBindingsBase Bindings)[]
            {
                (SpacesAtlasSurfaceCuiDocuments.LoadSubagents, new SpacesSubagentsCuiBindings(() => subagentsState, Dispatch)),
                (SpacesAtlasSurfaceCuiDocuments.LoadSubagentDetail, new SpacesSubagentDetailCuiBindings(() => detailState, Dispatch)),
                (SpacesAtlasSurfaceCuiDocuments.LoadWorkLog, new SpacesWorkLogCuiBindings(() => "1 receipt", () => workLog, Dispatch)),
                (SpacesAtlasSurfaceCuiDocuments.LoadGeneratedFiles, new SpacesGeneratedFilesCuiBindings(() => generatedFiles, Dispatch)),
                (SpacesAtlasSurfaceCuiDocuments.LoadExportRecovery, new SpacesExportRecoveryCuiBindings(() => exportRecovery, Dispatch)),
                (SpacesAtlasSurfaceCuiDocuments.LoadPresentWorking, new SpacesLiveArtifactWorkingCuiBindings("present-working", () => presentWorking, Dispatch)),
                (SpacesAtlasSurfaceCuiDocuments.LoadCanvasWorking, new SpacesLiveArtifactWorkingCuiBindings("canvas-working", () => canvasWorking, Dispatch)),
            };

            foreach (var (load, bindings) in cases)
            {
                using var loader = new CuiControlLoader();
                loader.SetBindingContext(bindings);
                loader.SetActionDispatcher(bindings);
                var (tree, diagnostics) = loader.TryLoad(load());
                Assert.Empty(diagnostics);
                var root = Assert.IsAssignableFrom<Control>(tree);
                loader.WireBindings(root);
            }
            return Task.FromResult(true);
        }, CancellationToken.None);

        // Verify fail-closed action dispatch on export recovery
        var recoveryBindings = new SpacesExportRecoveryCuiBindings(() => exportRecovery, Dispatch);
        await recoveryBindings.DispatchAsync("export-recovery.retry", "art-1");
        Assert.Contains("export-recovery.retry:art-1", dispatched);

        var unboundRecovery = new SpacesExportRecoveryCuiBindings(() => exportRecovery, dispatch: null);
        Assert.Equal(false, unboundRecovery.IsActionAvailable("export-recovery.retry"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            unboundRecovery.DispatchAsync("export-recovery.retry", "art-1").AsTask());
    }
}
