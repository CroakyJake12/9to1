using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;

namespace HavenOS.Apps.Flow;

public sealed partial class FlowCuiWorkspace : IAsyncDisposable
{
    private readonly List<FlowArtifact> _undo = [], _redo = [];
    private CuiControlLoader? _loader;
    private CuiContainerControl? _column;
    private CuiThemePreferenceContext? _theme;
    private Guid? _rendered;
    private bool _compact, _outlineOpen;
    private Control? _mountedEditor;
    private int _selected = -1;
    private string? _pendingCommand;
    private bool Editing { get; set; }
    private string EditedTitle { get; set; } = "";
    private bool CanTransform => _session is { PendingIntent: null, Editor: null } && EditedTitle == Title;
    private bool CanRename => Editing && !CanTransform && _session is { PendingIntent: null, Editor: null }
        && !string.IsNullOrWhiteSpace(EditedTitle);
    private IClipboard? Clipboard => _column is { IsEffectivelyVisible: true } column
        ? TopLevel.GetTopLevel(column)?.Clipboard : null;
    private bool CanCopy => Clipboard is not null && CanTransform && SelectedOutlineIndex >= 0 &&
        SelectedOutlineIndex < Outline.Count && SelectedPlacementPolicy is null &&
        (WorkTransfer.TextTypes.Contains(Outline[SelectedOutlineIndex].Kind) ||
         Outline[SelectedOutlineIndex].Kind is "drawing.vector" or "drawing.ink") &&
        _session!.Artifact.Content.Objects[SelectedOutlineIndex].Extensions is not { Count: > 0 };

    private void ObserveRevision(FlowArtifact before, string command)
    {
        var current = _session!.Artifact;
        if (command == "9to1.Flow.Reconcile") command = _pendingCommand ?? command;
        _pendingCommand = _session.PendingIntent is null ? null : command;
        if (before.RevisionId == current.RevisionId) return;
        if (command == "9to1.Flow.Undo" && _undo.Count > 0)
        {
            _undo.RemoveAt(_undo.Count - 1);
            _redo.Add(before);
        }
        else
        {
            if (command == "9to1.Flow.Redo" && _redo.Count > 0) _redo.RemoveAt(_redo.Count - 1);
            else _redo.Clear();
            _undo.Add(before);
            if (_undo.Count > 50) _undo.RemoveAt(0);
        }
        if (command is "9to1.Flow.InsertParagraph" or "9to1.Flow.InsertHeading" or "9to1.Flow.Paste" or "9to1.Flow.DuplicateBlock")
        {
            SelectedOutlineIndex++;
            if (command is "9to1.Flow.InsertParagraph" or "9to1.Flow.InsertHeading") NewBlockText = "";
        }
        EditedTitle = Title;
        TransferText = "";
        SelectedOutlineIndex = Math.Min(SelectedOutlineIndex, current.Content.Objects.Count - 1);
        ReadLayout();
    }

    private void ReadLayout()
    {
        if (_session is null || SelectedOutlineIndex < 0) return;
        var item = _session.Artifact.Content.Objects[SelectedOutlineIndex];
        CaptionText = _session.Artifact.CaptionOf(item.ObjectId) ?? "";
        if (item.Extensions is null || !item.Extensions.TryGetValue("flow.placement", out var layout) ||
            layout.ValueKind != System.Text.Json.JsonValueKind.Object) return;
        string Field(string key, string fallback) => layout.TryGetProperty(key, out var field) ? field.ToString() : fallback;
        SelectedPlacementWidthIndex = Array.IndexOf(PlacementWidthModes.ToArray(), Field("widthMode", "Standard"));
        if (SelectedPlacementWidthIndex < 0) SelectedPlacementWidthIndex = 0;
        PlacementCustomWidthText = Field("customWidth", "");
        PlacementSpaceBeforeText = Field("spaceBefore", "0");
        PlacementSpaceAfterText = Field("spaceAfter", "0");
    }

    private async Task TransferAsync(bool copy, CancellationToken token)
    {
        var session = _session!;
        var snapshot = session.Artifact;
        var clipboard = Clipboard ?? throw new InvalidOperationException();
        var index = SelectedOutlineIndex;
        var context = WorkTransfer.Context("flow", snapshot.ArtifactId, 0, "drawing.vector", "drawing.ink") with { ArtifactRevision = snapshot.OwnerRevision };
        void CheckTarget()
        {
            token.ThrowIfCancellationRequested();
            if (Clipboard != clipboard || _session != session || session.Artifact != snapshot ||
                index != SelectedOutlineIndex || !CanTransform) throw new InvalidOperationException();
        }
        if (copy)
        {
            var item = snapshot.Content.Objects[index];
            var text = item.ObjectType switch
            {
                "drawing.vector" => HomeVectorShapeObjectHandler.ReadCanonical(item.Content, item.ObjectId).Name,
                "drawing.ink" => "Drawing",
                _ => WorkTransfer.PlainText(WorkTransfer.ReadNotes(item))
            };
            var bytes = WorkTransfer.Encode(session.Engine, context, [item], text);
            CheckTarget();
            await clipboard.SetDataAsync(WorkClipboard.Create(text, bytes));
            CheckTarget();
            _status = "Block copied.";
            return;
        }

        using var data = await clipboard.TryGetDataAsync();
        CheckTarget();
        var selection = data is null ? null : await WorkClipboard.ReadAsync(data);
        CheckTarget();
        if (selection is null) { _status = "Copy a text block or table first."; return; }
        var copies = WorkTransfer.Decode(session.Engine, selection, context);
        var intent = await session.PasteAsync(snapshot.RevisionId,
            index < 0 ? null : snapshot.Content.Objects[index].ObjectId, copies, token);
        if (intent is null) _status = "Pasted into the draft.";
        else await FinishIntentAsync(intent, "Pasted into Flow.", token);
    }

    public Control Mount(CuiThemePreferenceContext theme)
    {
        if (_loader is not null) throw new InvalidOperationException("Flow is already open.");
        _theme = theme;
        _loader = NewLoader();
        _loader.SetBindingContext(this);
        _loader.SetActionDispatcher(this);
        _loader.BindAuthoredControl("flow-body", _ => _column = new CuiContainerControl("Vertical Stack"));
        var root = _loader.Load(LoadDocument()) ?? throw new InvalidDataException("Cannot open Flow.");
        _loader.WireBindings(root);
        root.SizeChanged += (_, change) =>
        {
            var compact = change.NewSize.Width < 720;
            if (_compact == compact) return;
            _compact = compact;
            _outlineOpen = false;
            PropertyChanged?.Invoke(this, new(null));
        };
        PropertyChanged += OnWorkspaceChanged;
        return root;
    }

    private CuiControlLoader NewLoader()
    {
        var loader = new CuiControlLoader();
        loader.SetThemePreferenceContext(_theme!);
        return loader;
    }

    private void OnWorkspaceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (_busy || _column is not { } column || _session is not { } session) return;
        var editor = session.Editor?.View;
        if (_rendered == session.Artifact.RevisionId && _mountedEditor == editor)
        {
            if (_selected != SelectedOutlineIndex) ScrollToSelection(column);
            return;
        }
        foreach (var child in column.AuthoredChildren.ToArray()) column.RemoveChild(child);
        _mountedEditor = editor;
        _rendered = session.Artifact.RevisionId;
        foreach (var item in session.Artifact.Content.Objects)
        {
            var group = new CuiContainerControl("Vertical Stack");
            var policy = session.Artifact.PlacementPolicy(item.ObjectId);
            if (policy is not null)
            {
                var layout = item.Extensions!["flow.placement"];
                double Bounded(string key, double fallback) => layout.TryGetProperty(key, out var property)
                    && property.ValueKind == System.Text.Json.JsonValueKind.Number &&
                    property.TryGetDouble(out var value) && double.IsFinite(value) && value >= 0
                    ? Math.Min(value, 10000) : fallback;
                group.Margin = new Thickness(0, Bounded("spaceBefore", 0), 0, Bounded("spaceAfter", 0));
                if (layout.TryGetProperty("widthMode", out var mode))
                    group.MaxWidth = mode.ToString() switch
                    {
                        "Custom" => Math.Max(48, Bounded("customWidth", 720)),
                        "Standard" => 720,
                        _ => double.PositiveInfinity
                    };
                AddLabel(group, policy == "Live" ? "Live" : "Pinned");
            }
            if (!CanRead(item)) AddLabel(group, "Access required");
            else if (_unavailablePlacements.TryGetValue(item.ObjectId, out var reason)) AddLabel(group, reason);
            else if (WorkTransfer.TextTypes.Contains(item.ObjectType))
            {
                try
                {
                    var block = WorkTransfer.ReadNotes(item);
                    if (block.Table is { } table)
                        group.AddChild(WorkTableView.Create(table, NewLoader(), (input, _) => input.IsReadOnly = true));
                    else
                    {
                        var text = WorkBlockView.CreateText(block, NewLoader());
                        text.IsReadOnly = true;
                        group.AddChild(text);
                    }
                }
                catch (Exception error) when (error is InvalidDataException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
                { AddLabel(group, "This block cannot be displayed."); }
            }
            else
            {
                try
                {
                    if (item.ObjectType == "drawing.vector" && item.SchemaVersion == 1)
                    {
                        var shape = HomeVectorShapeObjectHandler.ReadCanonical(item.Content, item.ObjectId);
                        var visual = WorkBlockView.CreateShape(shape);
                        visual.Height = Math.Clamp(shape.ViewBox.Height, 24, 640);
                        visual.MaxWidth = Math.Clamp(shape.ViewBox.Width, 24, 1600);
                        group.AddChild(visual);
                    }
                    else if (item.ObjectType == "math.equation" && item.SchemaVersion == 1)
                    {
                        var equation = HomeEquationObjectHandler.ReadCanonical(item.Content, item.ObjectId);
                        group.AddChild(new CuiMarkdownView { Text = "$$" + equation.Source + "$$" });
                    }
                    else
                    {
                        // Only the registered Home owner resolves raster content. No path,
                        // markup, image URL or chart query is executed from the document.
                        var rendered = session.Engine.RenderObject(item);
                        var raster = new HomeProductivityCuiObjectSession(rendered, item.ObjectId);
                        raster.View.DetachedFromVisualTree += (_, _) => raster.Dispose();
                        group.AddChild(raster.View);
                    }
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException or KeyNotFoundException
                    or InvalidDataException or NotSupportedException or UnauthorizedAccessException or System.Text.Json.JsonException)
                { AddLabel(group, "This section needs its original app."); }
            }
            if (session.Editor?.ObjectId == item.ObjectId && editor is not null) group.AddChild(editor);
            if (session.Artifact.CaptionOf(item.ObjectId) is { } caption) AddLabel(group, caption);
            column.AddChild(group);
        }
        ScrollToSelection(column);
    }

    private void ScrollToSelection(CuiContainerControl column)
    {
        _selected = SelectedOutlineIndex;
        if (_selected >= 0 && _selected < column.AuthoredChildren.Count)
            column.AuthoredChildren[_selected].BringIntoView();
    }

    private void AddLabel(CuiContainerControl group, string label)
    {
        var loader = NewLoader();
        if (loader.LoadMarkup("""<Cui><Text TextWrapping="Wrap" /></Cui>""").Root is not TextBlock text)
        {
            loader.Dispose();
            throw new InvalidDataException("Cannot display the section title.");
        }
        text.Text = label;
        text.DetachedFromVisualTree += (_, _) => loader.Dispose();
        group.AddChild(text);
    }

    public async ValueTask DisposeAsync()
    {
        PropertyChanged -= OnWorkspaceChanged;
        if (_loader is not null) await _loader.WhenActionsIdleAsync();
        if (_session is not null) await _session.DisposeAsync();
        _loader?.Dispose();
        _column = null;
    }
}
