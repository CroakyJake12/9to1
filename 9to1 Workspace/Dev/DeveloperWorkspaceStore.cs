using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text.Json;
using Haven.Application;

namespace HavenOS.Apps.Dev;

public interface IDeveloperWorkspaceStore
{
    Task<DeveloperOperationResult<DeveloperWorkspace>> CreateAsync(DeveloperWorkspace workspace, CancellationToken cancellationToken = default);
    Task<DeveloperOperationResult<DeveloperWorkspace>> GetAsync(Guid workspaceId, CancellationToken cancellationToken = default);
    Task<DeveloperOperationResult<DeveloperWorkspace>> SaveAsync(DeveloperWorkspace workspace, long expectedRevision, CancellationToken cancellationToken = default);

    /// <summary>Enumerates the saved workspace identities in this store (metadata only; no READ or
    /// execution authority, never a grant). Stores without a census observe an empty set.</summary>
    Task<DeveloperOperationResult<IReadOnlyList<DeveloperWorkspace>>> ListAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(DeveloperOperationResult<IReadOnlyList<DeveloperWorkspace>>.Success(Array.Empty<DeveloperWorkspace>()));
}

/// <summary>
/// Versioned, atomic Dev workspace persistence. The host supplies its application-data root; the store never
/// writes workspace metadata into source folders and does not persist secrets or mutable display-name identity.
/// </summary>
public sealed partial class FileDeveloperWorkspaceStore : IDeveloperWorkspaceStore, IDeveloperOriginalWorkspaceSetupStore
{
    private const int CurrentSchemaVersion = 1;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _workspaceDirectory;
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _locks = new();

    public FileDeveloperWorkspaceStore(string applicationDataRoot, Func<IDeveloperRootPublicationReader>? originalRootPublications = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationDataRoot);
        _workspaceDirectory = Path.Combine(Path.GetFullPath(applicationDataRoot), "workspaces");
        _rootPublications = originalRootPublications;
    }

    public async Task<DeveloperOperationResult<DeveloperWorkspace>> CreateAsync(
        DeveloperWorkspace workspace,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        if (workspace.Validate() is { } validationError)
            return DeveloperOperationResult<DeveloperWorkspace>.Failure(
                DeveloperOperationErrorCode.InvalidInput, validationError, workspace.WorkspaceId.ToString("D"));

        var acquired = await AcquireWriteLockAsync(workspace.WorkspaceId, cancellationToken).ConfigureAwait(false);
        if (acquired.Error is not null) return DeveloperOperationResult<DeveloperWorkspace>.Failure(
            acquired.Error.Code, acquired.Error.Message, acquired.Error.TargetId,
            acquired.Error.Recoverable, acquired.Error.Retryable);
        await using var writeLock = acquired.Lock!;

        try
        {
            var path = GetWorkspacePath(workspace.WorkspaceId);
            if (File.Exists(path))
                return DeveloperOperationResult<DeveloperWorkspace>.Failure(
                    DeveloperOperationErrorCode.RevisionConflict,
                    "A workspace with this stable ID already exists.", workspace.WorkspaceId.ToString("D"));

            var created = workspace with { Revision = 1, ModifiedAt = workspace.CreatedAt };
            await WriteAsync(path, created, cancellationToken).ConfigureAwait(false);
            return DeveloperOperationResult<DeveloperWorkspace>.Success(created);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return StorageFailure<DeveloperWorkspace>(workspace.WorkspaceId, exception);
        }
    }

    public async Task<DeveloperOperationResult<DeveloperWorkspace>> GetAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default)
    {
        if (workspaceId == Guid.Empty)
            return DeveloperOperationResult<DeveloperWorkspace>.Failure(
                DeveloperOperationErrorCode.InvalidInput, "WorkspaceID cannot be empty.", string.Empty);

        try
        {
            var path = GetWorkspacePath(workspaceId);
            if (!File.Exists(path) && await ReadPublishedOriginalRootAsync(workspaceId, cancellationToken).ConfigureAwait(false) is { } accepted)
                return DeveloperOperationResult<DeveloperWorkspace>.Success(accepted);
            if (!File.Exists(path))
                return DeveloperOperationResult<DeveloperWorkspace>.Failure(
                    DeveloperOperationErrorCode.WorkspaceNotFound,
                    "The requested workspace does not exist.", workspaceId.ToString("D"));

            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var document = await JsonDocument.ParseAsync(input, cancellationToken: cancellationToken).ConfigureAwait(false);
            return DecodeOriginalDocument(document.RootElement, workspaceId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (FileNotFoundException)
        {
            return DeveloperOperationResult<DeveloperWorkspace>.Failure(
                DeveloperOperationErrorCode.WorkspaceNotFound,
                "The requested workspace does not exist.", workspaceId.ToString("D"));
        }
        catch (JsonException)
        {
            return DeveloperOperationResult<DeveloperWorkspace>.Failure(
                DeveloperOperationErrorCode.InvalidStoredData,
                "The workspace file is malformed and was left unchanged.", workspaceId.ToString("D"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return StorageFailure<DeveloperWorkspace>(workspaceId, exception);
        }
    }

    /// <summary>Enumerates the saved workspace metadata files in this store. It is an observation
    /// of once-created workspace identities only; it grants no READ, source-selection or execution
    /// authority. Unreadable/unsupported files are skipped so the view still lists the rest, but a
    /// stored workspace is never assumed current — callers re-read and revalidate a specific saved
    /// reference before opening it.</summary>
    public async Task<DeveloperOperationResult<IReadOnlyList<DeveloperWorkspace>>> ListAsync(CancellationToken cancellationToken = default)
    {
        string[] paths;
        try
        {
            if (!Directory.Exists(_workspaceDirectory)) return DeveloperOperationResult<IReadOnlyList<DeveloperWorkspace>>.Success(Array.Empty<DeveloperWorkspace>());
            paths = Directory.GetFiles(_workspaceDirectory, "*.json", SearchOption.TopDirectoryOnly);
            if (_rootPublications is not null)
                paths = [.. paths, .. Directory.GetFiles(_workspaceDirectory, ".*.root-pending", SearchOption.TopDirectoryOnly)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return StorageFailureList(exception);
        }
        var workspaces = new List<DeveloperWorkspace>();
        var seen = new HashSet<Guid>();
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Guid id;
            var filename = Path.GetFileName(path);
            var rootStage = filename.EndsWith(".root-pending", StringComparison.Ordinal);
            try { id = Guid.Parse(rootStage ? Path.GetFileNameWithoutExtension(filename)[1..] : Path.GetFileNameWithoutExtension(filename)); }
            catch (Exception) { continue; } // Save a non-workspace file; never treat it as a grant.
            try
            {
                if (seen.Contains(id)) continue;
                if (rootStage)
                {
                    var item = await GetAsync(id, cancellationToken).ConfigureAwait(false);
                    if (item.Succeeded && item.Value is not null && seen.Add(id)) workspaces.Add(item.Value);
                    continue;
                }
                await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                    16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                using var document = await JsonDocument.ParseAsync(input, cancellationToken: cancellationToken).ConfigureAwait(false);
                var decoded = DecodeOriginalDocument(document.RootElement, id);
                if (decoded.Succeeded && decoded.Value is not null && seen.Add(id)) workspaces.Add(decoded.Value);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception) { continue; }
        }
        return DeveloperOperationResult<IReadOnlyList<DeveloperWorkspace>>.Success(workspaces);
    }

    private static DeveloperOperationResult<IReadOnlyList<DeveloperWorkspace>> StorageFailureList(Exception exception) =>
        DeveloperOperationResult<IReadOnlyList<DeveloperWorkspace>>.Failure(DeveloperOperationErrorCode.StorageUnavailable,
            exception is UnauthorizedAccessException ? "Dev cannot access its workspace-data location." :
            "Dev could not read its workspace-data directory.", string.Empty, recoverable: true, retryable: exception is IOException);

    /// <summary>Decode already observed metadata with this store's maintained schema.
    /// This performs no IO and grants no READ, source-selection or execution authority.</summary>
    public static DeveloperOperationResult<DeveloperWorkspace> DecodeOriginalDocument(JsonElement document, Guid workspaceId)
    {
        var version = ReadSchemaVersion(document);
        if (version < 0)
            return DeveloperOperationResult<DeveloperWorkspace>.Failure(
                DeveloperOperationErrorCode.InvalidStoredData,
                "The workspace document is missing a valid schema version and was left unchanged.", workspaceId.ToString("D"));
        if (version != CurrentSchemaVersion)
            return DeveloperOperationResult<DeveloperWorkspace>.Failure(
                DeveloperOperationErrorCode.UnsupportedSchemaVersion,
                $"Workspace schema version {version} is not supported by this Dev build.", workspaceId.ToString("D"));

        var envelope = document.Deserialize<WorkspaceDocument>(JsonOptions);
        if (envelope?.Workspace is null)
            return DeveloperOperationResult<DeveloperWorkspace>.Failure(
                DeveloperOperationErrorCode.InvalidStoredData,
                "The workspace document does not contain a workspace.", workspaceId.ToString("D"));
        if (envelope.Workspace.WorkspaceId != workspaceId)
            return DeveloperOperationResult<DeveloperWorkspace>.Failure(
                DeveloperOperationErrorCode.InvalidStoredData,
                "The stored workspace identity does not match its storage key.", workspaceId.ToString("D"));
        if (envelope.Workspace.Validate() is { } error)
            return DeveloperOperationResult<DeveloperWorkspace>.Failure(
                DeveloperOperationErrorCode.InvalidStoredData, error, workspaceId.ToString("D"));

        if (!ValidDraftRecoveryCatalogue(envelope.DraftRecoveries, workspaceId))
            return DeveloperOperationResult<DeveloperWorkspace>.Failure(
                DeveloperOperationErrorCode.InvalidStoredData,
                "The protected draft-recovery catalogue is invalid and was left unchanged.", workspaceId.ToString("D"));

        return DeveloperOperationResult<DeveloperWorkspace>.Success(envelope.Workspace);
    }

    public async Task<DeveloperOperationResult<DeveloperWorkspace>> SaveAsync(
        DeveloperWorkspace workspace,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        if (workspace.Validate() is { } validationError)
            return DeveloperOperationResult<DeveloperWorkspace>.Failure(
                DeveloperOperationErrorCode.InvalidInput, validationError, workspace.WorkspaceId.ToString("D"));
        if (expectedRevision < 1)
            return DeveloperOperationResult<DeveloperWorkspace>.Failure(
                DeveloperOperationErrorCode.InvalidInput, "Expected revision must be positive.", workspace.WorkspaceId.ToString("D"));

        var acquired = await AcquireWriteLockAsync(workspace.WorkspaceId, cancellationToken).ConfigureAwait(false);
        if (acquired.Error is not null) return DeveloperOperationResult<DeveloperWorkspace>.Failure(
            acquired.Error.Code, acquired.Error.Message, acquired.Error.TargetId,
            acquired.Error.Recoverable, acquired.Error.Retryable);
        await using var writeLock = acquired.Lock!;

        try
        {
            var path = GetWorkspacePath(workspace.WorkspaceId);
            if (!File.Exists(path))
                return DeveloperOperationResult<DeveloperWorkspace>.Failure(
                    DeveloperOperationErrorCode.WorkspaceNotFound,
                    "The requested workspace does not exist.", workspace.WorkspaceId.ToString("D"));

            var currentResult = await ReadEditorDocumentAsync(workspace.WorkspaceId, cancellationToken).ConfigureAwait(false);
            if (!currentResult.Succeeded) return CopyEditorError<DeveloperWorkspace>(currentResult.Error!);
            var current = currentResult.Value!.Workspace;
            if (current.Revision != expectedRevision || workspace.CreatedAt != current.CreatedAt)
                return DeveloperOperationResult<DeveloperWorkspace>.Failure(
                    DeveloperOperationErrorCode.RevisionConflict,
                    "Workspace state changed since it was read. Reload before applying this update.",
                    workspace.WorkspaceId.ToString("D"), retryable: true);

            var updated = workspace with { Revision = checked(current.Revision + 1), CreatedAt = current.CreatedAt, ModifiedAt = DateTimeOffset.UtcNow };
            if (updated.Validate() is { } updatedValidation)
                return DeveloperOperationResult<DeveloperWorkspace>.Failure(
                    DeveloperOperationErrorCode.InvalidInput, updatedValidation, workspace.WorkspaceId.ToString("D"));
            await WriteAsync(path, updated, cancellationToken, currentResult.Value!.EditorSessions, currentResult.Value!.DraftRecoveries).ConfigureAwait(false);
            return DeveloperOperationResult<DeveloperWorkspace>.Success(updated);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or OverflowException)
        {
            return StorageFailure<DeveloperWorkspace>(workspace.WorkspaceId, exception);
        }
    }

    private async Task<(IAsyncDisposable? Lock, DeveloperOperationError? Error)> AcquireWriteLockAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        if (workspaceId == Guid.Empty)
            return (null, new DeveloperOperationError(DeveloperOperationErrorCode.InvalidInput,
                "WorkspaceID cannot be empty.", string.Empty, true, false));

        var admission = AcquireOriginalMetadataWriteAdmission(workspaceId);
        if (admission is null)
            return (null, new DeveloperOperationError(DeveloperOperationErrorCode.RevisionConflict,
                "A genuine manual Run is entering native Start. Workspace metadata was preserved; retry after that finite original settles.", workspaceId.ToString("D"), true, true));
        var processLock = _locks.GetOrAdd(workspaceId, static _ => new SemaphoreSlim(1, 1));
        var entered = false;
        try
        {
            await processLock.WaitAsync(cancellationToken).ConfigureAwait(false); entered = true;
            Directory.CreateDirectory(_workspaceDirectory);
            var lockPath = Path.Combine(_workspaceDirectory, workspaceId.ToString("N") + ".lock");
            var fileLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                1, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            return (new ReleasingFileLock(fileLock, processLock, admission), null);
        }
        catch (IOException)
        {
            if (entered) processLock.Release(); admission.Dispose();
            return (null, new DeveloperOperationError(DeveloperOperationErrorCode.RevisionConflict,
                "Another Dev process is updating this workspace. Reload and retry.", workspaceId.ToString("D"), true, true));
        }
        catch (UnauthorizedAccessException exception)
        {
            if (entered) processLock.Release(); admission.Dispose();
            return (null, new DeveloperOperationError(DeveloperOperationErrorCode.StorageUnavailable,
                SafeMessage(exception), workspaceId.ToString("D"), true, false));
        }
        catch
        {
            if (entered) processLock.Release(); admission.Dispose();
            throw;
        }
    }

    private string GetWorkspacePath(Guid workspaceId) =>
        Path.Combine(_workspaceDirectory, workspaceId.ToString("N") + ".json");

    private static Task WriteAsync(string path, DeveloperWorkspace workspace, CancellationToken cancellationToken,
        IReadOnlyList<DeveloperCleanEditorSession>? editorSessions = null,
        IReadOnlyList<DeveloperDraftRecoverySnapshot>? draftRecoveries = null) =>
        WriteEditorDocumentAsync(path, new WorkspaceDocument(CurrentSchemaVersion, workspace, editorSessions, draftRecoveries), cancellationToken);

    private static async Task WriteEditorDocumentAsync(string path, WorkspaceDocument document, CancellationToken cancellationToken,
        Action<ReadOnlyMemory<byte>>? observeOriginalSerializedDocument = null,
        Func<Action, CancellationToken, Task>? originalFinalPublication = null,
        bool overwrite = true)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);
        // All writers share the genuine native reader's one-MiB bound, including ordinary
        // workspace saves that now preserve protected recovery alongside clean metadata.
        if (bytes.Length > 1024 * 1024)
            throw new IOException("The canonical workspace document exceeds its native reader limit; prior state was preserved.");
        // Original metadata provenance observes THESE exact bytes before any write. This is
        // an internal finite validation callback, not a grant or a second physical writer.
        observeOriginalSerializedDocument?.Invoke(bytes.AsMemory());
        await WriteAtomicWorkspaceBytesAsync(path, bytes, overwrite, null, cancellationToken, originalFinalPublication).ConfigureAwait(false);
    }

    private static async Task WriteAtomicWorkspaceBytesAsync(string path, byte[] bytes, bool overwrite,
        Func<CancellationToken, Task>? demandBeforePublication, CancellationToken cancellationToken,
        Func<Action, CancellationToken, Task>? originalFinalPublication = null)
    {
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             16 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            if (demandBeforePublication is not null) await demandBeforePublication(cancellationToken).ConfigureAwait(false);
            if (originalFinalPublication is null) File.Move(temporaryPath, path, overwrite);
            else
            {
                var moved = false;
                await originalFinalPublication(() =>
                {
                    if (moved) throw new UnauthorizedAccessException("The original canonical metadata can publish only once.");
                    cancellationToken.ThrowIfCancellationRequested();
                    File.Move(temporaryPath, path, overwrite);
                    moved = true;
                }, cancellationToken).ConfigureAwait(false);
                if (!moved) throw new UnauthorizedAccessException("The original canonical metadata did not enter its final publication.");
            }
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private static int ReadSchemaVersion(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return -1;
        foreach (var property in root.EnumerateObject())
            if (string.Equals(property.Name, nameof(WorkspaceDocument.SchemaVersion), StringComparison.OrdinalIgnoreCase) &&
                property.Value.TryGetInt32(out var version)) return version;
        return -1;
    }

    private static DeveloperOperationResult<T> StorageFailure<T>(Guid workspaceId, Exception exception) =>
        DeveloperOperationResult<T>.Failure(DeveloperOperationErrorCode.StorageUnavailable,
            SafeMessage(exception), workspaceId.ToString("D"), recoverable: true, retryable: exception is IOException);

    private static string SafeMessage(Exception exception) =>
        exception is UnauthorizedAccessException ? "Dev cannot access its workspace-data location." :
        "Dev could not read or atomically save workspace state.";

    // Editor sessions are metadata only, in this SAME atomic document. Their independent CAS
    // generation does not change the workspace/project authority revision or registered route.
    private sealed record WorkspaceDocument(int SchemaVersion, DeveloperWorkspace Workspace,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        IReadOnlyList<DeveloperCleanEditorSession>? EditorSessions = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        IReadOnlyList<DeveloperDraftRecoverySnapshot>? DraftRecoveries = null);

    private sealed class ReleasingFileLock(FileStream file, SemaphoreSlim processLock, IDisposable admission) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            var errors = new List<Exception>();
            try { await file.DisposeAsync().ConfigureAwait(false); } catch (Exception error) { errors.Add(error); }
            try { processLock.Release(); } catch (Exception error) { errors.Add(error); }
            try { admission.Dispose(); } catch (Exception error) { errors.Add(error); }
            if (errors.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors.Count > 1) throw new AggregateException("Canonical metadata lock and independent admission cleanup failed.", errors);
        }
    }
}
