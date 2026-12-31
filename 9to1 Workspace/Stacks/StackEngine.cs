using System.Text.Json;

namespace HavenOS.Apps.Stacks;

/// <summary>
/// Implements Stack's canonical project/domain rules over a durable project store.
/// Provider and UI adapters call these same operations; they must not implement parallel mutation rules.
/// </summary>
public sealed partial class StackEngine
{
    private readonly IStackProjectStore _store;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private StackManifest? _manifest;
    private IStackOriginalSourceRevision? _originalSourceRevision;
    private bool _originalSourceNeedsReopen;

    public StackEngine(IStackProjectStore store, TimeProvider? clock = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<StackDomainSnapshot> CreateProjectAsync(
        StackProjectConfiguration configuration,
        StackActor? actor = null,
        CancellationToken cancellationToken = default)
    {
        configuration = configuration.Validate();
        actor ??= StackActor.System;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            Guid projectId = Guid.NewGuid();
            Guid mainId = Guid.NewGuid();
            Guid revisionId = Guid.NewGuid();
            var main = new StackDomainRecord
            {
                Id = mainId,
                ProjectId = projectId,
                Name = "main",
                Kind = StackDomainKind.Main,
                BaseRevisionId = revisionId,
                HeadRevisionId = revisionId,
                IsActive = true,
            };
            var manifest = new StackManifest
            {
                ProjectId = projectId,
                Name = configuration.Name,
                StorageMode = configuration.StorageMode,
                AuthorityMode = configuration.AuthorityMode,
                RequireTwoFactorForPrune = configuration.RequireTwoFactorForPrune,
                RequireTwoFactorForPurge = configuration.RequireTwoFactorForPurge,
                DeletedRetentionTicks = (configuration.DeletedRetention ?? TimeSpan.FromDays(30)).Ticks,
                MainDomainId = mainId,
                ActiveDomainId = mainId,
                RevisionSequence = 1,
                Domains = [main],
                Revisions = [new StackRevision(revisionId, 1, mainId, null, now, actor.ActorId, "Initialize Stack project", [])],
            };
            AddAudit(manifest, actor, "ProjectCreated", projectId, mainId, null, revisionId, "Succeeded");
            await _store.CreateAsync(manifest, cancellationToken).ConfigureAwait(false);
            _manifest = manifest;
            if (_store is IStackOriginalSourceProjectStore) _manifest = await LoadOriginalStateAsync(cancellationToken).ConfigureAwait(false);
            return ToSnapshot(main);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StackDomainSnapshot> OpenProjectAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _manifest = await LoadOriginalStateAsync(cancellationToken).ConfigureAwait(false);
            _originalSourceNeedsReopen = false;
            ValidateProjectState(_manifest);
            StackDomainRecord active = FindDomain(_manifest, _manifest.ActiveDomainId ?? _manifest.MainDomainId);
            return ToSnapshot(active);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<StackDomainSnapshot>> GetLineageAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            return state.Domains.Where(static domain => !domain.IsDeleted)
                .OrderBy(static domain => domain.Kind)
                .ThenBy(static domain => domain.Name, StringComparer.OrdinalIgnoreCase)
                .Select(ToSnapshot)
                .ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StackDomainSnapshot> CreateDomainAsync(
        Guid parentDomainId,
        string name,
        StackActor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Demand(actor, StackCapability.CreateDomain, parentDomainId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            StackDomainRecord parent = FindDomain(state, parentDomainId);
            if (parent.IsDeleted)
            {
                throw Failure(StackFailureCode.DomainNotFound, "Deleted domains cannot own new development domains.", parentDomainId);
            }

            StackDomainKind childKind = StackHierarchy.ChildKind(parent.Kind);
            var child = new StackDomainRecord
            {
                Id = Guid.NewGuid(),
                ProjectId = state.ProjectId,
                Name = name.Trim(),
                Kind = childKind,
                ParentId = parent.Id,
                BaseRevisionId = parent.HeadRevisionId ?? parent.BaseRevisionId,
                BaseTree = ToNullableTree(BuildEffectiveTree(state, parent.Id)),
            };
            parent.ChildDomainIds.Add(child.Id);
            state.Domains.Add(child);
            InheritActiveFreezes(state, child);
            AddAudit(state, actor, $"{childKind}Created", state.ProjectId, child.Id, parent.HeadRevisionId, child.BaseRevisionId, "Succeeded");
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return ToSnapshot(child);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StackDomainSnapshot> CreateBranchAsync(Guid projectId, string name, StackActor actor, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        Guid mainId;
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            if (state.ProjectId != projectId)
            {
                throw Failure(StackFailureCode.ProjectNotFound, "The supplied project identity does not match this Stack project.", projectId);
            }

            mainId = state.MainDomainId;
        }
        finally
        {
            _gate.Release();
        }

        return await CreateExpectedChildAsync(mainId, StackDomainKind.Main, name, actor, cancellationToken).ConfigureAwait(false);
    }

    public Task<StackDomainSnapshot> CreateTwigAsync(Guid branchId, string name, StackActor actor, CancellationToken cancellationToken = default) =>
        CreateExpectedChildAsync(branchId, StackDomainKind.Branch, name, actor, cancellationToken);

    public Task<StackDomainSnapshot> CreateLeafAsync(Guid twigId, string name, StackActor actor, CancellationToken cancellationToken = default) =>
        CreateExpectedChildAsync(twigId, StackDomainKind.Twig, name, actor, cancellationToken);

    public async Task RenameDomainAsync(Guid domainId, string name, StackActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Demand(actor, StackCapability.CreateDomain, domainId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            StackDomainRecord domain = FindDomain(state, domainId);
            if (domain.Kind == StackDomainKind.Main || domain.IsDeleted)
            {
                throw Failure(StackFailureCode.InvalidHierarchy, "Main cannot be renamed and deleted domains cannot be renamed.", domainId);
            }

            domain.Name = name.Trim();
            AddAudit(state, actor, "DomainRenamed", state.ProjectId, domainId, domain.HeadRevisionId, domain.HeadRevisionId, "Succeeded");
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetActiveDomainAsync(Guid domainId, StackActor actor, CancellationToken cancellationToken = default)
    {
        Demand(actor, StackCapability.ViewSource, domainId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            StackDomainRecord selected = FindDomain(state, domainId);
            if (selected.IsDeleted)
            {
                throw Failure(StackFailureCode.DomainNotFound, "A deleted domain cannot become active.", domainId);
            }

            foreach (StackDomainRecord domain in state.Domains)
            {
                domain.IsActive = domain.Id == selected.Id;
            }

            state.ActiveDomainId = selected.Id;
            AddAudit(state, actor, "ActiveDomainChanged", state.ProjectId, selected.Id, selected.HeadRevisionId, selected.HeadRevisionId, "Succeeded");
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StackEffectiveTreeSnapshot> GetEffectiveTreeAsync(Guid domainId, StackActor actor, CancellationToken cancellationToken = default)
    {
        Demand(actor, StackCapability.ViewSource, domainId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            await CascadeAsync(state, FindDomain(state, state.MainDomainId), actor, cancellationToken).ConfigureAwait(false);
            StackDomainRecord domain = FindDomain(state, domainId);
            Guid revision = domain.HeadRevisionId ?? domain.BaseRevisionId;
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return new StackEffectiveTreeSnapshot(domain.Id, revision, CloneTree(BuildEffectiveTree(state, domain.Id)));
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task ApplyChangeAsync(Guid domainId, StackMutation mutation, StackActor actor, CancellationToken cancellationToken = default)
        => ApplyChangeCoreAsync(domainId, mutation, actor, null, cancellationToken);

    public Task ApplyObservedChangeAsync(StackPersistedSourceObservation observation, StackMutation mutation,
        StackActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(observation);
        ArgumentNullException.ThrowIfNull(mutation);
        if (mutation.Kind != StackMutationKind.Upsert)
            throw new ArgumentException("The observed text editing path accepts upserts only.", nameof(mutation));
        return ApplyChangeCoreAsync(observation.DomainId, mutation, actor, observation, cancellationToken);
    }

    private async Task ApplyChangeCoreAsync(Guid domainId, StackMutation mutation, StackActor actor,
        StackPersistedSourceObservation? observation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        Demand(actor, StackCapability.Contribute, domainId.ToString("D"));
        mutation = NormalizeMutation(mutation);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            if (observation is not null)
                await DemandObservedMutationAsync(observation, state, domainId, actor, cancellationToken).ConfigureAwait(false);
            await CascadeAsync(state, FindDomain(state, state.MainDomainId), actor, cancellationToken).ConfigureAwait(false);
            StackDomainRecord domain = FindDomain(state, domainId);
            EnsureWritableDomain(domain);
            EnsureMutationNotFrozen(state, domain, mutation);
            EnsureRootEditable(state, domain, mutation.Path);
            if (observation is not null)
            {
                var previous = observation.Tree.Files;
                var current = BuildEffectiveTree(state, domainId);
                if (!Equivalent(previous.GetValueOrDefault(mutation.Path), current.GetValueOrDefault(mutation.Path)))
                    throw Failure(StackFailureCode.RevisionConflict,
                        "Upstream reconciliation would change the reviewed file. Reconcile and reopen before editing.", domainId);
                if (state.Conflicts.Any(conflict => conflict.DomainId == domainId && !conflict.IsResolved &&
                    StringComparer.OrdinalIgnoreCase.Equals(conflict.Path, mutation.Path)))
                    throw Failure(StackFailureCode.ConflictUnresolved, "Resolve the source conflict before editing this file.", domainId);
            }
            ApplyWorkingMutation(domain, mutation);
            AddAudit(state, actor, "SourceChanged", state.ProjectId, domainId, domain.HeadRevisionId, domain.HeadRevisionId, "Succeeded", mutation.Path);
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Read-only comparison of committed changes against the immediate parent, not a merge authorization.</summary>
    public async Task<StackPromotionPreview> PreviewPromotionAsync(Guid domainId, StackActor actor,
        CancellationToken cancellationToken = default)
    {
        Demand(actor, StackCapability.ViewSource, domainId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            var source = FindDomain(state, domainId);
            if (source.IsDeleted || source.ParentId is not { } targetId)
                throw Failure(StackFailureCode.InvalidHierarchy, "Select an active Branch, Twig or Leaf with a parent.", domainId);
            var target = FindDomain(state, targetId);
            if (target.IsDeleted) throw Failure(StackFailureCode.InvalidHierarchy, "The parent domain is deleted.", target.Id);

            // Exclude the parent's working changes and the viewer's own staged drafts.
            var parent = target.BaseTree.Where(pair => pair.Value is not null)
                .ToDictionary(pair => pair.Key, pair => pair.Value!.Copy(), StringComparer.OrdinalIgnoreCase);
            foreach (var mutation in target.LocalChanges.Values)
                ApplyToTree(parent, NormalizeMutation(mutation));
            var targetWorking = target.WorkingChanges.Values.SelectMany(Touched)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unresolved = state.Conflicts.Where(row => !row.IsResolved &&
                (row.DomainId == target.Id || row.DomainId == source.Id)).Select(row => row.Path)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var rows = new List<StackPromotionPath>();
            var total = 0;
            foreach (var mutation in source.LocalChanges.Values.OrderBy(row => row.Path, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var paths = Touched(mutation).ToArray();
                var flags = new List<string>(5);
                if (paths.Any(path => !Equivalent(source.BaseTree.GetValueOrDefault(path), parent.GetValueOrDefault(path))))
                    flags.Add("Parent differs from source base");
                if (paths.Any(targetWorking.Contains)) flags.Add("Parent has an uncommitted edit");
                if (paths.Any(unresolved.Contains)) flags.Add("Unresolved conflict");
                if (paths.Any(path => ActiveFreeze(state, source, path) is not null || ActiveFreeze(state, target, path) is not null))
                    flags.Add("Active Freeze");
                if (state.Roots.Any(root => root.IsActive && IsDescendantOrSelf(state, target.Id, root.OwnerDomainId) &&
                    paths.Any(path => root.Paths.Any(owned => StackPath.IsWithin(path, owned)))))
                    flags.Add("Authoritative Root");
                total++;
                if (rows.Count < 100) rows.Add(new(mutation.Path, mutation.RenameTo, mutation.Kind, flags.AsReadOnly()));
            }
            return new(state.ProjectId, source.Id, source.Name, source.HeadRevisionId ?? source.BaseRevisionId,
                target.Id, target.Name, target.HeadRevisionId ?? target.BaseRevisionId, source.WorkingChanges.Count,
                total, rows.AsReadOnly());
        }
        finally { _gate.Release(); }

        static IEnumerable<string> Touched(StackMutation mutation) => mutation.RenameTo is { } destination
            ? [mutation.Path, destination] : [mutation.Path];
    }

    public Task<StackRevision> CreateCommitAsync(
        Guid domainId,
        string message,
        StackActor actor,
        IReadOnlyCollection<string>? changeSelection = null,
        CancellationToken cancellationToken = default)
        => CreateCommitCoreAsync(domainId, message, actor, changeSelection, null, cancellationToken);

    public Task<StackRevision> CreateObservedCommitAsync(StackPersistedSourceObservation observation,
        string message, StackActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(observation);
        return CreateCommitCoreAsync(observation.DomainId, message, actor, null, observation, cancellationToken);
    }

    /// <summary>The staged set uses the same receipt and conflict, root and freeze checks as a full commit.
    /// Snapshot the selection before entering any asynchronous admission or persistence path.</summary>
    public Task<StackRevision> CreateObservedSelectionCommitAsync(StackPersistedSourceObservation observation,
        string message, StackActor actor, IReadOnlyCollection<string> selectedPaths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(observation);
        ArgumentNullException.ThrowIfNull(selectedPaths);
        return CreateCommitCoreAsync(observation.DomainId, message, actor, selectedPaths.ToArray(), observation, cancellationToken);
    }

    private async Task<StackRevision> CreateCommitCoreAsync(Guid domainId, string message, StackActor actor,
        IReadOnlyCollection<string>? changeSelection, StackPersistedSourceObservation? observation, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Demand(actor, StackCapability.Contribute, domainId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            if (observation is not null)
                await DemandObservedMutationAsync(observation, state, domainId, actor, cancellationToken).ConfigureAwait(false);
            await CascadeAsync(state, FindDomain(state, state.MainDomainId), actor, cancellationToken).ConfigureAwait(false);
            StackDomainRecord domain = FindDomain(state, domainId);
            EnsureWritableDomain(domain);
            if (state.Conflicts.Any(conflict => conflict.DomainId == domainId && !conflict.IsResolved))
            {
                throw Failure(StackFailureCode.ConflictUnresolved, "A commit cannot include a domain with unresolved upstream conflicts.", domainId);
            }

            string[] selected = changeSelection is null
                ? domain.WorkingChanges.Keys.ToArray()
                : changeSelection.Select(StackPath.Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (selected.Length == 0)
            {
                throw Failure(StackFailureCode.RevisionConflict, "There are no eligible uncommitted changes to commit.", domainId);
            }

            foreach (string path in selected)
            {
                if (!domain.WorkingChanges.TryGetValue(path, out var change))
                {
                    throw Failure(StackFailureCode.RevisionConflict, $"The selected working change no longer exists: {path}.", domainId, retryable: true);
                }

                EnsureMutationNotFrozen(state, domain, change);
                EnsureRootEditable(state, domain, path);
                if (change.RenameTo is { } destination) EnsureRootEditable(state, domain, destination);
            }

            if (observation is not null && changeSelection is not null)
            {
                var ordered = StackWorkingSelection.Related(domain.WorkingChanges.Values, selected);
                if (!new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase).SetEquals(ordered))
                    throw Failure(StackFailureCode.RevisionConflict, "Stage the rename and all related edits together.", domainId);
                selected = ordered;
            }

            foreach (string path in selected)
            {
                StackMutation change = domain.WorkingChanges[path];
                domain.WorkingChanges.Remove(path);
                domain.LocalChanges[path] = change;
            }

            if (observation is not null && changeSelection is not null)
            {
                var reviewed = observation.Tree.Files;
                var projected = BuildEffectiveTree(state, domainId);
                if (reviewed.Count != projected.Count || reviewed.Any(pair => !Equivalent(pair.Value, projected.GetValueOrDefault(pair.Key))))
                    throw Failure(StackFailureCode.RevisionConflict, "The effective files changed. Refresh and review the staged files again.", domainId, retryable: true);
            }

            StackRevision revision = NewRevision(state, domain, actor, message.Trim(), selected);
            domain.HeadRevisionId = revision.Id;
            AddAudit(state, actor, "CommitCreated", state.ProjectId, domainId, revision.ParentRevisionId, revision.Id, "Succeeded");
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return revision;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StackDomainChanges> GetDomainChangesAsync(Guid domainId, StackActor actor, CancellationToken cancellationToken = default)
    {
        Demand(actor, StackCapability.ViewSource, domainId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            await CascadeAsync(state, FindDomain(state, state.MainDomainId), actor, cancellationToken).ConfigureAwait(false);
            StackDomainRecord domain = FindDomain(state, domainId);
            var effective = BuildEffectiveTree(state, domainId);
            var changes = DescribeDomainChanges(domain, effective);
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return changes;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static StackDomainChanges DescribeDomainChanges(StackDomainRecord domain, IReadOnlyDictionary<string, StackResource> effective)
    {
        var owned = new Dictionary<string, StackMutation>(domain.LocalChanges, StringComparer.OrdinalIgnoreCase);
        foreach (var mutation in domain.WorkingChanges.Values) owned[mutation.Path] = mutation;
        var totals = StackOwnedDeltaCalculator.Compute(domain.BaseTree,
            effective.ToDictionary(pair => pair.Key, pair => (StackResource?)pair.Value, StringComparer.OrdinalIgnoreCase), owned);
        StackMutation[] changes = domain.LocalChanges.Values.Concat(domain.WorkingChanges.Values)
            .OrderBy(static mutation => mutation.Path, StringComparer.OrdinalIgnoreCase)
            .Select(mutation => mutation with { Resource = mutation.Resource?.Copy() }).ToArray();
        return new StackDomainChanges(totals.Added, totals.Deleted, totals.Modified, totals.Renamed, changes);
    }

    public async Task<IReadOnlyList<StackConflict>> GetConflictsAsync(Guid? domainId, StackActor actor, CancellationToken cancellationToken = default)
    {
        Demand(actor, StackCapability.ViewSource, domainId?.ToString("D") ?? "project");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            return state.Conflicts.Where(conflict => domainId is null || conflict.DomainId == domainId).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<StackConflictProposal>> GetConflictProposalsAsync(StackActor actor, CancellationToken cancellationToken = default)
    {
        Demand(actor, StackCapability.ViewSource, "conflict-proposals");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            return state.ConflictProposals.ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ResolveConflictAsync(
        Guid conflictId,
        StackConflictResolutionAction action,
        StackResource? manualResource,
        bool completeMerge,
        StackActor actor,
        CancellationToken cancellationToken = default)
    {
        Demand(actor, StackCapability.Contribute, conflictId.ToString("D"));
        if (action == StackConflictResolutionAction.UseManualContent && manualResource is null)
        {
            throw new ArgumentNullException(nameof(manualResource));
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            StackConflict conflict = FindConflict(state, conflictId);
            if (conflict.IsResolved)
            {
                throw Failure(StackFailureCode.RevisionConflict, "This conflict has already been resolved.", conflictId);
            }

            StackDomainRecord domain = FindDomain(state, conflict.DomainId);
            EnsureRootEditable(state, domain, conflict.Path);
            EnsureNotFrozen(state, domain, conflict.Path);
            StackResource? chosen = action switch
            {
                StackConflictResolutionAction.KeepLocal => conflict.Local,
                StackConflictResolutionAction.TakeIncoming => conflict.Incoming,
                StackConflictResolutionAction.UseManualContent => manualResource!.Copy(),
                _ => throw new ArgumentOutOfRangeException(nameof(action)),
            };

            domain.BaseTree[conflict.Path] = conflict.Incoming?.Copy();
            domain.WorkingChanges[conflict.Path] = chosen is null
                ? new StackMutation(StackMutationKind.Delete, conflict.Path)
                : new StackMutation(StackMutationKind.Upsert, conflict.Path, chosen.Copy());
            conflict = conflict with { IsResolved = true, MergeCompleted = completeMerge };
            Replace(state.Conflicts, conflict);

            if (completeMerge)
            {
                StackMutation resolved = domain.WorkingChanges[conflict.Path];
                domain.WorkingChanges.Remove(conflict.Path);
                domain.LocalChanges[conflict.Path] = resolved;
                StackRevision revision = NewRevision(state, domain, actor, $"Resolve conflict: {conflict.Path}", [conflict.Path]);
                domain.HeadRevisionId = revision.Id;
                AddAudit(state, actor, "ConflictResolvedAndMerged", state.ProjectId, conflictId, conflict.BaseRevisionId, revision.Id, "Succeeded", conflict.Path);
            }
            else
            {
                AddAudit(state, actor, "ConflictResolvedWithoutMerge", state.ProjectId, conflictId, conflict.BaseRevisionId, domain.HeadRevisionId, "Succeeded", conflict.Path);
            }

            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StackConflictProposal> ProposeConflictResolutionAsync(
        Guid conflictId,
        string summary,
        StackResource? proposedResource,
        string proposedBy,
        StackActor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(summary);
        ArgumentException.ThrowIfNullOrWhiteSpace(proposedBy);
        Demand(actor, StackCapability.Contribute, conflictId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            StackConflict conflict = FindConflict(state, conflictId);
            if (conflict.IsResolved)
            {
                throw Failure(StackFailureCode.RevisionConflict, "A proposal cannot target an already resolved conflict.", conflictId);
            }

            var proposal = new StackConflictProposal(Guid.NewGuid(), conflictId, summary.Trim(), proposedResource?.Copy(), StackConflictProposalState.PendingReview, DateTimeOffset.UtcNow, proposedBy);
            state.ConflictProposals.Add(proposal);
            AddAudit(state, actor, "ConflictProposalCreated", state.ProjectId, proposal.Id, conflict.BaseRevisionId, conflict.IncomingRevisionId, "PendingReview");
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return proposal;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StackConflictProposalReview?> ReadConflictProposalReviewAsync(Guid domainId, Guid proposalId,
        StackActor actor, CancellationToken cancellationToken = default)
    {
        Demand(actor, StackCapability.ViewSource, domainId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            var proposal = state.ConflictProposals.SingleOrDefault(item => item.Id == proposalId && item.State == StackConflictProposalState.PendingReview);
            var conflict = proposal is null ? null : state.Conflicts.SingleOrDefault(item =>
                item.Id == proposal.ConflictId && item.DomainId == domainId && !item.IsResolved);
            if (proposal is null || conflict is null) return null;
            var domain = FindDomain(state, domainId);
            return new(conflict, proposal, domain.HeadRevisionId, ConflictProposalAcceptanceBlocker(state, domain, conflict));
        }
        finally { _gate.Release(); }
    }

    public async Task ReviewConflictProposalAsync(Guid proposalId, bool accept, bool merge, StackActor actor, CancellationToken cancellationToken = default)
    {
        await ReviewConflictProposalCoreAsync(proposalId, accept, merge, actor, null, cancellationToken).ConfigureAwait(false);
    }

    public Task<StackConflictProposalReviewOutcome> ReviewObservedConflictProposalAsync(StackConflictProposalReview observed,
        bool accept, bool merge, StackActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(observed);
        if (merge && !accept) throw new ArgumentException("Rejecting a proposal cannot also merge it.");
        return ReviewConflictProposalCoreAsync(observed.Proposal.Id, accept, merge, actor, observed, cancellationToken);
    }

    private async Task<StackConflictProposalReviewOutcome> ReviewConflictProposalCoreAsync(Guid proposalId, bool accept, bool merge,
        StackActor actor, StackConflictProposalReview? observed, CancellationToken cancellationToken)
    {
        Demand(actor, StackCapability.Contribute, proposalId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            var currentProposal = state.ConflictProposals.FirstOrDefault(item => item.Id == proposalId);
            if (observed is not null)
            {
                var currentConflict = currentProposal is null ? null : state.Conflicts.SingleOrDefault(item => item.Id == currentProposal.ConflictId);
                if (currentProposal is null || currentProposal.State != StackConflictProposalState.PendingReview ||
                    currentConflict is null || currentConflict.IsResolved || currentConflict.Id != observed.Conflict.Id ||
                    currentConflict.ProjectId != observed.Conflict.ProjectId || currentConflict.DomainId != observed.Conflict.DomainId ||
                    !StringComparer.Ordinal.Equals(currentConflict.Path, observed.Conflict.Path) ||
                    currentConflict.BaseRevisionId != observed.Conflict.BaseRevisionId || currentConflict.IncomingRevisionId != observed.Conflict.IncomingRevisionId ||
                    !Equivalent(currentConflict.Base, observed.Conflict.Base) || !Equivalent(currentConflict.Local, observed.Conflict.Local) ||
                    !Equivalent(currentConflict.Incoming, observed.Conflict.Incoming) ||
                    !Equivalent(currentProposal.ProposedResource, observed.Proposal.ProposedResource))
                    return new(null, "This exact conflict proposal is no longer pending. Refresh and review the current record.");

                var reviewedDomain = FindDomain(state, currentConflict.DomainId);
                if (reviewedDomain.IsDeleted || reviewedDomain.HeadRevisionId != observed.DomainHeadRevisionId)
                    return new(null, "The domain revision changed. Refresh and review the proposal again.");
                if (accept && ConflictProposalAcceptanceBlocker(state, reviewedDomain, currentConflict) is { } blocker)
                    return new(null, blocker);
            }
            var proposal = currentProposal ?? throw Failure(StackFailureCode.DomainNotFound, "The conflict proposal was not found.", proposalId);
            if (proposal.State != StackConflictProposalState.PendingReview)
                throw Failure(StackFailureCode.RevisionConflict, "The conflict proposal has already been reviewed.", proposalId);

            if (!accept)
            {
                Replace(state.ConflictProposals, proposal with { State = StackConflictProposalState.Rejected });
                AddAudit(state, actor, "ConflictProposalRejected", state.ProjectId, proposalId, null, null, "Rejected");
                await SaveAsync(state, cancellationToken).ConfigureAwait(false);
                return new(StackConflictProposalState.Rejected, null);
            }

            StackConflict conflict = FindConflict(state, proposal.ConflictId);
            if (conflict.IsResolved)
            {
                throw Failure(StackFailureCode.RevisionConflict, "The conflict changed after the proposal was prepared; create a new proposal for its current revision.", conflict.Id, retryable: true);
            }

            StackDomainRecord domain = FindDomain(state, conflict.DomainId);
            EnsureRootEditable(state, domain, conflict.Path);
            EnsureNotFrozen(state, domain, conflict.Path);
            domain.BaseTree[conflict.Path] = conflict.Incoming?.Copy();
            domain.WorkingChanges[conflict.Path] = proposal.ProposedResource is null
                ? new StackMutation(StackMutationKind.Delete, conflict.Path)
                : new StackMutation(StackMutationKind.Upsert, conflict.Path, proposal.ProposedResource.Copy());
            conflict = conflict with { IsResolved = true, MergeCompleted = merge };
            Replace(state.Conflicts, conflict);
            Replace(state.ConflictProposals, proposal with { State = merge ? StackConflictProposalState.AcceptedAndMerged : StackConflictProposalState.AcceptedWithoutMerge });

            if (merge)
            {
                StackMutation resolved = domain.WorkingChanges[conflict.Path];
                domain.WorkingChanges.Remove(conflict.Path);
                domain.LocalChanges[conflict.Path] = resolved;
                StackRevision revision = NewRevision(state, domain, actor, $"Accept conflict resolution: {conflict.Path}", [conflict.Path]);
                domain.HeadRevisionId = revision.Id;
                AddAudit(state, actor, "ConflictProposalAcceptedAndMerged", state.ProjectId, proposalId, conflict.BaseRevisionId, revision.Id, "Succeeded", conflict.Path);
            }
            else
            {
                AddAudit(state, actor, "ConflictProposalAcceptedWithoutMerge", state.ProjectId, proposalId, conflict.BaseRevisionId, domain.HeadRevisionId, "Succeeded", conflict.Path);
            }

            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return new(merge ? StackConflictProposalState.AcceptedAndMerged : StackConflictProposalState.AcceptedWithoutMerge, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string? ConflictProposalAcceptanceBlocker(StackManifest state, StackDomainRecord domain, StackConflict conflict)
    {
        if (ActiveFreeze(state, domain, conflict.Path) is not null)
            return "An active Freeze blocks this path. Rejecting the proposal does not edit source.";
        if (domain.IsDeleted) return "The reviewed domain is deleted.";
        try { EnsureRootEditable(state, domain, conflict.Path); }
        catch (StackFailureException failure) when (failure.Code == StackFailureCode.RootLocked) { return failure.Message; }
        if (!Equivalent(BuildEffectiveTree(state, domain.Id, includeUnresolvedConflicts: false).GetValueOrDefault(conflict.Path), conflict.Local) ||
            domain.ParentId is { } parent && !Equivalent(BuildEffectiveTree(state, parent).GetValueOrDefault(conflict.Path), conflict.Incoming))
            return "Local or incoming content has changed since this conflict was captured. This proposal cannot overwrite those changes.";
        return null;
    }

    public async Task<StackRoot> CreateRootAsync(Guid ownerDomainId, IEnumerable<string> paths, StackActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Demand(actor, StackCapability.ManageRoots, ownerDomainId.ToString("D"));
        string[] normalized = paths.Select(StackPath.Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (normalized.Length == 0)
        {
            throw new ArgumentException("A Root must protect at least one path.", nameof(paths));
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            FindDomain(state, ownerDomainId);
            if (normalized.Any(IsManagedPath))
            {
                throw new StackFailureException(StackFailureCode.InvalidPath, "Stack infrastructure cannot be registered as project source Roots.", string.Join(",", normalized));
            }

            var root = new StackRoot(Guid.NewGuid(), ownerDomainId, normalized, DateTimeOffset.UtcNow, actor.ActorId);
            state.Roots.Add(root);
            AddAudit(state, actor, "RootCreated", state.ProjectId, root.Id, null, null, "Succeeded", string.Join(",", normalized));
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return root;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StackRevision> UpdateRootAsync(Guid rootId, IEnumerable<StackMutation> changes, string message, StackActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Demand(actor, StackCapability.ManageRoots, rootId.ToString("D"));
        StackMutation[] normalized = changes.Select(NormalizeMutation).ToArray();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            StackRoot root = FindRoot(state, rootId);
            if (!root.IsActive)
            {
                throw Failure(StackFailureCode.RootLocked, "An inactive Root cannot be updated.", rootId);
            }

            if (normalized.Length == 0 || normalized.Any(change => !root.Paths.Any(path => StackPath.IsWithin(change.Path, path))))
            {
                throw Failure(StackFailureCode.RootLocked, "Root updates may change only paths explicitly protected by that Root.", rootId);
            }

            StackDomainRecord owner = FindDomain(state, root.OwnerDomainId);
            foreach (StackMutation change in normalized)
            {
                EnsureWritableDomain(owner);
                EnsureMutationNotFrozen(state, owner, change);
                owner.WorkingChanges[change.Path] = change;
            }

            StackRevision revision = CommitWorkingChanges(state, owner, normalized.Select(static change => change.Path).ToArray(), message, actor);
            AddAudit(state, actor, "RootUpdated", state.ProjectId, rootId, revision.ParentRevisionId, revision.Id, "Succeeded", string.Join(",", normalized.Select(static change => change.Path)));
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return revision;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StackSubroot> CreateSubrootAsync(
        Guid ownerDomainId,
        IEnumerable<Guid> rootIds,
        IEnumerable<string>? requiredChecks,
        int requiredApprovals,
        StackActor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rootIds);
        Demand(actor, StackCapability.ManageRoots, ownerDomainId.ToString("D"));
        if (requiredApprovals < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requiredApprovals));
        }

        Guid[] rootsToClaim = rootIds.Distinct().ToArray();
        if (rootsToClaim.Length == 0)
        {
            throw new ArgumentException("A Subroot must claim at least one Root.", nameof(rootIds));
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            StackDomainRecord owner = FindDomain(state, ownerDomainId);
            if (owner.Kind == StackDomainKind.Main)
            {
                throw Failure(StackFailureCode.InvalidHierarchy, "Main may contain Roots but cannot contain Subroots.", ownerDomainId);
            }

            foreach (Guid rootId in rootsToClaim)
            {
                StackRoot root = FindRoot(state, rootId);
                if (root.OwnerDomainId != ownerDomainId || !root.IsActive)
                {
                    throw Failure(StackFailureCode.RootClaimed, "A Subroot can claim only active Roots owned by its own domain.", rootId);
                }

                if (state.Subroots.Any(subroot => subroot.IsActive && subroot.RootIds.Contains(rootId)))
                {
                    throw Failure(StackFailureCode.RootClaimed, "This Root is already claimed by another active Subroot in the domain.", rootId);
                }
            }

            var subroot = new StackSubroot(Guid.NewGuid(), ownerDomainId, rootsToClaim, [],
                (requiredChecks ?? []).ToHashSet(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal), requiredApprovals,
                new HashSet<string>(StringComparer.Ordinal), false, DateTimeOffset.UtcNow, actor.ActorId);
            state.Subroots.Add(subroot);
            AddAudit(state, actor, "SubrootCreated", state.ProjectId, subroot.Id, owner.HeadRevisionId, owner.HeadRevisionId, "Succeeded");
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return subroot;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RecordSubrootChangesAsync(Guid subrootId, IEnumerable<StackMutation> changes, StackActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        Demand(actor, StackCapability.ManageRoots, subrootId.ToString("D"));
        StackMutation[] normalized = changes.Select(NormalizeMutation).ToArray();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            StackSubroot subroot = FindSubroot(state, subrootId);
            if (!subroot.IsActive)
            {
                throw Failure(StackFailureCode.RootClaimed, "An inactive Subroot cannot be edited.", subrootId);
            }

            foreach (StackMutation change in normalized)
            {
                EnsureMutationNotFrozen(state, FindDomain(state, subroot.OwnerDomainId), change);
                if (!subroot.RootIds.Select(id => FindRoot(state, id)).Any(root => root.Paths.Any(path => StackPath.IsWithin(change.Path, path))))
                {
                    throw Failure(StackFailureCode.RootLocked, "Subroot changes must remain inside Roots claimed by that Subroot.", subrootId);
                }
            }

            Replace(state.Subroots, subroot with { ProposedChanges = subroot.ProposedChanges.Concat(normalized).ToArray() });
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StackSubroot> RecordSubrootCheckAsync(Guid subrootId, string checkId, bool passed, StackActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(checkId);
        Demand(actor, StackCapability.ManageRoots, subrootId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            StackSubroot subroot = FindSubroot(state, subrootId);
            if (!subroot.RequiredChecks.Contains(checkId))
            {
                throw Failure(StackFailureCode.RequiredCheckFailed, "The check is not part of this Subroot's configured policy.", checkId);
            }

            var completed = subroot.CompletedChecks.ToHashSet(StringComparer.Ordinal);
            if (passed) completed.Add(checkId); else completed.Remove(checkId);
            subroot = subroot with { CompletedChecks = completed };
            Replace(state.Subroots, subroot);
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return subroot;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StackSubroot> ApproveSubrootAsync(Guid subrootId, StackActor reviewer, CancellationToken cancellationToken = default)
    {
        Demand(reviewer, StackCapability.ManageRoots, subrootId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            StackSubroot subroot = FindSubroot(state, subrootId);
            StackSubroot updated = subroot with { Approvals = subroot.Approvals.Append(reviewer.ActorId).ToHashSet(StringComparer.Ordinal) };
            Replace(state.Subroots, updated);
            AddAudit(state, reviewer, "SubrootApproved", state.ProjectId, subrootId, null, null, "Succeeded");
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StackRevision> CompleteSubrootAsync(Guid subrootId, string message, StackActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Demand(actor, StackCapability.ManageRoots, subrootId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            StackSubroot subroot = FindSubroot(state, subrootId);
            if (!subroot.IsActive || subroot.ProposedChanges.Count == 0)
            {
                throw Failure(StackFailureCode.RootClaimed, "Only an active Subroot with proposed Root changes can be completed.", subrootId);
            }

            if (subroot.HasUnresolvedConflicts || state.Conflicts.Any(conflict => conflict.DomainId == subroot.OwnerDomainId && !conflict.IsResolved)
                || subroot.CompletedChecks.Count != subroot.RequiredChecks.Count || subroot.Approvals.Count < subroot.RequiredApprovals)
            {
                throw Failure(StackFailureCode.RequiredCheckFailed, "The Subroot cannot complete until configured checks, conflict resolution and approvals pass.", subrootId);
            }

            foreach (StackMutation change in subroot.ProposedChanges)
            {
                if (!subroot.RootIds.Select(id => FindRoot(state, id)).Any(root => root.Paths.Any(path => StackPath.IsWithin(change.Path, path))))
                {
                    throw Failure(StackFailureCode.RootLocked, "The Subroot contains a change outside its claimed Roots.", change.Path);
                }
            }

            StackDomainRecord owner = FindDomain(state, subroot.OwnerDomainId);
            EnsureWritableDomain(owner);
            foreach (StackMutation change in subroot.ProposedChanges)
            {
                EnsureMutationNotFrozen(state, owner, change);
            }
            StackRevision revision = CommitMutations(state, owner, subroot.ProposedChanges, message, actor);
            Replace(state.Subroots, subroot with { IsActive = false });
            AddAudit(state, actor, "SubrootCompleted", state.ProjectId, subrootId, revision.ParentRevisionId, revision.Id, "Succeeded");
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return revision;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task AbandonSubrootAsync(Guid subrootId, StackActor actor, CancellationToken cancellationToken = default)
    {
        Demand(actor, StackCapability.ManageRoots, subrootId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            StackSubroot subroot = FindSubroot(state, subrootId);
            Replace(state.Subroots, subroot with { IsActive = false, ProposedChanges = [] });
            AddAudit(state, actor, "SubrootAbandoned", state.ProjectId, subrootId, null, null, "Succeeded");
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StackFreeze> CreateFreezeAsync(
        Guid targetDomainId,
        string? targetPath,
        IEnumerable<Guid> selectedDescendantDomainIds,
        string reason,
        DateTimeOffset? expiresAt,
        string? expiryCondition,
        StackActor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selectedDescendantDomainIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Demand(actor, StackCapability.ManageFreezes, targetDomainId.ToString("D"));
        if (targetPath is not null) targetPath = StackPath.Normalize(targetPath);
        if (expiresAt is not null && expiresAt <= _clock.GetUtcNow())
        {
            throw new ArgumentOutOfRangeException(nameof(expiresAt), "A Freeze expiry must be in the future.");
        }

        if (expiresAt is not null && !string.IsNullOrWhiteSpace(expiryCondition))
        {
            throw new ArgumentException("A Freeze uses either a time expiry or a condition expiry, not both.", nameof(expiryCondition));
        }

        Guid[] scope = selectedDescendantDomainIds.Distinct().ToArray();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            var target = FindDomain(state, targetDomainId);
            if (scope.Length == 0 || scope.Any(id => id == targetDomainId || !IsDescendant(state, id, targetDomainId)))
            {
                throw Failure(StackFailureCode.InvalidHierarchy, "A Freeze must explicitly select one or more strict descendants of its target domain.", targetDomainId);
            }

            var freeze = new StackFreeze(Guid.NewGuid(), targetDomainId, targetPath, scope.ToHashSet(), _clock.GetUtcNow(),
                actor.ActorId, reason.Trim(), expiresAt, expiryCondition?.Trim(), StackFreezeState.Active,
                target.HeadRevisionId ?? target.BaseRevisionId);
            state.Freezes.Add(freeze);
            AddAudit(state, actor, "FreezeCreated", state.ProjectId, freeze.Id, freeze.CreatedAtRevisionId, null, "Active", targetPath);
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return freeze;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ThawFreezeAsync(Guid freezeId, bool early, bool hasInProgressOperations, StackActor actor, CancellationToken cancellationToken = default)
    {
        Demand(actor, StackCapability.ManageFreezes, freezeId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            StackFreeze freeze = FindFreeze(state, freezeId);
            if (freeze.State != StackFreezeState.Active)
            {
                return;
            }

            if (!early && freeze.ExpiresAt is not null && _clock.GetUtcNow() < freeze.ExpiresAt)
            {
                throw Failure(StackFailureCode.PermissionDenied, "The Freeze has not reached its configured expiry time.", freezeId);
            }

            if (!early && freeze.ExpiresAt is null && !string.IsNullOrWhiteSpace(freeze.ExpiryCondition))
            {
                throw Failure(StackFailureCode.FreezeActive, "This Freeze expires only when its configured condition is satisfied.", freezeId);
            }

            if (!early && freeze.ExpiresAt is null && string.IsNullOrWhiteSpace(freeze.ExpiryCondition))
            {
                throw Failure(StackFailureCode.PermissionDenied, "This Freeze has no automatic expiry and requires an authorised early thaw.", freezeId);
            }

            if (hasInProgressOperations)
            {
                throw new StackFailureException(StackFailureCode.FreezeActive,
                    "The Freeze cannot expire or thaw until in-progress operations and queued upstream changes have been reconciled.", freezeId.ToString("D"), recoverable: true, retryable: true);
            }

            MaterializeFrozenUpstreamReview(state, freeze, actor);
            Replace(state.Freezes, freeze with { State = early ? StackFreezeState.Thawed : StackFreezeState.Expired });
            AddAudit(state, actor, early ? "FreezeThawed" : "FreezeExpired", state.ProjectId, freezeId, null, null, "Succeeded");
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ExpireFreezeOnConditionAsync(Guid freezeId, string satisfiedCondition, bool hasInProgressOperations, StackActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(satisfiedCondition);
        Demand(actor, StackCapability.ManageFreezes, freezeId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            StackFreeze freeze = FindFreeze(state, freezeId);
            if (freeze.State != StackFreezeState.Active || !StringComparer.Ordinal.Equals(freeze.ExpiryCondition, satisfiedCondition))
            {
                throw Failure(StackFailureCode.FreezeActive, "The supplied condition does not satisfy this active Freeze's expiry policy.", freezeId);
            }

            if (hasInProgressOperations)
            {
                throw new StackFailureException(StackFailureCode.FreezeActive,
                    "The Freeze condition is met, but editability remains locked until in-progress operations and queued upstream changes are reconciled.", freezeId.ToString("D"), recoverable: true, retryable: true);
            }

            MaterializeFrozenUpstreamReview(state, freeze, actor);
            Replace(state.Freezes, freeze with { State = StackFreezeState.Expired });
            AddAudit(state, actor, "FreezeExpired", state.ProjectId, freezeId, null, null, "ConditionSatisfied");
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StackDomainSnapshot> RestorePrunedDomainAsync(Guid domainId, StackActor actor, CancellationToken cancellationToken = default)
    {
        Demand(actor, StackCapability.CreateDomain, domainId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            StackDomainRecord domain = FindDomain(state, domainId);
            if (!domain.IsDeleted)
            {
                return ToSnapshot(domain);
            }

            TimeSpan retention = TimeSpan.FromTicks(state.DeletedRetentionTicks);
            if (domain.DeletedAt is null || DateTimeOffset.UtcNow - domain.DeletedAt > retention)
            {
                throw Failure(StackFailureCode.RestoreIncomplete, "The configured recovery retention period has elapsed.", domainId);
            }

            domain.IsDeleted = false;
            domain.DeletedAt = null;
            StackDomainRecord? parent = domain.ParentId is Guid parentId ? FindDomain(state, parentId) : null;
            parent?.ChildDomainIds.Add(domain.Id);
            AddAudit(state, actor, "DomainRestored", state.ProjectId, domain.Id, domain.HeadRevisionId, domain.HeadRevisionId, "Succeeded");
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return ToSnapshot(domain);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task PruneDomainAsync(Guid domainId, StackActor actor, CancellationToken cancellationToken = default)
    {
        Demand(actor, StackCapability.Prune, domainId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            StackDomainRecord domain = FindDomain(state, domainId);
            if (domain.Kind == StackDomainKind.Main)
            {
                throw Failure(StackFailureCode.InvalidHierarchy, "Main cannot be pruned.", domainId);
            }

            if (state.RequireTwoFactorForPrune && !actor.TwoFactorVerified)
            {
                throw Failure(StackFailureCode.PermissionDenied, "This project's prune policy requires a verified 2FA decision.", domainId);
            }

            if (domain.ChildDomainIds.Select(id => FindDomain(state, id)).Any(static child => !child.IsDeleted))
            {
                throw Failure(StackFailureCode.PurgeBlocked, "A domain with active descendants cannot be pruned until they are swept or pruned.", domainId);
            }

            if (state.Subroots.Any(subroot => subroot.IsActive && subroot.OwnerDomainId == domainId))
            {
                throw Failure(StackFailureCode.PurgeBlocked, "A domain with an active Subroot cannot be pruned.", domainId);
            }

            domain.IsDeleted = true;
            domain.DeletedAt = DateTimeOffset.UtcNow;
            domain.IsActive = false;
            if (domain.ParentId is Guid parentId) FindDomain(state, parentId).ChildDomainIds.Remove(domainId);
            if (state.ActiveDomainId == domainId) state.ActiveDomainId = state.MainDomainId;
            AddAudit(state, actor, "DomainPruned", state.ProjectId, domainId, domain.HeadRevisionId, domain.HeadRevisionId, "RecoverableDeleted");
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StackProjectSummary> GetProjectSummaryAsync(StackActor actor, CancellationToken cancellationToken = default)
    {
        Demand(actor, StackCapability.ViewSource, "project");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            return DescribeProject(state);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static StackProjectSummary DescribeProject(StackManifest state) => new(state.ProjectId, state.Name,
        state.StorageMode, state.AuthorityMode, state.ActiveDomainId ?? state.MainDomainId,
        state.Domains.Count(static domain => !domain.IsDeleted),
        state.Conflicts.Count(static conflict => !conflict.IsResolved),
        state.Freezes.Count(static freeze => freeze.State == StackFreezeState.Active), state.RevisionSequence);

    private async Task<StackDomainSnapshot> CreateExpectedChildAsync(Guid parentId, StackDomainKind expectedParentKind, string name, StackActor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Demand(actor, StackCapability.CreateDomain, parentId.ToString("D"));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            StackDomainRecord parent = FindDomain(state, parentId);
            if (parent.IsDeleted)
                throw Failure(StackFailureCode.DomainNotFound, "Deleted domains cannot own new development domains.", parentId);
            if (parent.Kind != expectedParentKind)
            {
                throw Failure(StackFailureCode.InvalidHierarchy, $"A {expectedParentKind} is required for this operation.", parentId);
            }

            StackDomainKind childKind = StackHierarchy.ChildKind(parent.Kind);
            var child = new StackDomainRecord
            {
                Id = Guid.NewGuid(),
                ProjectId = state.ProjectId,
                Name = name.Trim(),
                Kind = childKind,
                ParentId = parent.Id,
                BaseRevisionId = parent.HeadRevisionId ?? parent.BaseRevisionId,
                BaseTree = ToNullableTree(BuildEffectiveTree(state, parent.Id)),
            };
            parent.ChildDomainIds.Add(child.Id);
            state.Domains.Add(child);
            InheritActiveFreezes(state, child);
            AddAudit(state, actor, $"{childKind}Created", state.ProjectId, child.Id, parent.HeadRevisionId, child.BaseRevisionId, "Succeeded");
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return ToSnapshot(child);
        }
        finally
        {
            _gate.Release();
        }

    }

    // Persist inherited scope in the same atomic source operation as the new domain.
    // Enforcement and thaw reconciliation both read this set; a presentation-only
    // ancestry check would leave new descendants editable through other interfaces.
    private static void InheritActiveFreezes(StackManifest state, StackDomainRecord child)
    {
        var ancestry = new HashSet<Guid>();
        for (var parentId = child.ParentId; parentId is Guid id; parentId = FindDomain(state, id).ParentId)
        {
            if (!ancestry.Add(id))
                throw Failure(StackFailureCode.InvalidHierarchy, "A new domain cannot inherit a cyclic ancestry.", child.Id);
        }
        foreach (var freeze in state.Freezes)
            if (StackFreezeScope.InheritsOnNewDescendant(freeze, ancestry))
                freeze.DescendantDomainIds.Add(child.Id);
    }

    private async Task<StackManifest> GetStateAsync(CancellationToken cancellationToken)
    {
        if (_originalSourceNeedsReopen) throw new StackFailureException(StackFailureCode.RevisionConflict,
            "Reopen the original project source before continuing.", JsonFileStackProjectStore.ManifestRelativePath, recoverable: true, retryable: true);
        _manifest ??= await LoadOriginalStateAsync(cancellationToken).ConfigureAwait(false);
        if (_store is IStackOriginalSourceProjectStore original && _originalSourceRevision is not null)
            try { await original.ValidateOriginalRevisionAsync(_originalSourceRevision, cancellationToken).ConfigureAwait(false); }
            catch { _originalSourceNeedsReopen = true; throw; }
        ValidateProjectState(_manifest);
        byte[] cloneBytes = JsonSerializer.SerializeToUtf8Bytes(_manifest);
        return JsonSerializer.Deserialize<StackManifest>(cloneBytes)
            ?? throw new StackFailureException(StackFailureCode.SourceCorrupt, "The in-memory Stack manifest could not be copied for an atomic operation.", JsonFileStackProjectStore.ManifestRelativePath, recoverable: true);
    }

    private async Task<StackManifest> LoadOriginalStateAsync(CancellationToken cancellationToken)
    {
        if (_store is not IStackOriginalSourceProjectStore original) return await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
        var loaded = await original.LoadOriginalAsync(cancellationToken).ConfigureAwait(false);
        _originalSourceRevision = loaded.Revision;
        return loaded.Manifest;
    }

    private async Task SaveAsync(StackManifest state, CancellationToken cancellationToken)
    {
        try
        {
            if (_store is IStackOriginalSourceProjectStore original)
            {
                if (_originalSourceRevision is null) throw new StackFailureException(StackFailureCode.RevisionConflict,
                    "The original project source must be reopened before saving.", JsonFileStackProjectStore.ManifestRelativePath, recoverable: true);
                _originalSourceRevision = await original.SaveOriginalAsync(state, _originalSourceRevision, cancellationToken).ConfigureAwait(false);
            }
            else await _store.SaveAsync(state, cancellationToken).ConfigureAwait(false);
            _manifest = state;
        }
        catch
        {
            // No retry or candidate adoption after stale/partial/unknown publication.
            _originalSourceNeedsReopen = true; _manifest = null; _originalSourceRevision = null; throw;
        }
    }

    private async Task CascadeAsync(StackManifest state, StackDomainRecord parent, StackActor actor, CancellationToken cancellationToken)
    {
        foreach (Guid childId in parent.ChildDomainIds.ToArray())
        {
            StackDomainRecord child = FindDomain(state, childId);
            if (child.IsDeleted) continue;

            Dictionary<string, StackResource> incoming = BuildEffectiveTree(state, parent.Id);
            HashSet<string> previouslyUnresolved = state.Conflicts
                .Where(conflict => conflict.DomainId == child.Id && !conflict.IsResolved)
                .Select(static conflict => conflict.Path)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var changedPaths = child.BaseTree.Keys.Union(incoming.Keys, StringComparer.OrdinalIgnoreCase)
                .Where(path => !Equivalent(child.BaseTree.GetValueOrDefault(path), incoming.GetValueOrDefault(path)))
                .ToArray();

            var heldByFreeze = false;
            foreach (string path in changedPaths)
            {
                if (ActiveFreeze(state, child, path) is not null)
                { heldByFreeze = true; continue; }
                if (previouslyUnresolved.Contains(path)) continue;
                if (OwnsPath(child, path))
                {
                    var conflict = new StackConflict(Guid.NewGuid(), state.ProjectId, child.Id, path,
                        child.BaseTree.GetValueOrDefault(path)?.Copy(), BuildEffectiveTree(state, child.Id).GetValueOrDefault(path)?.Copy(),
                        incoming.GetValueOrDefault(path)?.Copy(), child.BaseRevisionId,
                        parent.HeadRevisionId ?? parent.BaseRevisionId, DateTimeOffset.UtcNow);
                    state.Conflicts.Add(conflict);
                    AddAudit(state, actor, "UpstreamConflictDetected", state.ProjectId, conflict.Id, conflict.BaseRevisionId, conflict.IncomingRevisionId, "Unresolved", path);
                    continue;
                }

                child.BaseTree[path] = incoming.GetValueOrDefault(path)?.Copy();
            }

            if (!heldByFreeze && (previouslyUnresolved.Count == 0 || changedPaths.All(path => !previouslyUnresolved.Contains(path))))
            {
                child.BaseRevisionId = parent.HeadRevisionId ?? parent.BaseRevisionId;
            }

            await CascadeAsync(state, child, actor, cancellationToken).ConfigureAwait(false);
        }
    }

    private static Dictionary<string, StackResource> BuildEffectiveTree(StackManifest state, Guid domainId, bool includeUnresolvedConflicts = true)
    {
        StackDomainRecord domain = FindDomain(state, domainId);
        var tree = new Dictionary<string, StackResource>(StringComparer.OrdinalIgnoreCase);
        foreach ((string path, StackResource? resource) in domain.BaseTree)
        {
            if (resource is not null) tree[path] = resource.Copy();
        }

        foreach (StackMutation mutation in domain.LocalChanges.Values.Concat(domain.WorkingChanges.Values))
        {
            ApplyToTree(tree, mutation);
        }

        if (!includeUnresolvedConflicts) return tree;
        foreach (StackConflict conflict in state.Conflicts.Where(conflict => conflict.DomainId == domainId && !conflict.IsResolved))
        {
            if (conflict.Local is null) tree.Remove(conflict.Path);
            else tree[conflict.Path] = conflict.Local.Copy();
        }

        return tree;
    }

    private static void ApplyToTree(IDictionary<string, StackResource> tree, StackMutation mutation)
    {
        switch (mutation.Kind)
        {
            case StackMutationKind.Upsert:
                tree[mutation.Path] = mutation.Resource!.Copy();
                break;
            case StackMutationKind.Delete:
                tree.Remove(mutation.Path);
                break;
            case StackMutationKind.Rename:
                StackResource? resource = mutation.Resource?.Copy() ?? (tree.TryGetValue(mutation.Path, out StackResource? existing) ? existing.Copy() : null);
                tree.Remove(mutation.Path);
                if (resource is not null) tree[mutation.RenameTo!] = resource;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mutation));
        }
    }

    private static StackMutation NormalizeMutation(StackMutation mutation)
    {
        string path = StackPath.Normalize(mutation.Path);
        switch (mutation.Kind)
        {
            case StackMutationKind.Upsert when mutation.Resource is null:
                throw new ArgumentException("An upsert requires resource content.", nameof(mutation));
            case StackMutationKind.Delete when mutation.Resource is not null:
                throw new ArgumentException("A delete cannot include replacement content.", nameof(mutation));
            case StackMutationKind.Rename when string.IsNullOrWhiteSpace(mutation.RenameTo):
                throw new ArgumentException("A rename requires a destination path.", nameof(mutation));
        }

        string? destination = mutation.RenameTo is null ? null : StackPath.Normalize(mutation.RenameTo);
        if (destination is not null && destination.Equals(path, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("A rename must change the path.", nameof(mutation));
        }

        return mutation with { Path = path, RenameTo = destination, Resource = mutation.Resource?.Copy() };
    }

    private static void ApplyWorkingMutation(StackDomainRecord domain, StackMutation mutation)
    {
        if (mutation.Kind == StackMutationKind.Rename)
        {
            domain.WorkingChanges[mutation.Path] = mutation;
        }
        else
        {
            domain.WorkingChanges[mutation.Path] = mutation;
        }
    }

    private static bool IsManagedPath(string path)
    {
        string first = StackPath.Normalize(path).Split('/')[0];
        return new[] { ".git", ".branches", ".source", ".roots" }.Contains(first, StringComparer.OrdinalIgnoreCase);
    }

    private static bool OwnsPath(StackDomainRecord domain, string path) =>
        domain.LocalChanges.ContainsKey(path) || domain.WorkingChanges.ContainsKey(path)
        || domain.LocalChanges.Values.Concat(domain.WorkingChanges.Values).Any(mutation =>
            mutation.Kind == StackMutationKind.Rename && StringComparer.OrdinalIgnoreCase.Equals(mutation.RenameTo, path));

    private static void EnsureRootEditable(StackManifest state, StackDomainRecord domain, string path)
    {
        foreach (StackRoot root in state.Roots.Where(static root => root.IsActive))
        {
            if (!IsDescendantOrSelf(state, domain.Id, root.OwnerDomainId)) continue;
            if (root.Paths.Any(rootPath => StackPath.IsWithin(path, rootPath)))
            {
                throw new StackFailureException(StackFailureCode.RootLocked,
                    "This path is protected by an authoritative Root. Update it through the owning Root/Subroot workflow.", path);
            }
        }
    }

    private static bool FreezeCovers(StackFreeze freeze, StackDomainRecord domain, string path) =>
        freeze.State == StackFreezeState.Active && freeze.DescendantDomainIds.Contains(domain.Id) &&
        (freeze.TargetPath is null || StackPath.IsWithin(path, freeze.TargetPath));

    private static StackFreeze? ActiveFreeze(StackManifest state, StackDomainRecord domain, string path,
        Guid? excluding = null) => state.Freezes.FirstOrDefault(freeze => freeze.Id != excluding && FreezeCovers(freeze, domain, path));

    private static void EnsureNotFrozen(StackManifest state, StackDomainRecord domain, string path)
    {
        if (ActiveFreeze(state, domain, path) is { } freeze)
            throw new StackFailureException(StackFailureCode.FreezeActive,
                "This resource is frozen. Expiry or thaw must revalidate held upstream changes before editing.",
                freeze.Id.ToString("D"), recoverable: true);
    }

    private static void EnsureMutationNotFrozen(StackManifest state, StackDomainRecord domain, StackMutation mutation)
    {
        EnsureNotFrozen(state, domain, mutation.Path);
        if (mutation.RenameTo is { } destination) EnsureNotFrozen(state, domain, destination);
    }

    // Recompare with the original owner now, not a stale queue of bytes. A held
    // delta becomes an explicit base/local/incoming review; thaw never applies it.
    private void MaterializeFrozenUpstreamReview(StackManifest state, StackFreeze freeze, StackActor actor)
    {
        foreach (var domain in state.Domains.Where(domain => !domain.IsDeleted && freeze.DescendantDomainIds.Contains(domain.Id)))
        {
            if (domain.ParentId is not { } parentId) continue;
            var parent = FindDomain(state, parentId);
            var incoming = BuildEffectiveTree(state, parentId);
            var local = BuildEffectiveTree(state, domain.Id);
            foreach (var path in domain.BaseTree.Keys.Union(incoming.Keys, StringComparer.OrdinalIgnoreCase))
            {
                if (!FreezeCovers(freeze, domain, path) || ActiveFreeze(state, domain, path, freeze.Id) is not null ||
                    Equivalent(domain.BaseTree.GetValueOrDefault(path), incoming.GetValueOrDefault(path)) ||
                    state.Conflicts.Any(conflict => conflict.DomainId == domain.Id && !conflict.IsResolved &&
                        StringComparer.OrdinalIgnoreCase.Equals(conflict.Path, path))) continue;
                var conflict = new StackConflict(Guid.NewGuid(), state.ProjectId, domain.Id, path,
                    domain.BaseTree.GetValueOrDefault(path)?.Copy(), local.GetValueOrDefault(path)?.Copy(),
                    incoming.GetValueOrDefault(path)?.Copy(), domain.BaseRevisionId,
                    parent.HeadRevisionId ?? parent.BaseRevisionId, _clock.GetUtcNow());
                state.Conflicts.Add(conflict);
                AddAudit(state, actor, "FrozenUpstreamReviewRequired", state.ProjectId, conflict.Id,
                    conflict.BaseRevisionId, conflict.IncomingRevisionId, "Unresolved", path);
            }
        }
    }

    private static StackRevision CommitMutations(StackManifest state, StackDomainRecord domain, IEnumerable<StackMutation> mutations, string message, StackActor actor)
    {
        string[] paths = [];
        foreach (StackMutation mutation in mutations)
        {
            StackMutation normalized = NormalizeMutation(mutation);
            domain.WorkingChanges[normalized.Path] = normalized;
            paths = [.. paths, normalized.Path];
        }

        return CommitWorkingChanges(state, domain, paths, message, actor);
    }

    private static StackRevision CommitWorkingChanges(StackManifest state, StackDomainRecord domain, IReadOnlyCollection<string> paths, string message, StackActor actor)
    {
        string[] canonicalPaths = paths.Select(StackPath.Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (string path in canonicalPaths)
        {
            if (!domain.WorkingChanges.Remove(path, out StackMutation? change))
            {
                throw Failure(StackFailureCode.RevisionConflict, "A selected change disappeared before the commit was written.", path, retryable: true);
            }

            domain.LocalChanges[path] = change;
        }

        StackRevision revision = NewRevision(state, domain, actor, message, canonicalPaths);
        domain.HeadRevisionId = revision.Id;
        return revision;
    }

    private static StackRevision NewRevision(StackManifest state, StackDomainRecord domain, StackActor actor, string message, IReadOnlyList<string> paths)
    {
        var revision = new StackRevision(Guid.NewGuid(), ++state.RevisionSequence, domain.Id, domain.HeadRevisionId ?? domain.BaseRevisionId,
            DateTimeOffset.UtcNow, actor.ActorId, message, paths.ToArray());
        state.Revisions.Add(revision);
        return revision;
    }

    private static void EnsureWritableDomain(StackDomainRecord domain)
    {
        if (domain.IsDeleted)
        {
            throw Failure(StackFailureCode.DomainNotFound, "Deleted domains are read-only until restored.", domain.Id);
        }
    }

    private static void Demand(StackActor? actor, StackCapability capability, string target)
    {
        if (actor is null || !actor.Can(capability))
        {
            throw new StackFailureException(StackFailureCode.PermissionDenied, $"The caller is not permitted to {capability} in Stack.", target);
        }
    }

    private static StackDomainRecord FindDomain(StackManifest state, Guid id) => state.Domains.FirstOrDefault(domain => domain.Id == id)
        ?? throw Failure(StackFailureCode.DomainNotFound, "The Stack domain was not found.", id);

    private static StackConflict FindConflict(StackManifest state, Guid id) => state.Conflicts.FirstOrDefault(conflict => conflict.Id == id)
        ?? throw Failure(StackFailureCode.DomainNotFound, "The Stack conflict was not found.", id);

    private static StackRoot FindRoot(StackManifest state, Guid id) => state.Roots.FirstOrDefault(root => root.Id == id)
        ?? throw Failure(StackFailureCode.RootLocked, "The Stack Root was not found.", id);

    private static StackSubroot FindSubroot(StackManifest state, Guid id) => state.Subroots.FirstOrDefault(subroot => subroot.Id == id)
        ?? throw Failure(StackFailureCode.RootClaimed, "The Stack Subroot was not found.", id);

    private static StackFreeze FindFreeze(StackManifest state, Guid id) => state.Freezes.FirstOrDefault(freeze => freeze.Id == id)
        ?? throw Failure(StackFailureCode.FreezeActive, "The Stack Freeze was not found.", id);

    private static void Replace<T>(List<T> items, T item) where T : class
    {
        int index = items.FindIndex(candidate => candidate switch
        {
            StackConflict conflict when item is StackConflict replacement => conflict.Id == replacement.Id,
            StackConflictProposal proposal when item is StackConflictProposal replacement => proposal.Id == replacement.Id,
            StackSubroot subroot when item is StackSubroot replacement => subroot.Id == replacement.Id,
            StackFreeze freeze when item is StackFreeze replacement => freeze.Id == replacement.Id,
            _ => ReferenceEquals(candidate, item),
        });
        if (index < 0) throw new InvalidOperationException("Cannot replace a Stack object that is not in its manifest.");
        items[index] = item;
    }

    private static void AddAudit(StackManifest state, StackActor actor, string action, Guid projectId, Guid? target, Guid? before, Guid? after, string outcome, string? detail = null)
    {
        state.Audit.Add(new StackAuditEntry(Guid.NewGuid(), DateTimeOffset.UtcNow, actor.ActorId, action, projectId, target, before, after, outcome, detail));
    }

    private static StackDomainSnapshot ToSnapshot(StackDomainRecord domain) => new(domain.Id, domain.ProjectId, domain.Name, domain.Kind,
        domain.ParentId, domain.BaseRevisionId, domain.HeadRevisionId, domain.IsActive, domain.IsDeleted,
        CloneNullableTree(domain.BaseTree), domain.LocalChanges.Values.Concat(domain.WorkingChanges.Values)
            .Select(change => change with { Resource = change.Resource?.Copy() }).ToArray())
    {
        WorkingChanges = domain.WorkingChanges.Values.OrderBy(change => change.Path, StringComparer.OrdinalIgnoreCase)
            .Select(change => change with { Resource = change.Resource?.Copy() }).ToArray(),
    };

    private static IReadOnlyDictionary<string, StackResource?> CloneNullableTree(IReadOnlyDictionary<string, StackResource?> source) =>
        source.ToDictionary(static pair => pair.Key, static pair => pair.Value?.Copy(), StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, StackResource?> ToNullableTree(IReadOnlyDictionary<string, StackResource> source) =>
        source.ToDictionary(static pair => pair.Key, static pair => (StackResource?)pair.Value.Copy(), StringComparer.OrdinalIgnoreCase);

    private static IReadOnlyDictionary<string, StackResource> CloneTree(IReadOnlyDictionary<string, StackResource> source) =>
        source.ToDictionary(static pair => pair.Key, static pair => pair.Value.Copy(), StringComparer.OrdinalIgnoreCase);

    private static bool Equivalent(StackResource? left, StackResource? right) =>
        left is null ? right is null : right is not null && left.Visibility == right.Visibility && left.IsBinary == right.IsBinary && left.Content.AsSpan().SequenceEqual(right.Content);

    private static bool IsDescendant(StackManifest state, Guid candidateId, Guid ancestorId) =>
        candidateId != ancestorId && IsDescendantOrSelf(state, candidateId, ancestorId);

    private static bool IsDescendantOrSelf(StackManifest state, Guid candidateId, Guid ancestorId)
    {
        StackDomainRecord? cursor = state.Domains.FirstOrDefault(domain => domain.Id == candidateId);
        while (cursor is not null)
        {
            if (cursor.Id == ancestorId) return true;
            cursor = cursor.ParentId is Guid parentId ? state.Domains.FirstOrDefault(domain => domain.Id == parentId) : null;
        }

        return false;
    }

    private static StackFailureException Failure(StackFailureCode code, string message, Guid target, bool retryable = false) =>
        new(code, message, target.ToString("D"), recoverable: false, retryable);

    private static StackFailureException Failure(StackFailureCode code, string message, string target, bool retryable = false) =>
        new(code, message, target, recoverable: false, retryable);

    private static void ValidateProjectState(StackManifest state)
    {
        if (state.SchemaVersion != StackManifest.CurrentSchemaVersion)
        {
            throw new StackFailureException(StackFailureCode.SchemaVersionUnsupported, "The loaded Stack manifest schema is not supported.", JsonFileStackProjectStore.ManifestRelativePath, recoverable: true);
        }

        if (state.Domains.Count(static domain => domain.Kind == StackDomainKind.Main) != 1 || state.Domains.All(domain => domain.Id != state.MainDomainId))
        {
            throw new StackFailureException(StackFailureCode.SourceCorrupt, "The project state has no valid unique Main domain.", JsonFileStackProjectStore.ManifestRelativePath, recoverable: true);
        }
    }
}

public sealed record StackProjectSummary(Guid ProjectId, string Name, StackStorageMode StorageMode, StackAuthorityMode AuthorityMode,
    Guid ActiveDomainId, int ActiveDomainCount, int UnresolvedConflictCount, int ActiveFreezeCount, long RevisionSequence);
