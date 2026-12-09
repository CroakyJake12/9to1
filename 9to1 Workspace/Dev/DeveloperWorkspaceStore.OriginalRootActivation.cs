using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;

namespace HavenOS.Apps.Dev;

public sealed partial class FileDeveloperWorkspaceStore
{
    // A serialization boundary only. Caller must retain a current Home activation
    // entry and the exact native stage identities; these bytes grant no publication.
    byte[] IDeveloperProjectOriginalRootWorkspaceDocumentStore.EncodeOriginalRootWorkspaceForActivation(
        DeveloperProjectSetupCheckpoint settled, ReadOnlySpan<byte> exactHiddenWorkspace) =>
        EncodeOriginalRootWorkspaceForActivation(settled, exactHiddenWorkspace);

    internal byte[] EncodeOriginalRootWorkspaceForActivation(
        DeveloperProjectSetupCheckpoint settled, ReadOnlySpan<byte> exactHiddenWorkspace)
    {
        ArgumentNullException.ThrowIfNull(settled);
        var intent = settled.Intent;
        if (intent.Validate() is not null || intent.Mode != DeveloperProjectSetupMode.RegisterExistingRootOnly ||
            settled.Revision != 7 || settled.Observations.Length != 4 ||
            !settled.Observations.Select(value => value.StepId).SequenceEqual(intent.Steps.Select(value => value.StepId)) ||
            settled.Observations.Any(value => value.State != DeveloperProjectSetupStepState.Acknowledged || value.ErrorCode is not null) ||
            exactHiddenWorkspace.Length is < 1 or > 1024 * 1024)
            throw new UnauthorizedAccessException("The exact settled original registration and bounded hidden record are required.");

        var binding = settled.Observations[2];
        var saved = settled.Observations[3];
        if (binding.OriginalReceiptReference != "dev-original-root-binding:" + intent.Steps[2].StepId.ToString("N") ||
            binding.OriginalOutcomeDigest is not { Length: 64 } bindingDigest || !bindingDigest.All(char.IsAsciiHexDigit) ||
            saved.OriginalReceiptReference != "dev-original-root-workspace:" + intent.Steps[3].StepId.ToString("N") ||
            saved.OriginalOutcomeDigest is not { Length: 64 } savedDigest || !savedDigest.All(char.IsAsciiHexDigit) ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(exactHiddenWorkspace), Convert.FromHexString(savedDigest)))
            throw new UnauthorizedAccessException("The exact staged Files binding and Dev document receipts do not match.");

        var hidden = JsonSerializer.Deserialize<RootOnlyWorkspaceStageDocument>(exactHiddenWorkspace, JsonOptions);
        if (hidden is null || hidden.SchemaVersion != CurrentSchemaVersion || hidden.SetupId != intent.SetupId ||
            hidden.FinalStep != saved.StepId || hidden.Intent is null || hidden.Intent.Validate() is not null ||
            !string.Equals(hidden.Intent.Digest(), intent.Digest(), StringComparison.Ordinal) || hidden.StagedBinding != binding ||
            hidden.Workspace is not { } workspace || workspace.Validate() is not null ||
            workspace.CreatedAt == default || workspace.CreatedAt != workspace.ModifiedAt)
            throw new InvalidDataException("The hidden Build workspace does not match this original registration.");

        var canonical = CreateOriginalRootWorkspace(intent, workspace.CreatedAt);
        var expected = JsonSerializer.SerializeToUtf8Bytes(canonical, JsonOptions);
        var observed = JsonSerializer.SerializeToUtf8Bytes(workspace, JsonOptions);
        if (!expected.AsSpan().SequenceEqual(observed))
            throw new InvalidDataException("The staged workspace contains other changes or does not match the exact original project.");

        // Do not rename the hidden document: the genuine ordinary metadata has
        // a different envelope and does not contain staged review/receipt state.
        return JsonSerializer.SerializeToUtf8Bytes(new WorkspaceDocument(CurrentSchemaVersion, canonical), JsonOptions);
    }

    private static DeveloperWorkspace CreateOriginalRootWorkspace(DeveloperProjectSetupIntent intent, DateTimeOffset now)
    {
        var root = new DeveloperWorkspaceRoot(intent.RootId, intent.OriginalExistingProjectRoot!);
        return DeveloperWorkspace.Create([root], now) with
        {
            WorkspaceId = intent.WorkspaceId,
            Projects = [new(intent.ProjectId, "existing", intent.ProjectName, [intent.RootId], "unknown", null,
                "unconfigured", [], [], [], [], null)]
        };
    }
}
