using System.Text.Json;
using Haven.Core.Media;
using System.Text.Json.Serialization;

namespace HavenOS.Apps.Motion;

// FileId is retained as an opaque Files identity; resolution is not available in this Motion-only lane.
public sealed record MotionAssetReference(Guid AssetId, string FileId, string? SourceRevisionID = null);

public sealed record MotionElement(
    Guid ElementId,
    Guid TrackId,
    Guid AssetId,
    long TimelineStart,
    long Duration,
    long SourceIn,
    long SourceOut,
    Guid? ProxyAssetId = null);

public sealed record MotionTrack(Guid TrackId, string Name, IReadOnlyList<MotionElement> Elements, bool Locked = false, bool Visible = true);

public sealed record MotionSequence(
    Guid SequenceId,
    int Width,
    int Height,
    int FrameRateNumerator,
    int FrameRateDenominator,
    IReadOnlyList<MotionTrack> VideoTracks, IReadOnlyList<MotionCaptionTrack>? CaptionTracks = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MotionMarker>? Markers = null);

public sealed record MotionProject(
    int SchemaVersion,
    Guid ProjectId,
    IReadOnlyList<MotionSequence> Sequences,
    IReadOnlyList<MotionAssetReference> AssetReferences,
    DateTimeOffset CreatedAt,
    DateTimeOffset ModifiedAt,
    long Revision)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MotionGeneratedSource? Generated { get; init; }
}

public sealed partial class MotionProjectStore
{
    private const int CurrentSchemaVersion = 2;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public MotionProject Create(string fileId, int width, int height, int frameRateNumerator, int frameRateDenominator)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);
        if (width <= 0 || height <= 0 || frameRateNumerator <= 0 || frameRateDenominator <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Sequence dimensions and frame rate must be positive.");

        var now = DateTimeOffset.UtcNow;
        var assetId = Guid.NewGuid();
        return new MotionProject(CurrentSchemaVersion, Guid.NewGuid(),
            [new MotionSequence(Guid.NewGuid(), width, height, frameRateNumerator, frameRateDenominator,
                [new MotionTrack(Guid.NewGuid(), "Video 1", [])])],
            [new MotionAssetReference(assetId, fileId)], now, now, 0);
    }

    public MotionProject Insert(MotionProject project, long expectedRevision, Guid sequenceId, Guid trackId,
        Guid assetId, long timelineStart, long sourceIn, long sourceOut)
    {
        Validate(project); EnsureRevision(project, expectedRevision);
        if (timelineStart < 0 || sourceIn < 0 || sourceOut <= sourceIn || timelineStart > long.MaxValue - (sourceOut - sourceIn))
            throw new ArgumentOutOfRangeException(nameof(timelineStart), "Timeline and source ranges must be non-negative and have positive duration.");
        if (!project.AssetReferences.Any(asset => asset.AssetId == assetId))
            throw new KeyNotFoundException("AssetNotFound");

        var sequenceIndex = IndexOf(project.Sequences, sequenceId, sequence => sequence.SequenceId, "SequenceNotFound");
        var sequence = project.Sequences[sequenceIndex];
        var trackIndex = IndexOf(sequence.VideoTracks, trackId, track => track.TrackId, "TrackNotFound");
        var track = sequence.VideoTracks[trackIndex];
        var element = new MotionElement(Guid.NewGuid(), trackId, assetId, timelineStart, sourceOut - sourceIn, sourceIn, sourceOut);
        EnsureEditable(track);
        var updatedTrack = track with { Elements = InsertAt(sequence, track, element) };
        var tracks = sequence.VideoTracks.ToArray();
        tracks[trackIndex] = updatedTrack;
        var sequences = project.Sequences.ToArray();
        sequences[sequenceIndex] = sequence with { VideoTracks = tracks };
        return project with { Sequences = sequences, Revision = checked(project.Revision + 1), ModifiedAt = DateTimeOffset.UtcNow };
    }

    public MotionProject Split(MotionProject project, long expectedRevision, Guid sequenceId, Guid elementId, long timelineTime)
    {
        Validate(project); EnsureRevision(project, expectedRevision);
        var sequenceIndex = IndexOf(project.Sequences, sequenceId, sequence => sequence.SequenceId, "SequenceNotFound");
        var sequence = project.Sequences[sequenceIndex];
        for (var trackIndex = 0; trackIndex < sequence.VideoTracks.Count; trackIndex++)
        {
            var track = sequence.VideoTracks[trackIndex];
            var elementIndex = IndexOfOrDefault(track.Elements, elementId, element => element.ElementId);
            if (elementIndex < 0) continue;
            EnsureEditable(track);
            var original = track.Elements[elementIndex];
            var offset = timelineTime - original.TimelineStart;
            if (offset <= 0 || offset >= original.Duration)
                throw new ArgumentOutOfRangeException(nameof(timelineTime), "Split must be strictly inside the element.");

            var split = MediaTimelineEdits.Split(ToShared(sequence, original), Timebase(sequence).At(timelineTime));
            var left = FromShared(original, split.Left);
            var right = FromShared(original, split.Right);
            var elements = track.Elements.ToArray();
            elements[elementIndex] = left;
            var updatedTrack = track with { Elements = elements.Append(right).OrderBy(item => item.TimelineStart).ToArray() };
            var tracks = sequence.VideoTracks.ToArray();
            tracks[trackIndex] = updatedTrack;
            var sequences = project.Sequences.ToArray();
            sequences[sequenceIndex] = sequence with { VideoTracks = tracks };
            return project with { Sequences = sequences, Revision = checked(project.Revision + 1), ModifiedAt = DateTimeOffset.UtcNow };
        }
        throw new KeyNotFoundException("ElementNotFound");
    }

    // Values are integral frames in the ORIGINAL sequence timebase, never pixels or seconds.
    // Source references and bytes remain canonical; these edits only alter timeline metadata.
    public MotionProject Move(MotionProject project, long expectedRevision, Guid sequenceId, Guid elementId, long timelineStart)
        => EditElement(project, expectedRevision, sequenceId, elementId, original =>
        {
            if (timelineStart < 0 || timelineStart > long.MaxValue - original.Duration)
                throw new ArgumentOutOfRangeException(nameof(timelineStart));
            return original with { TimelineStart = timelineStart };
        });

    public MotionProject Slip(MotionProject project, long expectedRevision, Guid sequenceId, Guid elementId, long sourceIn)
        => EditElement(project, expectedRevision, sequenceId, elementId, original =>
        {
            if (sourceIn < 0 || sourceIn > long.MaxValue - original.Duration)
                throw new ArgumentOutOfRangeException(nameof(sourceIn));
            return original with { SourceIn = sourceIn, SourceOut = sourceIn + original.Duration };
        });

    // Non-ripple trim narrows the original source range and preserves its timeline mapping.
    // Extending beyond the original range needs source-duration evidence and is deliberately rejected.
    public MotionProject Trim(MotionProject project, long expectedRevision, Guid sequenceId, Guid elementId, long sourceIn, long sourceOut)
        => EditElement(project, expectedRevision, sequenceId, elementId, original =>
        {
            if (sourceIn < original.SourceIn || sourceOut > original.SourceOut || sourceOut <= sourceIn)
                throw new ArgumentOutOfRangeException(nameof(sourceIn));
            return original with { TimelineStart = checked(original.TimelineStart + (sourceIn - original.SourceIn)),
                SourceIn = sourceIn, SourceOut = sourceOut, Duration = sourceOut - sourceIn };
        });

    private static MotionProject EditElement(MotionProject project, long expectedRevision, Guid sequenceId,
        Guid elementId, Func<MotionElement, MotionElement> edit)
    {
        Validate(project); EnsureRevision(project, expectedRevision);
        var sequenceIndex = IndexOf(project.Sequences, sequenceId, item => item.SequenceId, "SequenceNotFound");
        var sequence = project.Sequences[sequenceIndex];
        for (var i = 0; i < sequence.VideoTracks.Count; i++)
        {
            var track = sequence.VideoTracks[i];
            var index = IndexOfOrDefault(track.Elements, elementId, item => item.ElementId);
            if (index < 0) continue;
            EnsureEditable(track);
            var elements = track.Elements.ToArray(); elements[index] = edit(elements[index]);
            var tracks = sequence.VideoTracks.ToArray();
            tracks[i] = track with { Elements = elements.OrderBy(item => item.TimelineStart).ThenBy(item => item.ElementId).ToArray() };
            var sequences = project.Sequences.ToArray(); sequences[sequenceIndex] = sequence with { VideoTracks = tracks };
            var result = project with { Sequences = sequences, Revision = checked(project.Revision + 1), ModifiedAt = DateTimeOffset.UtcNow };
            Validate(result); return result;
        }
        throw new KeyNotFoundException("ElementNotFound");
    }

    public void Save(string path, MotionProject project, long expectedStoredRevision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Validate(project);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        var lockPath = fullPath + ".lock";
        using var projectLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var storedProject = File.Exists(fullPath) ? Load(fullPath) : null;
            var storedRevision = storedProject?.Revision ?? -1;
            if (storedRevision != expectedStoredRevision
                || (storedProject is null && project.Revision != 0)
                || (storedProject is not null
                    && (project.ProjectId != storedProject.ProjectId
                        || project.SchemaVersion != storedProject.SchemaVersion
                        || project.Revision != checked(expectedStoredRevision + 1))))
                throw new InvalidOperationException("RevisionConflict");
            // A legacy document is migrated only on an explicit successful edit/save. Keep its exact
            // original bytes beside the project before replacing it; loading alone never writes.
            if (storedProject is not null)
            {
                using var original = JsonDocument.Parse(File.ReadAllBytes(fullPath));
                if (original.RootElement.GetProperty("SchemaVersion").GetInt32() == 1)
                    File.Copy(fullPath, fullPath + ".schema1." + Guid.NewGuid().ToString("N") + ".backup", overwrite: false);
            }
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, project, JsonOptions);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    public MotionProject Load(string path)
    {
        using var stream = File.OpenRead(path);
        var project = JsonSerializer.Deserialize<MotionProject>(stream, JsonOptions)
            ?? throw new InvalidDataException("Project document is empty.");
        project = project.SchemaVersion switch
        {
            1 => project with { SchemaVersion = CurrentSchemaVersion },
            CurrentSchemaVersion => project,
            _ => throw new InvalidDataException($"Unsupported Motion project schema version {project.SchemaVersion}.")
        };
        Validate(project);
        return project;
    }

    public static void Validate(MotionProject project)
    {
        if (project.Sequences is null || project.AssetReferences is null
            || project.SchemaVersion != CurrentSchemaVersion || project.ProjectId == Guid.Empty || project.Revision < 0
            || project.Sequences.Count == 0 || project.Sequences.Any(sequence => sequence is null || sequence.SequenceId == Guid.Empty
                || sequence.VideoTracks is null || sequence.Width <= 0 || sequence.Height <= 0
                || sequence.FrameRateNumerator <= 0 || sequence.FrameRateDenominator <= 0))
            throw new InvalidDataException("Motion project identity, schema, revision, or sequence metadata is invalid.");
        if (project.AssetReferences.Any(asset => asset is null)) throw new InvalidDataException("Motion asset references cannot be null.");
        var assets = project.AssetReferences.Select(asset => asset.AssetId).ToHashSet();
        if (assets.Count != project.AssetReferences.Count || project.AssetReferences.Any(asset => asset.AssetId == Guid.Empty || string.IsNullOrWhiteSpace(asset.FileId)))
            throw new InvalidDataException("Motion asset references must have unique stable IDs and a canonical FileID.");
        if (project.Generated is { } generated)
        {
            // A local generated clip is not a Files import. No FileID or
            // authority to open an arbitrary path can be derived from it.
            generated.Validate(project);
            if (!assets.Add(generated.AssetId))
                throw new InvalidDataException("The generated source conflicts with a Files asset.");
        }
        var sequenceIds = new HashSet<Guid>();
        var trackIds = new HashSet<Guid>();
        var elementIds = new HashSet<Guid>();
        var captionIds = new HashSet<Guid>();
        var markerIds = new HashSet<Guid>();
        foreach (var sequence in project.Sequences)
        {
            if (!sequenceIds.Add(sequence.SequenceId)) throw new InvalidDataException("Sequence IDs must be unique.");
            foreach (var marker in sequence.Markers ?? [])
            {
                MotionMarkers.Validate(marker);
                if (!markerIds.Add(marker.MarkerId)) throw new InvalidDataException("Marker IDs must be globally unique.");
            }
            if ((sequence.Markers?.Count ?? 0) > MotionMarkers.MaximumMarkersPerSequence)
                throw new InvalidDataException("The sequence marker limit was exceeded.");
            foreach (var caption in sequence.CaptionTracks ?? [])
            {
                MotionCaptions.Validate(caption);
                if (!trackIds.Add(caption.TrackId) || caption.Cues.Any(c => !captionIds.Add(c.CueId)))
                    throw new InvalidDataException("Caption track and cue identities must be globally unique.");
            }
            foreach (var track in sequence.VideoTracks)
            {
                if (track is null || track.Elements is null || track.TrackId == Guid.Empty || !trackIds.Add(track.TrackId)) throw new InvalidDataException("Track IDs and element lists must be valid and unique.");
                foreach (var element in track.Elements)
                    if (element is null || element.TrackId != track.TrackId || element.ElementId == Guid.Empty || !elementIds.Add(element.ElementId) || !assets.Contains(element.AssetId)
                        || element.TimelineStart < 0 || element.Duration <= 0 || element.TimelineStart > long.MaxValue - element.Duration
                        || element.SourceIn < 0 || element.SourceOut <= element.SourceIn || element.SourceOut - element.SourceIn != element.Duration)
                        throw new InvalidDataException("Motion element identity, asset, or time ranges are invalid.");
            }
        }
    }

    private static void EnsureRevision(MotionProject project, long expectedRevision)
    {
        if (project.Revision != expectedRevision) throw new InvalidOperationException("RevisionConflict");
    }

    private static int IndexOf<T>(IReadOnlyList<T> values, Guid id, Func<T, Guid> getId, string error)
    {
        var index = IndexOfOrDefault(values, id, getId);
        return index >= 0 ? index : throw new KeyNotFoundException(error);
    }

    private static int IndexOfOrDefault<T>(IReadOnlyList<T> values, Guid id, Func<T, Guid> getId)
    {
        for (var index = 0; index < values.Count; index++) if (getId(values[index]) == id) return index;
        return -1;
    }
}
