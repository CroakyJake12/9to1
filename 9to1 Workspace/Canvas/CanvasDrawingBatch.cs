using System.Text.Json;
using Haven.Application;
using HavenOS.Files;
using HavenOS.Home.Core;

namespace HavenOS.Apps.Canvas;

/// <summary>Frozen edits for the original Files item. The approved payload
/// contains the exact new blocks, removals, original target and ink commands.
/// User identity and authority come exclusively from the live Home broker.</summary>
public sealed class CanvasDrawingBatch
{
    internal sealed record Target(HostedItemId FileId, FilesRevisionId ExpectedFilesRevision,
        Guid ExpectedStoreId, Guid ArtifactId, Guid ExpectedArtifactRevision, IReadOnlyList<ResourceScope> Scopes)
    {
        internal static Target For(CanvasStrokeWriteIntent stroke) => new(stroke.FileId, stroke.ExpectedFilesRevision,
            stroke.ExpectedStoreId, stroke.ArtifactId, stroke.ExpectedArtifactRevision, stroke.Scopes);
    }

    private readonly JsonElement _arguments;
    internal Target Destination { get; }
    internal CanvasStrokeBatch? Ink { get; }
    internal Guid PageId { get; }
    internal IReadOnlyList<CanvasObject> Added { get; }
    internal IReadOnlyList<CanvasObject> Updated { get; }
    internal IReadOnlyList<Guid> Removed { get; }
    public IReadOnlyList<ResourceScope> Scopes => Destination.Scopes;
    public JsonElement Arguments => _arguments.Clone();
    public int Count => Added.Count + Updated.Count + Removed.Count + (Ink?.Count ?? 0);
    public string Description { get; }

    public CanvasDrawingBatch(HostedItemId fileId, FilesRevisionId revision, Guid storeId, Guid artifactId,
        Guid artifactRevision, Guid pageId, IReadOnlyList<CanvasObject> added, IReadOnlyList<CanvasObject> updated,
        IReadOnlyList<Guid> removed, CanvasStrokeBatch? ink)
    {
        if (fileId.Value == Guid.Empty || revision.Value == Guid.Empty || storeId == Guid.Empty ||
            artifactId == Guid.Empty || artifactRevision == Guid.Empty || pageId == Guid.Empty)
            throw new ArgumentException("Open the current drawing in Files.");
        var scopes = Array.AsReadOnly(new[] { new ResourceScope("files.item", fileId.ToString(), revision.ToString(), ResourceAccess.Write) });
        Destination = new(fileId, revision, storeId, artifactId, artifactRevision, scopes);
        PageId = pageId;
        Ink = ink;
        if (ink is not null && ink.Strokes.Any(item => item.FileId != fileId || item.ExpectedFilesRevision != revision ||
            item.ExpectedStoreId != storeId || item.ArtifactId != artifactId || item.ExpectedArtifactRevision != artifactRevision))
            throw new InvalidDataException("The drawing changed before the edits could be prepared.");

        var ids = new HashSet<Guid>();
        var total = 0;
        IReadOnlyList<CanvasObject> Freeze(IReadOnlyList<CanvasObject> input)
        {
            var values = new List<CanvasObject>();
            foreach (var block in input)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(block);
                if (bytes.Length > WorkTransfer.MaxBytes - total || ids.Count >= 512 || !ids.Add(block.ObjectId))
                    throw new InvalidDataException("Choose fewer or smaller drawing items.");
                total += bytes.Length;
                var copy = JsonSerializer.Deserialize<CanvasObject>(bytes) ?? throw new InvalidDataException("Missing drawing item.");
                _ = CanvasWorkContent.Read(copy);
                values.Add(copy);
            }
            return values.AsReadOnly();
        }
        Added = Freeze(added);
        Updated = Freeze(updated);
        var deleted = removed.Take(513).ToArray();
        if (deleted.Any(id => id == Guid.Empty || ids.Count >= 512 || !ids.Add(id)) ||
            ink is not null && ink.Strokes.Any(item => ids.Contains(item.OperationId)))
            throw new InvalidDataException("The selection contains conflicting edits.");
        Removed = Array.AsReadOnly(deleted);
        if (Count == 0) throw new InvalidOperationException("There are no changes to save.");
        if (ids.Count == 0 && ink is not null)
        {
            Description = "Add " + ink.Description + " to";
            _arguments = ink.Arguments;
            return;
        }

        var summary = new List<string>();
        if (Added.Count != 0) summary.Add("add " + Added.Count);
        if (Updated.Count != 0) summary.Add("edit " + Updated.Count);
        if (Removed.Count != 0) summary.Add("remove " + Removed.Count);
        if (ink is not null) summary.Add("draw " + ink.Count);
        Description = "Save " + Count + (Count == 1 ? " change" : " changes") + " (" + string.Join(", ", summary) + ") in";
        _arguments = JsonSerializer.SerializeToElement(new
        {
            operation = "drawing.edit", fileId = fileId.Value, expectedStoreId = storeId,
            expectedFilesRevision = revision.Value, artifactId, expectedArtifactRevision = artifactRevision, pageId,
            added = Added, updated = Updated, removed = Removed, strokes = ink?.Arguments
        }, JsonSerializerOptions.Web);
    }
}
