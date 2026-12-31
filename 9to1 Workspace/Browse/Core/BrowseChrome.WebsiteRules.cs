using Haven.Browser;
using Haven.Core;

namespace HavenOS.Apps.Browse;

public sealed record BrowseWebsiteRule(string Domain, bool Blocked, string? Redirect, int? DailyMinutes);

public sealed partial record BrowseEngineTabRequest
{
    internal BrowseWebsitePolicy? WebsitePolicy { get; init; }
}

internal sealed class BrowseWebsitePolicy(BrowserDataService data, string profile, bool isPrivate, Func<bool> selected)
{
    internal BrowserWebsiteDecision Check(Uri address) => data.CheckWebsite(profile, isPrivate, address);

    internal async Task ObserveAsync(Func<Uri?> current, Func<Uri, BrowserWebsiteDecision, Task> restrict,
        CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                if (current() is not { Scheme: "http" or "https" } uri) continue;
                if (selected())
                {
                    try { await data.ChargeWebsiteSecondAsync(profile, isPrivate, uri).ConfigureAwait(false); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        if (current() == uri && !token.IsCancellationRequested)
                            await restrict(uri, new(uri, BrowserWebsiteDecision.StorageError)).ConfigureAwait(false);
                        continue;
                    }
                }
                var decision = Check(uri);
                if ((decision.Refusal != null || decision.Destination != uri) && current() == uri && !token.IsCancellationRequested)
                    await restrict(uri, decision).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (!isPrivate) await data.FlushWebsiteUsageAsync(profile).ConfigureAwait(false);
        }
    }
}

public sealed partial class BrowseChrome
{
    public IReadOnlyList<BrowseWebsiteRule> WebsiteRules => _data.WebsiteRulesFor(_homeProfileId)
        .Select(r => new BrowseWebsiteRule(r.Domain, r.Blocked, r.Redirect, r.DailyMinutes)).ToArray();

    public Task<BrowseChromeSnapshot> SaveWebsiteRuleAsync(BrowseWebsiteRule rule, CancellationToken token = default) =>
        UpdateWebsiteRuleAsync(rule.Domain, rule, token);

    public Task<BrowseChromeSnapshot> RemoveWebsiteRuleAsync(string domain, CancellationToken token = default) =>
        UpdateWebsiteRuleAsync(domain, null, token);

    private Task<BrowseChromeSnapshot> UpdateWebsiteRuleAsync(string domain, BrowseWebsiteRule? rule, CancellationToken token) =>
        RetainContentTransition(async () =>
        {
            DemandBrowserSettings();
            var host = SiteOrigin(domain, true).IdnHost.TrimEnd('.');
            var destination = string.IsNullOrWhiteSpace(rule?.Redirect) ? null :
                SiteOrigin(rule!.Redirect!, true).GetLeftPart(UriPartial.Authority);
            BrowserWebsiteRule? next = rule == null ? null :
                new(_homeProfileId, host, rule.Blocked, destination, rule.DailyMinutes);
            await _data.UpdateWebsiteRuleAsync(_homeProfileId, host, next, token).ConfigureAwait(false);
            _status = rule == null ? "Website rule removed." : "Website rule updated.";
            return Publish();
        }, token);
}
