using Haven.Browser;

namespace HavenOS.Apps.Browse;

internal sealed partial class ChromiumEngineTab : IBrowseHistorySource, IBrowseHardReload
{
    private readonly Guid _historySource = Guid.NewGuid();

    public Task ReloadIgnoringCacheAsync(CancellationToken token) =>
        _websiteRefusal != null ? ReloadAsync(token) : SendVoidAsync("Page.reload", new Dictionary<string, object?> { ["ignoreCache"] = true }, token);

    public async Task<IReadOnlyList<BrowseHistoryStep>> ReadStepsAsync(bool forward, CancellationToken token)
    {
        ThrowIfDisposed();
        var result = await SendCommandAsync("Page.getNavigationHistory", null, token).ConfigureAwait(false);
        var entries = result.GetProperty("entries");
        var current = result.GetProperty("currentIndex").GetInt32();
        var steps = new List<BrowseHistoryStep>();
        var delta = forward ? 1 : -1;
        for (var i = current + delta; i >= 0 && i < entries.GetArrayLength(); i += delta)
        {
            var entry = entries[i];
            if (!Uri.TryCreate(entry.GetProperty("url").GetString(), UriKind.Absolute, out var uri) ||
                uri.Scheme is not ("http" or "https") || BrowserNativeRequestPolicy.RequiresEphemeralAddress(uri) ||
                !ChromiumNavigationPolicy.Assess(uri).IsAllowed) continue;
            var title = entry.GetProperty("title").GetString();
            steps.Add(new BrowseHistoryStep(entry.GetProperty("id").GetInt32(),
                string.IsNullOrWhiteSpace(title) ? uri.Host : title, uri.AbsoluteUri) { Source = _historySource });
        }
        return steps;
    }

    public async Task JumpAsync(BrowseHistoryStep step, Func<Uri, bool> admit, CancellationToken token)
    {
        if (step.Source != _historySource ||
            !((await ReadStepsAsync(false, token).ConfigureAwait(false)).Contains(step) ||
              (await ReadStepsAsync(true, token).ConfigureAwait(false)).Contains(step)))
            throw new InvalidOperationException("Navigation history changed. Choose a page again.");
        if (!Uri.TryCreate(step.Address, UriKind.Absolute, out var uri) ||
            !ChromiumNavigationPolicy.Assess(uri).IsAllowed || !admit(uri))
            throw new InvalidOperationException("Check the selected tab and site engine before opening this page.");
        if (_websites?.Check(uri) is { } rule && (rule.Refusal != null || rule.Destination != uri))
        {
            await NavigateAsync(uri, token).ConfigureAwait(false);
            return;
        }
        await SendVoidAsync("Page.navigateToHistoryEntry",
            new Dictionary<string, object?> { ["entryId"] = step.EntryId }, token).ConfigureAwait(false);
    }
}

internal sealed partial class GeckoEngineTab : IBrowseHistorySource, IBrowseHardReload
{
    private readonly Guid _historySource = Guid.NewGuid();

    public Task<IReadOnlyList<BrowseHistoryStep>> ReadStepsAsync(bool forward, CancellationToken token)
    {
        ThrowIfDisposed();
        token.ThrowIfCancellationRequested();
        var steps = new List<BrowseHistoryStep>();
        var delta = forward ? 1 : -1;
        lock (_gate)
        {
            for (var i = _historyIndex + delta; i >= 0 && i < _history.Count; i += delta)
            {
                if (!Uri.TryCreate(_history[i].Address, UriKind.Absolute, out var uri) ||
                    uri.Scheme is not ("http" or "https") || BrowserNativeRequestPolicy.RequiresEphemeralAddress(uri) ||
                    !GeckoNavigationPolicy.Assess(uri).IsAllowed) continue;
                steps.Add(new BrowseHistoryStep(i, _history[i].Title, _history[i].Address) { Source = _historySource });
            }
        }
        return Task.FromResult<IReadOnlyList<BrowseHistoryStep>>(steps);
    }

    public Task JumpAsync(BrowseHistoryStep step, Func<Uri, bool> admit, CancellationToken token) => HistoryStepAsync(0, token, step, admit);
}
