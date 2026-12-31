namespace HavenOS.Apps.Stacks;

/// <summary>
/// Detached snapshot of the persisted domain, before any cascade/reconciliation.
/// Its receipt is for read currentness only, never a grant or a write proposal.
/// </summary>
public sealed class StackPersistedSourceObservation
{
    internal StackPersistedSourceObservation(StackEngine owner, string actorId,
        IStackOriginalSourceRevision receipt, Guid projectId, Guid activeDomainId,
        long revisionSequence, StackEffectiveTreeSnapshot tree, bool parentDiffers)
    {
        Owner = owner;
        ActorId = actorId;
        Receipt = receipt;
        ProjectId = projectId;
        ActiveDomainId = activeDomainId;
        RevisionSequence = revisionSequence;
        _tree = tree;
        ParentDiffers = parentDiffers;
    }

    internal StackEngine Owner { get; }
    internal string ActorId { get; }
    internal IStackOriginalSourceRevision Receipt { get; }
    public Guid ProjectId { get; }
    public Guid ActiveDomainId { get; }
    public long RevisionSequence { get; }
    private readonly StackEffectiveTreeSnapshot _tree;
    public Guid DomainId => _tree.DomainId;
    public Guid RevisionId => _tree.RevisionId;

    /// <summary>Metadata only: tests membership without copying any source bytes.</summary>
    public bool ContainsEffectiveFile(string selectedPath) => _tree.Files.ContainsKey(selectedPath);

    /// <summary>Detached copy of one effective source file; never reads the physical backing folder.</summary>
    public StackResource? CopyEffectiveFile(string selectedPath)
        => _tree.Files.TryGetValue(selectedPath, out var file) ? file.Copy() : null;
    public StackEffectiveTreeSnapshot Tree => new(_tree.DomainId, _tree.RevisionId,
        _tree.Files.ToDictionary(pair => pair.Key, pair => pair.Value.Copy(), StringComparer.OrdinalIgnoreCase));

    /// <summary>A parent difference may be deliberately held by Freeze or an unresolved conflict.</summary>
    public bool ParentDiffers { get; }
}

/// <summary>Lightweight lineage row from the same stored project revision as the selected source.</summary>
public sealed record StackPersistedDomainInfo(Guid Id, string Name, StackDomainKind Kind, Guid? ParentId,
    bool IsActive, bool HasWorkingChanges);

/// <summary>Read-only source metadata from the same observed manifest. No physical repository access.</summary>
public sealed record StackLinkSummary(string Branch, string Commit, long LinkedSequence, bool MatchesHead);
public sealed record StackHistorySummary(long Sequence, DateTimeOffset CreatedAt, string Message, int PathCount);
public sealed record StackFreezeSummary(string? Path, DateTimeOffset? ExpiresAt);

/// <summary>One detached, receipt-bound workspace observation. Reading this never reconciles or activates a domain.</summary>
public sealed class StackPersistedWorkspaceObservation
{
    internal StackPersistedWorkspaceObservation(StackPersistedSourceObservation source, StackProjectSummary summary,
        IReadOnlyList<StackPersistedDomainInfo> domains, StackDomainSnapshot domain,
        StackDomainChanges changes, StackConflict[] conflicts, StackConflictProposal[] proposals)
    {
        Source = source;
        Summary = summary;
        Domains = Array.AsReadOnly(domains.ToArray());
        _domain = domain;
        _changes = changes;
        _conflicts = conflicts;
        _proposals = proposals;
    }

    public IReadOnlyList<string> ProtectedPaths { get; internal init; } = [];
    public StackLinkSummary? PhysicalLink { get; internal init; }
    public IReadOnlyList<StackHistorySummary> RecentRevisions { get; internal init; } = [];
    public IReadOnlyList<StackFreezeSummary> ActiveFreezes { get; internal init; } = [];
    public StackPersistedSourceObservation Source { get; }
    public StackProjectSummary Summary { get; }
    public IReadOnlyList<StackPersistedDomainInfo> Domains { get; }
    private readonly StackDomainSnapshot _domain;
    private readonly StackDomainChanges _changes;
    private readonly StackConflict[] _conflicts;
    private readonly StackConflictProposal[] _proposals;

    private static StackMutation CopyMutation(StackMutation mutation) => mutation with { Resource = mutation.Resource?.Copy() };
    public StackDomainSnapshot Domain => _domain with
    {
        BaseTree = _domain.BaseTree.ToDictionary(pair => pair.Key, pair => pair.Value?.Copy(), StringComparer.OrdinalIgnoreCase),
        LocalChanges = Array.AsReadOnly(_domain.LocalChanges.Select(CopyMutation).ToArray()),
        WorkingChanges = Array.AsReadOnly(_domain.WorkingChanges.Select(CopyMutation).ToArray()),
    };
    public StackDomainChanges Changes => _changes with { Changes = Array.AsReadOnly(_changes.Changes.Select(CopyMutation).ToArray()) };
    public IReadOnlyList<StackConflict> Conflicts => Array.AsReadOnly(_conflicts.Select(conflict => conflict with
    {
        Base = conflict.Base?.Copy(), Local = conflict.Local?.Copy(), Incoming = conflict.Incoming?.Copy()
    }).ToArray());
    public IReadOnlyList<StackConflictProposal> PendingProposals => Array.AsReadOnly(_proposals.Select(proposal =>
        proposal with { ProposedResource = proposal.ProposedResource?.Copy() }).ToArray());
}

public sealed partial class StackEngine
{
    /// <summary>
    /// Observe actual stored source without activating a domain, cascading, creating conflicts,
    /// auditing or saving. Unlike GetEffectiveTreeAsync, this is not a reconciliation operation.
    /// The original Home caller must separately admit the read and revalidate before publication.
    /// </summary>
    public Task<StackPersistedSourceObservation> ObservePersistedSourceAsync(
        Guid expectedProjectId, Guid domainId, StackActor actor, CancellationToken cancellationToken = default)
        => ObservePersistedAsync(expectedProjectId, domainId, false, actor,
            static (_, _, source) => source, cancellationToken);

    /// <summary>Read through an existing fenced original without creating anything. Requires separate Home/Files admission.</summary>
    public Task<StackPersistedSourceObservation> ObserveBorrowedPersistedSourceAsync(
        Guid expectedProjectId, Guid domainId, StackActor actor, CancellationToken cancellationToken = default)
        => ObservePersistedAsync(expectedProjectId, domainId, false, actor,
            static (_, _, source) => source, cancellationToken, borrowed: true);

    /// <summary>
    /// Observe the project catalogue identity, lineage, selected domain, changes and conflict rows
    /// from the SAME original stored source. A null preferred domain opens the persisted active
    /// domain. Only ordinary refresh may fall back to active when a previously browsed domain
    /// disappears; explicit navigation must require its exact domain.
    /// </summary>
    public Task<StackPersistedWorkspaceObservation> ObservePersistedWorkspaceAsync(
        Guid? expectedProjectId, Guid? preferredDomainId, bool fallbackToActive, StackActor actor,
        CancellationToken cancellationToken = default)
        => ObservePersistedAsync(expectedProjectId, preferredDomainId, fallbackToActive, actor,
            static (state, domain, source) =>
            {
                var summary = DescribeProject(state);
                var domains = state.Domains.Where(item => !item.IsDeleted)
                    .Select(item => new StackPersistedDomainInfo(item.Id, item.Name, item.Kind, item.ParentId,
                        item.IsActive, item.WorkingChanges.Count > 0)).ToArray();
                var conflicts = state.Conflicts.Where(conflict => conflict.DomainId == domain.Id).ToArray();
                var unresolved = conflicts.Where(conflict => !conflict.IsResolved).Select(conflict => conflict.Id).ToHashSet();
                var proposals = state.ConflictProposals.Where(proposal => unresolved.Contains(proposal.ConflictId) &&
                    proposal.State == StackConflictProposalState.PendingReview)
                    .OrderBy(proposal => proposal.CreatedAt).ThenBy(proposal => proposal.Id).ToArray();
                var link = state.PhysicalBuildWorktreeLinks?.SingleOrDefault(item => item.StackBranchId == domain.Id && item.IsValidForProject(state.ProjectId));
                return new StackPersistedWorkspaceObservation(source, summary, domains, ToSnapshot(domain),
                    DescribeDomainChanges(domain, source.Tree.Files), conflicts, proposals)
                {
                    ProtectedPaths = Array.AsReadOnly(state.Roots.Where(root => root.IsActive &&
                        IsDescendantOrSelf(state, domain.Id, root.OwnerDomainId))
                        .SelectMany(root => root.Paths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()),
                    PhysicalLink = link is null ? null : new(link.FullGitReference["refs/heads/".Length..],
                        link.GitCommitObjectId, link.StackRevisionSequence, source.RevisionId == link.StackRevisionId),
                    RecentRevisions = Array.AsReadOnly(state.Revisions.Where(item => item.DomainId == domain.Id)
                        .OrderByDescending(item => item.Sequence).Take(20)
                        .Select(item => new StackHistorySummary(item.Sequence, item.CreatedAt, item.Message, item.ChangedPaths.Count)).ToArray()),
                    ActiveFreezes = Array.AsReadOnly(state.Freezes.Where(item => item.State == StackFreezeState.Active &&
                        item.DescendantDomainIds.Contains(domain.Id))
                        .Select(item => new StackFreezeSummary(item.TargetPath, item.ExpiresAt)).ToArray())
                };
            }, cancellationToken);

    private async Task<T> ObservePersistedAsync<T>(Guid? expectedProjectId, Guid? preferredDomainId,
        bool fallbackToActive, StackActor actor,
        Func<StackManifest, StackDomainRecord, StackPersistedSourceObservation, T> project,
        CancellationToken cancellationToken, bool borrowed = false)
    {
        var target = preferredDomainId?.ToString("D") ?? "project";
        Demand(actor, StackCapability.ViewSource, target);
        if (_store is not IStackOriginalSourceProjectStore original)
            throw Failure(StackFailureCode.CapabilityUnavailable, "This store cannot issue a full-source observation.", target);
        var borrowedStore = original as IStackBorrowedOriginalSourceProjectStore;
        if (borrowed && borrowedStore is null)
            throw Failure(StackFailureCode.CapabilityUnavailable, "This store cannot borrow the existing original source fence.", target);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Demand(actor, StackCapability.ViewSource, target);
            // Independent read receipt: never refresh the mutation cache while observing.
            var loaded = borrowed
                ? await borrowedStore!.LoadBorrowedOriginalAsync(cancellationToken).ConfigureAwait(false)
                : await original.LoadOriginalAsync(cancellationToken).ConfigureAwait(false);
            var state = loaded.Manifest;
            ValidateProjectState(state);
            if (expectedProjectId is Guid expected && state.ProjectId != expected)
                throw Failure(StackFailureCode.RevisionConflict, "The observed source belongs to another project.", target);
            var active = state.ActiveDomainId ?? state.MainDomainId;
            var domainId = preferredDomainId ?? active;
            if (fallbackToActive && !state.Domains.Any(item => item.Id == domainId && !item.IsDeleted))
                domainId = active;
            var domain = FindDomain(state, domainId);
            if (domain.IsDeleted)
                throw Failure(StackFailureCode.DomainNotFound, "The observed domain has been deleted.", domainId);
            var parentDiffers = false;
            if (domain.ParentId is Guid parentId)
            {
                var parentTree = BuildEffectiveTree(state, parentId);
                parentDiffers = domain.BaseTree.Keys.Union(parentTree.Keys, StringComparer.OrdinalIgnoreCase)
                    .Any(path => !Equivalent(domain.BaseTree.GetValueOrDefault(path), parentTree.GetValueOrDefault(path)));
            }
            var tree = new StackEffectiveTreeSnapshot(domainId, domain.HeadRevisionId ?? domain.BaseRevisionId,
                CloneTree(BuildEffectiveTree(state, domainId)));
            var source = new StackPersistedSourceObservation(this, actor.ActorId, loaded.Revision, state.ProjectId,
                active, state.RevisionSequence, tree, parentDiffers);
            var result = project(state, domain, source);
            await original.ValidateOriginalRevisionAsync(loaded.Revision, cancellationToken).ConfigureAwait(false);
            Demand(actor, StackCapability.ViewSource, domainId.ToString("D"));
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        finally { _gate.Release(); }
    }

    private async Task DemandObservedMutationAsync(StackPersistedSourceObservation observation,
        StackManifest state, Guid domainId, StackActor actor, CancellationToken cancellationToken)
    {
        Demand(actor, StackCapability.ViewSource, domainId.ToString("D"));
        if (!ReferenceEquals(observation.Owner, this) || !StringComparer.Ordinal.Equals(observation.ActorId, actor.ActorId) ||
            observation.ProjectId != state.ProjectId || observation.DomainId != domainId ||
            _store is not IStackOriginalSourceProjectStore original || _originalSourceRevision is null)
            throw Failure(StackFailureCode.RevisionConflict, "The observed source does not belong to this mutation session.", domainId);
        await original.ValidateOriginalRevisionPairAsync(_originalSourceRevision, observation.Receipt, cancellationToken).ConfigureAwait(false);
        Demand(actor, StackCapability.ViewSource, domainId.ToString("D"));
        Demand(actor, StackCapability.Contribute, domainId.ToString("D"));
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Check the exact stored bytes, including working changes and active selection.</summary>
    public async Task RevalidatePersistedSourceAsync(StackPersistedSourceObservation observation,
        StackActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(observation);
        Demand(actor, StackCapability.ViewSource, observation.DomainId.ToString("D"));
        if (!ReferenceEquals(observation.Owner, this) || !StringComparer.Ordinal.Equals(observation.ActorId, actor.ActorId)
            || _store is not IStackOriginalSourceProjectStore original)
            throw Failure(StackFailureCode.RevisionConflict, "The observation belongs to another source owner or actor.", observation.DomainId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Demand(actor, StackCapability.ViewSource, observation.DomainId.ToString("D"));
            await original.ValidateOriginalRevisionAsync(observation.Receipt, cancellationToken).ConfigureAwait(false);
            Demand(actor, StackCapability.ViewSource, observation.DomainId.ToString("D"));
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally { _gate.Release(); }
    }
}
