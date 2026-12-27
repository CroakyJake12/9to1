using System.Security.Cryptography;
using System.Text.Json;
using NineToOne.Cui.AI;

namespace Haven.Application;

/// <summary>Open Build target captured by the trusted host, never from model arguments.</summary>
public sealed record DeveloperAiTarget(
    Guid WorkspaceId,
    long WorkspaceRevision,
    Guid ProjectId,
    long ProjectRevision,
    Guid RootId,
    string? RepositoryBindingId,
    string? CurrentSourcePath,
    string? CurrentSourceRevision,
    bool HostAllowsWrites)
{
    public string? ProjectName { get; init; }

    // Bind responses to the whole target, including path, workspace, repository and draft.
    public ResourceScope MetadataScope() => new("dev.project", ProjectId.ToString("D"),
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this))), ResourceAccess.Read);
}

/// <summary>Only the registered owner can issue a valid observation of an open project.</summary>
public interface IDeveloperAiProjectRead : IOriginalCanonicalReadContext
{
    AuthenticatedResourceActor Actor { get; }
    DeveloperAiTarget Target { get; }
}

/// <summary>Supplies only project and editor metadata, without granting file access.</summary>
public sealed class DeveloperAppAiContext(
    Func<CancellationToken, ValueTask<IDeveloperAiProjectRead?>> currentTarget,
    ResourceAuthorizationService authorization) : IAppAiContext
{
    public async ValueTask<AppAiContextSnapshot> CaptureAsync(CancellationToken cancellationToken)
    {
        var read = await currentTarget(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Open a Build project first.");
        var target = read.Target;
        var actor = read.Actor;
        var scope = target.MetadataScope();
        if (target.WorkspaceId == Guid.Empty || target.ProjectId == Guid.Empty || target.RootId == Guid.Empty ||
            target.WorkspaceRevision < 1 || target.ProjectRevision < 1 || target.HostAllowsWrites ||
            read.OriginalScope != scope ||
            await authorization.AuthorizeOriginalReadForActorAsync(actor, read,
                "dev.project.open", [scope], cancellationToken).ConfigureAwait(false) != actor)
            throw new UnauthorizedAccessException("Build cannot inspect this project.");

        var semantic = JsonSerializer.SerializeToElement(new
        {
            target.ProjectName,
            target.ProjectRevision,
            target.CurrentSourcePath,
            target.CurrentSourceRevision,
            target.HostAllowsWrites
        });
        var name = string.IsNullOrWhiteSpace(target.ProjectName) ? "Build" : target.ProjectName;
        var file = target.CurrentSourcePath;
        return new("dev", "Developer.Workspace", target.ProjectId.ToString(),
            file is null ? name : name + " · " + file,
            file is null ? null : new("source-file", file, JsonSerializer.SerializeToElement(file)),
            new Dictionary<string, JsonElement> { ["Build"] = semantic }, AppAiDataSensitivity.UserContent,
            DateTimeOffset.UtcNow, scope.Revision, file is null ? [] : [file], "ReadOnly");
    }
}
