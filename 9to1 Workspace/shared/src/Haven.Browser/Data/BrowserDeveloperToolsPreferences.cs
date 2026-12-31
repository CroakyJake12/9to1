namespace Haven.Browser;

public sealed record BrowserDeveloperToolsPreferences(string DefaultPanel = "Elements", string DockPosition = "Bottom",
    bool PreserveNetworkLog = false, bool DisableCache = false)
{
    internal bool Valid => DefaultPanel is "Elements" or "Console" or "Network" &&
        DockPosition is "Bottom" or "Right" or "Detached";
}

public sealed partial class BrowserDataService
{
    public BrowserDeveloperToolsPreferences DeveloperToolsFor(string profile) =>
        _data.DeveloperTools.GetValueOrDefault(profile) is { Valid: true } value ? value : new();

    public Task SaveDeveloperToolsAsync(string profile, BrowserDeveloperToolsPreferences value, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!value.Valid) throw new ArgumentException("Choose a supported panel and dock position.");
        return MutateAndSaveAsync(data => data with
        {
            DeveloperTools = new Dictionary<string, BrowserDeveloperToolsPreferences>(data.DeveloperTools,
                StringComparer.Ordinal) { [profile] = value }
        }, token);
    }
}
