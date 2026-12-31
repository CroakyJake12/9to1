namespace Haven.Browser;

public sealed record BrowserRenderingPreferences(bool ForceSystemDpi = true, bool DoNotTrack = false,
    bool BlockThirdPartyCookiesInChromium = false);

public sealed partial class BrowserDataService
{
    public BrowserRenderingPreferences RenderingFor(string profile) =>
        _data.Rendering.GetValueOrDefault(profile) ?? new();

    public Task SaveRenderingAsync(string profile, BrowserRenderingPreferences value, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(value);
        return MutateAndSaveAsync(data => data with
        {
            Rendering = new Dictionary<string, BrowserRenderingPreferences>(data.Rendering, StringComparer.Ordinal)
            {
                [profile] = value
            }
        }, token);
    }
}
