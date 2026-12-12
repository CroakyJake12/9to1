using System.Text.Json;
using Haven.Application;
using NineToOne.Cui.AI;

namespace Haven.Application;

/// <summary>Current canonical open Build/Dev target captured by the trusted host, not model arguments.</summary>
public sealed record DeveloperAiTarget(
    Guid WorkspaceId,
    long WorkspaceRevision,
    Guid ProjectId,
    long ProjectRevision,
    Guid RootId,
    string? RepositoryBindingId,
    string? CurrentSourcePath,
    string? CurrentSourceRevision,
    bool HostAllowsWrites);

/// <summary>Permission-filtered semantic context for the shared Dulche coordinator.
/// Captures the actual open Build project/source revision and requires explicit authority.</summary>
public sealed class DeveloperAppAiContext(
    Func<CancellationToken, ValueTask<DeveloperAiTarget?>> currentTarget,
    ResourceAuthorizationService authorization) : IAppAiContext
{
    public async ValueTask<AppAiContextSnapshot> CaptureAsync(CancellationToken cancellationToken)
    {
        var target = await currentTarget(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("No canonical Build/Dev project is open.");

        if (target.WorkspaceId == Guid.Empty || target.ProjectId == Guid.Empty || target.RootId == Guid.Empty ||
            target.WorkspaceRevision < 1 || target.ProjectRevision < 1)
            throw new UnauthorizedAccessException("Build AI requires a committed canonical project identity and revision.");

        var scope = new ResourceScope("dev.project", target.ProjectId.ToString(), target.ProjectRevision.ToString(), ResourceAccess.Read);
        var actor = await authorization.AuthorizeAsync("dev.project.open", [scope], cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Build AI cannot inspect this project.");

        var current = await currentTarget(cancellationToken).ConfigureAwait(false);
        if (current is null || current.WorkspaceId != target.WorkspaceId || current.ProjectId != target.ProjectId ||
            current.RootId != target.RootId || current.WorkspaceRevision != target.WorkspaceRevision ||
            current.ProjectRevision != target.ProjectRevision || current.CurrentSourceRevision != target.CurrentSourceRevision ||
            current.HostAllowsWrites != target.HostAllowsWrites ||
            await authorization.AuthorizeAsync("dev.project.open", [scope], cancellationToken).ConfigureAwait(false) != actor)
            throw new UnauthorizedAccessException("Build target, revision or authority changed during context capture.");

        var semantic = JsonSerializer.SerializeToElement(new
        {
            target.WorkspaceId,
            target.WorkspaceRevision,
            target.ProjectId,
            target.ProjectRevision,
            target.RootId,
            target.RepositoryBindingId,
            target.CurrentSourcePath,
            target.CurrentSourceRevision,
            target.HostAllowsWrites,
        });

        return new("dev", "Developer.Workspace", target.ProjectId.ToString(),
            $"Build project {target.ProjectId} at revision {target.ProjectRevision}.",
            target.CurrentSourcePath is null ? null : new("source-file", target.CurrentSourcePath, JsonSerializer.SerializeToElement(target.CurrentSourcePath)),
            new Dictionary<string, JsonElement> { ["Build"] = semantic }, AppAiDataSensitivity.UserContent,
            DateTimeOffset.UtcNow, target.CurrentSourceRevision ?? target.ProjectRevision.ToString(),
            target.CurrentSourcePath is null ? [] : [target.CurrentSourcePath],
            target.HostAllowsWrites ? "Editable; AI mutations require separate Home-brokered typed actions" : "ReadOnly");
    }
}