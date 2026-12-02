using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;

namespace HavenOS.Apps.Flow;

public enum FlowOriginalOperationOutcome { PendingApproval, Rejected, Committed, NeedsRecovery }

/// <summary>An actual Files content acknowledgement or exact canonical observation.
/// Files metadata CAS, immutable content revision and the Flow owner GUID remain distinct.</summary>
public sealed record FlowOriginalFileCommit(HostedItemId FileId, FlowArtifact Artifact,
    FilesRevision Revision, FilesRevisionId CasRevisionId, Guid StoreId);

public sealed record FlowOriginalOperationResult(FlowOriginalOperationOutcome Outcome, string Code,
    string Message, FlowOriginalFileCommit? Commit = null, bool AuditRecorded = false);

/// <summary>One process-local reviewed value, issued only by its original Flow session.
/// The identity, source, action, proposed bytes and destination are fixed before Home admission.
/// Serializing its public observations cannot mint an original context or execution capability.</summary>
public sealed class FlowHomeFileIntent
{
    private readonly byte[] _bytes;
    private readonly JsonElement _arguments;
    internal FlowOriginalFileSession Origin { get; }
    internal NativeFilesWorkspace Workspace { get; }
    internal FilesWorkspaceDirectoryBinding Binding { get; }
    internal IOriginalCanonicalWriteContext WriteContext { get; }
    internal FilesArtifactSnapshot? ExpectedFile { get; }
    internal FlowArtifact? ExpectedArtifact { get; }
    internal FlowArtifact ProposedArtifact { get; }
    internal HomeProductivityContext? EditContext { get; }
    internal HomeProductivityAction? EditAction { get; }
    internal DateTimeOffset PreparedAt { get; }
    internal string RelativeContentReference { get; }
    internal ReadOnlyMemory<byte> CapturedBytes => _bytes;

    public const string TargetAppId = "flow";
    public Guid OperationId { get; }
    public HostedItemId FileId { get; }
    public Guid StoreId => Workspace.Configuration.StoreId;
    public Guid ArtifactId => ProposedArtifact.ArtifactId;
    public Guid RevisionId => ProposedArtifact.RevisionId;
    public bool IsCreate => ExpectedFile is null;
    public string ActionId => IsCreate ? "flow.file.create" : "flow.file.save";
    public string ContentHash { get; }
    public long SizeBytes => _bytes.LongLength;
    public JsonElement Arguments => _arguments.Clone();
    public IReadOnlyList<ResourceScope> Scopes { get; }

    internal FlowHomeFileIntent(FlowOriginalFileSession origin, NativeFilesWorkspace workspace,
        FilesWorkspaceDirectoryBinding binding, IOriginalCanonicalWriteContext writeContext,
        HostedItemId fileId, FlowArtifact proposed, FlowArtifactByteBudget budget,
        FilesArtifactSnapshot? expectedFile = null, FlowArtifact? expectedArtifact = null,
        HomeProductivityContext? editContext = null, HomeProductivityAction? editAction = null)
    {
        Origin = origin; Workspace = workspace; Binding = binding; WriteContext = writeContext;
        ExpectedFile = expectedFile; ExpectedArtifact = expectedArtifact;
        if (fileId.Value == Guid.Empty || workspace.Configuration.StoreId == Guid.Empty ||
            binding.FolderId.Value == Guid.Empty || binding.OwningAppId != TargetAppId ||
            binding.LocationId != workspace.Provider.Location.Id ||
            expectedFile is not null && (expectedArtifact is null || editAction is null) ||
            (expectedArtifact is null) != (editAction is null) || (editAction is null) != (editContext is null))
            throw new ArgumentException("Retain one complete original Flow create or selected-run save.");
        if (proposed.Title.IndexOfAny(['/', '\\', '\0']) >= 0)
            throw new ArgumentException("The Flow title cannot contain a path separator or null character.", nameof(proposed));
        _bytes = FlowArtifactCodec.Serialize(proposed, budget);
        ProposedArtifact = FlowArtifactCodec.Deserialize(_bytes, budget);
        FileId = fileId; OperationId = Guid.NewGuid(); PreparedAt = DateTimeOffset.UtcNow;
        ContentHash = Convert.ToHexString(SHA256.HashData(_bytes));
        RelativeContentReference = Path.Combine(".9to1-artifacts", fileId.ToString(), OperationId.ToString("N") + FlowArtifactCodec.FileExtension);
        EditContext = editContext is null ? null : editContext with
        {
            SelectedObjectIds = Array.AsReadOnly(editContext.SelectedObjectIds.ToArray()),
            SupportedObjectTypes = editContext.SupportedObjectTypes.ToFrozenSet(StringComparer.Ordinal)
        };
        EditAction = editAction is null ? null : editAction with
        { ObjectIds = Array.AsReadOnly(editAction.ObjectIds.ToArray()), Arguments = editAction.Arguments.Clone() };
        Scopes = Array.AsReadOnly(new[] { writeContext.OriginalScope });
        _arguments = JsonSerializer.SerializeToElement(new
        {
            operationId = OperationId, operation = IsCreate ? "artifact.create" : "text.run.text",
            fileId = fileId.Value, storeId = StoreId, folderId = binding.FolderId.Value,
            expectedFilesRevision = expectedFile?.Metadata.CurrentRevisionId?.Value,
            expectedArtifactRevision = expectedArtifact?.RevisionId,
            artifactId = ArtifactId, revisionId = RevisionId, title = proposed.Title,
            scope = writeContext.OriginalScope, action = EditAction,
            contentHash = ContentHash, sizeBytes = _bytes.LongLength
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    internal bool MatchesBytes(FlowArtifact artifact, FlowArtifactByteBudget budget) =>
        _bytes.AsSpan().SequenceEqual(FlowArtifactCodec.Serialize(artifact, budget));
}
