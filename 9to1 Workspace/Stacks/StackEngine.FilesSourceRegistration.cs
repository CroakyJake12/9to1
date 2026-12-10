namespace HavenOS.Apps.Stacks;

public sealed partial class StackEngine
{
    /// <summary>
    /// Publish one exact Files/Build source registration into this project's manifest,
    /// using the existing writer fence and journal. Idempotent for the identical
    /// registration; a different registration for the same backing or source folder
    /// is refused. The owning host must supply genuine owned-write currentness
    /// (folder, binding and actor revalidation); this method grants no such authority.
    /// </summary>
    public async Task<StackFilesSourceRegistration> RegisterFilesSourceAsync(
        StackFilesSourceRegistration registration,
        StackActor actor,
        Func<CancellationToken, ValueTask<bool>>? originalWriteCurrent = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(actor);
        Demand(actor, StackCapability.ViewSource, "project");
        Demand(actor, StackCapability.Contribute, "project");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Demand(actor, StackCapability.ViewSource, "project");
            Demand(actor, StackCapability.Contribute, "project");
            StackManifest state = await GetStateAsync(cancellationToken).ConfigureAwait(false);
            if (!registration.IsValidForProject(state.ProjectId))
                throw Failure(StackFailureCode.SourceCorrupt,
                    "The Files source registration does not belong to this project.", "project");

            var existing = state.FilesSourceRegistrations ?? [];
            if (existing.Any(value => value == registration))
                return registration;
            if (existing.Any(value => value.BackingFolderId == registration.BackingFolderId ||
                    value.SourceFolderId == registration.SourceFolderId))
                throw Failure(StackFailureCode.RevisionConflict,
                    "This project already has a different Files source registration for that folder. Reopen and inspect before retrying.",
                    "project");

            if (originalWriteCurrent is not null && !await originalWriteCurrent(cancellationToken).ConfigureAwait(false))
                throw new UnauthorizedAccessException("The original Files source write is no longer current.");

            state.FilesSourceRegistrations = [.. existing, registration];
            AddAudit(state, actor, "FilesSourceRegistered", state.ProjectId, registration.BackingFolderId,
                null, null, "Succeeded", registration.SourceFolderId.ToString("D"));

            if (originalWriteCurrent is not null && !await originalWriteCurrent(cancellationToken).ConfigureAwait(false))
                throw new UnauthorizedAccessException("The original Files source write changed before publication.");

            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return registration;
        }
        finally { _gate.Release(); }
    }
}
