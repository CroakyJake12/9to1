using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using CakeOS.Apps.Boards.Contract;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;

namespace CakeOS.Apps.Boards.App;

/// <summary>The modal is bound to one Board destination. The dialog holds
/// detached previews and returns only the selected Data reference.</summary>
internal sealed class BoardDataPicker(IBoardsDataLibrary source, Func<bool> current) : ICuiActionDispatcher
{
    private readonly CuiViewModel _model = new();
    private readonly Window _dialog = new()
    {
        Title = "Link a Data view", WindowStartupLocation = WindowStartupLocation.CenterOwner,
        Width = 740, Height = 540, MinWidth = 480, MinHeight = 370
    };
    private IReadOnlyList<DataWorkbookSummary> _books = [];
    private DataWorkbook? _snapshot;
    private DataArtifactReference? _source;
    private DataRecordViewDefinition? _selected;
    private HavenBoardDatabaseReference? _result;
    private CancellationToken _token;
    private bool _busy, _creating, _committing, _closed, _pinned, _listed;

    private bool Active => !_closed && !_token.IsCancellationRequested && current();
    private string Name => _model.Get("Name")?.ToString()?.Trim() ?? "";
    private bool ValidName => Name.Length is > 0 and <= 160 && !Name.Any(char.IsControl);
    private string Search => _model.Get("Search")?.ToString()?.Trim() ?? "";

    internal async Task<HavenBoardDatabaseReference?> ChooseAsync(Window owner, string destination, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(token);
        _token = scope.Token;
        if (!Active) return null;
        _dialog.Width = Math.Clamp(owner.Bounds.Width - 40, _dialog.MinWidth, _dialog.Width);
        _dialog.Height = Math.Clamp(owner.Bounds.Height - 40, _dialog.MinHeight, _dialog.Height);
        _model.Set("Destination", "Page · " + destination);
        _model.Set("Search", "");
        _model.Set("Name", "");
        _model.Set("PreviewTitle", "");
        _model.Set("Preview", "");
        _model.Set("Revision", "");
        _model.OnInput("Search", value =>
        {
            _model.Set("Search", value);
            if (_snapshot is not null && !Matches(_snapshot.Title)) ResetSelection();
            Refresh();
        });
        _model.OnInput("Name", value => { _model.Set("Name", value); _model.Set("ValidName", ValidName); });
        using var loader = BoardsCuiDocuments.CreateLoader(source.DatabaseTheme);
        _busy = true;
        Status("Opening Data…");
        Refresh();
        loader.SetBindingContext(_model);
        loader.SetActionDispatcher(this);
        var (content, _) = loader.TryLoad(BoardsCuiDocuments.Load("BoardDataPicker.cui"));
        if (content is null) throw new InvalidDataException("Couldn’t open the Data picker.");
        loader.WireBindings(content);
        _dialog.Content = content;
        _dialog.Closing += (_, args) => { if (_committing && !token.IsCancellationRequested) args.Cancel = true; };
        _dialog.Closed += (_, _) => { _closed = true; scope.Cancel(); };
        _dialog.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (!_committing) _dialog.Close();
        };
        using var onCancel = token.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (!_closed) _dialog.Close();
        }));
        var modal = _dialog.ShowDialog(owner);
        var listing = ListAsync();
        await modal;
        await listing;
        await loader.WhenActionsIdleAsync();
        return !token.IsCancellationRequested && current() ? _result : null;
    }

    private async Task ListAsync()
    {
        try
        {
            var books = await source.ListWorkbooksAsync(_token);
            if (!Active) return;
            _books = books;
            _listed = true;
            Status("");
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        catch (Exception error) when (LibraryFailure(error))
        {
            if (Active) Status("Can’t open the Data library. Check the active profile and access in Data.");
        }
        finally
        {
            _busy = false;
            if (Active) Refresh();
        }
    }

    private static bool LibraryFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidOperationException or
            InvalidDataException or ArgumentException or System.Text.Json.JsonException or BoardEngineException;

    private void ResetSelection()
    {
        _source = null;
        _snapshot = null;
        _selected = null;
        _pinned = false;
    }

    private void Status(string text)
    {
        _model.Set("HasStatus", text.Length > 0);
        _model.Set("Status", text);
    }

    private bool Matches(string title) => title.Contains(Search, StringComparison.CurrentCultureIgnoreCase);

    private void Refresh()
    {
        var visible = _books.Where(book => Matches(book.Title)).ToArray();
        _model.Set("NoBooks", _listed && !_busy && visible.Length == 0);
        _model.Set("Empty", _books.Count == 0 ? "No workbooks here. Create one in Data to get started." : "No matching workbooks.");
        _model.Set("Workbooks", visible.Select(book => new Dictionary<string, object?>
        {
            ["Id"] = book.Id, ["Name"] = book.Title, ["Selected"] = book.Id == _source?.WorkbookID,
            ["Detail"] = $"This device · version {book.Version}" + (book.RecoveredFromBackup ? " · recovered" : "")
        }).ToArray());
        var entries = _snapshot?.RecordViews.Select(view =>
        {
            var table = _snapshot.Tables.Single(item => item.Id == view.TableID);
            return new Dictionary<string, object?>
            {
                ["Id"] = view.ViewID, ["Label"] = table.Name + " · " + ViewLabel(view),
                ["Selected"] = view.ViewID == _selected?.ViewID
            };
        }).ToArray() ?? [];
        _model.Set("Regions", entries);
        _model.Set("NoViews", entries.Length == 0);
        _model.Set("RegionHint", _snapshot is null ? "Choose a workbook." : "This workbook has no saved record views.");
        _model.Set("HasPreview", _selected is not null);
        _model.Set("Browsing", !_creating);
        _model.Set("Creating", _creating);
        _model.Set("ShowCreate", _listed && !_creating);
        _model.Set("CanPin", _selected is not null && _snapshot is { Recovery.RecoveredFromBackup: false });
        _model.Set("Live", !_pinned);
        _model.Set("Pinned", _pinned);
        _model.Set("PolicyHint", _pinned
            ? "Pinned · Data keeps this workbook version for reading. Later edits won’t appear here."
            : "Live · follows the latest permitted revision in Data.");
        _model.Set("Idle", !_busy);
        _model.Set("CanClose", !_committing);
        _model.Set("ValidName", ValidName);
        _model.Set("CanInsert", !_busy && !_creating && _selected is not null);
    }

    private static string ViewLabel(DataRecordViewDefinition view) =>
        view.Kind == DataRecordViewKind.Timeline && view.Name == "Timeline" ? "Calendar" : view.Name;

    private async Task LoadAsync(Guid id)
    {
        if (!_books.Any(book => book.Id == id && Matches(book.Title))) return;
        ResetSelection();
        await using var original = await source.OpenDatabaseAsync(id, _token);
        if (!Active) return;
        var snapshot = original.Snapshot;
        if (snapshot.Id != id || snapshot.RevisionId != original.Reference.RevisionID || !Matches(snapshot.Title))
            throw new InvalidDataException();
        DataRecordViews.Validate(snapshot);
        _source = original.Reference;
        _snapshot = snapshot;
    }

    private async Task ShowPreviewAsync(Guid id)
    {
        if (_snapshot is not { } book || book.RecordViews.SingleOrDefault(item => item.ViewID == id) is not { } view) return;
        _selected = null;
        var projection = await Task.Run(() => DataRecordViews.Project(book, view.ViewID, 0, 5), _token);
        if (!Active) return;
        string Caption(DataRecordViewRow row)
        {
            var fields = view.FieldIDs.Select(field => row.Cells[field]?.Value).Where(value => !string.IsNullOrWhiteSpace(value))
                .Take(3).Select(value => value!.Length > 40 ? value[..40] + "…" : value);
            var text = string.Join("  ·  ", fields);
            return text.Length > 0 ? text : "Empty record";
        }
        var group = projection.Rows.Select(Caption).ToArray();
        var preview = group.Length == 0 ? "This view has no records." : string.Join("\n", group);
        if (view.Kind == DataRecordViewKind.Timeline && BoardsEngine.Supported)
        {
            var undated = await BoardsEngine.UndatedAsync(projection, _token);
            if (!Active) return;
            if (undated.Count > 0) preview += $"\n{undated.Count} without a date in this preview";
        }
        _selected = view;
        _model.Set("PreviewTitle", ViewLabel(view) + $" · {projection.TotalRows} " +
            (projection.TotalRows == 1 ? "record" : "records"));
        _model.Set("Preview", preview);
        _model.Set("Revision", book.Title + $" · version {book.Version}");
    }

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (command == "Cancel" && !_committing && !_closed) { _dialog.Close(); return; }
        if (!Active || _busy || cancellationToken.IsCancellationRequested) return;
        Status("");
        if (command is "NewBook" or "Back")
        {
            _creating = command == "NewBook";
            Refresh();
            return;
        }
        if (command is "Live" or "Pin" && !_creating && _selected is not null && _snapshot is { Recovery.RecoveredFromBackup: false })
        {
            _pinned = command == "Pin";
            Refresh();
            return;
        }
        _busy = true;
        _committing = command == "Create" || (command == "Insert" && _pinned);
        Refresh();
        try
        {
            switch (command)
            {
                case "Create" when _creating && ValidName:
                {
                    Status("Creating the workbook in Data…");
                    await using var created = await source.CreateDatabaseAsync(Name, _token);
                    if (!Active) return;
                    var book = created.Snapshot;
                    _books = [new(book.Id, book.Title, book.UpdatedAt, book.Version, book.Sheets.Count, book.Queries.Count, false), .._books];
                    _model.Set("Search", "");
                    _model.Set("Name", "");
                    _creating = false;
                    _pinned = false;
                    _source = created.Reference;
                    _snapshot = book;
                    _selected = null;
                    Status("Workbook created. Select the view to link.");
                    break;
                }
                case "OpenBook" when !_creating && parameter is Guid book:
                    Status("Checking access…");
                    await LoadAsync(book);
                    if (Active) Status("");
                    break;
                case "ChooseRegion" when !_creating && parameter is Guid region:
                    await ShowPreviewAsync(region);
                    break;
                case "Insert" when !_creating && _selected is { } selected && _source is { } expected:
                {
                    await using var check = await source.OpenDatabaseAsync(expected.WorkbookID, _token);
                    if (!Active) return;
                    if (check.Reference != expected)
                    {
                        ResetSelection();
                        Status("This workbook changed. Select it again to review the latest version.");
                        return;
                    }
                    var latest = check.Snapshot;
                    var table = latest.Tables.Single(item => item.Id == selected.TableID);
                    var choice = latest.RecordViews.Single(view => view.ViewID == selected.ViewID && view.TableID == selected.TableID);
                    var link = new HavenBoardDatabaseReference(expected.StoreID, expected.WorkbookID, table.Id, choice.ViewID)
                    {
                        Placement = new(latest.Title, table.Name, choice.Name, expected.Version, expected.RevisionID)
                    };
                    link.Validate();
                    if (_pinned)
                    {
                        if (latest.Recovery.RecoveredFromBackup) throw new InvalidOperationException();
                        Status("Retaining this version in Data…");
                        var pin = await source.PinAsync(expected, _token);
                        if (!Active) return;
                        if (pin.Source != expected) throw new InvalidDataException();
                        link = link with { Placement = link.Placement! with { RetainedDigest = pin.Digest } };
                        link.Validate();
                    }
                    _result = link;
                    _committing = false;
                    _dialog.Close();
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        catch (Exception error) when (LibraryFailure(error))
        {
            if (!Active) return;
            ResetSelection();
            Status(command == "Create" ? "Couldn’t confirm creation. Check Data before creating another workbook." :
                "Couldn’t open this view. Check the source and your access in Data.");
        }
        finally
        {
            _busy = _committing = false;
            if (Active) Refresh();
        }
    }
}
