using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>Explicitly retained Data revisions live beside their original.
/// Only the original profile can open one and only while Data still grants
/// access to the workbook. The ordinary current and recovery files never
/// change during a pin.</summary>
public sealed partial class DataWorkbookRepository : IDataPinnedWorkbookReader
{
    private string PinnedPath(DataArtifactReference source)
    {
        if (source.StoreID == Guid.Empty || source.WorkbookID == Guid.Empty || source.Version < 1 ||
            source.RevisionID == Guid.Empty) throw new InvalidDataException("A saved Data revision is required.");
        var folder = Path.Combine(WorkbookDirectory(source.WorkbookID), "pinned");
        DemandOrdinaryDirectory(folder);
        var path = Path.Combine(folder, source.RevisionID.ToString("N") + ".json");
        DemandOrdinaryFile(path);
        return path;
    }

    private static async Task DemandPinAccessAsync(DataArtifactReference source, IDataWorkbookCommitAdmission admission,
        DataWorkbookCommitPhase phase, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var context = new DataWorkbookCommitContext(source.StoreID, source.WorkbookID, source.Version, source.RevisionID, phase);
        if (!await admission.CheckAsync(context, token).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The Data source or its permissions changed.");
    }

    private static async Task<byte[]> ReadEditionAsync(string path, CancellationToken token)
    {
        DemandOrdinaryFile(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length is <= 0 or > MaximumWorkbookBytes)
            throw new InvalidDataException("The Data revision size is invalid.");
        var bytes = new byte[checked((int)stream.Length)];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (stream.Length != bytes.Length) throw new InvalidDataException("The Data revision changed.");
        return bytes;
    }

    private static DataWorkbook DecodeEdition(byte[] bytes, DataArtifactReference source)
    {
        var workbook = JsonSerializer.Deserialize<DataWorkbook>(bytes, JsonOptions);
        if (workbook is null || workbook.Id != source.WorkbookID || workbook.Version != source.Version ||
            workbook.RevisionId != source.RevisionID || workbook.SchemaVersion is < 1 or > DataWorkbook.CurrentSchemaVersion ||
            workbook.Recovery?.RecoveredFromBackup == true)
            throw new InvalidDataException("The Data revision does not match this link.");
        workbook.Normalize();
        if (workbook.RecordViews.Count == 0) throw new InvalidDataException("Choose a saved record view.");
        return workbook;
    }

    internal Task<DataPinnedRevision> RetainVersionAsync(DataArtifactReference source,
        IDataWorkbookCommitAdmission admission, CancellationToken token) => WithRootLeaseAsync(async () =>
    {
        await DemandPinAccessAsync(source, admission, DataWorkbookCommitPhase.Admission, token).ConfigureAwait(false);
        var path = PinnedPath(source);
        var original = Paths(source.WorkbookID).CurrentPath;
        var bytes = await ReadEditionAsync(original, token).ConfigureAwait(false);
        _ = DecodeEdition(bytes, source);
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        DemandOrdinaryDirectory(folder);
        var temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        var staged = false;
        try
        {
            var exists = File.Exists(path);
            if (!exists)
            {
                await using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    65536, FileOptions.Asynchronous | FileOptions.WriteThrough);
                staged = true;
                await stream.WriteAsync(bytes, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
                stream.Flush(true);
            }
            if (await FingerprintAsync(exists ? path : temporary, token).ConfigureAwait(false) != digest ||
                await FingerprintAsync(original, token).ConfigureAwait(false) != digest)
                throw new InvalidDataException("The saved and retained Data revisions differ.");
            await DemandPinAccessAsync(source, admission, DataWorkbookCommitPhase.Publication, token).ConfigureAwait(false);
            DemandOrdinaryDirectory(folder);
            token.ThrowIfCancellationRequested();
            if (!exists)
            {
                DemandOrdinaryFile(temporary);
                File.Move(temporary, path, overwrite: false);
                staged = false;
            }
            return new DataPinnedRevision(source, digest);
        }
        finally { if (staged) TryDelete(temporary); }
    }, token);

    public Task<DataWorkbook> LoadPinnedAsync(DataPinnedRevision pin, IDataWorkbookCommitAdmission admission,
        CancellationToken cancellationToken) => WithRootLeaseAsync(async () =>
    {
        var source = pin.Source;
        await DemandPinAccessAsync(source, admission, DataWorkbookCommitPhase.Admission, cancellationToken).ConfigureAwait(false);
        var bytes = await ReadEditionAsync(PinnedPath(source), cancellationToken).ConfigureAwait(false);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), pin.Digest, StringComparison.Ordinal))
            throw new InvalidDataException("The retained Data revision has changed.");
        var workbook = DecodeEdition(bytes, source);
        await DemandPinAccessAsync(source, admission, DataWorkbookCommitPhase.Publication, cancellationToken).ConfigureAwait(false);
        return workbook;
    }, cancellationToken);
}
