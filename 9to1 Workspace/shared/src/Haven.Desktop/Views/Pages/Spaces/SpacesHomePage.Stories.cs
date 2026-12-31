using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Views.Pages.Chat;
using Avalonia.Threading;
using Haven.Application;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Spaces;

public sealed partial class SpacesHomePage
{
    private HavenLayoutPreferences<StoryShelf>? _stories;
    private HavenLayoutPreferences<StoryShelf>.Snapshot? _shelf;
    private long _storyGeneration;
    private sealed record StoryInvocation(long Generation, object? Selection, object? Argument);
    private sealed record StoryRow(string Key, string Label, string Command, Guid Id, bool Selected = false);
    private StoryRow[] _bookRows = [], _stepRows = [], _routeRows = [];
    private StoryAttempt? _reader;
    private StoryRow[] _previousRows = [];
    private bool _historical;
    private int? _visitedIndex;
    private bool ReadOnlyStep => _historical || _visitedIndex.HasValue;
    private int DisplayedIndex => _visitedIndex ?? (_reader?.Path.Length ?? 1) - 1;
    private StoryStep? DisplayedStep => _reader?.Publication.Step(_reader.Path[DisplayedIndex]);
    private bool WideStory => _sidebarViewportWidth >= 1000;
    private Guid? _bookId, _stepId, _routeId;
    private bool _storyOpen, _storyBusy, _preview, _confirmDelete, _reviewPublication, _confirmRestart;
    private string _storyName = "", _stepName = "", _storyBody = "", _choice = "", _storyStatus = "";
    private int _stepType, _targetIndex, _conditionIndex;

    internal void AttachStories(IVersionedSettingsStore store, string profileId, Func<CancellationToken, Task<bool>> admit,
        Func<CancellationToken, Task<bool>> prepareWrite) =>
        _stories = new(store, profileId, "stories", admit, prepareWrite, new(1, []), shelf => shelf.IsValid());

    private bool StorySelected => _stories != null && _controller.State.Selection is { IsBuiltIn: true } selection &&
        selection.Id == SpaceRegistry.StorySequencesSpaceId && !_controller.State.IsManaging;
    private bool StoryVisible => StorySelected && _storyOpen;
    private StoryBook? ActiveBook => _shelf?.Value.Books.FirstOrDefault(book => book.Draft.Id == _bookId);
    private StoryStep? ActiveStep => ActiveBook?.Draft.Steps.FirstOrDefault(step => step.Id == _stepId);
    private bool StoryDirty => _storyName.Length != 0 || _stepName != (ActiveStep?.Title ?? "") || _storyBody != (ActiveStep?.Body ?? "") ||
        RouteChanged;

    private bool RouteChanged
    {
        get
        {
            if (_routeId == null) return _choice.Length > 0;
            if (ActiveBook?.Draft is not { } draft || ActiveStep is not { } step ||
                step.Routes.FirstOrDefault(item => item.Id == _routeId) is not { } existing ||
                _targetIndex >= draft.Steps.Length || _conditionIndex > draft.Steps.Length) return true;
            return existing.Target != draft.Steps[_targetIndex].Id ||
                existing.RequiresVisit != (_conditionIndex == 0 ? (Guid?)null : draft.Steps[_conditionIndex - 1].Id) ||
                step.Kind == StoryStepKind.Choice && _choice != existing.Label;
        }
    }

    private bool _showStoryGraph;
    private double _storyZoom = 1;
    private ChatActionGraphImage? _storyGraphImage;
    private double GraphWidth()
    {
        var (rail, sidebar) = ResponsiveSidebarTracks();
        var available = (double.IsFinite(_sidebarViewportWidth) ? _sidebarViewportWidth : 1000) - rail - sidebar - 60;
        return Math.Clamp(available * (WideStory ? 0.4 : 1) - 40, 200, 800);
    }

    private ChatActionGraphPalette? StoryPalette()
    {
        IBrush? Brush(string key) => _host.TryFindResource(key, out var resource) ? resource as IBrush : null;
        return Brush("CuiPanelBrush") is { } panel && Brush("CuiLineBrush") is { } line &&
            Brush("CuiTextBrush") is { } text && Brush("CuiTextSoftBrush") is { } soft &&
            Brush("CuiAccentBrush") is { } accent ? new(panel, line, text, soft, accent) : null;
    }

    private IImage StoryMap(StorySequence? draft)
    {
        if (!_showStoryGraph || draft is not { Steps.Length: > 0 } || StoryPalette() is not { } palette)
            return ChatActionGraphImage.Empty;
        var width = GraphWidth();
        var scale = CuiInterfaceScale.For(_host);
        if (_storyGraphImage == null || _storyGraphImage.Palette != palette ||
            _storyGraphImage.LogicalWidth != width || _storyGraphImage.InterfaceScale != scale)
            _storyGraphImage = ChatActionGraphProjection.FromStory(draft, _stepId)
                .Draw(palette, width, scale, new Typeface(_host.FontFamily));
        return _storyGraphImage;
    }

    private bool StoryValue(string path, out object? value)
    {
        var book = ActiveBook;
        var draft = book?.Draft;
        var step = ActiveStep;
        var reader = _reader;
        var targets = path is "story.targets" or "story.conditions"
            ? draft?.Steps.Select((item, index) => $"{index + 1}. {item.Title}").ToArray() ?? [] : Array.Empty<string>();
        var position = step == null ? -1 : Array.IndexOf(draft!.Steps, step);
        value = path switch
        {
            "story.selected" => StorySelected,
            "story.visible" => StoryVisible,
            "story.ready" => !_storyBusy,
            "story.status" => _storyBusy ? "Updating story…" : _storyStatus.Length > 0 ? _storyStatus :
                reader != null ? _preview ? "Preview only. Your saved progress stays unchanged." :
                    ReadOnlyStep ? "Reviewing a visited step. Your progress stays unchanged." : "Reading the published version." :
                book == null ? "Open a story or give a new one a title." : "Select a step to edit its content and routes.",
            "story.editorColumns" => WideStory ? "2fr 3fr" : "1fr",
            "story.editorRows" => WideStory ? "Auto" : "Auto Auto",
            "story.inspectorColumn" => WideStory ? 1 : 0,
            "story.inspectorRow" => WideStory ? 0 : 1,
            "story.named" => !string.IsNullOrWhiteSpace(_storyName),
            "story.hasName" => _storyName.Length != 0,
            "story.hasPrevious" => _previousRows.Length > 0,
            "story.previous" => _previousRows,
            "story.needsTarget" => draft?.Steps.Length == 1,
            "story.canBack" => reader != null && DisplayedIndex > 0,
            "story.canForward" => reader != null && DisplayedIndex + 1 < reader.Path.Length,
            "story.library" => reader == null && book == null,
            "story.canCreate" => _shelf?.Value.Books.Length < 64,
            "story.books" => _bookRows,
            "story.name" => _storyName,
            "story.editor" => reader == null && book != null,
            "story.heading" => draft == null ? "" : $"{draft.Title} · Draft {draft.Revision}",
            "story.steps" => _stepRows,
            "story.hasGraph" => draft is { Steps.Length: > 0 } && StoryPalette() != null,
            "story.graphVisible" => _showStoryGraph && draft is { Steps.Length: > 0 } && StoryPalette() != null,
            "story.graphButton" => _showStoryGraph ? "Hide map" : "Route map",
            "story.graph" => StoryMap(draft),
            "story.graphHeight" => ((draft?.Steps.Length ?? 0) * ChatActionGraphProjection.RowPitch + 16) * _storyZoom,
            "story.graphWidth" => GraphWidth() * _storyZoom,
            "story.zoomIn" => _storyZoom < 2,
            "story.zoomOut" => _storyZoom > 0.5,
            "story.types" => Enum.GetNames<StoryStepKind>(),
            "story.kind" => _stepType,
            "story.adding" => step == null,
            "story.editing" => step != null,
            "story.stepName" => _stepName,
            "story.body" => _storyBody,
            "story.stepHeading" => step == null ? "New step" : $"Edit {step.Kind.ToString().ToLowerInvariant()}",
            "story.canMoveUp" => position > 0,
            "story.canMoveDown" => position >= 0 && position + 1 < draft!.Steps.Length,
            "story.canStart" => step != null && step.Id != draft?.Start,
            "story.deleting" => _confirmDelete,
            "story.deleteImpact" => step == null ? "" : $"Delete “{step.Title}”? " +
                $"{draft!.Steps.Sum(s => s.Routes.Count(r => r.Target == step.Id || r.RequiresVisit == step.Id))} incoming references, " +
                $"{step.Routes.Length} outgoing routes. Published versions stay unchanged.",
            "story.routes" => _routeRows,
            "story.routePanel" => step != null && step.Kind != StoryStepKind.Outcome,
            "story.canConnect" => step != null && draft!.Steps.Length > 1 &&
                (_routeId.HasValue || step.Kind == StoryStepKind.Choice && step.Routes.Length < 16 || step.Routes.Length == 0),
            "story.routeLabel" => _routeId.HasValue ? "Save route" : "Connect steps",
            "story.routeEditing" => _routeId.HasValue,
            "story.moveRouteUp" => _routeId.HasValue && step != null && step.Routes[0].Id != _routeId,
            "story.moveRouteDown" => _routeId.HasValue && step != null && step.Routes[^1].Id != _routeId,
            "story.choiceStep" => step?.Kind == StoryStepKind.Choice,
            "story.choice" => _choice,
            "story.targets" => targets,
            "story.conditions" => new[] { "Always available" }.Concat(targets.Select(name => "After visiting " + name)).ToArray(),
            "story.condition" => _conditionIndex,
            "story.target" => _targetIndex,
            "story.review" => _reviewPublication,
            "story.publication" => draft?.Start is Guid first
                ? $"Publish revision {draft.Revision} to this profile? It starts at “{draft!.Step(first).Title}”. Existing attempts keep their version." : "",
            "story.published" => book?.Published != null,
            "story.readLabel" => book?.Attempt == null ? "Start reading" : $"Resume version {book.Attempt.Publication.Revision}",
            "story.canRestart" => book?.Attempt != null,
            "story.restartReview" => _confirmRestart,
            "story.reading" => reader != null,
            "story.readerHeading" => reader == null ? "" :
                $"{(_preview ? "Preview" : _historical ? "Previous attempt" : "Reading")} · {reader.Publication.Title} · Version {reader.Publication.Revision}",
            "story.progress" => reader == null ? "" :
                $"Step {DisplayedIndex + 1} of {reader.Path.Length} in this attempt · Checkpoints reached: " +
                reader.Path.Count(id => reader.Publication.Step(id).Kind == StoryStepKind.Checkpoint),
            "story.readerTitle" => DisplayedStep?.Title ?? "",
            "story.readerBody" => DisplayedStep?.Body ?? "",
            "story.finished" => DisplayedStep?.Kind == StoryStepKind.Outcome,
            "story.preview" => _preview && reader != null,
            _ => null
        };
        return value is not null;
    }

    private bool SetStoryValue(string path, object? value)
    {
        if (_storyBusy || !StoryVisible || _reader != null) return false;
        var previous = (_storyName, _stepName, _storyBody, _choice, _stepType, _targetIndex, _conditionIndex);
        switch (path, value)
        {
            case ("story.name", string name): _storyName = name; break;
            case ("story.stepName", string name): _stepName = name; break;
            case ("story.body", string body): _storyBody = body; break;
            case ("story.choice", string label): _choice = label; break;
            case ("story.kind", int kind) when kind >= 0 && kind < Enum.GetValues<StoryStepKind>().Length: _stepType = kind; break;
            case ("story.target", int target) when target >= 0: _targetIndex = target; break;
            case ("story.condition", int condition) when condition >= 0: _conditionIndex = condition; break;
            default: return false;
        }
        if (previous != (_storyName, _stepName, _storyBody, _choice, _stepType, _targetIndex, _conditionIndex))
        {
            _storyGeneration++;
            StoryNotice(StoryDirty ? "Unsaved changes" : "");
        }
        return true;
    }

    private void StoryNotice(string text)
    {
        _storyStatus = text;
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs("story.status"));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs("story.named"));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs("story.hasName"));
    }

    private void SelectStoryStep(Guid? id)
    {
        _routeId = null;
        _stepId = id;
        _stepName = ActiveStep?.Title ?? "";
        _storyBody = ActiveStep?.Body ?? "";
        _stepType = (int)(ActiveStep?.Kind ?? StoryStepKind.Information);
        _targetIndex = ActiveBook?.Draft.Steps is { Length: > 1 } steps && steps[0].Id == id ? 1 : 0;
        _conditionIndex = 0;
        _choice = "";
        _confirmDelete = _reviewPublication = _confirmRestart = false;
    }

    private void StoryRows()
    {
        _storyGraphImage = null;
        _bookRows = _shelf?.Value.Books.Select(book => new StoryRow(book.Draft.Id.ToString("N"),
            $"{book.Draft.Title} · {book.Draft.Steps.Length} {(book.Draft.Steps.Length == 1 ? "step" : "steps")}", "open", book.Draft.Id)).ToArray() ?? [];
        _previousRows = ActiveBook?.Previous.Select((attempt, index) => new StoryRow(attempt.Id.ToString("N"),
            $"Attempt {index + 1} · Version {attempt.Publication.Revision} · {attempt.Current().Title}",
            "history", attempt.Id)).Reverse().ToArray() ?? [];
        var draft = ActiveBook?.Draft;
        _stepRows = draft?.Steps.Select((step, index) => new StoryRow(step.Id.ToString("N"),
            $"{index + 1}. {step.Kind} · {step.Title}" + (draft!.Start == step.Id ? " · Start" : ""),
            "select", step.Id, step.Id == _stepId)).ToArray() ?? [];
        if (_reader is { } reader)
            _routeRows = ReadOnlyStep ? [] : reader.Current().Routes.Where(reader.Available).Select(route =>
                new StoryRow(route.Id.ToString("N"), route.Label, "follow", route.Id)).ToArray();
        else
            _routeRows = ActiveStep?.Routes.Select(route => new StoryRow(route.Id.ToString("N"),
                $"“{route.Label}” → {draft!.Step(route.Target).Title}" +
                (route.RequiresVisit is Guid condition ? $" · after {draft!.Step(condition).Title}" : ""),
                "route", route.Id, _routeId == route.Id)).ToArray() ?? [];
    }

    private async Task DispatchStoryAsync(DesktopOriginalWorkLifetime.Original original, string action, object? parameter, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_stories is not { } store || _storyBusy || !StorySelected ||
            parameter is not StoryInvocation invocation || invocation.Generation != _storyGeneration ||
            !ReferenceEquals(invocation.Selection, _controller.State.Selection)) return;
        parameter = invocation.Argument;
        if (action == "row")
        {
            if (parameter is not StoryRow row || !_bookRows.Concat(_stepRows).Concat(_routeRows).Concat(_previousRows).Any(r => ReferenceEquals(r, row))) return;
            action = row.Command;
        }
        var selected = (parameter as StoryRow)?.Id;
        original.DemandPublication();
        token.ThrowIfCancellationRequested();
        _storyGeneration++;
        _storyBusy = true;
        _storyStatus = "";
        try
        {
            original.RunAcceptedPublicationCallback(_bindings.Refresh);
            if (action == "map") { _showStoryGraph = !_showStoryGraph; return; }
            if (action == "zoom-in") { _storyZoom = Math.Min(2, _storyZoom + 0.25); return; }
            if (action == "zoom-out") { _storyZoom = Math.Max(0.5, _storyZoom - 0.25); return; }
            if (action == "fit") { _storyZoom = 1; return; }
            if (action == "cancel") { _confirmDelete = _reviewPublication = _confirmRestart = false; return; }
            if (_storyName.Length != 0 && action is not ("create" or "clear-title" or "show"))
                throw new InvalidOperationException("Choose Create story or Clear title first.");
            if (StoryDirty && action is not ("create" or "clear-title" or "save" or "discard" or "connect" or "close" or "show" or "disconnect" or "route-up" or "route-down"))
                throw new InvalidOperationException("Save or discard the current edits first.");
            if (action == "close")
            {
                if (StoryDirty) throw new InvalidOperationException("Save or discard the edits before returning to chat.");
                _storyOpen = false;
                return;
            }
            if (action == "show")
            {
                _storyOpen = true;
                if (_shelf != null) return;
            }
            if (action is "show" or "reload")
            {
                var loaded = await original.AwaitAsync(InvokeOriginalSource(() => store.ReadAsync(token)));
                original.DemandPublication();
                _shelf = loaded;
                _bookId = null;
                _reader = null;
                SelectStoryStep(null);
                return;
            }
            if (_shelf is not { } shelf) throw new InvalidOperationException("Reload your stories to continue.");
            var book = ActiveBook;
            var draft = book?.Draft;
            var step = ActiveStep;
            async Task Save(StoryBook next)
            {
                StoryBook[] books = book == null ? [.. shelf.Value.Books, next] :
                    shelf.Value.Books.Select(item => item == book ? next : item).ToArray();
                var updated = shelf.Value with { Books = books };
                var result = await original.AwaitAsync(InvokeOriginalSource(() => store.SaveAsync(shelf, updated, token)));
                original.DemandPublication();
                if (!result.Saved)
                    throw new InvalidOperationException(result.Current.Serialized != shelf.Serialized
                        ? "Stories changed in another window. Keep a copy of your edits, then discard and reload."
                        : "Couldn’t save this change. Check storage access or shorten the story.");
                _shelf = result.Current;
                _bookId = next.Draft.Id;
                _storyStatus = "Saved to this profile.";
            }
            switch (action)
            {
                case "library": _reader = null; _bookId = null; SelectStoryStep(null); return;
                case "open": _bookId = selected; SelectStoryStep(ActiveBook?.Draft.Start); return;
                case "clear-title" when book == null: _storyName = ""; return;
                case "create" when book == null:
                    await Save(new(StorySequence.Create(_storyName), null, null));
                    _storyName = "";
                    SelectStoryStep(null);
                    return;
            }
            if (book == null || draft == null) return;
            switch (action)
            {
                case "select": SelectStoryStep(selected); return;
                case "new": SelectStoryStep(null); return;
                case "discard": SelectStoryStep(_stepId); return;
                case "save":
                    if (RouteChanged) throw new InvalidOperationException("Connect or clear the pending choice first.");
                    var changed = draft.SaveStep(_stepId, (StoryStepKind)_stepType, _stepName, _storyBody);
                    await Save(book with { Draft = changed });
                    SelectStoryStep(_stepId ?? changed.Steps[^1].Id);
                    return;
                case "start" when step != null: await Save(book with { Draft = draft.SetStart(step.Id) }); break;
                case "up" or "down" when step != null:
                    await Save(book with { Draft = draft.Move(step.Id, action == "up" ? -1 : 1) }); break;
                case "delete" when step != null: _confirmDelete = true; return;
                case "remove" when step != null && _confirmDelete:
                    await Save(book with { Draft = draft.Remove(step.Id) });
                    SelectStoryStep(null);
                    return;
                case "route" when step != null && selected is Guid route:
                    var current = step.Routes.Single(item => item.Id == route);
                    _routeId = current.Id;
                    _targetIndex = Array.FindIndex(draft.Steps, item => item.Id == current.Target);
                    _conditionIndex = Array.FindIndex(draft.Steps, item => item.Id == current.RequiresVisit) + 1;
                    _choice = step.Kind == StoryStepKind.Choice ? current.Label : "";
                    return;
                case "connect" when step != null:
                    if (_stepName != step.Title || _storyBody != step.Body)
                        throw new InvalidOperationException("Save the step before adding a route.");
                    if (_targetIndex >= draft.Steps.Length || _conditionIndex > draft.Steps.Length)
                        throw new InvalidOperationException("Choose a target step.");
                    Guid? condition = _conditionIndex == 0 ? null : draft.Steps[_conditionIndex - 1].Id;
                    var target = draft.Steps[_targetIndex].Id;
                    await Save(book with { Draft = _routeId is Guid editing
                        ? draft.ChangeRoute(step.Id, editing, target, _choice, condition)
                        : draft.Connect(step.Id, target, _choice, condition) });
                    break;
                case "disconnect" or "route-up" or "route-down" when step != null && _routeId is Guid edge:
                    if (_stepName != step.Title || _storyBody != step.Body)
                        throw new InvalidOperationException("Save or discard the step before changing its routes.");
                    if (RouteChanged)
                        throw new InvalidOperationException("Save or discard your route edits first.");
                    await Save(book with { Draft = action == "disconnect" ? draft.Disconnect(step.Id, edge)
                        : draft.MoveRoute(step.Id, edge, action == "route-up" ? -1 : 1) });
                    break;
                case "preview":
                    _reader = StoryAttempt.Begin(draft);
                    _visitedIndex = null;
                    _historical = false;
                    _preview = true;
                    return;
                case "history" when selected is Guid previous:
                    if (book.Previous.FirstOrDefault(item => item.Id == previous) is not { } prior) return;
                    _reader = prior;
                    _visitedIndex = null;
                    _historical = true;
                    _preview = false;
                    return;
                case "back" when _reader != null && DisplayedIndex > 0:
                    _visitedIndex = DisplayedIndex - 1;
                    return;
                case "forward" when _reader != null && DisplayedIndex + 1 < _reader.Path.Length:
                    _visitedIndex = DisplayedIndex + 2 == _reader.Path.Length ? null : DisplayedIndex + 1;
                    return;
                case "validate": draft.ValidateForReading(); _storyStatus = "All steps connect to an outcome."; return;
                case "review": draft.ValidateForReading(); _reviewPublication = true; return;
                case "publish" when _reviewPublication:
                    draft.ValidateForReading();
                    await Save(book with { Published = draft });
                    _storyStatus = $"Version {draft.Revision} published to this profile.";
                    break;
                case "restart": _confirmRestart = true; return;
                case "read" or "replace" when book.Published != null:
                    if (action == "replace" && !_confirmRestart) return;
                    var attempt = action == "read" ? book.Attempt : null;
                    if (attempt == null)
                    {
                        attempt = StoryAttempt.Begin(book.Published);
                        await Save(book with
                        {
                            Attempt = attempt,
                            Previous = book.Attempt is null ? book.Previous : [.. book.Previous, book.Attempt]
                        });
                    }
                    _reader = attempt;
                    _visitedIndex = null;
                    _historical = _preview = _confirmRestart = false;
                    return;
                case "follow" when _reader != null && !ReadOnlyStep && selected is Guid answer:
                    var next = _reader.Follow(answer);
                    if (!_preview) await Save(book with { Attempt = next });
                    _reader = next;
                    return;
                case "reset" when _preview: _reader = StoryAttempt.Begin(draft); _visitedIndex = null; return;
                case "edit": _reader = null; _visitedIndex = null; _preview = _historical = false; return;
                default: return;
            }
            SelectStoryStep(_stepId);
        }
        catch (InvalidOperationException error) { _storyStatus = error.Message; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _storyStatus = "Couldn’t open or save the current profile’s stories. Reopen this Space and try again.";
        }
        finally
        {
            _storyGeneration++;
            _storyBusy = false;
            original.RunAcceptedPublicationCallback(() => { StoryRows(); _bindings.Refresh(); });
        }
    }
}
