using CakeOS.Cui.Runtime;
using Xunit;

namespace CakeOS.Cui.Runtime.Tests;

/// <summary>Build V4 workspace tiling: snapped shared-boundary resizing with
/// minimum sizes and gap-free totals, title-on-title grouping, tab
/// undocking, pop-out/move-in, and per-state snapshots.</summary>
public sealed class CuiWorkspaceLayoutModelTests
{
    private static CuiWorkspaceLayoutModel ModelWith(params string[] tools)
    {
        var model = new CuiWorkspaceLayoutModel();
        foreach (var tool in tools) model.AddTool(tool);
        return model;
    }

    [Fact]
    public void ResizePair_SnapsSharedBoundaryToTwelfthGrid()
    {
        var updated = CuiWorkspaceLayoutModel.ResizePair([0.5, 0.5], 1, 0.1, 1000, 150);
        Assert.Equal(1.0, updated.Sum(), 9);
        Assert.Equal(7.0 / 12, updated[0], 9);
        Assert.Equal(5.0 / 12, updated[1], 9);
    }

    [Fact]
    public void ResizePair_RespectsPixelMinimums()
    {
        var updated = CuiWorkspaceLayoutModel.ResizePair([0.5, 0.5], 1, -10, 1000, 150);
        Assert.Equal(1.0, updated.Sum(), 9);
        Assert.True(updated[0] >= 0.15 - 1e-9, $"left {updated[0]} below minimum");
        Assert.True(updated[1] >= 0.15 - 1e-9, $"right {updated[1]} below minimum");
    }

    [Fact]
    public void ResizePair_InvalidBoundaryReturnsUnchangedCopy()
    {
        var input = new[] { 0.5, 0.5 };
        var updated = CuiWorkspaceLayoutModel.ResizePair(input, 0, 0.2, 1000, 150);
        Assert.Equal(input, updated);
        Assert.NotSame(input, updated);
    }

    [Fact]
    public void DefaultTracks_MatchV4Pairing()
    {
        var four = CuiWorkspaceLayoutModel.DefaultTracks(4);
        Assert.Equal(2, four.Cols.Length);
        Assert.Equal(2, four.Rows.Length);
        Assert.Equal(1.0, four.Rows.Sum(), 9);
        var two = CuiWorkspaceLayoutModel.DefaultTracks(2);
        Assert.Equal(1.28 / 2.28, two.Cols[0], 9);
        Assert.Equal(1.0 / 2.28, two.Cols[1], 9);
    }

    [Fact]
    public void ResizeAxes_FollowsTwoColumnPairing()
    {
        var model = ModelWith("a", "b", "c", "d");
        Assert.Equal(1, model.ResizeAxes(0, "se").ColumnBoundary);
        Assert.Equal(1, model.ResizeAxes(0, "se").RowBoundary);
        Assert.Equal(0, model.ResizeAxes(0, "nw").ColumnBoundary);
        Assert.Equal(0, model.ResizeAxes(0, "nw").RowBoundary);
        Assert.Equal(1, model.ResizeAxes(3, "nw").ColumnBoundary);
        Assert.Equal(1, model.ResizeAxes(3, "nw").RowBoundary);
    }

    [Fact]
    public void MergeInto_GroupsAsTabsAndActivatesNewTab()
    {
        var model = ModelWith("code", "visual", "test");
        model.MergeInto("test", "visual");
        Assert.Equal(["code", "visual"], model.Order);
        Assert.Equal(["visual", "test"], model.MembersOf("visual"));
        Assert.Equal("test", model.ActiveToolOf("visual"));
        Assert.Equal("visual", model.AnchorOf("test"));
    }

    [Fact]
    public void RemoveMember_UngroupsTabIntoOwnTileAndRetainsActive()
    {
        var model = ModelWith("code", "visual", "test", "props");
        model.MergeInto("test", "visual");
        model.MergeInto("props", "visual");
        model.RemoveMember("test");
        Assert.Equal("visual", model.AnchorOf("visual"));
        Assert.Equal(["visual", "props"], model.MembersOf("visual"));
        Assert.Equal("props", model.ActiveToolOf("visual"));
        // Undocking the result into its own tile (drag tab out) re-adds it.
        model.AddTool("test");
        Assert.Contains("test", model.Order);
        Assert.Equal("test", model.AnchorOf("test"));
    }

    [Fact]
    public void RemoveMember_LastMemberRemovesTile()
    {
        var model = ModelWith("code", "visual");
        model.RemoveMember("visual");
        Assert.Equal(["code"], model.Order);
    }

    [Fact]
    public void PopOutAndMoveIn_RoundTrip()
    {
        var model = ModelWith("code", "visual");
        model.PopOut("visual");
        Assert.Equal(["code"], model.Order);
        Assert.Contains("visual", model.Popped);
        model.MoveIn("visual");
        Assert.Equal(["code", "visual"], model.Order);
        Assert.Empty(model.Popped);
    }

    [Fact]
    public void DeleteTool_RemovesGroupMemberAndCollapsesAnchor()
    {
        var model = ModelWith("code", "visual", "test");
        model.MergeInto("test", "visual");
        model.DeleteTool("visual");
        Assert.Equal(["code", "test"], model.Order);
        Assert.Equal("test", model.ActiveToolOf("test"));
        Assert.DoesNotContain(model.Groups.Keys, k => k == "visual");
    }

    [Fact]
    public void MoveOrder_ReordersAnchorsOnly()
    {
        var model = ModelWith("a", "b", "c");
        model.MergeInto("c", "b");
        model.MoveOrder("b", 0);
        Assert.Equal(["b", "a"], model.Order);
        Assert.Equal(["b", "c"], model.MembersOf("b"));
    }

    [Fact]
    public void Snapshot_RestoresPerStateArrangement()
    {
        var model = ModelWith("visual", "code", "test", "props");
        model.MergeInto("props", "test");
        var snapshot = model.Snapshot();
        var restored = new CuiWorkspaceLayoutModel();
        restored.LoadState("cui:editing", snapshot.Order, snapshot.Popped, snapshot.Groups, snapshot.ActiveTabs, snapshot.Tracks);
        Assert.Equal(model.Order, restored.Order);
        Assert.Equal(["test", "props"], restored.MembersOf("test"));
        Assert.Equal("props", restored.ActiveToolOf("test"));
        Assert.Equal("cui:editing", restored.StateKey);
    }

    [Fact]
    public void SetActiveTab_OnlyAcceptsMembers()
    {
        var model = ModelWith("visual", "test");
        model.MergeInto("test", "visual");
        model.SetActiveTab("visual", "code");
        Assert.Equal("test", model.ActiveToolOf("visual"));
        model.SetActiveTab("visual", "visual");
        Assert.Equal("visual", model.ActiveToolOf("visual"));
    }
}
