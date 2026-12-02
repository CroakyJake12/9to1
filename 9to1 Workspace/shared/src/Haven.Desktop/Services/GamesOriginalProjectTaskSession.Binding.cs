using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Games;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Services;

internal sealed partial class GamesOriginalProjectTaskSession
{
    private async Task Admit(DesktopOriginalWorkLifetime.Original original,
        GamesProjectTaskSelection selection, CancellationToken token)
    {
        await Acquire(original, () => _admitSelection(selection, token));
        _owners.DemandSame(); original.DemandPublication(); token.ThrowIfCancellationRequested();
    }

    private async Task<DeveloperResolvedProject> ResolveProjectAsync(DesktopOriginalWorkLifetime.Original original,
        GamesProjectTaskSelection selection, CancellationToken token)
    {
        var listed = await Acquire(original, () => _owners.Workspaces.ListAsync(token));
        if (!listed.Succeeded || listed.Value is null)
            throw new InvalidOperationException(listed.Error?.Message ?? "The saved developer project catalogue is unavailable.");
        var candidates = (from workspace in listed.Value
            from root in workspace.Roots
            where root.EnvironmentId == "local" && GamesProjectTaskContext.SameRoot(root.Location, selection.Project.Root)
            from project in workspace.Projects
            where project.RootIds.Contains(root.RootId)
            select new DeveloperProjectReference(workspace.WorkspaceId, workspace.Revision,
                project.ProjectId, project.Revision, root.RootId,
                workspace.SourceControlBindings.SingleOrDefault(binding => binding.RootId == root.RootId)?.BindingId)).ToArray();
        if (candidates.Length > 1)
            throw new InvalidOperationException("More than one saved developer project selects this folder. Resolve the project selection in Build before binding Games.");
        await Admit(original, selection, token);
        DeveloperProjectReference reference;
        if (candidates.Length == 1) reference = candidates[0];
        else
        {
            var register = _register ?? throw new NotSupportedException(
                "This folder is not a saved developer project and its original Files registration owner is unavailable. Register it through Build first.");
            reference = await Acquire(original, () => register(selection.Project.Root, token));
            // The maintained registration adapter keeps the actual outcome even when the
            // current Games source/profile changes while its existing review is displayed.
            await Admit(original, selection, token);
        }
        var resolved = await Acquire(original, () => _owners.Development.ResolveAsync(reference, token));
        if (!resolved.Succeeded || resolved.Value is null)
            throw new InvalidOperationException(resolved.Error?.Message ?? "The saved developer project could not be resolved.");
        if (!GamesProjectTaskContext.SameRoot(resolved.Value.Root.Location, selection.Project.Root)
            || resolved.Value.Root.EnvironmentId != "local")
            throw new UnauthorizedAccessException("The registered developer project selected a different Games root.");
        await Admit(original, selection, token);
        return resolved.Value;
    }

    private async Task RevalidateBindingAsync(DesktopOriginalWorkLifetime.Original original, Binding binding, CancellationToken token)
    {
        _owners.DemandSame();
        var resolved = await Acquire(original, () => _owners.Development.ResolveAsync(binding.Project.Reference, token));
        if (!resolved.Succeeded || resolved.Value is null
            || !GamesProjectTaskContext.SameRoot(resolved.Value.Root.Location, binding.Project.Root.Location))
            throw new InvalidOperationException("The saved developer project revision changed. Bind its current Games source again.");
        var containers = await Acquire(original, () => _owners.Containers.GetByModeAsync(HavenMode.Tasks, token));
        var actual = containers.SingleOrDefault(value => value.Id == binding.Container.Id);
        if (actual is null || actual != binding.Container)
            throw new InvalidOperationException("The original project Tasks container changed. Rebind before submitting; no existing task was retargeted.");
        GamesProjectTaskContainerBinding.DemandMatches(resolved.Value, actual);
    }

    private async Task<ITaskRunColdOriginalProjectInput> PrepareProjectInputAsync(
        DesktopOriginalWorkLifetime.Original original, Submission submission, CancellationToken token)
    {
        var source = _owners.ProjectInputs;
        var gate = new object();
        var retained = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        Task<ITaskRunColdOriginalProjectInput>? preparation = null;
        ITaskRunColdOriginalProjectInput? input = null;
        void Retain(Task actual) { ArgumentNullException.ThrowIfNull(actual); lock (gate) retained.Add(actual); }
        try
        {
            try
            {
                Scope(original, () => preparation = source.PrepareOriginalProjectInputWithinSourceAsync(
                    submission.Conversation, submission.Binding.Container,
                    JsonSerializer.Serialize(submission.Binding.Project.Reference),
                    callback => Scope(original, callback), Retain, token,
                    (requestId, actor, reviewToken) => _owners.PresentOriginalProjectReadAsync(requestId, actor,
                        () => Scope(original, submission.Request.Selection.PendingAdmission.DemandPending), reviewToken)));
            }
            catch (Exception cause) { original.Retain(cause); }
            if (preparation is null)
            {
                original.ThrowRetained();
                throw new InvalidOperationException("The original Home project input source supplied no preparation task.");
            }
            Retain(preparation); lock (gate) joined.Add(preparation);
            input = await original.AwaitAsync(preparation);
            submission.ProjectInput = input; // Keep a genuine late result before presentation checks.
        }
        finally
        {
            // The real source owns its short preparation leases. Join every retained raw
            // task independently; failure/cancellation never abandons another acquired child.
            while (true)
            {
                Task[] pending;
                lock (gate) pending = retained.Where(actual => joined.Add(actual)).ToArray();
                if (pending.Length == 0) break;
                foreach (var actual in pending)
                    try { await original.AwaitAsync(actual); }
                    catch (Exception cause) { original.Retain(cause); }
            }
        }
        original.ThrowRetained();
        if (input is null || preparation is null || !preparation.IsCompletedSuccessfully
            || !source.IsOwnedOriginalProjectInput(input) || !source.IsIssuedOriginalProjectInput(input)
            || !ReferenceEquals(input.OriginalConversation, submission.Conversation)
            || !ReferenceEquals(input.OriginalContainer, submission.Binding.Container)
            || !ReferenceEquals(input.OriginalPreparation, preparation))
            throw new UnauthorizedAccessException("The original Home source did not retain the same conversation, container and healthy project preparation.");
        var identity = input.OriginalIdentity; var reference = submission.Binding.Project.Reference;
        if (identity.WorkspaceId != reference.WorkspaceId || identity.ProjectId != reference.ProjectId
            || identity.RootId != reference.RootId || identity.WorkspaceRevision != reference.WorkspaceRevision
            || identity.ProjectRevision != reference.ProjectRevision || identity.RepositoryBindingId != reference.RepositoryBindingId
            || identity.ContainerId != submission.Binding.Container.Id
            || identity.OriginalProjectContextJson != JsonSerializer.Serialize(reference)
            || !GamesProjectTaskContext.SameRoot(identity.CanonicalRoot, submission.Request.Selection.Project.Root))
            throw new UnauthorizedAccessException("The issued original project input selected a different saved Games project identity.");
        return input;
    }
}
