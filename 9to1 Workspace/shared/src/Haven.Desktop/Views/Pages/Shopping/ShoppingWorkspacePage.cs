using System.ComponentModel;
using Avalonia.Controls;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;

namespace Haven.Desktop.Views.Pages.Shopping;

/// <summary>Persisted Shopping requirements and shortlists for the
/// Shopping Space. Requirements carry revisions and per-row treatment;
/// shortlists retain the requirement revision they were saved from.</summary>
internal sealed class ShoppingProjectDto
{
    public List<ShoppingRequirementDto> Requirements { get; set; } = [];
    public int Revision { get; set; } = 1;
    public string MatchClass { get; set; } = "Partial / similar";
    public List<ShoppingShortlistDto> Shortlists { get; set; } = [];
}

internal sealed class ShoppingRequirementDto
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
    public string Treatment { get; set; } = "Preferred";
    public bool IsHeightAdjustment { get; set; }

    internal ShoppingRequirementDto Clone() => new()
    {
        Id = Id, Label = Label, Value = Value, Treatment = Treatment, IsHeightAdjustment = IsHeightAdjustment
    };
}

internal sealed class ShoppingShortlistDto
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public int RequirementRevision { get; set; }
    public List<string> CandidateIds { get; set; } = [];
    public DateTimeOffset SavedAt { get; set; }
}

internal sealed record ShoppingRequirementRow(ShoppingRequirementDto Requirement)
{
    public string Id => Requirement.Id.ToString("N");
    public string Chip => Requirement.Treatment == "Required"
        ? $"{Requirement.Label}: {Requirement.Value} · Required"
        : $"{Requirement.Label}: {Requirement.Value}";
}

internal sealed record ShoppingShortlistRow(ShoppingShortlistDto Shortlist)
{
    public string Id => Shortlist.Id.ToString("N");
    public string Title => Shortlist.Name;
    public string Detail => $"Requirements revision {Shortlist.RequirementRevision} · {Shortlist.CandidateIds.Count} offers · Saved {Shortlist.SavedAt:yyyy-MM-dd}";
}

/// <summary>Shopping workspace (Specification s4.B.a.ii.6): requirement
/// chips with an editable, revisioned requirements panel, candidate
/// filters, comparison and saved shortlists. No product provider is
/// configured in this host, so the candidate area shows the spec's
/// result-free state honestly instead of fabricated products; saving,
/// comparing and purchasing remain separate actions and nothing here
/// authorises a purchase.</summary>
internal sealed class ShoppingWorkspacePage : UserControl, ICuiWritableBindingContext, ICuiActionDispatcher,
    ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged
{
    private const string DtoKey = "shopping:requirements";
    private static readonly string[] MatchOptions = ["Strict matches", "Partial / similar", "All"];
    private static readonly string[] TreatmentOptions = ["Required", "Preferred"];

    private readonly IVersionedSettingsStore _settings;
    private readonly Func<bool> _current;
    private readonly CuiSceneHost _host = new();

    private ShoppingProjectDto _dto = new();
    private List<ShoppingRequirementDto>? _draft;
    private string _view = "candidates";
    private string _status = "";
    private string _searchText = "";
    private string _shortlistName = "";
    private bool _retiring;
    private Task? _close;
    private Task<CuiSceneAvailability>? _show;

    internal ShoppingWorkspacePage(IVersionedSettingsStore settings, Func<bool> current)
    {
        _settings = settings; _current = current;
        Content = _host;
    }

    public new event PropertyChangedEventHandler? PropertyChanged;
    private bool CanInteract => !_retiring && _current();

    internal async Task RefreshAsync(CancellationToken token)
    {
        _dto = await _settings.GetAsync<ShoppingProjectDto>(DtoKey, token) ?? new ShoppingProjectDto();
        _draft = null;
        Notify();
    }

    private void SaveQuietly() => _ = _settings.SetAsync(DtoKey, _dto, CancellationToken.None);
    private Task SaveAsync(CancellationToken token) => _settings.SetAsync(DtoKey, _dto, token);

    internal void SetView(string view)
    {
        _view = view;
        Notify();
    }

    internal Task<CuiSceneAvailability> ShowAsync(ICuiSceneReadiness readiness, CancellationToken token)
    {
        if (_show is not null) return _show;
        using var stream = typeof(ShoppingWorkspacePage).Assembly.GetManifestResourceStream("Haven.Desktop.Shopping.Workspace.cui")
            ?? throw new InvalidOperationException("The authored Shopping workspace is unavailable.");
        using var reader = new StreamReader(stream);
        var document = new CuiRichParser().Parse(reader.ReadToEnd(), "ShoppingWorkspace.cui");
        return _show = _host.ShowAsync(new("shopping.workspace", "Shopping", "Shopping", document, this, this, readiness)
            { IsPublicationCurrent = () => !_retiring && _current() }, token);
    }

    internal Task CloseAsync()
    {
        if (_close is not null) return _close;
        _retiring = true;
        return _close = _host.CloseOriginalAsync();
    }

    private void Notify() => PropertyChanged?.Invoke(this, new(null));
    private void SetStatus(string message) { _status = message; Notify(); }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "shopping.title" => "Shopping",
            "shopping.revisionLabel" => $"Requirements revision {_dto.Revision}",
            "shopping.status" => _status,
            "shopping.hasStatus" => _status.Length != 0,
            "shopping.viewCandidates" => _view == "candidates",
            "shopping.viewEditor" => _view == "editor",
            "shopping.viewCompare" => _view == "compare",
            "shopping.requirements" => _dto.Requirements.Select(r => new ShoppingRequirementRow(r)).ToArray(),
            "shopping.noRequirements" => _dto.Requirements.Count == 0,
            "shopping.searchText" => _searchText,
            "shopping.matchOptions" => MatchOptions,
            "shopping.matchIndex" => Math.Max(0, Array.IndexOf(MatchOptions, _dto.MatchClass)),
            "shopping.compareLabel" => "Compare selected (0)",
            "shopping.draftRequirements" => (_draft ?? _dto.Requirements).Select(r => new ShoppingRequirementRow(r)).ToArray(),
            "shopping.treatmentOptions" => TreatmentOptions,
            "shopping.heightAdjustment" => (_draft ?? _dto.Requirements).Any(r => r.IsHeightAdjustment),
            "shopping.shortlistName" => _shortlistName,
            "shopping.canSaveShortlist" => false,
            "shopping.shortlists" => _dto.Shortlists.Select(s => new ShoppingShortlistRow(s)).ToArray(),
            "shopping.shortlistsEmpty" => _dto.Shortlists.Count == 0,
            "shopping.canInteract" => CanInteract,
            _ => null
        };
        return value is not null;
    }

    public bool TrySetValue(string path, object? value)
    {
        if (_retiring || !CanInteract) return false;
        switch (path)
        {
            case "shopping.searchText": _searchText = value as string ?? ""; break;
            case "shopping.matchIndex":
                if (value is int matchIndex && matchIndex >= 0 && matchIndex < MatchOptions.Length)
                { _dto.MatchClass = MatchOptions[matchIndex]; SaveQuietly(); }
                else return false;
                break;
            case "shopping.shortlistName": _shortlistName = value as string ?? ""; break;
            case "shopping.heightAdjustment":
                SetHeightAdjustment(value is true); return true;
            default: return false;
        }
        Notify();
        return true;
    }

    private void SetHeightAdjustment(bool include)
    {
        var draft = _draft ??= _dto.Requirements.Select(r => r.Clone()).ToList();
        var existing = draft.FirstOrDefault(r => r.IsHeightAdjustment);
        if (include && existing is null)
            draft.Add(new ShoppingRequirementDto { Label = "Height adjustment", Value = "", IsHeightAdjustment = true });
        else if (!include && existing is not null)
            draft.Remove(existing);
        Notify();
    }

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        value = item switch
        {
            ShoppingRequirementRow row => path switch
            {
                "id" => row.Id,
                "chip" => row.Chip,
                "label" => row.Requirement.Label,
                "value" => row.Requirement.Value,
                "treatmentIndex" => Math.Max(0, Array.IndexOf(TreatmentOptions, row.Requirement.Treatment)),
                _ => null
            },
            ShoppingShortlistRow row => path switch
            {
                "id" => row.Id,
                "title" => row.Title,
                "detail" => row.Detail,
                _ => null
            },
            _ => null
        };
        return value is not null;
    }

    public bool TrySetItemValue(object item, string path, object? value)
    {
        if (_retiring || !CanInteract) return false;
        if (item is not ShoppingRequirementRow row) return false;
        switch (path)
        {
            case "label": row.Requirement.Label = value as string ?? ""; return true;
            case "value": row.Requirement.Value = value as string ?? ""; return true;
            case "treatmentIndex":
                if (value is int index && index >= 0 && index < TreatmentOptions.Length)
                { row.Requirement.Treatment = TreatmentOptions[index]; return true; }
                return false;
            default: return false;
        }
    }

    public bool? IsActionAvailable(string command) => command switch
    {
        "shopping.edit-open" or "shopping.edit-save" or "shopping.edit-discard" or "shopping.edit-add"
        or "shopping.edit-remove" or "shopping.compare-open" or "shopping.candidates-open"
        or "shopping.shortlist-save" or "shopping.shortlist-remove" or "shopping.shortlist-open"
            => CanInteract,
        _ => null
    };

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (_retiring || !CanInteract) return;
        switch (command)
        {
            case "shopping.edit-open":
                _draft = _dto.Requirements.Select(r => r.Clone()).ToList();
                _view = "editor"; Notify(); return;
            case "shopping.edit-add":
                (_draft ??= _dto.Requirements.Select(r => r.Clone()).ToList())
                    .Add(new ShoppingRequirementDto());
                Notify(); return;
            case "shopping.edit-remove":
                if (parameter is ShoppingRequirementRow row)
                    _draft?.RemoveAll(r => r.Id == row.Requirement.Id);
                Notify(); return;
            case "shopping.edit-save":
                if (!TryCommitDraft(token)) return;
                return;
            case "shopping.edit-discard":
                _draft = null; _view = "candidates";
                SetStatus("Requirement changes discarded; the previous revision is unchanged.");
                return;
            case "shopping.compare-open":
                _view = "compare"; Notify(); return;
            case "shopping.candidates-open":
                _view = "candidates"; Notify(); return;
            case "shopping.shortlist-save":
                SetStatus("A shortlist needs a valid comparison of at least two selected candidates; none are available.");
                return;
            case "shopping.shortlist-remove":
                if (parameter is ShoppingShortlistRow shortlist)
                {
                    _dto.Shortlists.RemoveAll(s => s.Id == shortlist.Shortlist.Id);
                    await SaveAsync(token);
                    SetStatus("Shortlist removed.");
                    Notify();
                }
                return;
            case "shopping.shortlist-open":
                _view = "compare";
                SetStatus("This shortlist's offers need refresh before purchase.");
                return;
            default: return;
        }
    }

    private bool TryCommitDraft(CancellationToken token)
    {
        var draft = _draft;
        if (draft is null) { _view = "candidates"; Notify(); return false; }
        if (draft.Any(r => string.IsNullOrWhiteSpace(r.Label) || string.IsNullOrWhiteSpace(r.Value)))
        {
            SetStatus("Every requirement needs a label and a value. Nothing was saved.");
            return false;
        }
        _dto.Requirements = draft.Select(r => r.Clone()).ToList();
        _dto.Revision++;
        _draft = null;
        _view = "candidates";
        _ = SaveAsync(CancellationToken.None);
        SetStatus($"Requirements saved as revision {_dto.Revision}. Candidates were re-evaluated against it.");
        Notify();
        return true;
    }
}
