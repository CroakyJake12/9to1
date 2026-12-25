namespace Haven.Application.Haven;

/// <summary>Read-only product projection of the canonical V10 Haven host-menus
/// contract. A host that does not own V10 composition omits this interface;
/// the Browse surface then renders no V10 host-menus panel rather than inventing one.</summary>
public sealed record HavenHostMenusProjection(
    bool Available,
    string Status,
    string AnchoredPanels,
    string ProfileResources,
    string ModelControl,
    string Notifications,
    string Settings,
    string KeyboardFocus,
    string Responsive,
    string Customisation,
    string SharedWorkflow,
    string LastOutcome);

/// <summary>Optional typed host context that supplies the canonical V10 host-menus
/// projection and refreshes it from the shared runtime. Refresh returns the actual
/// current projection or null when the host owner is unavailable; it never invents success.</summary>
public interface IHavenHostMenusContext
{
    HavenHostMenusProjection? HostMenus { get; }
    Task<HavenHostMenusProjection?> RefreshHostMenusAsync(string action, CancellationToken cancellationToken = default);
}
