using CakeOS.Cui;
using Haven.Application;
using Xunit;

namespace HavenOS.Apps.Canvas.Tests;

public sealed class CanvasCuiWorkspaceTests
{

    [Fact]
    public void Layers_summary_names_layers_from_snapshot()
    {
        using var workspace = new CanvasCuiWorkspace(
            (_, _) => ValueTask.CompletedTask, _ => true);
        workspace.Refresh(CanvasArtifact.Create("Layered notes"), "Opened");
        Assert.True(workspace.TryGetValue("LayersSummary", out var summary));
        Assert.Contains("Layer 1", summary as string, StringComparison.Ordinal);
        workspace.Refresh(null, "No artifact open");
        Assert.True(workspace.TryGetValue("LayersSummary", out var empty));
        Assert.Contains("No layers", empty as string, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("canvas-fit", "CanFitView", "9to1.Canvas.View.Fit", CanvasWorkspaceCommandKind.FitView)]
    [InlineData("canvas-zoom-in", "CanZoomIn", "9to1.Canvas.View.ZoomIn", CanvasWorkspaceCommandKind.ZoomIn)]
    [InlineData("canvas-zoom-out", "CanZoomOut", "9to1.Canvas.View.ZoomOut", CanvasWorkspaceCommandKind.ZoomOut)]
    public async Task View_control_bindings_follow_live_host_availability_and_keep_the_captured_artifact(
        string controlId, string binding, string action, CanvasWorkspaceCommandKind kind)
    {
        var hostAllowsView = true;
        CanvasWorkspaceCommand? captured = null;
        using var workspace = new CanvasCuiWorkspace((command, _) =>
        {
            captured = command;
            return ValueTask.CompletedTask;
        }, command => hostAllowsView && command == kind);
        var artifact = CanvasArtifact.Create("Revision notes");
        workspace.Refresh(artifact, "Opened canonical artifact");

        // Exercise the actual authored control through the canonical evaluator.
        // An unrecognised binding discards its computed out value.
        var shell = WorkspaceShell();
        var controls = shell.Children.Single(component => component.AuthoredId == "canvas-view-controls");
        var control = controls.Children.Single(component => component.AuthoredId == controlId);
        var authoredBinding = Assert.IsType<CuiBindingValue>(control.Properties["Interactive"]);
        Assert.Equal(binding, authoredBinding.Path);
        Assert.True(workspace.TryGetValue(binding, out var available));
        Assert.Equal(true, available);
        Assert.Equal(true, CuiBindingEvaluator.Evaluate(authoredBinding, workspace));
        await workspace.DispatchAsync(action, null);
        Assert.NotNull(captured);
        Assert.Equal(kind, captured.Kind);
        Assert.Equal(artifact.ArtifactId, captured.ArtifactId);
        Assert.Equal(artifact.RevisionId, captured.BaseRevisionId);

        // Host revocation must still disable the recognised control and prevent
        // action dispatch; recognising the name supplies no authority.
        hostAllowsView = false;
        workspace.RefreshAvailability();
        Assert.True(workspace.TryGetValue(binding, out available));
        Assert.Equal(false, available);
        Assert.Equal(false, CuiBindingEvaluator.Evaluate(authoredBinding, workspace));
        Assert.Throws<NotSupportedException>(() => workspace.DispatchAsync(action, null));

        // No open artifact remains unavailable even if the host allows viewing.
        hostAllowsView = true;
        workspace.Refresh(null, "No artifact open");
        Assert.True(workspace.TryGetValue(binding, out available));
        Assert.Equal(false, available);
        Assert.Equal(false, CuiBindingEvaluator.Evaluate(authoredBinding, workspace));
        Assert.Throws<NotSupportedException>(() => workspace.DispatchAsync(action, null));
        Assert.False(workspace.TryGetValue("UnknownViewBinding", out _));
    }

    [Fact]
    public async Task Embedded_scene_and_dispatch_keep_the_target_captured_before_host_authorization()
    {
        var shell = WorkspaceShell();
        var spatial = Assert.Single(shell.Children, component => component.AuthoredId == "canvas-surface");
        Assert.Equal("Object", spatial.Type);
        Assert.Equal("CanvasSpatialSurface", Assert.IsType<CuiLiteralValue>(spatial.Properties["Type"]).Value);
        CanvasWorkspaceCommand? captured = null;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workspace = new CanvasCuiWorkspace(async (command, _) => { captured = command; await gate.Task; }, _ => true);
        var first = CanvasArtifact.Create("First");
        workspace.Refresh(first, "Pending flush");
        var invocation = workspace.DispatchAsync("9to1.Canvas.Artifact.Save", null);
        workspace.Refresh(CanvasArtifact.Create("Second"), "Ready");
        gate.SetResult();
        await invocation;
        Assert.Equal(first.ArtifactId, captured!.ArtifactId);
        Assert.Equal(first.RevisionId, captured.BaseRevisionId);
        Assert.Equal(CanvasWorkspaceCommandKind.Flush, captured.Kind);
        Assert.False(workspace.IsActionAvailable("arbitrary.resource.write"));
        Assert.Throws<ArgumentException>(() => workspace.DispatchAsync("9to1.Canvas.Artifact.Save", "/untrusted/path"));
    }

    [Fact]
    public void Host_read_only_state_disables_mutations_and_unknown_bindings_fail_closed()
    {
        var workspace = new CanvasCuiWorkspace((_, _) => throw new InvalidOperationException("Must not dispatch"), kind => kind == CanvasWorkspaceCommandKind.Open);
        workspace.Refresh(CanvasArtifact.Create(), "Read only");
        Assert.True(workspace.IsActionAvailable("9to1.Canvas.Artifact.Open"));
        Assert.False(workspace.IsActionAvailable("9to1.Canvas.History.Undo"));
        Assert.Throws<NotSupportedException>(() => workspace.DispatchAsync("9to1.Canvas.History.Undo", null));
        Assert.False(workspace.TryGetValue("ActorId", out _));
        Assert.True(workspace.TryGetValue("CanOpen", out var open));
        Assert.Equal(true, open);
        foreach (var binding in new[] { "CanUndo", "CanRedo", "CanEditInk" })
        {
            Assert.True(workspace.TryGetValue(binding, out var allowed));
            Assert.Equal(false, allowed);
        }
        // Tool and Open/Import/Save buttons stay pressable with a document
        // open so an unavailable action reports its reason
        // (ToolCapabilityStatus) instead of silently ignoring the press;
        // execution itself remains capability-gated below.
        foreach (var binding in new[] { "CanPenTool", "CanEraserTool", "CanInsertTool", "CanImport", "CanFlush" })
        {
            Assert.True(workspace.TryGetValue(binding, out var allowed));
            Assert.Equal(true, allowed);
        }
        var notifications = 0;
        workspace.PropertyChanged += (_, _) => notifications++;
        workspace.RefreshAvailability();
        Assert.Equal(1, notifications);
    }

    [Fact]
    public async Task Unavailable_tool_press_reports_its_reason_without_selecting_it()
    {
        using var tools = new CanvasToolState(tool => tool == CanvasPrimaryTool.Pen
            ? new CanvasToolCapability(true, "pen ready")
            : CanvasToolCapability.Unavailable("Insert is not admitted by the native host (test reason)."), _ => { });
        using var workspace = new CanvasCuiWorkspace((_, _) => ValueTask.CompletedTask, _ => false, tools);
        workspace.Refresh(CanvasArtifact.Create("Tool notes"), "Opened");
        Assert.True(workspace.TryGetValue("CanInsertTool", out var canInsert));
        Assert.Equal(true, canInsert);
        await workspace.DispatchAsync("9to1.Canvas.Tool.insert", null);
        Assert.Equal(CanvasPrimaryTool.Select, tools.Selected);
        Assert.True(workspace.TryGetValue("ToolCapabilityStatus", out var status));
        Assert.Equal("Insert is not admitted by the native host (test reason).", status as string);
        await workspace.DispatchAsync("9to1.Canvas.Tool.pen", null);
        Assert.Equal(CanvasPrimaryTool.Pen, tools.Selected);
        Assert.True(workspace.TryGetValue("ToolCapabilityStatus", out status));
        Assert.Equal("pen ready", status as string);
    }

    [Fact]
    public async Task Unavailable_open_import_save_presses_report_where_the_action_lives()
    {
        var dispatched = 0;
        using var workspace = new CanvasCuiWorkspace((_, _) => { dispatched++; return ValueTask.CompletedTask; }, _ => false);
        workspace.Refresh(CanvasArtifact.Create("Command notes"), "Opened");
        foreach (var (action, reason) in new[]
        {
            ("9to1.Canvas.Artifact.Open", "Open another Canvas from All canvases"),
            ("9to1.Canvas.Import", "Import a Rnote or Xournal++ drawing from the Canvas home"),
            ("9to1.Canvas.Artifact.Save", "no separate Save step"),
        })
        {
            await workspace.DispatchAsync(action, null);
            Assert.True(workspace.TryGetValue("ToolCapabilityStatus", out var status));
            Assert.Contains(reason, status as string, StringComparison.Ordinal);
        }
        Assert.Equal(0, dispatched);
        Assert.Throws<NotSupportedException>(() => workspace.DispatchAsync("9to1.Canvas.History.Undo", null));
        await workspace.DispatchAsync("9to1.Canvas.Artifact.Export", null);
        Assert.True(workspace.TryGetValue("ToolCapabilityStatus", out var exportStatus));
        Assert.Contains("Export needs a desktop window", exportStatus as string, StringComparison.Ordinal);
        Assert.Equal(0, dispatched);
    }

    [Fact]
    public void Presentation_reports_real_selected_tool_and_deduplicates_view_zoom_without_action_authority()
    {
        using var tools = new CanvasToolState(_ => new(true, "test"), _ => { });
        using var workspace = new CanvasCuiWorkspace((_, _) => throw new InvalidOperationException("No dispatch expected"), _ => false, tools);
        Assert.True(workspace.TryGetValue("SelectToolSelected", out var selected));
        Assert.Equal(true, selected);
        tools.Select(CanvasPrimaryTool.Pan);
        Assert.True(workspace.TryGetValue("SelectToolSelected", out selected));
        Assert.Equal(false, selected);
        Assert.True(workspace.TryGetValue("PanToolSelected", out selected));
        Assert.Equal(true, selected);
        Assert.True(workspace.TryGetValue("ViewZoomLabel", out var label));
        Assert.Equal("100%", label);
        var changes = 0;
        workspace.PropertyChanged += (_, args) => { if (args.PropertyName == "ViewZoomLabel") changes++; };
        workspace.RefreshViewZoom(1.2);
        workspace.RefreshViewZoom(1.20001); // pan / resize or same displayed percentage
        workspace.RefreshViewZoom(double.NaN);
        Assert.Equal(1, changes);
        Assert.True(workspace.TryGetValue("ViewZoomLabel", out label));
        Assert.Equal("120%", label);
        workspace.RefreshViewZoom(1);
        Assert.Equal(2, changes);
        Assert.False(workspace.IsActionAvailable("9to1.Canvas.View.ZoomIn"));
    }

    private static CuiComponent WorkspaceShell()
    {
        // Page is an explicit canonical component. The parser preserves this
        // authored hierarchy rather than flattening its single child.
        var page = Assert.Single(CanvasCuiWorkspace.LoadDocument().Components);
        Assert.Equal("Page", page.Type);
        var shell = Assert.Single(page.Children);
        Assert.Equal("canvas-shell", shell.AuthoredId);
        return shell;
    }
}
