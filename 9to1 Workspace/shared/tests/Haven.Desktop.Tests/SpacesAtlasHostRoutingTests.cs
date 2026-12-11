using Haven.Core;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Spaces;
using HavenOS.Apps.Browse;
using HavenOS.Apps.Spaces.Atlas;
using HavenOS.Apps.Spaces.Tasks;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed class SpacesAtlasHostRoutingTests
{
    [Fact]
    public void Atlas_surface_routes_roundtrip_all_seven_canonical_ids_and_fail_closed_on_unknown()
    {
        foreach (SpacesAtlasSurfaceKind kind in Enum.GetValues<SpacesAtlasSurfaceKind>())
        {
            var address = SpacesBrowseAppContentSession.CreateAtlasSurfaceRouteAddress(kind);
            Assert.True(SpacesBrowseAppContentSession.TryReadAtlasSurfaceRoute(address, out var parsed));
            Assert.Equal(kind, parsed);
        }

        Assert.False(SpacesBrowseAppContentSession.TryReadAtlasSurfaceRoute(
            AppContentAddress.Parse("9to1://spaces/assistant"), out _));
        Assert.Throws<FormatException>(() => SpacesBrowseAppContentSession.TryReadAtlasSurfaceRoute(
            AppContentAddress.Parse("9to1://spaces/atlas/nonexistent-surface"), out _));
        Assert.Throws<FormatException>(() => SpacesBrowseAppContentSession.TryReadAtlasSurfaceRoute(
            AppContentAddress.Parse("9to1://spaces/atlas"), out _));
    }

    [AvaloniaFact]
    public async Task All_seven_atlas_surface_pages_mount_with_real_cui_trees_and_fail_closed_when_unbound()
    {
        var observedOutput = new TasksJobOutput(
            Guid.NewGuid(),
            TasksOutputKind.File,
            "Verified Report.pdf",
            "Verified PDF export",
            "/tmp/verified-report.pdf",
            true,
            DateTimeOffset.UtcNow);
        var unobservedOutput = new TasksJobOutput(
            Guid.NewGuid(),
            TasksOutputKind.File,
            "Unverified Draft.pdf",
            "Pending dispatch",
            "/tmp/unverified.pdf",
            false,
            DateTimeOffset.UtcNow);
        var receipts = SpacesAtlasProjections.FromObservedOutputs([observedOutput, unobservedOutput]);
        Assert.Single(receipts);

        var snapshot = new SpacesAtlasSurfaceSnapshot(
            Subagents: new SpacesSubagentsState("Subagents", "1 active · 1 total subagent run(s)",
                [new SpacesSubagentSummary("job-1", "Verifier", "Run parity checks", "Scope: 9to1", "1 verified output(s)", "Running", true)]),
            SubagentDetail: new SpacesSubagentDetailState("job-1", "Verifier", "Running", "Run parity checks",
                "Read-only workspace", "Test logs", "CPU bounded", true, false,
                [new SpacesSubagentActivityEvent("ev-1", "Started", "17:40 GMT")]),
            WorkLogSummary: "1 observed step",
            WorkLogEntries: [new SpacesWorkLogEntry("w-1", "Compiled Spaces Atlas", "0 diagnostics", "Completed")],
            GeneratedFiles: receipts,
            ExportRecovery: new SpacesExportFailureRecord("art-1", "Deck", "PDF", "/tmp/deck.pdf", 3,
                "Disk full", true, true, true, true),
            PresentWorking: new SpacesLiveArtifactWorkingState("pres-1", "V8 Deck", "Editing slide 2", "Slide 2", true, true,
                [new SpacesLiveArtifactElement("s-1", "Slide 1", "Ready")]),
            CanvasWorking: new SpacesLiveArtifactWorkingState("canv-1", "System Map", "Updating node", "Node A", true, true,
                [new SpacesLiveArtifactElement("n-1", "Node A", "Connected")]));

        foreach (SpacesAtlasSurfaceKind kind in Enum.GetValues<SpacesAtlasSurfaceKind>())
        {
            var unbound = new SpacesAtlasSurfacePage(kind, snapshot, dispatch: null);
            Assert.NotNull(unbound.Content);
            Assert.Equal(SpacesAtlasSurfacePage.GetCanonicalSurfaceId(kind), unbound.CanonicalSurfaceId);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                unbound.Bindings.DispatchAsync("subagents.refresh", null, CancellationToken.None).AsTask());

            var dispatched = new List<string>();
            var bound = new SpacesAtlasSurfacePage(kind, snapshot, (cmd, _, _) =>
            {
                dispatched.Add(cmd);
                return ValueTask.CompletedTask;
            });
            Assert.NotNull(bound.Content);
            if (kind == SpacesAtlasSurfaceKind.Subagents)
            {
                await bound.Bindings.DispatchAsync("subagents.refresh", null, CancellationToken.None);
                Assert.Single(dispatched, "subagents.refresh");
            }
        }
    }
}
