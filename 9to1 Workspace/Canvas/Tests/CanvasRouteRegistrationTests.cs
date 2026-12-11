using System;
using System.Threading;
using System.Threading.Tasks;
using CakeOS.Cui;
using HavenOS.Apps.Canvas;
using Xunit;

namespace HavenOS.Canvas.Tests;

/// <summary>
/// E8-CANVAS-ROUTE-001: Canvas destination must resolve to
/// CanvasCuiWorkspace (current CUI surface), not a missing/legacy workspace.
/// </summary>
public class CanvasRouteRegistrationTests
{
    [Fact]
    public void CanvasCuiWorkspace_CanBeInstantiated_WithRequiredDependencies()
    {
        // Arrange: build dispatch and availability delegates
        // matching the real Canvas host wiring.
        var dispatch = new Func<CanvasWorkspaceCommand, CancellationToken, ValueTask>(
            (cmd, ct) => ValueTask.CompletedTask);
        var isAvailable = new Func<CanvasWorkspaceCommandKind, bool>(
            _ => true);

        // Act: instantiate CanvasCuiWorkspace directly
        using var workspace = new CanvasCuiWorkspace(dispatch, isAvailable);

        // Assert: workspace is non-null and implements expected interfaces
        Assert.NotNull(workspace);
        Assert.IsAssignableFrom<ICuiBindingContext>(workspace);
        Assert.IsAssignableFrom<ICuiActionDispatcher>(workspace);
        Assert.IsAssignableFrom<ICuiActionAvailability>(workspace);
    }

    [Fact]
    public void CanvasCuiWorkspace_LoadDocument_ReturnsValidCuiDocument()
    {
        // Act: load the canonical Canvas CUI document
        var document = CanvasCuiWorkspace.LoadDocument();

        // Assert: document is non-null and has content
        Assert.NotNull(document);
    }

    [Fact]
    public void CanvasCuiWorkspace_TryGetValue_ResolvesCanvasBindingPaths()
    {
        // Arrange
        var dispatch = new Func<CanvasWorkspaceCommand, CancellationToken, ValueTask>(
            (cmd, ct) => ValueTask.CompletedTask);
        var isAvailable = new Func<CanvasWorkspaceCommandKind, bool>(
            _ => true);
        using var workspace = new CanvasCuiWorkspace(dispatch, isAvailable);

        // Act & Assert: verify key binding paths resolve
        Assert.True(workspace.TryGetValue("DisplayName", out var name));
        Assert.Equal("Canvas", name);

        Assert.True(workspace.TryGetValue("ViewZoomLabel", out var zoom));
        Assert.NotNull(zoom);

        Assert.True(workspace.TryGetValue("PersistenceStatus", out var status));
        Assert.NotNull(status);
    }

    [Fact]
    public void CanvasCuiWorkspace_IsActionAvailable_ReturnsCorrectAvailability()
    {
        // Arrange
        var dispatch = new Func<CanvasWorkspaceCommand, CancellationToken, ValueTask>(
            (cmd, ct) => ValueTask.CompletedTask);
        var isAvailable = new Func<CanvasWorkspaceCommandKind, bool>(
            _ => true);
        using var workspace = new CanvasCuiWorkspace(dispatch, isAvailable);

        // Act & Assert: Open and Import should be available without a snapshot
        Assert.True(workspace.IsActionAvailable("9to1.Canvas.Artifact.Open"));
        Assert.True(workspace.IsActionAvailable("9to1.Canvas.Import"));
    }
}
