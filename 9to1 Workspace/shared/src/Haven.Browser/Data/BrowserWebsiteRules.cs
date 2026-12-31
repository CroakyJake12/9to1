namespace Haven.Browser;

public sealed record BrowserWebsiteRule(string Profile, string Domain, bool Blocked, string? Redirect, int? DailyMinutes,
    DateOnly Day = default, int UsedSeconds = 0);

public sealed record BrowserWebsiteDecision(Uri Destination, string? Refusal)
{
    public const string Blocked = "Blocked by your website rules.";
    public const string TimeLimit = "Daily website time limit reached.";
    public const string RedirectLoop = "Check your website rules for a redirect loop.";
    public const string StorageError = "Could not save website time. Check available storage.";
    public static bool IsRefusal(string? status) => status is Blocked or TimeLimit or RedirectLoop or StorageError;
}

public sealed partial class BrowserDataService
{
    private readonly object _usageGate = new();
    private readonly Dictionary<(string Profile, string Domain, bool Private), (DateOnly Day, int Seconds)> _pendingUsage = [];

    public IReadOnlyList<BrowserWebsiteRule> WebsiteRulesFor(string profile) => _data.WebsiteRules
        .Where(rule => rule.Profile == profile).OrderBy(rule => rule.Domain).ToArray();

    private static bool MatchesDomain(string host, string domain) =>
        host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    private static Uri RedirectOrigin(string target)
    {
        if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !BrowserNativeRequestPolicy.AssessTopLevel(uri).IsAllowed || uri.AbsolutePath != "/" ||
            !uri.IsDefaultPort || uri.Fragment.Length != 0 || uri.Query.Length != 0)
            throw new InvalidOperationException("Choose an HTTPS domain without a path for the redirect.");
        return uri;
    }

    public Task UpdateWebsiteRuleAsync(string profile, string domain, BrowserWebsiteRule? rule, CancellationToken token) =>
        MutateAndSaveAsync(data =>
        {
            if (string.IsNullOrWhiteSpace(domain) || domain.Length > 253 ||
                Uri.CheckHostName(domain) is not (UriHostNameType.Dns or UriHostNameType.IPv4) ||
                !domain.Contains('.') && domain != "localhost")
                throw new InvalidOperationException("Enter a parent domain such as example.org.");
            var previous = data.WebsiteRules.SingleOrDefault(item => item.Profile == profile && item.Domain == domain);
            var rules = data.WebsiteRules.Where(item => item != previous).ToList();
            if (rule != null)
            {
                if (rule.Domain != domain || rule.Profile != profile || rule.DailyMinutes is < 1 or > 1440 ||
                    (rule.Blocked ? 1 : 0) + (rule.Redirect != null ? 1 : 0) + (rule.DailyMinutes.HasValue ? 1 : 0) != 1)
                    throw new InvalidOperationException("Choose one block, redirect or daily time limit of 1 to 1440 minutes.");
                if (rule.Redirect != null) RedirectOrigin(rule.Redirect);
                if (rules.Count >= 512) throw new InvalidOperationException("Remove a website rule before adding another.");
                rules.Add(rule with { Day = previous?.Day ?? default, UsedSeconds = previous?.UsedSeconds ?? 0 });
                if (rule.Redirect != null)
                {
                    var result = ResolveWebsite(rules, profile, false, RedirectOrigin(rule.Redirect));
                    if (result.Refusal != null)
                        throw new InvalidOperationException("This redirect leads to a blocked site or creates a loop.");
                }
            }
            return data with { WebsiteRules = rules.ToArray() };
        }, token);

    public BrowserWebsiteDecision CheckWebsite(string profile, bool isPrivate, Uri address) =>
        ResolveWebsite(_data.WebsiteRules, profile, isPrivate, address);

    private BrowserWebsiteDecision ResolveWebsite(IReadOnlyList<BrowserWebsiteRule> rules, string profile,
        bool isPrivate, Uri address)
    {
        if (address.Scheme is not ("http" or "https") || rules.Count == 0) return new(address, null);
        var current = address;
        for (var hop = 0; hop < 12; hop++)
        {
            var host = current.IdnHost.TrimEnd('.');
            BrowserWebsiteRule? redirect = null;
            foreach (var rule in rules)
            {
                if (rule.Profile != profile || !MatchesDomain(host, rule.Domain)) continue;
                if (rule.Blocked) return new(address, BrowserWebsiteDecision.Blocked);
                if (rule.DailyMinutes is int minutes)
                {
                    var today = DateOnly.FromDateTime(DateTime.Now);
                    var used = rule.Day == today ? rule.UsedSeconds : 0;
                    lock (_usageGate)
                    {
                        var standard = _pendingUsage.GetValueOrDefault((profile, rule.Domain, false));
                        if (standard.Day == today) used += standard.Seconds;
                        var ephemeral = _pendingUsage.GetValueOrDefault((profile, rule.Domain, true));
                        if (isPrivate && ephemeral.Day == today) used += ephemeral.Seconds;
                    }
                    if (used >= minutes * 60) return new(address, BrowserWebsiteDecision.TimeLimit);
                }
                if (rule.Redirect != null && (redirect == null || rule.Domain.Length > redirect.Domain.Length))
                    redirect = rule;
            }
            if (redirect?.Redirect is not { } destination) return new(current, null);
            try { current = RedirectOrigin(destination); }
            catch (InvalidOperationException) { return new(address, BrowserWebsiteDecision.Blocked); }
        }
        return new(address, BrowserWebsiteDecision.RedirectLoop);
    }

    // Keep only aggregate seconds against configured parent domains. Never
    // persist private activity or record the visited URL, path or subdomain.
    public async Task ChargeWebsiteSecondAsync(string profile, bool isPrivate, Uri address)
    {
        var rules = _data.WebsiteRules;
        if (rules.Count == 0) return;
        var today = DateOnly.FromDateTime(DateTime.Now);
        var host = address.IdnHost.TrimEnd('.');
        var flush = false;
        lock (_usageGate)
        {
            foreach (var rule in rules)
            {
                if (rule.Profile != profile || rule.DailyMinutes == null || !MatchesDomain(host, rule.Domain)) continue;
                var key = (profile, rule.Domain, isPrivate);
                var prior = _pendingUsage.GetValueOrDefault(key);
                var seconds = (prior.Day == today ? prior.Seconds : 0) + 1;
                _pendingUsage[key] = (today, seconds);
                if (!isPrivate && seconds >= 15) flush = true;
            }
        }
        if (flush) await FlushWebsiteUsageAsync(profile).ConfigureAwait(false);
    }

    private readonly SemaphoreSlim _usageWriter = new(1, 1);
    public async Task FlushWebsiteUsageAsync(string profile)
    {
        await _usageWriter.WaitAsync().ConfigureAwait(false);
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            Dictionary<string, int> pending;
            lock (_usageGate)
                pending = _pendingUsage.Where(pair => pair.Key.Profile == profile && !pair.Key.Private &&
                    pair.Value.Day == today && pair.Value.Seconds > 0)
                    .ToDictionary(pair => pair.Key.Domain, pair => pair.Value.Seconds);
            if (pending.Count == 0) return;
            await MutateAndSaveAsync(data => data with
            {
                WebsiteRules = data.WebsiteRules.Select(item =>
                    item.Profile == profile && pending.TryGetValue(item.Domain, out var seconds)
                    ? item with { Day = today, UsedSeconds = (item.Day == today ? item.UsedSeconds : 0) + seconds }
                    : item).ToArray()
            }, CancellationToken.None).ConfigureAwait(false);
            lock (_usageGate)
            {
                foreach (var (domain, saved) in pending)
                {
                    var key = (profile, domain, false);
                    var remaining = _pendingUsage.GetValueOrDefault(key);
                    if (remaining.Day == today) _pendingUsage[key] = (today, Math.Max(0, remaining.Seconds - saved));
                }
            }
        }
        finally { _usageWriter.Release(); }
    }
}
