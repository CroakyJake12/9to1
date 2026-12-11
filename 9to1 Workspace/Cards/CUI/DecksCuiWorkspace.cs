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
            "Status" => Status,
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
            default:
                return false;
        }
    }

    public bool? IsActionAvailable(string action) => !_busy && action switch
    {
        "9to1.Decks.Refresh" => true,
        "9to1.Decks.CreateSet" => CanCreate,
        "9to1.Decks.OpenSet" => CanOpenSet,
        "9to1.Decks.DuplicateSet" => CanDuplicateSet,
        "9to1.Decks.TrashSet" => CanTrashSet,
        "9to1.Decks.RestoreSet" => CanRestoreSet,
        "9to1.Decks.ExportJson" => CanTransfer,
        "9to1.Decks.ExportCsv" => CanTransfer,
        "9to1.Decks.ImportJson" => CanImport,
        _ => false
    };

    public async ValueTask DispatchAsync(string command, object? parameter,
        CancellationToken cancellationToken = default)
    {
        if (parameter is not null || IsActionAvailable(command) != true)
            throw new InvalidOperationException("The requested Decks action is unavailable.");
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _busy = true;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            try
            {
                switch (command)
                {
                    case "9to1.Decks.Refresh":
                        await RefreshAsync(cancellationToken).ConfigureAwait(false);
                        break;
                    case "9to1.Decks.CreateSet":
                    {
                        var created = await catalogue.CreateSetAsync(
                            _newSetName.Trim(), await currentOwnerScope().ConfigureAwait(false),
                            cancellationToken).ConfigureAwait(false);
                        _newSetName = string.Empty;
                        await RefreshAsync(cancellationToken).ConfigureAwait(false);
                        SelectedSetIndex = IndexOf(created.SetId);
                        _status = $"Created set “{created.Title}”.";
                        SetOpenRequested?.Invoke(created.SetId);
                        break;
                    }
                    case "9to1.Decks.OpenSet":
                        SetOpenRequested?.Invoke(_sets[SelectedSetIndex].SetId);
                        _status = $"Opening “{_sets[SelectedSetIndex].Title}”.";
                        break;
                    case "9to1.Decks.DuplicateSet":
                    {
                        var copy = await catalogue.DuplicateSetAsync(
                            _sets[SelectedSetIndex].SetId, null, cancellationToken).ConfigureAwait(false);
                        await RefreshAsync(cancellationToken).ConfigureAwait(false);
                        SelectedSetIndex = IndexOf(copy.SetId);
                        _status = $"Duplicated as “{copy.Title}” (independent cards, no review history).";
                        break;
                    }
                    case "9to1.Decks.TrashSet":
                    {
                        var title = _sets[SelectedSetIndex].Title;
                        await catalogue.MoveSetToTrashAsync(_sets[SelectedSetIndex].SetId, cancellationToken)
                            .ConfigureAwait(false);
                        await RefreshAsync(cancellationToken).ConfigureAwait(false);
                        _status = $"Moved “{title}” to trash. Restore keeps its identity.";
                        break;
                    }
                    case "9to1.Decks.ExportJson":
                        TransferText = await catalogue.ExportSetJsonAsync(_sets[SelectedSetIndex].SetId, cancellationToken).ConfigureAwait(false);
                        _status = "Native JSON export ready in the transfer box (editable, lossless).";
                        break;
                    case "9to1.Decks.ExportCsv":
                        TransferText = await catalogue.ExportSetCsvAsync(_sets[SelectedSetIndex].SetId, cancellationToken).ConfigureAwait(false);
                        _status = "CSV export ready in the transfer box (rich formatting is lost; see its header note).";
                        break;
                    case "9to1.Decks.ImportJson":
                    {
                        var imported = await catalogue.ImportSetJsonAsync(TransferText, cancellationToken).ConfigureAwait(false);
                        await RefreshAsync(cancellationToken).ConfigureAwait(false);
                        SelectedSetIndex = IndexOf(imported.SetId);
                        _status = $"Imported \u201c{imported.Title}\u201d as a new set.";
                        break;
                    }
                    case "9to1.Decks.RestoreSet":
                    {
                        var title = _trash[SelectedTrashIndex].Title;
                        await catalogue.RestoreSetAsync(_trash[SelectedTrashIndex].SetId, cancellationToken)
                            .ConfigureAwait(false);
                        await RefreshAsync(cancellationToken).ConfigureAwait(false);
                        _status = $"Restored “{title}”.";
                        break;
                    }
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                _status = "Decks action could not complete: " + error.Message;
            }
        }
        finally
        {
            _busy = false;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            _operations.Release();
        }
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
        _sets = await catalogue.ListAsync(cancellationToken).ConfigureAwait(false);
        _trash = await catalogue.ListTrashAsync(cancellationToken).ConfigureAwait(false);
        SelectedSetIndex = selectedId != Guid.Empty ? IndexOf(selectedId) : (_sets.Count > 0 ? 0 : -1);
        if (SelectedTrashIndex >= _trash.Count) SelectedTrashIndex = -1;
        _status = _sets.Count == 0 ? "No sets yet. Name a set and choose Create set." : $"{_sets.Count} set(s) in your collection.";
    }
}
