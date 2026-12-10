#if !ANDROID
using HavenOS.Apps.Dev;
using HavenOS.Apps.Stacks;
using HavenOS.Files.NativeHost;

namespace Haven.Desktop.Services;

internal sealed partial class NativeHomeRegisteredStackIdentitySource
{
    internal sealed record PreparedPhysicalBuildOpen(DeveloperProjectReference Project, Guid OriginalFilesStoreId,
        string ProfileId, string ActorId, Guid StacksProjectId, Guid StacksBranchId,
        Guid StacksRevisionId, long StacksRevisionSequence, DeveloperGitWorktreeIdentity ExpectedWorktree);

    /// <summary>Prepare the exact original Stacks/Build worktree handoff inputs. This is not
    /// authority to publish a native tab or to save a physical file. A receiver must perform its
    /// own native admission and revalidate this association at each physical effect.</summary>
    internal async Task<PreparedPhysicalBuildOpen?> PrepareOriginalPhysicalBuildOpenAsync(Proof proof,
        Guid selectedBranch, IDeveloperWorkspaceStore buildStore, FilesDeveloperOriginalSourceSelection buildSelections,
        DeveloperManualProjectProcessOwner gitOwner, Func<bool> selectionCurrent, Action<Action> actualCaller,
        CancellationToken cancellationToken = default)
    {
        DemandPhysicalSelection(proof, selectedBranch, selectionCurrent);
        var original = _issued.GetValue(proof, _ => throw new UnauthorizedAccessException());
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, original.Revocation);
        var token = linked.Token;
        var opened = await ObservePhysicalSourceAsync(proof, original, selectionCurrent, token).ConfigureAwait(false);
        var link = opened.Manifest.PhysicalBuildWorktreeLinks?.SingleOrDefault(value => value.StackBranchId == selectedBranch);
        var revision = ExactPhysicalSourceRevision(opened.Manifest, selectedBranch);
        if (link is null || revision is null || revision.Id != link.StackRevisionId ||
            revision.Sequence != link.StackRevisionSequence ||
            link.StackProjectId != proof.ProjectId || link.OriginalFilesStoreId != proof.StoreId ||
            link.OriginalStacksFolderId != proof.BackingFolderId)
            return null;
        var resolved = await ResolvePhysicalBuildAsync(buildStore, link.BuildWorkspaceId, link.BuildProjectId,
            link.BuildRootId, link.BuildRepositoryBindingId, token).ConfigureAwait(false);
        if (resolved is null || resolved.Repository?.CanonicalRepositoryId != link.CanonicalRepositoryId) return null;
        var identity = await ObserveRegisteredGitIdentityAsync(proof, buildStore, buildSelections, gitOwner,
            resolved, actualCaller, token).ConfigureAwait(false);
        if (identity is null || identity.FullReference != link.FullGitReference ||
            identity.CommitObjectId != link.GitCommitObjectId) return null;
        _ = await ObservePhysicalSourceAsync(proof, original, selectionCurrent, token).ConfigureAwait(false);
        return new(resolved.Reference, proof.StoreId, proof.ProfileId, proof.ActorId, proof.ProjectId, selectedBranch,
            revision.Id, revision.Sequence, identity);
    }

    /// <summary>Prepare a reviewed link from a genuine, explicitly picked registered Build
    /// project. The user's exact selected Git ref and concurrent native Git observation must
    /// agree. This does not claim the Stacks and Git contents are synchronised, and writes
    /// neither project. A dedicated Home write claim must authorise publishing the review.</summary>
    internal async Task<StackPhysicalBuildWorktreeLinkReview?> PrepareOriginalPhysicalBuildLinkReviewAsync(Proof proof,
        Guid selectedBranch, DeveloperProjectReference pickedProject, string pickedFullGitReference,
        IDeveloperWorkspaceStore buildStore, FilesDeveloperOriginalSourceSelection buildSelections,
        DeveloperManualProjectProcessOwner gitOwner, Func<bool> selectionCurrent, Action<Action> actualCaller,
        CancellationToken cancellationToken = default)
    {
        DemandPhysicalSelection(proof, selectedBranch, selectionCurrent);
        if (pickedProject.RepositoryBindingId is not { } bindingId ||
            string.IsNullOrWhiteSpace(pickedFullGitReference) ||
            pickedFullGitReference is "refs/heads/main" or "refs/heads/master") return null;
        var original = _issued.GetValue(proof, _ => throw new UnauthorizedAccessException());
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, original.Revocation);
        var token = linked.Token;
        var opened = await ObservePhysicalSourceAsync(proof, original, selectionCurrent, token).ConfigureAwait(false);
        var revision = ExactPhysicalSourceRevision(opened.Manifest, selectedBranch);
        if (revision is null || opened.Manifest.PhysicalBuildWorktreeLinks?.Any(link => link.StackBranchId == selectedBranch) == true)
            return null;
        var resolved = await ResolvePhysicalBuildAsync(buildStore, pickedProject.WorkspaceId, pickedProject.ProjectId,
            pickedProject.RootId, bindingId, token).ConfigureAwait(false);
        if (resolved is null || resolved.Reference != pickedProject || resolved.Repository is not { } repo) return null;
        var git = await ObserveRegisteredGitIdentityAsync(proof, buildStore, buildSelections, gitOwner,
            resolved, actualCaller, token).ConfigureAwait(false);
        if (git is null || git.FullReference != pickedFullGitReference ||
            (revision.GitCommitId is not null && revision.GitCommitId != git.CommitObjectId))
            return null;
        var link = new StackPhysicalBuildWorktreeLink(proof.ProjectId, selectedBranch, proof.StoreId,
            proof.BackingFolderId, pickedProject.WorkspaceId, pickedProject.ProjectId, pickedProject.RootId, bindingId,
            repo.CanonicalRepositoryId, git.FullReference, git.CommitObjectId, revision.Id, revision.Sequence);
        var checkedAgain = await ObservePhysicalSourceAsync(proof, original, selectionCurrent, token).ConfigureAwait(false);
        return await original.Store.CompareBorrowedPhysicalBuildLinkAsync(checkedAgain.Revision, link, token).ConfigureAwait(false);
    }

    private void DemandPhysicalSelection(Proof proof, Guid selectedBranch, Func<bool> current)
    {
        ArgumentNullException.ThrowIfNull(proof);
        ArgumentNullException.ThrowIfNull(current);
        if (selectedBranch == Guid.Empty || !_issued.TryGetValue(proof, out _))
            throw new UnauthorizedAccessException("Select a branch from the original registered Stacks project.");
    }

    private async Task<StackOriginalSourceLoad> ObservePhysicalSourceAsync(Proof proof, Original original,
        Func<bool> current, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!current()) throw new UnauthorizedAccessException("The selected Stacks branch changed.");
        await RevalidateAsync(proof, token).ConfigureAwait(false);
        var observed = await original.Store.LoadBorrowedOriginalAsync(token).ConfigureAwait(false);
        await original.Store.ValidateBorrowedOriginalRevisionPairAsync(observed.Revision, original.Pair, token).ConfigureAwait(false);
        if (!current()) throw new UnauthorizedAccessException("The selected Stacks branch changed.");
        return observed;
    }

    private static StackRevision? ExactPhysicalSourceRevision(StackManifest manifest, Guid selectedBranch)
    {
        var domain = manifest.Domains.SingleOrDefault(value => value.Id == selectedBranch && !value.IsDeleted);
        if (domain is null || domain.Kind == StackDomainKind.Main) return null;
        return manifest.Revisions.SingleOrDefault(value => value.Id == (domain.HeadRevisionId ?? domain.BaseRevisionId) &&
            value.DomainId == domain.Id);
    }

    private static async Task<DeveloperResolvedProject?> ResolvePhysicalBuildAsync(IDeveloperWorkspaceStore buildStore,
        Guid workspaceId, Guid projectId, Guid rootId, string bindingId, CancellationToken token)
    {
        var saved = await buildStore.GetAsync(workspaceId, token).ConfigureAwait(false);
        if (!saved.Succeeded || saved.Value is not { } workspace || workspace.Validate() is not null ||
            workspace.WorkspaceId != workspaceId) return null;
        var projects = workspace.Projects.Where(row => row.ProjectId == projectId).Take(2).ToArray();
        var roots = workspace.Roots.Where(row => row.RootId == rootId).Take(2).ToArray();
        var repositories = workspace.SourceControlBindings.Where(row => row.RootId == rootId).Take(2).ToArray();
        if (projects is not [var project] || roots is not [{ EnvironmentId: "local" } root] ||
            repositories is not [{ ProviderId: "git" } repository] || !project.RootIds.Contains(rootId) ||
            repository.BindingId != bindingId)
            return null;
        var reference = new DeveloperProjectReference(workspaceId, workspace.Revision, projectId, project.Revision, rootId, bindingId);
        return new(reference, workspace, project, root, repository);
    }

    private static async Task<DeveloperGitWorktreeIdentity?> ObserveRegisteredGitIdentityAsync(Proof proof,
        IDeveloperWorkspaceStore buildStore, FilesDeveloperOriginalSourceSelection buildSelections,
        DeveloperManualProjectProcessOwner gitOwner, DeveloperResolvedProject resolved,
        Action<Action> actualCaller, CancellationToken token)
    {
        if (!await buildSelections.ProbeOriginalRegisteredDirectoryAsync(proof.StoreId, resolved, false, token).ConfigureAwait(false))
            return null;
        var observed = await gitOwner.InspectOriginalGitWorktreeIdentityAsync(resolved, proof.StoreId, actualCaller, token).ConfigureAwait(false);
        var reference = resolved.Reference;
        var again = await ResolvePhysicalBuildAsync(buildStore, reference.WorkspaceId, reference.ProjectId,
            reference.RootId, resolved.Repository!.BindingId, token).ConfigureAwait(false);
        if (again is null || again.Reference != reference || again.Root != resolved.Root ||
            again.Repository != resolved.Repository ||
            !await buildSelections.ProbeOriginalRegisteredDirectoryAsync(proof.StoreId, again, false, token).ConfigureAwait(false))
            return null;
        if (resolved.Repository!.CanonicalRepositoryId.StartsWith("native-git:", StringComparison.Ordinal) &&
            observed.Identity?.NativeRepositoryId != resolved.Repository.CanonicalRepositoryId)
            return null;
        return observed.Identity;
    }
}
#endif
