using System.Globalization;
using System.Text.Json;
using CakeOS.Cui;
using Haven.Core;
using HavenOS.Home.Core;
using NineToOne.Dulche.Den;

namespace HavenOS.Home;

/// <summary>Explicit read-only CUI values for the route editor; no runtime reflection or routing decisions.</summary>
public sealed class HomeModelPickerCuiProjection : ICuiBindingContext
{
    private readonly HomeModelPickerEditorState _state;
    private readonly string _scope;
    private readonly string _category;
    private readonly IReadOnlyList<string>? _advertisedReasoningIds;
    private readonly string? _effectiveProviderId;
    private readonly string? _effectiveModelId;
    private readonly string? _effectiveArtifactRevision;
    private readonly string? _effectiveSelectedReasoningId;
    private readonly string? _pendingApprovalRequestId;
    private readonly IReadOnlyList<HomeModelPickerCatalogueEntry> _catalogue;
    private readonly string _catalogueStatus;

    public HomeModelPickerCuiProjection(
        HomeModelPickerEditorState state,
        string scope,
        string category,
        IReadOnlyList<string>? advertisedReasoningIds = null,
        string? effectiveProviderId = null,
        string? effectiveModelId = null,
        string? effectiveArtifactRevision = null,
        string? effectiveSelectedReasoningId = null,
        string? pendingApprovalRequestId = null,
        IReadOnlyList<HomeModelPickerCatalogueEntry>? catalogue = null,
        string? catalogueStatus = null,
        HomeModelFamilyReleaseContext? familyRelease = null,
        IReadOnlySet<string>? expandedFamilies = null,
        bool? catalogueObserved = null,
        bool catalogueReadFailed = false)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _scope = scope;
        _category = category;
        _advertisedReasoningIds = advertisedReasoningIds;
        _effectiveProviderId = effectiveProviderId;
        _effectiveModelId = effectiveModelId;
        _effectiveArtifactRevision = effectiveArtifactRevision;
        _effectiveSelectedReasoningId = effectiveSelectedReasoningId;
        _pendingApprovalRequestId = pendingApprovalRequestId;
        _catalogue = catalogue ?? [];
        _catalogueStatus = catalogueStatus ?? "Refresh the model list to add a model to your route.";
        Routes = Array.AsReadOnly((state.Snapshot?.Routes ?? [])
            .Select(route => new HomeModelPickerRouteRow(
                route.RouteId == state.SelectedRouteId && state.DraftRoute is { } draft ? draft : route,
                _advertisedReasoningIds, _effectiveProviderId, _effectiveModelId, _effectiveArtifactRevision,
                _effectiveSelectedReasoningId, _catalogue))
            .ToArray());

        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        Trace = Array.AsReadOnly((state.Preview?.Trace ?? []).Select(text =>
        {
            var occurrence = occurrences.GetValueOrDefault(text);
            occurrences[text] = occurrence + 1;
            return new HomeModelPickerTraceRow(text, occurrence);
        }).ToArray());
        Catalogue = Array.AsReadOnly(_catalogue.Select(entry => new HomeModelPickerCatalogueRow(entry)).ToArray());
        var planned = (familyRelease ?? new()).Phase == ModelFamilyCataloguePhase.PlannedLocalRelease;
        var fallback = planned ? _catalogue.Where(HomeModelPickerFamilyRow.IsExactFallback).ToArray() : [];
        Families = fallback.Length > 0 ? Array.AsReadOnly(new[] { new HomeModelPickerFamilyRow(fallback,
            expandedFamilies?.Contains(HomeModelPickerFamilyRow.PlannedQwen4Key) == true,
            catalogueObserved ?? catalogue is not null, catalogueReadFailed) }) : [];
        UngroupedCatalogue = Array.AsReadOnly(_catalogue.Where(entry => !planned || !HomeModelPickerFamilyRow.IsExactFallback(entry))
            .Select(entry => new HomeModelPickerCatalogueRow(entry)).ToArray());
    }

    public IReadOnlyList<HomeModelPickerRouteRow> Routes { get; }
    public IReadOnlyList<HomeModelPickerTraceRow> Trace { get; }
    public IReadOnlyList<HomeModelPickerCatalogueRow> Catalogue { get; }
    public IReadOnlyList<HomeModelPickerCatalogueRow> UngroupedCatalogue { get; }
    public IReadOnlyList<HomeModelPickerFamilyRow> Families { get; }

    public bool HasSnapshot => _state.Snapshot is not null;

    /// <summary>Canonical boolean for the authored picker's <c>&lt;If&gt;</c> condition. The canonical CUI
    /// runtime requires a strict <c>bool</c> for condition tests; a nullable/string request ID would throw
    /// CUIR011 at load time, so the panel binds this boolean, never the request-ID string.</summary>
    public bool HasPendingApproval => !string.IsNullOrWhiteSpace(_pendingApprovalRequestId);

    public bool TryGetValue(string path, out object? value)
    {
        switch (path)
        {
            case "State.SelectedRouteId": value = _state.SelectedRouteId; return true;
            case "Scope": value = _scope; return true;
            case "Category": value = _category; return true;
            case "StatusMessage": value = _state.StatusMessage; return true;
            case "Snapshot.Routes": value = Routes; return true;
            case "HasSnapshot": value = HasSnapshot; return true;
            case "State.HasSnapshot": value = HasSnapshot; return true;
            case "HasRoutes": value = HasSnapshot && Routes.Count != 0; return true;
            case "HasPreview": value = _state.Preview is not null; return true;
            case "HasTrace": value = Trace.Count != 0; return true;
            case "Catalogue": value = Catalogue; return true;
            case "HasCatalogue": value = Catalogue.Count != 0; return true;
            case "UngroupedCatalogue": value = UngroupedCatalogue; return true;
            case "HasUngroupedCatalogue": value = UngroupedCatalogue.Count != 0; return true;
            case "Families": value = Families; return true;
            case "CatalogueStatus": value = _catalogueStatus; return true;
            case "Preview.ResolutionState": value = _state.Preview?.ResolutionState ?? string.Empty; return true;
            case "Preview.Trace": value = Trace; return true;
            case "RefreshSelection": value = new HomeModelPickerScopeSelection(_scope, _category); return true;
            case "HasPendingApproval": value = HasPendingApproval; return true;
            case "PendingApprovalRequestId": value = _pendingApprovalRequestId; return true;
            case "CurrentRouteSelection": value = string.IsNullOrWhiteSpace(_state.SelectedRouteId)
                ? null : new HomeModelPickerRouteSelection(_state.SelectedRouteId); return _state.SelectedRouteId is not null;
            default: value = null; return false;
        }
    }
}

/// <summary>Canonical typed CUI action parameters for the model picker. These are the only
/// objects routed through named &lt;Action parameter=...&gt; declarations; no ad-hoc metadata
/// attributes are transported.</summary>
/// <summary>Canonical label projection for an advertised reasoning-level ID list. The label derives
/// only from the level's ordinal and the model's advertised level count via
/// <see cref="ReasoningScale.TierPercentages"/> (3=35/70/100, 4=25/50/75/100, 5=20/40/60/80/100).
/// Unknown counts and out-of-range ordinals stay a truthful unknown (null), never a fake 100 or an
/// invented on/off or enum mapping.</summary>
public static class HomeModelPickerReasoningLabels
{
    public static string? LabelForLevel(IReadOnlyList<string> advertisedIds, string? levelId) =>
        TryTierPercentage(advertisedIds, levelId, out var percentage) ? $"{percentage}%" : null;

    /// <summary>Resolves the ordered tier percentage for an exact advertised level ID. A missing,
    /// blank or non-advertised ID stays a truthful unknown (false) rather than a guessed tier.</summary>
    public static bool TryTierPercentage(IReadOnlyList<string>? advertisedIds, string? levelId, out int percentage)
    {
        percentage = 0;
        if (advertisedIds is null || string.IsNullOrWhiteSpace(levelId)) return false;
        var ordinal = -1;
        for (var i = 0; i < advertisedIds.Count; i++)
        {
            if (StringComparer.Ordinal.Equals(advertisedIds[i], levelId)) { ordinal = i; break; }
        }
        return ordinal >= 0
            && ReasoningScale.TryTierPercentage(advertisedIds.Count, ordinal, out percentage);
    }
}

public sealed record HomeModelPickerScopeSelection(string Scope, string Category);
public sealed record HomeModelPickerRouteSelection(string RouteId);
public sealed record HomeModelPickerCandidateSelection(string ProviderId, string ModelId, string? ArtifactRevision);
public sealed record HomeModelPickerCandidateToggleSelection(string ProviderId, string ModelId, string? ArtifactRevision, bool Enabled);
public sealed record HomeModelPickerReasoningLevelSelection(string ProviderId, string ModelId, string? ArtifactRevision, string? ReasoningLevelId);
public sealed record HomeModelPickerCatalogueSelection(string ProviderId, string ModelId, string? ArtifactRevision, string? CompactRole = null);
public sealed record HomeModelPickerFamilySelection(string FamilyKey);

/// <summary>Non-executable presentation grouping. Deliberately exposes no model Selection.</summary>
public sealed class HomeModelPickerFamilyRow : ICuiBindingContext
{
    public const string PlannedQwen4Key = "planned:qwen4-local";
    public string Identity => PlannedQwen4Key;
    public bool Expanded { get; }
    private readonly bool _catalogueObserved;
    private readonly bool _catalogueReadFailed;
    public IReadOnlyList<HomeModelPickerCatalogueRow> Children { get; }
    internal HomeModelPickerFamilyRow(IReadOnlyList<HomeModelPickerCatalogueEntry> entries, bool expanded, bool catalogueObserved, bool catalogueReadFailed)
    { Expanded = expanded; _catalogueObserved = catalogueObserved; _catalogueReadFailed = catalogueReadFailed; Children = Array.AsReadOnly(entries.Select(entry => new HomeModelPickerCatalogueRow(entry)).ToArray()); }

    internal static bool IsExactFallback(HomeModelPickerCatalogueEntry entry) =>
        entry.IsLocal == true && entry.Presentation is { FamilyLabel: ModelFamilyCatalogueLabel.TemporaryDevelopmentFallbackForPlannedQwen4 } facts &&
        !string.IsNullOrWhiteSpace(facts.BindingRevision) &&
        string.Equals(facts.ExternalModelId, "Qwen/Qwen3.8-Flash-Next", StringComparison.OrdinalIgnoreCase);

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Identity" => Identity, "Title" => "Qwen4 — planned", "Expanded" => Expanded,
            "Description" => "Qwen4 is planned for local use. Qwen3.8-Flash-Next is the development fallback.",
            "ToggleLabel" => Expanded ? "Collapse Qwen4 planned family" : "Expand Qwen4 planned family",
            "ToggleSelection" => new HomeModelPickerFamilySelection(Identity), "Children" => Children,
            "FallbackStatus" => !_catalogueObserved
                ? _catalogueReadFailed ? "Could not check the Qwen3.8 fallback. Try refreshing." : "Refresh to check for a Qwen3.8 fallback."
                : Children.Count == 0 ? "No Qwen3.8 fallback is registered yet."
                : "Qwen3.8 development fallback",
            _ => null
        };
        return value is not null;
    }
}

public sealed class HomeModelPickerCatalogueRow : ICuiBindingContext
{
    private readonly HomeModelPickerCatalogueEntry _entry;

    private readonly string? _compactRole;
    private readonly bool _selected;
    private readonly bool _available;
    private readonly bool _canChoose;

    internal HomeModelPickerCatalogueRow(HomeModelPickerCatalogueEntry entry, string? compactRole = null, bool selected = false, bool available = true, bool canChoose = true)
    {
        _entry = entry;
        _compactRole = compactRole;
        _selected = selected;
        _available = available;
        _canChoose = available && canChoose;
        Identity = JsonSerializer.Serialize(new[] { entry.ProviderId, entry.ModelId, entry.ArtifactRevision });
        Locality = entry.IsLocal switch { true => "Local", false => "Remote", null => "Locality unknown" };
        Capabilities = entry.Capabilities is { Count: > 0 }
            ? HomeModelLabels.Capabilities(entry.Capabilities)
            : "Capabilities unknown";
    }

    public string Identity { get; }
    public string Locality { get; }
    public string Capabilities { get; }
    private string DisplayName => HomeModelLabels.Name(_entry.DisplayName, _entry.ModelId);
    private string Source => _entry.IsLocal == true ? "This device" : HomeModelLabels.Provider(_entry.ProviderName);

    private string CatalogueFacts()
    {
        var pieces = new List<string> { Source };
        if (_entry.ContextWindow is > 0)
            pieces.Add($"{_entry.ContextWindow:N0} tokens" + (_entry.ContextEstimated ? " (estimated)" : ""));
        if ((_entry.Presentation?.KnownStorageBytes ?? _entry.ReportedMetadata?.ReportedSizeBytes) is > 0 and var bytes)
            pieces.Add(SizeLabel(bytes));
        if (_entry.Presentation?.KnownHardwareMemoryBytes is > 0 and var ram)
            pieces.Add(SizeLabel(ram) + " required");
        var format = _entry.Presentation?.Quantisation ?? _entry.ReportedMetadata?.ReportedQuantisation;
        if (!string.IsNullOrWhiteSpace(format) && !string.Equals(format, "unknown", StringComparison.OrdinalIgnoreCase))
            pieces.Add(format);
        return string.Join(" · ", pieces);
    }

    public bool TryGetValue(string path, out object? value)
    {
        switch (path)
        {
            case "Identity": value = Identity; return true;
            case "ProviderId": value = _entry.ProviderId; return true;
            case "ModelId": value = _entry.ModelId; return true;
            case "DisplayName": value = DisplayName; return true;
            case "CatalogueFacts": value = CatalogueFacts(); return true;
            case "HasCapabilities": value = _entry.Capabilities is { Count: > 0 }; return true;
            case "DiagnosticIdentity": value = _entry.ProviderId + " · " + _entry.ModelId; return true;
            case "ProviderName": value = _entry.ProviderName; return true;
            case "CompactSource": value = Source; return true;
            case "CompactChooseLabel": value = "Use model"; return true;
            case "CanChoose": value = _canChoose; return true;
            case "CompactAccent": value = _selected ? "Secondary" : "None"; return true;
            case "IsSelected": value = _selected; return true;
            case "CompactDetails":
                value = !_available ? "Saved selection · unavailable in the current catalogue" :
                    Source +
                    (_entry.ContextWindow is > 0
                        ? _entry.ContextEstimated ? $" · {_entry.ContextWindow:N0} estimated context" : $" · {_entry.ContextWindow:N0} context"
                        : ""); return true;
            case "CompactChooseName": value = $"Use {DisplayName} from {Source}"; return true;
            case "Locality": value = Locality; return true;
            case "Capabilities": value = Capabilities; return true;
            case "FamilyLabel": value = _entry.Presentation?.FamilyLabel switch
            {
                ModelFamilyCatalogueLabel.TemporaryDevelopmentFallbackForPlannedQwen4 => "Qwen3.8-Flash-Next · Development fallback",
                ModelFamilyCatalogueLabel.Legacy => "Qwen3.8 Legacy",
                _ => ""
            }; return true;
            case "PublisherIdentity": value = _entry.Presentation?.ExternalModelId ?? "Publisher identity not supplied"; return true;
            case "RuntimeState": value = string.IsNullOrWhiteSpace(_entry.LifecycleState) ? "Availability unknown" : "Status: " + _entry.LifecycleState; return true;
            case "ResourceSummary":
                var metadata = _entry.Presentation;
                var sizeLabel = metadata?.KnownStorageBytes is > 0
                    ? "Model file: " + SizeLabel(metadata?.KnownStorageBytes)
                    : _entry.ReportedMetadata is { } reported
                        ? "Reported model file: " + SizeLabel(reported.ReportedSizeBytes)
                        : "Model file: unknown";
                value = (metadata is { ResourceClass: not ModelResourceClass.Unknown } ? metadata.ResourceClass + " · " : "")
                    + sizeLabel + $" · Required memory: {SizeLabel(metadata?.KnownHardwareMemoryBytes)}";
                return true;
            case "HardwareFit":
                value = _entry.Presentation?.KnownHardwareMemoryBytes is > 0
                    ? "Required memory " + SizeLabel(_entry.Presentation.KnownHardwareMemoryBytes)
                    : "Required memory not reported";
                return true;
            case "Quantisation":
                value = _entry.Presentation?.Quantisation is { } declaredQuant && !string.IsNullOrWhiteSpace(declaredQuant) ? declaredQuant
                    : _entry.ReportedMetadata?.ReportedQuantisation is { } quant ? "Reported quantization: " + quant
                    : "Quantization unknown";
                return true;
            case "Selection": value = new HomeModelPickerCatalogueSelection(_entry.ProviderId, _entry.ModelId, _entry.ArtifactRevision, _compactRole); return true;
            default: value = null; return false;
        }
    }
    private static string SizeLabel(long? bytes)
    {
        if (bytes is not > 0) return "unknown";
        var gib = bytes.Value / (1024m * 1024 * 1024);
        return gib < 0.01m ? "<0.01 GiB" : gib.ToString("0.##", CultureInfo.InvariantCulture) + " GiB";
    }
}

public sealed class HomeModelPickerRouteRow : ICuiBindingContext
{
    private readonly HomeModelRouteContract _route;

    internal HomeModelPickerRouteRow(
        HomeModelRouteContract route,
        IReadOnlyList<string>? advertisedReasoningIds = null,
        string? effectiveProviderId = null,
        string? effectiveModelId = null,
        string? effectiveArtifactRevision = null,
        string? effectiveSelectedReasoningId = null,
        IReadOnlyList<HomeModelPickerCatalogueEntry>? catalogue = null)
    {
        _route = route;
        Candidates = Array.AsReadOnly(route.Candidates.OrderBy(candidate => candidate.Order)
            .Select((candidate, index) => new HomeModelPickerCandidateRow(candidate,
                advertisedReasoningIds, effectiveProviderId, effectiveModelId, effectiveArtifactRevision,
                effectiveSelectedReasoningId, catalogue?.FirstOrDefault(entry =>
                    entry.ProviderId == candidate.ProviderId && entry.ModelId == candidate.ModelId &&
                    entry.ArtifactRevision == candidate.ArtifactRevision), index + 1)).ToArray());
    }

    public IReadOnlyList<HomeModelPickerCandidateRow> Candidates { get; }

    public bool TryGetValue(string path, out object? value)
    {
        switch (path)
        {
            case "RouteId": value = _route.RouteId; return true;
            case "Title": value = _route.Category.ToLowerInvariant() switch
            {
                "chat" => "Chat and tasks", "voice" => "Voice", "image" => "Images",
                "video" => "Video", "audio" => "Audio", "vision" => "Vision", _ => "Model route"
            }; return true;
            case "Scope": value = _route.Scope; return true;
            case "Category": value = _route.Category; return true;
            case "Candidates": value = Candidates; return true;
            case "HasCandidates": value = Candidates.Count != 0; return true;
            case "Selection": value = new HomeModelPickerRouteSelection(_route.RouteId); return true;
            default: value = null; return false;
        }
    }
}

public sealed class HomeModelPickerCandidateRow : ICuiBindingContext
{
    private readonly HomeModelRouteCandidate _candidate;
    private readonly IReadOnlyList<string>? _advertisedReasoningIds;
    private readonly bool _isEffective;
    private readonly HomeModelPickerCatalogueEntry? _entry;
    private readonly int _position;

    internal HomeModelPickerCandidateRow(
        HomeModelRouteCandidate candidate,
        IReadOnlyList<string>? advertisedReasoningIds = null,
        string? effectiveProviderId = null,
        string? effectiveModelId = null,
        string? effectiveArtifactRevision = null,
        string? effectiveSelectedReasoningId = null, HomeModelPickerCatalogueEntry? entry = null, int position = 1)
    {
        _candidate = candidate;
        _entry = entry;
        _position = position;
        _advertisedReasoningIds = advertisedReasoningIds;
        // View identity excludes mutable order/enabled state and keeps provider/revision boundaries unambiguous.
        Identity = JsonSerializer.Serialize(new[] { candidate.ProviderId, candidate.ModelId, candidate.ArtifactRevision });
        _isEffective = !string.IsNullOrWhiteSpace(effectiveProviderId) && !string.IsNullOrWhiteSpace(effectiveModelId)
            && StringComparer.OrdinalIgnoreCase.Equals(candidate.ProviderId, effectiveProviderId)
            && StringComparer.OrdinalIgnoreCase.Equals(candidate.ModelId, effectiveModelId)
            && (effectiveArtifactRevision is null
                || string.Equals(candidate.ArtifactRevision, effectiveArtifactRevision, StringComparison.Ordinal));

        // The selected tier is the effective candidate's LIVE selected reasoning id from the shared
        // source (verbatim), not the raw persisted field — the live label and the selection state must
        // agree with what the picker shows as the current effective choice. Non-effective candidates
        // never expose advertised choices.
        var selectedReasoningId = _isEffective ? effectiveSelectedReasoningId : null;
        if (HasAdvertisedReasoningLevels)
        {
            ReasoningLevelChoices = Array.AsReadOnly(_advertisedReasoningIds!.Select(id => new HomeModelPickerReasoningChoice(
                candidate, id, HomeModelPickerReasoningLabels.LabelForLevel(_advertisedReasoningIds!, id)
                    ?? id, string.Equals(id, selectedReasoningId, StringComparison.Ordinal))).ToArray());
            SelectedReasoningLabel = HomeModelPickerReasoningLabels.LabelForLevel(
                _advertisedReasoningIds!, selectedReasoningId);
        }
        else
        {
            ReasoningLevelChoices = Array.Empty<HomeModelPickerReasoningChoice>();
            SelectedReasoningLabel = null;
        }
    }

    public string Identity { get; }
    public bool HasAdvertisedReasoningLevels => _advertisedReasoningIds is { Count: > 0 } && _isEffective;
    public IReadOnlyList<HomeModelPickerReasoningChoice> ReasoningLevelChoices { get; }
    public string? SelectedReasoningLabel { get; }

    public bool TryGetValue(string path, out object? value)
    {
        switch (path)
        {
            case "Identity": value = Identity; return true;
            case "ProviderId": value = _candidate.ProviderId; return true;
            case "Name": value = _entry is { } entry ? HomeModelLabels.Name(entry.DisplayName, entry.ModelId)
                : _candidate.ProviderId == "dulche-local" ? "Saved local model" : HomeModelLabels.Name(null, _candidate.ModelId); return true;
            case "Position": value = _position; return true;
            case "ProviderName": value = _entry?.IsLocal == true || _candidate.ProviderId == "dulche-local"
                ? "This device" : HomeModelLabels.Provider(_entry?.ProviderName ?? "Provider unavailable"); return true;
            case "Availability": value = _candidate.Enabled ? "Enabled" : "Disabled"; return true;
            case "ModelId": value = _candidate.ModelId; return true;
            case "ArtifactRevision": value = _candidate.ArtifactRevision; return true;
            case "Enabled": value = _candidate.Enabled; return true;
            case "Order": value = _candidate.Order; return true;
            case "ReasoningLevelId": value = _candidate.ReasoningLevelId; return true;
            case "HasReasoningLevel": value = !string.IsNullOrWhiteSpace(_candidate.ReasoningLevelId); return true;
            case "HasAdvertisedReasoningLevels": value = HasAdvertisedReasoningLevels; return true;
            case "ReasoningLevelChoices": value = ReasoningLevelChoices; return true;
            case "SelectedReasoningLabel": value = SelectedReasoningLabel; return true;
            case "Selection": value = new HomeModelPickerCandidateSelection(_candidate.ProviderId, _candidate.ModelId, _candidate.ArtifactRevision); return true;
            case "EnableSelection": value = new HomeModelPickerCandidateToggleSelection(_candidate.ProviderId, _candidate.ModelId, _candidate.ArtifactRevision, true); return true;
            case "DisableSelection": value = new HomeModelPickerCandidateToggleSelection(_candidate.ProviderId, _candidate.ModelId, _candidate.ArtifactRevision, false); return true;
            case "SetReasoningLevelSelection": value = new HomeModelPickerReasoningLevelSelection(_candidate.ProviderId, _candidate.ModelId, _candidate.ArtifactRevision, _candidate.ReasoningLevelId); return true;
            case "ClearReasoningLevelSelection": value = new HomeModelPickerReasoningLevelSelection(_candidate.ProviderId, _candidate.ModelId, _candidate.ArtifactRevision, null); return true;
            default: value = null; return false;
        }
    }
}

/// <summary>One real advertised reasoning-level choice for the effective route candidate, carrying the
/// exact advertised LevelID and its canonical tier label plus a typed selection action.</summary>
public sealed class HomeModelPickerReasoningChoice : ICuiBindingContext
{
    private readonly HomeModelPickerReasoningLevelSelection _selection;

    internal HomeModelPickerReasoningChoice(HomeModelRouteCandidate candidate, string id, string label, bool isSelected)
    {
        Identity = JsonSerializer.Serialize(new[] { candidate.ProviderId, candidate.ModelId, id });
        Id = id;
        Label = label;
        IsSelected = isSelected;
        _selection = new HomeModelPickerReasoningLevelSelection(candidate.ProviderId, candidate.ModelId, candidate.ArtifactRevision, id);
    }

    public string Identity { get; }
    public string Id { get; }
    public string Label { get; }
    public bool IsSelected { get; }

    public bool TryGetValue(string path, out object? value)
    {
        switch (path)
        {
            case "Identity": value = Identity; return true;
            case "Id": value = Id; return true;
            case "Label": value = Label; return true;
            case "IsSelected": value = IsSelected; return true;
            case "AccentRole": value = IsSelected ? "Secondary" : "None"; return true;
            case "Selection": value = _selection; return true;
            default: value = null; return false;
        }
    }
}

public sealed class HomeModelPickerTraceRow : ICuiBindingContext
{
    internal HomeModelPickerTraceRow(string text, int occurrence)
    {
        Text = text;
        Identity = JsonSerializer.Serialize(new[] { text, occurrence.ToString(CultureInfo.InvariantCulture) });
    }

    public string Text { get; }
    public string Identity { get; }

    public bool TryGetValue(string path, out object? value)
    {
        switch (path)
        {
            case "Identity": value = Identity; return true;
            case "Text": value = Text; return true;
            default: value = null; return false;
        }
    }
}
