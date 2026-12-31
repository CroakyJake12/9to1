using System.ComponentModel;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;

namespace HavenOS.Apps.Cards.CUI;

/// <summary>
/// Decks collection workspace (s8.B.f.ii): lists canonical sets from the
/// catalogue seam, creates/duplicates/trashes/restores whole sets, and
/// asks the host to open a set (the host then composes CardCuiWorkspace
/// for it). Personal review counts are never fabricated here — summaries
/// carry only canonical title/card-count/revision facts.
/// </summary>
public sealed class DecksCuiWorkspace(
    ICardCuiSetCatalogue catalogue,
    Func<Task<string>> currentOwnerScope) : ICuiWritableBindingContext,
    ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged
{
    private readonly SemaphoreSlim _operations = new(1, 1);
    private IReadOnlyList<CardSetSummary> _sets = [];
    private IReadOnlyList<CardSetSummary> _trash = [];
    private bool _busy;
    private long? _due, _today;
    private string _storage = "Collection not loaded";
    private bool _showTransfer;
    public DecksScheduleSource? Schedule { get; init; }
    public Func<Guid, CancellationToken, Task>? ShowSet { get; init; }
    public Func<CancellationToken, Task<string?>>? LoadPackageDraft { get; init; }
    public Func<CardSet, CardSet>? ProjectText { get; init; }
    public Func<CardSet, CancellationToken, Task<bool>>? SavePackage { get; init; }

    private async Task<CardSet> ExportTextAsync(CancellationToken token)
    {
        var selected = _sets[SelectedSetIndex];
        var set = CardSetOperations.ImportJson(await catalogue.ExportSetJsonAsync(selected.SetId, token));
        if (set.SetId != selected.SetId || set.Revision != selected.Revision) throw new InvalidOperationException();
        return ProjectText is null ? throw new NotSupportedException() : ProjectText(set);
    }

    private async Task OpenAsync(Guid id, CancellationToken token)
    {
        if (ShowSet is not null) await ShowSet(id, token);
        else SetOpenRequested?.Invoke(id);
    }

    private string _status = "Open Decks to list your sets";
    private string _newSetName = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Raised when the user asks to open a set; the host switches
    /// its per-set composition to this SetID.</summary>
    public event Action<Guid>? SetOpenRequested;

    public string Status => _status;
    public string NewSetName { get => _newSetName; private set => _newSetName = value; }
    public IReadOnlyList<CardSetSummary> Sets => _sets;
    public IReadOnlyList<string> SetLabels => _sets.Select(summary =>
        $"{summary.Title} · {summary.CardCount} card(s)").ToArray();
    public IReadOnlyList<string> TrashLabels => _trash.Select(summary =>
        $"{summary.Title} · {summary.CardCount} card(s)").ToArray();
    public int SelectedSetIndex { get; private set; } = -1;
    public int SelectedTrashIndex { get; private set; } = -1;
    public bool CanCreate => !_busy && !string.IsNullOrWhiteSpace(_newSetName);
    public bool CanOpenSet => !_busy && SelectedSetIndex >= 0 && SelectedSetIndex < _sets.Count;
    public bool CanDuplicateSet => CanOpenSet;
    public bool CanTrashSet => CanOpenSet;
    public bool CanRestoreSet => !_busy && SelectedTrashIndex >= 0 && SelectedTrashIndex < _trash.Count;
    public string TransferText { get; private set; } = string.Empty;
    public bool CanTransfer => !_busy && SelectedSetIndex >= 0 && SelectedSetIndex < _sets.Count;
    public bool CanImport => !_busy && !string.IsNullOrWhiteSpace(TransferText);

    // Delimited import mapping (s8.B.f.vii.2): delimiter + Front/Back column
    // choices (Auto = header-name/positional resolution in the domain),
    // first-row-headings and Include-valid-rows-only explicit choices.
    private int _delimiterIndex;
    private int _frontColumnIndex;
    private int _backColumnIndex;
    private bool _hasHeader = true;
    private bool _includeValidRowsOnly;
    private string _delimitedTitle = string.Empty;
    public IReadOnlyList<string> DelimiterModes => ["CSV (comma)", "TSV (tab)", "Semicolon"];
    public int SelectedDelimiterIndex { get => _delimiterIndex; private set => _delimiterIndex = value; }
    public IReadOnlyList<string> ColumnModes => ["Auto", "Column 1", "Column 2", "Column 3", "Column 4"];
    public int SelectedFrontColumnIndex { get => _frontColumnIndex; private set => _frontColumnIndex = value; }
    public int SelectedBackColumnIndex { get => _backColumnIndex; private set => _backColumnIndex = value; }
    public string ImportHeaderLabel => _hasHeader ? "First row is headings: On" : "First row is headings: Off";
    public string IncludeValidLabel => _includeValidRowsOnly ? "Include valid rows only: On" : "Include valid rows only: Off";
    public string DelimitedTitle { get => _delimitedTitle; private set => _delimitedTitle = value; }
    private char Delimiter => _delimiterIndex switch { 1 => '\t', 2 => ';', _ => ',' };
    private CardDelimitedMapping ImportMapping => new(
        FrontColumn: _frontColumnIndex == 0 ? -1 : _frontColumnIndex - 1,
        BackColumn: _backColumnIndex == 0 ? -1 : _backColumnIndex - 1,
        HasHeader: _hasHeader);

    public static CuiDocument LoadDocument()
    {
        const string name = "HavenOS.Apps.Cards.CUI.UI.DecksWorkspace.cui";
        using var source = typeof(DecksCuiWorkspace).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException("Canonical Decks CUI source is missing.");
        using var reader = new StreamReader(source);
        var parser = new CuiRichParser();
        var document = parser.Parse(reader.ReadToEnd(), name);
        if (parser.Diagnostics.Diagnostics.Any(d => d.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("Invalid Decks CUI: " +
                string.Join("; ", parser.Diagnostics.Diagnostics));
        return document;
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Status" => Status, "Storage" => _storage,
            "Due" => _due?.ToString() ?? "—", "Today" => _today?.ToString() ?? "—",
            "Total" => _sets.Sum(item => (long)item.CardCount).ToString(),
            "HasTrash" => _trash.Count > 0,
            "ShowTransfer" => _showTransfer,
            "CanLoadPackage" => LoadPackageDraft is not null,
            "CanSavePackage" => SavePackage is not null && CanTransfer,
            "TransferLabel" => _showTransfer ? "Close import and export" : "Import or export",
            "NewSetName" => NewSetName,
            "SetLabels" => SetLabels,
            "TrashLabels" => TrashLabels,
            "SelectedSetIndex" => SelectedSetIndex,
            "SelectedTrashIndex" => SelectedTrashIndex,
            "CanCreate" => CanCreate,
            "CanOpenSet" => CanOpenSet,
            "CanDuplicateSet" => CanDuplicateSet,
            "CanTrashSet" => CanTrashSet,
            "CanRestoreSet" => CanRestoreSet,
            "TransferText" => TransferText, "CanTransfer" => CanTransfer, "CanImport" => CanImport,
            "DelimiterModes" => DelimiterModes, "SelectedDelimiterIndex" => SelectedDelimiterIndex,
            "ColumnModes" => ColumnModes, "SelectedFrontColumnIndex" => SelectedFrontColumnIndex,
            "SelectedBackColumnIndex" => SelectedBackColumnIndex,
            "ImportHeaderLabel" => ImportHeaderLabel, "IncludeValidLabel" => IncludeValidLabel,
            "DelimitedTitle" => DelimitedTitle,
            _ => null
        };
        return value is not null;
    }

    public bool TrySetValue(string path, object? value)
    {
        if (_busy) return false;
        switch (path)
        {
            case "NewSetName" when value is string name:
                _newSetName = name;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
                return true;
            case "TransferText" when value is string text:
                TransferText = text;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
                return true;
            case "SelectedSetIndex" when value is int index && index >= 0 && index < _sets.Count:
                SelectedSetIndex = index;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
                return true;
            case "SelectedTrashIndex" when value is int trashIndex && trashIndex >= 0 && trashIndex < _trash.Count:
                SelectedTrashIndex = trashIndex;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
                return true;
            case "SelectedDelimiterIndex" when value is int delimiterIndex && delimiterIndex is >= 0 and <= 2:
                SelectedDelimiterIndex = delimiterIndex;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
                return true;
            case "SelectedFrontColumnIndex" when value is int frontIndex && frontIndex is >= 0 and <= 4:
                SelectedFrontColumnIndex = frontIndex;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
                return true;
            case "SelectedBackColumnIndex" when value is int backIndex && backIndex is >= 0 and <= 4:
                SelectedBackColumnIndex = backIndex;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
                return true;
            case "DelimitedTitle" when value is string title:
                DelimitedTitle = title;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
                return true;
            default:
                return false;
        }
    }

    public bool? IsActionAvailable(string action) => !_busy && action switch
    {
        "9to1.Decks.Refresh" or "9to1.Decks.Transfer" => true,
        "9to1.Decks.LoadPackage" => LoadPackageDraft is not null,
        "9to1.Decks.SavePackage" => SavePackage is not null && CanTransfer,
        "9to1.Decks.CreateSet" => CanCreate,
        "9to1.Decks.OpenSet" => CanOpenSet,
        "9to1.Decks.DuplicateSet" => CanDuplicateSet,
        "9to1.Decks.TrashSet" => CanTrashSet,
        "9to1.Decks.RestoreSet" => CanRestoreSet,
        "9to1.Decks.ExportJson" => CanTransfer,
        "9to1.Decks.ExportCsv" => CanTransfer,
        "9to1.Decks.ExportTsv" => CanTransfer,
        "9to1.Decks.ImportJson" => CanImport,
        "9to1.Decks.PreviewDelimitedImport" => CanImport,
        "9to1.Decks.ImportDelimited" => CanImport,
        "9to1.Decks.ToggleImportHeader" => true,
        "9to1.Decks.ToggleIncludeValid" => true,
        _ => false
    };

    public async ValueTask DispatchAsync(string command, object? parameter,
        CancellationToken cancellationToken = default)
    {
        if (parameter is not null || IsActionAvailable(command) != true)
            throw new InvalidOperationException("The requested Decks action is unavailable.");
        await _operations.WaitAsync(cancellationToken);
        try
        {
            _busy = true;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            try
            {
                switch (command)
                {
                    case "9to1.Decks.Transfer":
                        _showTransfer = !_showTransfer;
                        break;
                    case "9to1.Decks.LoadPackage":
                        if (await LoadPackageDraft!(cancellationToken) is { } draft)
                        {
                            TransferText = draft;
                            _delimiterIndex = 1;
                            _hasHeader = true;
                            _frontColumnIndex = 1;
                            _backColumnIndex = 2;
                            _includeValidRowsOnly = false;
                            _status = "Anki text preview · Check the front and back columns before importing. Media and review history are excluded.";
                        }
                        break;
                    case "9to1.Decks.SavePackage":
                        var export = await ExportTextAsync(cancellationToken);
                        _status = await SavePackage!(export, cancellationToken)
                            ? "Anki text package exported." : "Export cancelled.";
                        break;
                    case "9to1.Decks.Refresh":
                        await RefreshAsync(cancellationToken);
                        break;
                    case "9to1.Decks.CreateSet":
                    {
                        var created = await catalogue.CreateSetAsync(
                            _newSetName.Trim(), await currentOwnerScope(),
                            cancellationToken);
                        _newSetName = string.Empty;
                        await RefreshAsync(cancellationToken);
                        SelectedSetIndex = IndexOf(created.SetId);
                        _status = $"Created set “{created.Title}”.";
                        await OpenAsync(created.SetId, cancellationToken);
                        break;
                    }
                    case "9to1.Decks.OpenSet":
                        await OpenAsync(_sets[SelectedSetIndex].SetId, cancellationToken);
                        _status = $"Opening “{_sets[SelectedSetIndex].Title}”.";
                        break;
                    case "9to1.Decks.DuplicateSet":
                    {
                        var copy = await catalogue.DuplicateSetAsync(
                            _sets[SelectedSetIndex].SetId, null, cancellationToken);
                        await RefreshAsync(cancellationToken);
                        SelectedSetIndex = IndexOf(copy.SetId);
                        _status = $"Duplicated as “{copy.Title}” (independent cards, no review history).";
                        break;
                    }
                    case "9to1.Decks.TrashSet":
                    {
                        var title = _sets[SelectedSetIndex].Title;
                        if (!await catalogue.MoveSetToTrashAsync(_sets[SelectedSetIndex].SetId, cancellationToken))
                            throw new InvalidOperationException();
                        await RefreshAsync(cancellationToken);
                        _status = $"Moved “{title}” to trash. Restore keeps its identity.";
                        break;
                    }
                    case "9to1.Decks.ExportJson":
                        TransferText = await catalogue.ExportSetJsonAsync(_sets[SelectedSetIndex].SetId, cancellationToken);
                        _status = "Native JSON export ready in the transfer box (editable, lossless).";
                        break;
                    case "9to1.Decks.ExportCsv":
                        TransferText = ProjectText is null
                            ? await catalogue.ExportSetCsvAsync(_sets[SelectedSetIndex].SetId, cancellationToken)
                            : CardSetOperations.ExportDelimited(await ExportTextAsync(cancellationToken), ',');
                        _status = "CSV export ready in the transfer box (rich formatting is lost; see its header note).";
                        break;
                    case "9to1.Decks.ExportTsv":
                        TransferText = ProjectText is null
                            ? await catalogue.ExportSetTsvAsync(_sets[SelectedSetIndex].SetId, cancellationToken)
                            : CardSetOperations.ExportDelimited(await ExportTextAsync(cancellationToken), '\t');
                        _status = "TSV export ready in the transfer box (rich formatting is lost; see its header note).";
                        break;
                    case "9to1.Decks.ToggleImportHeader":
                        _hasHeader = !_hasHeader;
                        _status = $"Delimited import: {ImportHeaderLabel}.";
                        break;
                    case "9to1.Decks.ToggleIncludeValid":
                        _includeValidRowsOnly = !_includeValidRowsOnly;
                        _status = $"Delimited import: {IncludeValidLabel}.";
                        break;
                    case "9to1.Decks.PreviewDelimitedImport":
                    {
                        var preview = CardSetOperations.PreviewDelimitedImport(TransferText, Delimiter, ImportMapping);
                        _status = DescribePreview(preview);
                        break;
                    }
                    case "9to1.Decks.ImportDelimited":
                    {
                        var title = string.IsNullOrWhiteSpace(_delimitedTitle) ? "Imported set" : _delimitedTitle.Trim();
                        var (imported, preview) = await catalogue.ImportSetDelimitedAsync(
                            TransferText, Delimiter, ImportMapping, _includeValidRowsOnly,
                            title, await currentOwnerScope(),
                            cancellationToken);
                        await RefreshAsync(cancellationToken);
                        SelectedSetIndex = IndexOf(imported.SetId);
                        _status = $"Imported \u201c{imported.Title}\u201d with {preview.ValidCount} card(s)"
                            + (preview.InvalidCount > 0 ? $" ({preview.InvalidCount} invalid row(s) excluded by Include valid rows only)." : ".");
                        break;
                    }
                    case "9to1.Decks.ImportJson":
                    {
                        var incoming = CardSetOperations.ImportJson(TransferText) with { OwnerScope = await currentOwnerScope() };
                        var imported = await catalogue.ImportSetJsonAsync(CardSetOperations.ExportJson(incoming), cancellationToken);
                        await RefreshAsync(cancellationToken);
                        SelectedSetIndex = IndexOf(imported.SetId);
                        _status = $"Imported \u201c{imported.Title}\u201d as a new set.";
                        break;
                    }
                    case "9to1.Decks.RestoreSet":
                    {
                        var title = _trash[SelectedTrashIndex].Title;
                        if (!await catalogue.RestoreSetAsync(_trash[SelectedTrashIndex].SetId, cancellationToken))
                            throw new InvalidOperationException();
                        await RefreshAsync(cancellationToken);
                        _status = $"Restored “{title}”.";
                        break;
                    }
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                if (_storage == "Checking collection…") _storage = "Collection unavailable";
                _status = command == "9to1.Decks.LoadPackage"
                    ? "Choose a legacy Anki package with two plain-text fields per note and no media."
                    : error is NotSupportedException
                        ? "This set contains content that text export cannot preserve. Use native JSON."
                    : "The action could not be confirmed. Check your selection and refresh.";
            }
        }
        finally
        {
            _busy = false;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            _operations.Release();
        }
    }

    private static string DescribePreview(CardDelimitedImportPreview preview)
    {
        var lines = preview.Rows.Take(12).Select(row =>
            $"Row {row.RowNumber}: {(row.IsValid ? "valid" : "invalid")} — {row.Message}");
        return $"Import preview: {preview.ValidCount} valid row(s), {preview.InvalidCount} invalid row(s) " +
            $"(Front = column {preview.Mapping.FrontColumn + 1}, Back = column {preview.Mapping.BackColumn + 1}).\n"
            + string.Join("\n", lines)
            + (preview.Rows.Count > 12 ? $"\n\u2026 and {preview.Rows.Count - 12} more row(s)." : string.Empty);
    }

    private int IndexOf(Guid setId)
    {
        for (var index = 0; index < _sets.Count; index++)
            if (_sets[index].SetId == setId) return index;
        return -1;
    }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var selectedId = SelectedSetIndex >= 0 && SelectedSetIndex < _sets.Count ? _sets[SelectedSetIndex].SetId : Guid.Empty;
        _due = _today = null;
        _storage = "Checking collection…";
        var sets = await catalogue.ListAsync(cancellationToken);
        var trash = await catalogue.ListTrashAsync(cancellationToken);
        _sets = sets;
        _trash = trash;
        _storage = "Collection loaded";
        if (Schedule is not null)
        {
            long due = 0, today = 0;
            try
            {
                foreach (var item in sets)
                {
                    var current = await Schedule.ReadAsync(item.SetId, cancellationToken);
                    if (current.SetRevision != item.Revision) throw new InvalidOperationException();
                    due += current.Due.Count;
                    today += current.ReviewedToday;
                }
                _due = due;
                _today = today;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            { _storage = "Review counts unavailable"; }
        }
        SelectedSetIndex = IndexOf(selectedId);
        if (SelectedSetIndex < 0 && _sets.Count > 0) SelectedSetIndex = 0;
        SelectedTrashIndex = _trash.Count == 0 ? -1 : 0;
        _status = _sets.Count == 0 ? "No sets yet. Name a set and choose Create set." : $"{_sets.Count} set(s) in your collection.";
    }
}
