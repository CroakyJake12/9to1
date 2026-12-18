using System.Globalization;
using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>
/// Permission-filtered search and exact-anchor resolution. Access is evaluated before candidate
/// names, counts, snippets or scores are disclosed.
/// </summary>
public sealed class SearchService : ISearchService
{
    private readonly JsonState<SearchState> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SearchService(string rootDirectory, IPermissionAuthority permissions)
    {
        _state = new JsonState<SearchState>(rootDirectory, "info.search");
        _permissions = permissions;
    }

    public async Task UpsertAsync(SearchDocument document, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(document, nameof(document));
        V10Guard.NotNull(document.Resource, nameof(document.Resource));
        V10Guard.Required(document.Revision, nameof(document.Revision));
        await RequireAsync(document.Resource, "search", ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Documents[document.Resource.IdentityKey] = document;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RemoveAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        await RequireAsync(resource, "search", ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Documents.Remove(resource.IdentityKey);
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<SearchDocument>> ReindexAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Documents.Values.Select(document => document with { }).ToArray(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SearchPage> QueryAsync(SearchQuery query, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(query, nameof(query));
        var documents = await _state.ReadAsync(state => state.Documents.Values.ToArray(), ct).ConfigureAwait(false);
        var admitted = new List<SearchDocument>();
        foreach (var document in documents)
        {
            if (query.Filter?.Type is not null && !string.Equals(document.Resource.Type, query.Filter.Type, StringComparison.Ordinal)) continue;
            if (query.Filter?.Owner is not null && !string.Equals(document.Resource.Owner, query.Filter.Owner, StringComparison.Ordinal)) continue;

            if (await IsAllowedAsync(document.Resource, ctx, ct).ConfigureAwait(false))
            {
                admitted.Add(document);
            }
        }

        var terms = Tokenize(query.Text);
        var scored = new List<(SearchDocument Document, SearchResult Result)>();
        foreach (var document in admitted)
        {
            var score = Score(document, terms, out var snippet, out var anchor);
            if (terms.Count > 0 && score <= 0)
            {
                continue;
            }

            var resultId = $"{document.Resource.IdentityKey}@{document.Revision}";
            var result = new SearchResult(resultId, document.Resource.WithRevision(document.Revision), document.Revision, document.Title, snippet, anchor, score);
            scored.Add((document, result));
        }

        var ordered = scored
            .OrderByDescending(item => item.Result.Score)
            .ThenBy(item => item.Result.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Result.Resource.IdentityKey, StringComparer.Ordinal)
            .ToList();

        var offset = 0;
        if (query.PageToken is not null && int.TryParse(query.PageToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
        {
            offset = parsed;
        }

        var limit = Math.Clamp(query.Limit, 1, 200);
        var page = ordered.Skip(offset).Take(limit).Select(item => item.Result).ToList();
        var next = offset + limit < ordered.Count ? (offset + limit).ToString(CultureInfo.InvariantCulture) : null;
        var freshness = await _state.ReadAsync(state => state.Documents.Count == 0 ? "empty" : "fresh", CancellationToken.None).ConfigureAwait(false);
        return new SearchPage(page, ordered.Count, freshness, next);
    }

    public async Task<AnchorResolution> ResolveAnchorAsync(string resultId, string anchorId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(resultId, nameof(resultId));
        V10Guard.Required(anchorId, nameof(anchorId));
        var at = resultId.LastIndexOf('@');
        if (at <= 0)
        {
            return new AnchorResolution(ResourceAvailability.Missing, Message: "The search result is not available.");
        }

        var identity = resultId[..at];
        var revision = resultId[(at + 1)..];
        var document = await _state.ReadAsync(state => state.Documents.Values.FirstOrDefault(item => item.Resource.IdentityKey == identity), ct).ConfigureAwait(false);
        if (document is null)
        {
            return new AnchorResolution(ResourceAvailability.Missing, Message: "The search result is not available.");
        }

        if (!await IsAllowedAsync(document.Resource, ctx, ct).ConfigureAwait(false))
        {
            return new AnchorResolution(ResourceAvailability.Denied, Message: "The search result is not available.");
        }

        if (!string.Equals(document.Revision, revision, StringComparison.Ordinal))
        {
            return new AnchorResolution(ResourceAvailability.Stale, document.Resource.WithRevision(document.Revision), document.Revision, null, "The result revision changed; resolve the search again.");
        }

        var anchor = document.Anchors.FirstOrDefault(item => string.Equals(item.AnchorId, anchorId, StringComparison.Ordinal));
        if (anchor is null)
        {
            return new AnchorResolution(ResourceAvailability.Stale, document.Resource.WithRevision(document.Revision), document.Revision, null, "The requested anchor is no longer present in this revision.");
        }

        return new AnchorResolution(ResourceAvailability.Available, document.Resource.WithRevision(document.Revision), document.Revision, anchor.AnchorId);
    }

    private static List<string> Tokenize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        return text.Split([' ', '\t', '\r', '\n', ',', '.', ';', ':', '!', '?', '(', ')', '[', ']', '{', '}', '"', '\''], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(token => token.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static double Score(SearchDocument document, IReadOnlyList<string> terms, out string? snippet, out string? matchedAnchor)
    {
        snippet = null;
        matchedAnchor = null;
        if (terms.Count == 0)
        {
            return 1.0;
        }

        var title = document.Title.ToLowerInvariant();
        var content = document.Content.ToLowerInvariant();
        var fields = string.Join(' ', document.Fields.Values).ToLowerInvariant();
        double score = 0;
        var firstIndex = -1;
        foreach (var term in terms)
        {
            if (title.Contains(term, StringComparison.Ordinal)) score += 10;
            if (fields.Contains(term, StringComparison.Ordinal)) score += 3;
            var index = content.IndexOf(term, StringComparison.Ordinal);
            if (index >= 0)
            {
                score += 1;
                if (firstIndex < 0 || index < firstIndex)
                {
                    firstIndex = index;
                }
            }

            foreach (var anchor in document.Anchors)
            {
                if (anchor.Label.Contains(term, StringComparison.OrdinalIgnoreCase))
                {
                    matchedAnchor ??= anchor.AnchorId;
                }
            }
        }

        if (firstIndex >= 0)
        {
            var start = Math.Max(0, firstIndex - 60);
            var length = Math.Min(160, document.Content.Length - start);
            snippet = document.Content.Substring(start, length);
        }

        return score;
    }

    private async Task<bool> IsAllowedAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(
                ctx.Principal,
                ctx.SessionId,
                "resource.read",
                V10Contract.Version,
                resource,
                ctx.Scope,
                ["search"],
                EffectClass.LocalRead),
            ctx,
            ct).ConfigureAwait(false);
        return decision.Kind == PolicyDecisionKind.Allow;
    }

    private async Task RequireAsync(ResourceRef resource, string scope, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(
                ctx.Principal,
                ctx.SessionId,
                "resource.write",
                V10Contract.Version,
                resource,
                ctx.Scope,
                ["index", scope],
                EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised to update the search index.", ctx.TraceId);
        }
    }

    private sealed class SearchState
    {
        public Dictionary<string, SearchDocument> Documents { get; set; } = new(StringComparer.Ordinal);
    }
}
