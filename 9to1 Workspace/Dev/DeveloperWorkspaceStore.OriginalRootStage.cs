using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;

namespace HavenOS.Apps.Dev;

public sealed partial class FileDeveloperWorkspaceStore : IDeveloperProjectOriginalRootWorkspaceDocumentStore
{
    // No production caller: the eventual native owner still needs a distinct
    // no-follow held physical writer and authenticated Home Dev-stage entry.
    // These internal primitives qualify canonical hidden metadata and CAS only.
    private sealed record RootOnlyWorkspaceStageDocument(int SchemaVersion, Guid SetupId, Guid FinalStep,
        DeveloperProjectSetupIntent Intent, DeveloperProjectSetupStepObservation StagedBinding, DeveloperWorkspace Workspace);

    internal sealed class OriginalRootWorkspaceStage(Guid workspaceId, Guid setupId, string sha256)
    {
        internal Guid WorkspaceId { get; } = workspaceId;
        internal Guid SetupId { get; } = setupId;
        internal string DocumentSha256 { get; } = sha256;
    }
    private readonly ConditionalWeakTable<OriginalRootWorkspaceStage, byte[]> _rootWorkspaceStageOutcomes = new();

    internal async Task<OriginalRootWorkspaceStage> StageOriginalRootWorkspaceDocumentAsync(
        DeveloperProjectSetupCheckpoint exactOriginalShape, Func<CancellationToken, ValueTask<bool>> verifyOriginalStageCurrent,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(exactOriginalShape);
        ArgumentNullException.ThrowIfNull(verifyOriginalStageCurrent);
        var intent = exactOriginalShape.Intent;
        var bytes = CreateOriginalRootWorkspaceStageDocument(exactOriginalShape);
        await DemandCurrent(token).ConfigureAwait(false);
        var acquired = await AcquireWriteLockAsync(intent.WorkspaceId, token).ConfigureAwait(false);
        if (acquired.Lock is not { } held) throw new IOException(acquired.Error?.Message ?? "The exact workspace metadata lock is unavailable.");
        await using var lease = held;
        var stagedPath = RootOnlyWorkspaceStagePath(intent.WorkspaceId);
        async Task BeforePublish(CancellationToken ct)
        {
            await DemandCurrent(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (File.Exists(GetWorkspacePath(intent.WorkspaceId)) || File.Exists(stagedPath))
                throw new IOException("An active or staged workspace already owns this workspace identity; do not replay.");
        }
        await BeforePublish(token).ConfigureAwait(false);
        await WriteAtomicWorkspaceBytesAsync(stagedPath, bytes, false, BeforePublish, token).ConfigureAwait(false);
        var readback = await ReadExactRootStageBytesAsync(stagedPath, bytes.Length, token).ConfigureAwait(false);
        await DemandCurrent(token).ConfigureAwait(false);
        if (!readback.AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException("The complete staged workspace readback differs from the original bytes.");
        var actual = new OriginalRootWorkspaceStage(intent.WorkspaceId, intent.SetupId,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        _rootWorkspaceStageOutcomes.Add(actual, bytes);
        return actual;

        async Task DemandCurrent(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!await verifyOriginalStageCurrent(ct).ConfigureAwait(false))
                throw new UnauthorizedAccessException("The original staged workspace owner is not current.");
        }
    }

    // Canonical serialization shared by the controlled store operation and the
    // future protected native owner. Creating these bytes provides no authority.
    byte[] IDeveloperProjectOriginalRootWorkspaceDocumentStore.EncodeAdmittedOriginalRootWorkspace(DeveloperProjectSetupCheckpoint admitted)
    {
        if (admitted.Revision != 6 || admitted.Observations.Length != 4 || admitted.Observations[3].State != DeveloperProjectSetupStepState.Admitted)
            throw new UnauthorizedAccessException("The exact admitted workspace stage is required.");
        var initial = admitted.Observations[3] with { State = DeveloperProjectSetupStepState.NotStarted };
        return CreateOriginalRootWorkspaceStageDocument(admitted with { Revision = 5, Observations = admitted.Observations.SetItem(3, initial) });
    }

    internal byte[] CreateOriginalRootWorkspaceStageDocument(DeveloperProjectSetupCheckpoint exactOriginalShape)
    {
        ArgumentNullException.ThrowIfNull(exactOriginalShape);
        var intent = exactOriginalShape.Intent;
        if (intent.Validate() is not null || intent.Mode != DeveloperProjectSetupMode.RegisterExistingRootOnly ||
            exactOriginalShape.Revision != 5 || exactOriginalShape.Observations.Length != 4 ||
            !exactOriginalShape.Observations.Select(row => row.StepId).SequenceEqual(intent.Steps.Select(step => step.StepId)) ||
            exactOriginalShape.Observations.Take(3).Any(row => row.State != DeveloperProjectSetupStepState.Acknowledged) ||
            exactOriginalShape.Observations[3].State != DeveloperProjectSetupStepState.NotStarted)
            throw new UnauthorizedAccessException("An exact original root-only setup shape after staged binding is required.");
        var staged = exactOriginalShape.Observations[2];
        if (staged.OriginalReceiptReference != "dev-original-root-binding:" + intent.Steps[2].StepId.ToString("N") ||
            staged.OriginalOutcomeDigest is not { Length: 64 } || !staged.OriginalOutcomeDigest.All(char.IsAsciiHexDigit))
            throw new UnauthorizedAccessException("Retain the exact original staged-bind checkpoint identity.");
        var root = new DeveloperWorkspaceRoot(intent.RootId, intent.OriginalExistingProjectRoot!);
        var workspace = DeveloperWorkspace.Create([root]) with
        {
            WorkspaceId = intent.WorkspaceId,
            Projects = [new(intent.ProjectId, "existing", intent.ProjectName, [intent.RootId], "unknown", null,
                "unconfigured", [], [], [], [], null)]
        };
        if (workspace.Validate() is { } message) throw new InvalidDataException(message);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new RootOnlyWorkspaceStageDocument(CurrentSchemaVersion,
            intent.SetupId, intent.Steps[3].StepId, intent, staged, workspace), JsonOptions);
        if (bytes.Length is 0 or > 1024 * 1024) throw new InvalidDataException("The original staged workspace exceeds its exact metadata bound.");
        return bytes;
    }

    internal async Task VerifyOriginalRootWorkspaceStageAsync(OriginalRootWorkspaceStage same, CancellationToken token)
    {
        if (!_rootWorkspaceStageOutcomes.TryGetValue(same, out var exact))
            throw new UnauthorizedAccessException("The same actually issued staged workspace outcome is required.");
        var actual = await ReadExactRootStageBytesAsync(RootOnlyWorkspaceStagePath(same.WorkspaceId), exact.Length, token).ConfigureAwait(false);
        if (!actual.AsSpan().SequenceEqual(exact)) throw new InvalidDataException("The original staged workspace was changed; preserve it for review.");
    }

    private string RootOnlyWorkspaceStagePath(Guid id) => Path.Combine(_workspaceDirectory, "." + id.ToString("N") + ".root-pending");

    private static async Task<byte[]> ReadExactRootStageBytesAsync(string path, int size, CancellationToken token)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length != size) throw new InvalidDataException("The actual staged workspace size differs from the original.");
        var bytes = new byte[size];
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (input.Length != size) throw new InvalidDataException("The staged workspace length changed while reading.");
        return bytes;
    }
}
