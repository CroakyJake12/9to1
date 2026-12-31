using System.Globalization;
using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;

namespace HavenOS.Apps.Data.RecordsUI;

/// <summary>The embedder resolves the same authorised source. It never
/// supplies alternative records or receives unsubmitted field text.</summary>
public sealed record DataRecordLink(Guid TableID,
    Func<DataArtifactReference, CancellationToken, Task<DataArtifactReference>> Refresh,
    Func<DataRecordViewSnapshot, CancellationToken, Task<IReadOnlyList<Guid>>>? Undated);

/// <summary>One 9UI record view and editor, shared by Data and linked blocks.
/// The session owns the workbook and the caller owns its lifetime.</summary>
public sealed partial class DataRecordViewControl : UserControl, ICuiActionDispatcher, IAsyncDisposable
{
    // Bound the realised editor cells as well as the number of visible rows.
    private int _windowSize = 32;
    private readonly DataRecordSession _session;
    private readonly DataRecordLink? _link;
    private readonly CuiViewModel _model = new();
    private readonly CuiControlLoader _loader;
    private readonly List<Task> _operations = [];
    private Guid _selectedView;
    private Guid? _filterField;
    private DataArtifactReference? _observed;
    private DataRecordViewSnapshot? _shown;
    private DataRecordViewDefinition? _localView;
    private DataTableDefinition? _table;
    private int _offset;
    private bool _closed, _busy, _readOnly, _filtering;
    private IReadOnlySet<Guid>? _undated;
    private static readonly Lazy<CuiDocumentSource> SourceMarkup = new(() =>
    {
        using var stream = typeof(DataRecordViewControl).Assembly.GetManifestResourceStream("HavenOS.Data.RecordViews.cui")
            ?? throw new InvalidDataException("The Data record view is unavailable.");
        using var reader = new StreamReader(stream);
        return new CuiDocumentSource(reader.ReadToEnd(), "DataRecordViews.cui");
    });

    public Guid SelectedViewID => _selectedView;
    public event EventHandler? SelectedViewChanged;
    public bool IsReadOnly
    {
        get => _readOnly || _session.IsPinned;
        set
        {
            Dispatcher.UIThread.VerifyAccess();
            if (_closed || _readOnly == value) return;
            _readOnly = value;
            Render();
        }
    }

    public DataRecordViewControl(DataRecordSession session, Guid? initialView = null,
        CuiThemePreferenceContext? theme = null, DataRecordLink? link = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _link = link;
        _selectedView = initialView ?? session.Snapshot.RecordViews.FirstOrDefault()?.ViewID ?? Guid.Empty;
        _loader = new CuiControlLoader(new CuiControlRegistry());
        try
        {
            _loader.SetSurface("data");
            if (theme is not null) _loader.SetThemePreferenceContext(theme);
            _model.Set("FilterText", "");
            Render();
            _loader.SetBindingContext(_model);
            _loader.SetActionDispatcher(this);
            var loaded = _loader.TryLoad(SourceMarkup.Value.Document);
            if (loaded.Root is null || loaded.Diagnostics.Any(d => d.Severity == CuiDiagnosticSeverity.Error))
                throw new InvalidDataException("The Data record view couldn’t open.");
            _loader.WireBindings(loaded.Root);
            Content = loaded.Root;
            _session.Changed += SessionChanged;
        }
        catch { _loader.Dispose(); throw; }
    }

    public void SelectView(Guid viewID)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_closed || _selectedView == viewID) return;
        if (HasUnsavedDrafts)
        {
            Status("Save or discard the edited fields before switching views.");
            return;
        }
        var snapshot = _session.Snapshot;
        if (!snapshot.RecordViews.Any(view => view.ViewID == viewID && Allowed(view)))
            throw new InvalidOperationException("This view changed. Choose it again in Data.");
        ClearEditor();
        _selectedView = viewID;
        _localView = null;
        _offset = 0;
        _filterField = null;
        _filtering = false;
        _undated = null;
        _model.Set("FilterText", "");
        Render();
        SelectedViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool Allowed(DataRecordViewDefinition view) => _link is null || _link.TableID == view.TableID;

    private void SessionChanged(object? sender, EventArgs args) => Dispatcher.UIThread.Post(() =>
    {
        if (_closed || _busy) return;
        if (HasUnsavedDrafts)
        {
            Status("Data changed while you were editing. Your draft is still here.");
            return;
        }
        try
        {
            if (_session.Reference == _observed) return;
            ClearEditor();
            _undated = null;
            Render();
        }
        catch (Exception error) when (Recoverable(error))
        {
            _model.Set("Idle", false);
            _model.Set("Browsing", false);
            Status("Reopen the Data view to check the source.");
        }
    });

    private static string Label(DataRecordViewDefinition view) =>
        view.Kind == DataRecordViewKind.Timeline && view.Name == "Timeline" ? "Calendar" : view.Name;

    private string NameOf(Guid id)
    {
        var name = _table?.RelationalSchema?.Fields.FirstOrDefault(field => field.FieldID == id)?.Name;
        if (!string.IsNullOrWhiteSpace(name)) return name;
        var ordinal = _table?.Fields.FindIndex(field => field.FieldID == id) ?? -1;
        return ordinal < 0 ? "Field" : $"Field {ordinal + 1}";
    }

    private void Render()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_closed) return;
        var workbook = _session.Snapshot;
        var observed = new DataArtifactReference(_session.Reference.StoreID, workbook.Id, workbook.Version, workbook.RevisionId);
        if (_observed != observed) _undated = null;
        _observed = observed;
        _model.Set("Source", workbook.Title);
        var policy = _session.IsPinned ? "Pinned" : _link is not null ? "Live" : "Data";
        _model.Set("Edition", $"{policy} · version {observed.Version}" + (IsReadOnly ? " · Read only" : ""));
        var views = workbook.RecordViews.Where(Allowed).ToArray();
        _model.Set("Views", views.Select(view => new Dictionary<string, object?>
        {
            ["ID"] = view.ViewID, ["Name"] = Label(view), ["Selected"] = view.ViewID == _selectedView
        }).ToArray());
        var selected = views.SingleOrDefault(view => view.ViewID == _selectedView);
        _table = selected is null ? null : workbook.Tables.SingleOrDefault(t => t.Id == selected.TableID);
        _model.Set("Idle", !_busy);
        var browsing = !_editing;
        _model.Set("Browsing", browsing);
        _model.Set("Editing", _editing);
        _model.Set("CanRefresh", browsing && _link is not null);
        _model.Set("CanAdd", browsing && !IsReadOnly && _table is not null && selected is { FieldIDs.Count: > 0 });
        _model.Set("CanUndo", browsing && !IsReadOnly && _session.CanUndo);
        _model.Set("CanRedo", browsing && !IsReadOnly && _session.CanRedo);
        _model.Set("Filtering", browsing && _filtering && _table is not null);
        _model.Set("HasFields", selected is { FieldIDs.Count: > 0 } && (_link is not null || !IsReadOnly));
        _model.Set("HasCalendar", selected?.Kind == DataRecordViewKind.Timeline && _link?.Undated is not null);
        _model.Set("Undated", _undated is not null);
        _model.Set("UndatedLabel", _undated is null ? "Without dates" : "Show all dates");
        _model.Set("FilterHint", _link is null ? "Changes this saved view in Data." : "Applies to this placement only.");
        _model.Set("CanSave", _editing && !IsReadOnly);
        _model.Set("CanMove", false);
        _model.Set("Previous", false);
        _model.Set("Next", false);
        if (_table is null || selected is null)
        {
            _shown = null;
            _model.Set("Records", Array.Empty<object>());
            _model.Set("Groups", Array.Empty<object>());
            _model.Set("Headers", Array.Empty<object>());
            _model.Set("Fields", Array.Empty<object>());
            _model.Set("Table", false);
            _model.Set("Board", false);
            _model.Set("Calendar", false);
            _model.Set("Empty", false);
            _model.Set("EmptyLabel", "");
            _model.Set("FieldName", "Field");
            _model.Set("RangeCaption", "");
            PaintEditor(null);
            Status("This saved view is unavailable. Check the original in Data.");
            return;
        }

        var table = _table;
        _model.Set("Source", $"{workbook.Title}   /   {table.Name}");
        if (_filterField is not { } field || !selected.FieldIDs.Contains(field)) _filterField = selected.FieldIDs.FirstOrDefault();
        _model.Set("Fields", selected.FieldIDs.Select(id => new Dictionary<string, object?>
            { ["ID"] = id, ["Name"] = NameOf(id) }).ToArray());
        _model.Set("FieldName", _filterField is { } active ? NameOf(active) : "Choose field");
        if (_link is not null && _localView is { } local && local.ViewID == selected.ViewID)
        {
            // Keep local criteria separate from Data's named view and apply
            // them only to the current authorised schema.
            if (selected.Filters.Count + local.Filters.Count > 32 ||
                local.Filters.Any(f => !selected.FieldIDs.Contains(f.FieldID)) ||
                local.Sorts.Any(s => !selected.FieldIDs.Contains(s.FieldID)))
            {
                _localView = null;
                _model.Set("FilterText", "");
            }
            else
            {
                var index = workbook.RecordViews.IndexOf(selected);
                selected = selected with
                {
                    Filters = selected.Filters.Concat(local.Filters).ToArray(),
                    Sorts = local.Sorts.Count == 0 ? selected.Sorts : local.Sorts
                };
                workbook.RecordViews[index] = selected;
            }
        }
        _windowSize = Math.Clamp(384 / Math.Max(1, selected.FieldIDs.Count), 1, 32);
        _offset = _offset / _windowSize * _windowSize;
        var projection = DataRecordViews.Project(workbook, selected.ViewID, _offset, _windowSize);
        if (_offset > 0 && _offset >= projection.TotalRows)
        {
            _offset = Math.Max(0, (projection.TotalRows - 1) / _windowSize * _windowSize);
            projection = DataRecordViews.Project(workbook, selected.ViewID, _offset, _windowSize);
        }
        _shown = projection;
        _model.Set("Previous", browsing && _offset > 0);
        _model.Set("Next", browsing && projection.HasMore);
        var rows = projection.Rows.Where(row => _undated is null || _undated.Contains(row.RecordID)).ToArray();
        ProjectRows(selected, table, rows);
        PaintEditor(selected);
        if (!_editing)
        {
            var status = projection.TotalRows == 0 ? "No matching records" :
                $"{_offset + 1}–{_offset + projection.Rows.Count} of {projection.TotalRows}";
            if (_undated is not null) status = $"{rows.Length} without a date on this page · " + status;
            else if (_link is not null && _localView is not null) status += " · Local view";
            Status(status);
        }
    }

    private void ProjectRows(DataRecordViewDefinition view, DataTableDefinition table, DataRecordViewRow[] rows)
    {
        var board = view.Kind == DataRecordViewKind.Kanban;
        var calendar = view.Kind == DataRecordViewKind.Timeline;
        _model.Set("Table", !board && !calendar);
        _model.Set("Board", board);
        _model.Set("Calendar", calendar);
        _model.Set("Empty", rows.Length == 0);
        _model.Set("EmptyLabel", _undated is not null ? "Every record on this page has a date." :
            view.Filters.Count > 0 ? "No records match the filters." :
            IsReadOnly ? "No records in this view." : "Use Add record to enter the first record.");
        var columns = view.Kind == DataRecordViewKind.Table ? view.FieldIDs.ToArray() : view.FieldIDs.Take(4).ToArray();
        _model.Set("Headers", columns.Select(id => new Dictionary<string, object?>
            { ["ID"] = id, ["Name"] = NameOf(id) }).ToArray());
        var origin = rows.Where(row => row.Start.HasValue && row.TimelineIssue is null)
            .Select(row => row.Start!.Value.UtcDateTime.Date).DefaultIfEmpty().Min();
        _model.Set("RangeCaption", origin == default ? "Dates in UTC" :
            $"Daily timeline from {origin:dd MMM yyyy} · UTC");
        if (calendar) rows = rows.OrderBy(row => row.Start ?? DateTimeOffset.MaxValue).ToArray();

        object Format(DataRecordViewRow row)
        {
            string Cell(Guid id)
            {
                var value = row.Cells[id]?.Value ?? "";
                return value.Length > 180 ? value[..180] + "…" : value;
            }
            var name = columns.Select(Cell).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text)) ?? "Empty record";
            var dated = row.Start is not null && row.TimelineIssue is null;
            var days = dated ? (row.Start!.Value.UtcDateTime.Date - origin).TotalDays : 0;
            var duration = dated ? ((row.End ?? row.Start)!.Value.UtcDateTime.Date - row.Start!.Value.UtcDateTime.Date).TotalDays + 1 : 1;
            return new Dictionary<string, object?>
            {
                ["ID"] = row.RecordID, ["Title"] = name, ["Open"] = "Open " + name,
                ["Cells"] = columns.Select(id => new Dictionary<string, object?>
                    { ["ID"] = id, ["Text"] = Cell(id) }).ToArray(),
                ["Detail"] = string.Join(" · ", columns.Skip(1).Where(id => id != view.GroupFieldID)
                    .Select(Cell).Where(text => text.Length > 0).Take(2)),
                ["Dated"] = dated,
                ["When"] = row.TimelineIssue ?? row.Start?.ToString("dd MMM yyyy", CultureInfo.InvariantCulture) ?? "Undated",
                ["Offset"] = Math.Clamp(days * 24, 0, 4000).ToString(CultureInfo.InvariantCulture) + " 0 0 0",
                ["Duration"] = Math.Clamp(duration * 24, 6, 2000)
            };
        }

        _model.Set("Records", board ? Array.Empty<object>() : rows.Select(Format).ToArray());
        _groups = board ? (table.RelationalSchema?.Fields.FirstOrDefault(f => f.FieldID == view.GroupFieldID)?.Categories ?? [])
            .Concat(rows.Select(row => row.Group)).Append("").Distinct(StringComparer.Ordinal).ToArray() : [];
        _model.Set("Groups", _groups.Select((name, i) => new Dictionary<string, object?>
        {
            ["Key"] = i, ["Title"] = (name.Length == 0 ? "Unassigned" : name) + $" · {rows.Count(row => row.Group == name)}",
            ["Items"] = rows.Where(row => row.Group == name).Select(Format).ToArray()
        }).ToArray());
    }

    private void Status(string text) => _model.Set("Status", text);
    private static bool Recoverable(Exception error) => error is IOException or InvalidDataException or
        InvalidOperationException or UnauthorizedAccessException or ArgumentException or OperationCanceledException or
        NotSupportedException or KeyNotFoundException or System.Text.Json.JsonException or TimeoutException;

    public Task WhenIdleAsync() => Task.WhenAll(_operations.Append(_loader.WhenActionsIdleAsync()).ToArray());

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (_closed || _busy || token.IsCancellationRequested) return ValueTask.CompletedTask;
        if (command == "DiscardDrafts") { DiscardDrafts(); return ValueTask.CompletedTask; }
        var task = RunAsync(command, parameter, token);
        _operations.RemoveAll(item => item.IsCompletedSuccessfully);
        _operations.Add(task);
        return new ValueTask(task);
    }

    private async Task RunAsync(string command, object? parameter, CancellationToken token)
    {
        _busy = true;
        _model.Set("Idle", false);
        PublishDrafts();
        try
        {
            if (_editing)
            {
                if (command == "SaveRecord") await SaveRecordAsync(token);
                else if (command == "MoveCard" && int.TryParse(parameter?.ToString(), out var choice)) await MoveAsync(choice, token);
                return;
            }
            if (_observed is not { } before || before != _session.Reference)
            {
                Render();
                Status("Data changed. Review the current view before continuing.");
                return;
            }

            if (command == "Refresh" && _link is not null)
            {
                Status("Refreshing…");
                var latest = await _link.Refresh(before, token);
                if (_closed) return;
                if (_session.IsPinned)
                {
                    if (latest != before) throw new InvalidDataException("Pinned revision changed.");
                }
                else await _session.RefreshAsync(before, latest, token);
                if (_closed) return;
                Render();
                if (_shown is not null) Status($"Checked in Data · version {latest.Version}");
                return;
            }
            if (command == "SelectView" && Guid.TryParse(parameter?.ToString(), out var id))
            {
                SelectView(id);
                return;
            }
            if (_shown is not { } shown || _table is not { } table) return;
            var view = shown.View;
            switch (command)
            {
                case "OpenRecord" when Guid.TryParse(parameter?.ToString(), out var record):
                    if (shown.Rows.FirstOrDefault(row => row.RecordID == record) is { } found &&
                        (_undated is null || _undated.Contains(record))) OpenRecord(found);
                    return;
                case "AddRecord" when !IsReadOnly && view.FieldIDs.Count > 0:
                    OpenRecord(null);
                    return;
                case "ToggleFilter" when _link is not null || !IsReadOnly:
                    _filtering = !_filtering;
                    break;
                case "SelectField" when Guid.TryParse(parameter?.ToString(), out var field) && view.FieldIDs.Contains(field):
                    _filterField = field;
                    break;
                case "Previous" when _offset > 0:
                    _offset = Math.Max(0, _offset - _windowSize);
                    _undated = null;
                    break;
                case "Next" when shown.HasMore:
                    _offset += _windowSize;
                    _undated = null;
                    break;
                case "Undated" when view.Kind == DataRecordViewKind.Timeline && _link?.Undated is { } query:
                    if (_undated is null)
                    {
                        Status("Finding records without a date…");
                        var matches = await query(shown, token);
                        if (_closed) return;
                        if (before != _session.Reference || !ReferenceEquals(shown, _shown))
                            throw new InvalidOperationException("DataRevisionConflict");
                        _undated = matches.ToHashSet();
                    }
                    else _undated = null;
                    break;
                case "Undo" when !IsReadOnly && _session.CanUndo:
                    await _session.UndoAsync(token);
                    break;
                case "Redo" when !IsReadOnly && _session.CanRedo:
                    await _session.RedoAsync(token);
                    break;
                case "Filter" or "SortAscending" or "SortDescending" or "ClearFilter" when _link is not null || !IsReadOnly:
                    if (_filterField is not { } selected || !view.FieldIDs.Contains(selected)) return;
                    var value = _model.Get("FilterText")?.ToString() ?? "";
                    if (value.Length > 4096) { Status("Use a shorter filter."); return; }
                    var apply = _link is null ? view : _localView ?? view with { Filters = [], Sorts = [] };
                    apply = command switch
                    {
                        "ClearFilter" => apply with { Filters = [], Sorts = [] },
                        "Filter" => apply with { Filters = value.Length == 0 ? [] : [new(selected, DataRecordFilterOperator.Contains, value)] },
                        _ => apply with { Sorts = [new(selected, command == "SortDescending")] }
                    };
                    if (_link is null)
                    {
                        var book = _session.Snapshot;
                        await _session.SetViewsAsync(book.RecordViews.Select(item => item.ViewID == apply.ViewID ? apply : item).ToArray(), token);
                    }
                    else
                    {
                        var original = _session.Snapshot.RecordViews.Single(item => item.ViewID == view.ViewID);
                        if (original.Filters.Count + apply.Filters.Count > 32)
                        { Status("This view already uses the maximum number of filters."); return; }
                        _localView = apply.Filters.Count == 0 && apply.Sorts.Count == 0 ? null : apply;
                    }
                    if (command == "ClearFilter") _model.Set("FilterText", "");
                    _offset = 0;
                    _undated = null;
                    break;
                default: return;
            }
            Render();
        }
        catch (Exception error) when (Recoverable(error))
        {
            if (_closed) return;
            Status(error switch
            {
                OperationCanceledException => "Operation cancelled.",
                UnauthorizedAccessException => "Check your access in Data.",
                InvalidOperationException when error.Message.Contains("DataRevisionConflict", StringComparison.Ordinal) =>
                    "The original changed. Review this draft before refreshing.",
                _ when command is "SaveRecord" or "MoveCard" =>
                    "Couldn’t save this record. Check the fields and the source in Data.",
                _ when command == "Refresh" => "Refresh failed. The displayed version may be out of date.",
                _ => "Couldn’t open this view. Check the source in Data."
            });
        }
        finally
        {
            _busy = false;
            if (!_closed) { _model.Set("Idle", true); PublishDrafts(); }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_closed) return;
        if (HasUnsavedDrafts) throw new InvalidOperationException("Save or discard the edited Data fields before closing.");
        _closed = true;
        _session.Changed -= SessionChanged;
        await Task.WhenAll(_operations.ToArray());
        if (Dispatcher.UIThread.CheckAccess()) _loader.Dispose();
        else await Dispatcher.UIThread.InvokeAsync(() => _loader.Dispose()).GetTask();
    }
}
