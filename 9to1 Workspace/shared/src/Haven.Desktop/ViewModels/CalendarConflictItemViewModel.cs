using System.Text.Json;
using Haven.Core;

namespace Haven.Desktop.ViewModels;

/// <summary>
/// Represents calendar conflict item view model and keeps its related state and behavior together.
/// </summary>
public sealed class CalendarConflictItemViewModel
{
    /// <summary>
    /// Stores haven locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private readonly PlannerEvent? _haven;
    /// <summary>
    /// Stores provider locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private readonly PlannerEvent? _provider;

    public CalendarConflictItemViewModel(CalendarConflict definition)
    {
        Definition = definition;
        try { _haven = JsonSerializer.Deserialize<PlannerEvent>(definition.HavenSnapshotJson); } catch (JsonException) { }
        try { _provider = JsonSerializer.Deserialize<PlannerEvent>(definition.ProviderSnapshotJson); } catch (JsonException) { }
    }

    /// <summary>
    /// Gets or updates definition, the bindable or domain state represented by this property.
    /// </summary>
    public CalendarConflict Definition { get; }
    /// <summary>
    /// Gets or updates title, the bindable or domain state represented by this property.
    /// </summary>
    public string Title => _haven?.Title ?? _provider?.Title ?? "Calendar event conflict";
    /// <summary>
    /// Gets or updates detected, the bindable or domain state represented by this property.
    /// </summary>
    public string Detected => $"Detected {Definition.DetectedAt.ToLocalTime():g}";
    /// <summary>
    /// Gets or updates haven version, the bindable or domain state represented by this property.
    /// </summary>
    public string HavenVersion => _haven is null
        ? "9to1 version unavailable"
        : $"9to1: {_haven.StartsAt.ToLocalTime():g} · {_haven.Title}";
    /// <summary>
    /// Gets or updates provider version, the bindable or domain state represented by this property.
    /// </summary>
    public string ProviderVersion => _provider is null
        ? "Provider version unavailable"
        : _provider.DeletedAt is not null
            ? "Provider: event was deleted"
            : $"Provider: {_provider.StartsAt.ToLocalTime():g} · {_provider.Title}";
}
