using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HavenOS.Apps.Motion;

public sealed class MotionMissingFrameException(Guid projectId, long revision, int index)
    : IOException($"Frame {index + 1} is missing.")
{
    public Guid ProjectId { get; } = projectId;
    public long Revision { get; } = revision;
    public int Index { get; } = index;
}

/// <summary>The local source is a bounded set of original PNG frames. No
/// external URI, cache path or Files grant is serialized into the document.</summary>
public sealed record MotionGeneratedSource(Guid AssetId, string Kind, string Prompt, string Ending, string Style,
    int Seed, string Engine, string Revision, string[] Hashes)
{
    public void Validate(MotionProject project)
    {
        if (AssetId == Guid.Empty || Kind is not ("title" or "prompt" or "sequence") || string.IsNullOrWhiteSpace(Prompt) ||
            Prompt.Length > 1500 || Ending is null or { Length: > 1500 } || string.IsNullOrWhiteSpace(Engine) ||
            string.IsNullOrWhiteSpace(Style) || string.IsNullOrWhiteSpace(Revision) ||
            Hashes is not { Length: >= 2 and <= 144 } || Hashes.Any(h => h is not { Length: 64 } || !h.All(Uri.IsHexDigit)) ||
            project.AssetReferences.Count != 0 || project.Sequences is not [{ VideoTracks: [{ Elements: [var clip] }] } seq] ||
            clip is null || clip.AssetId != AssetId || clip.SourceIn < 0 || clip.SourceOut > Hashes.Length ||
            clip.TimelineStart != 0 || clip.ProxyAssetId is not null || seq.FrameRateDenominator != 1 ||
            seq.FrameRateNumerator is < 4 or > 30 || seq.Width is < 128 or > 1280 || seq.Height is < 128 or > 720 ||
            seq.VideoTracks[0].Locked || !seq.VideoTracks[0].Visible || seq.CaptionTracks is { Count: > 0 })
            throw new InvalidDataException("Unsupported generated sequence. The original is unchanged.");
    }
}

public sealed partial class MotionProjectStore
{
    public MotionProject CreateGenerated(MotionGeneratedSource source, int width, int height, int fps)
    {
        var track = Guid.NewGuid();
        var clip = new MotionElement(Guid.NewGuid(), track, source.AssetId, 0, source.Hashes.Length, 0, source.Hashes.Length);
        var sequence = new MotionSequence(Guid.NewGuid(), width, height, fps, 1,
            [new MotionTrack(track, source.Kind switch { "title" => "Title", "sequence" => "Frames", _ => "Illustration" }, [clip])]);
        var now = DateTimeOffset.UtcNow;
        var project = new MotionProject(CurrentSchemaVersion, Guid.NewGuid(), [sequence], [], now, now, 0)
            { Generated = source };
        Validate(project);
        return project;
    }

    public MotionProject SetGeneratedRange(MotionProject project, long expected, int first, int last)
    {
        Validate(project); EnsureRevision(project, expected);
        if (project.Generated is null || first < 0 || last <= first || last > project.Generated.Hashes.Length)
            throw new ArgumentException("Choose a range within the original frames.");
        var seq = project.Sequences.Single();
        var track = seq.VideoTracks.Single();
        var changed = track.Elements.Single() with { SourceIn = first, SourceOut = last, Duration = last - first };
        return project with
        {
            Sequences = [seq with { VideoTracks = [track with { Elements = [changed] }] }],
            ModifiedAt = DateTimeOffset.UtcNow, Revision = checked(project.Revision + 1)
        };
    }
}

public sealed class MotionGeneratedProjects(string dataDirectory, string profileId)
{
    private readonly MotionProjectStore _store = new();
    private readonly string _root = Path.Combine(Path.GetFullPath(dataDirectory), "Motion",
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(profileId))));
    private const string Manifest = "sequence.9to1motion";

    private static void CheckPath(string path)
    {
        for (var dir = new DirectoryInfo(path); dir is not null; dir = dir.Parent)
            if (dir.LinkTarget is not null || dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Motion needs an unlinked local project directory.");
    }

    private static void CheckFrame(byte[] image, int width, int height)
    {
        if (image.Length is < 40 or > 4000000 || !image.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            BinaryPrimitives.ReadInt32BigEndian(image.AsSpan(16, 4)) != width ||
            BinaryPrimitives.ReadInt32BigEndian(image.AsSpan(20, 4)) != height)
            throw new InvalidDataException("One image does not match the sequence.");
    }

    public async Task<MotionEditSession> PublishAsync(MotionGeneratedSource description, int width, int height, int fps,
        IReadOnlyList<byte[]> frames, CancellationToken token)
    {
        if (frames.Count is < 2 or > 144) throw new ArgumentException("Choose a shorter sequence.");
        CheckPath(_root);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(_root);
        else Directory.CreateDirectory(_root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        CheckPath(_root);
        var stage = Path.Combine(_root, ".pending-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        var hashes = new string[frames.Count];
        long total = 0;
        try
        {
            for (var i = 0; i < frames.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                CheckFrame(frames[i], width, height);
                total += frames[i].Length;
                if (total > 201326592) throw new InvalidDataException("This sequence exceeds the local 192 MiB frame limit.");
                hashes[i] = Convert.ToHexString(SHA256.HashData(frames[i]));
                await using var output = new FileStream(Path.Combine(stage, $"{i:D4}.png"), FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 131072, FileOptions.Asynchronous | FileOptions.WriteThrough);
                await output.WriteAsync(frames[i].AsMemory(), token).ConfigureAwait(false);
                output.Flush(true);
            }
            var project = _store.CreateGenerated(description with { Hashes = hashes }, width, height, fps);
            _store.Save(Path.Combine(stage, Manifest), project, -1);
            token.ThrowIfCancellationRequested();
            var destination = Path.Combine(_root, project.ProjectId.ToString("N"));
            Directory.Move(stage, destination);
            return new MotionEditSession(_store, Path.Combine(destination, Manifest));
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }

    private string ProjectPath(Guid id)
    {
        var folder = Path.Combine(_root, id.ToString("N"));
        CheckPath(folder);
        var path = Path.Combine(folder, Manifest);
        if (new FileInfo(path) is not { Exists: true, LinkTarget: null, Length: > 0 and <= 262144 })
            throw new InvalidDataException("The sequence is missing or invalid.");
        return path;
    }

    public IReadOnlyList<MotionProject> Recent(CancellationToken token)
    {
        var result = new List<MotionProject>();
        CheckPath(_root);
        if (!Directory.Exists(_root)) return result;
        foreach (var folder in Directory.EnumerateDirectories(_root))
        {
            token.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out var id)) continue;
            try
            {
                var project = _store.Load(ProjectPath(id));
                if (project.ProjectId == id && project.Generated is not null) result.Add(project);
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
            { System.Diagnostics.Trace.TraceWarning("An unreadable Motion project was preserved."); }
        }
        return result.OrderByDescending(p => p.ModifiedAt).Take(100).ToArray();
    }

    public async Task<(MotionEditSession Session, byte[][] Frames)> OpenAsync(Guid id, CancellationToken token)
    {
        var path = ProjectPath(id);
        var session = new MotionEditSession(_store, path);
        if (session.Project.ProjectId != id || session.Project.Generated is not { } source)
            throw new InvalidDataException("The selected Motion source changed.");
        var seq = session.Project.Sequences.Single();
        var frames = new byte[source.Hashes.Length][];
        long total = 0;
        for (var i = 0; i < frames.Length; i++)
        {
            var item = Path.Combine(Path.GetDirectoryName(path)!, $"{i:D4}.png");
            var info = new FileInfo(item);
            if (!info.Exists && info.LinkTarget is null)
                throw new MotionMissingFrameException(id, session.Project.Revision, i);
            if (info is not { Exists: true, LinkTarget: null, Length: >= 40 and <= 4000000 } ||
                (total += info.Length) > 201326592)
                throw new InvalidDataException("One of the original frames is missing or too large.");
            await using var stream = new FileStream(item, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true);
            frames[i] = new byte[info.Length];
            await stream.ReadExactlyAsync(frames[i].AsMemory(), token).ConfigureAwait(false);
            CheckFrame(frames[i], seq.Width, seq.Height);
            if (Convert.ToHexString(SHA256.HashData(frames[i])) != source.Hashes[i])
                throw new InvalidDataException($"Frame {i + 1} has changed. No video has been rendered.");
        }
        return (session, frames);
    }

    // A repair may restore only a missing original, never change a mapping or
    // write over existing media. The project manifest and edit history stay intact.
    public async Task RestoreMissingAsync(MotionMissingFrameException missing, byte[] replacement, CancellationToken token)
    {
        var path = ProjectPath(missing.ProjectId);
        var project = _store.Load(path);
        if (project.ProjectId != missing.ProjectId || project.Revision != missing.Revision ||
            project.Generated is not { } source || (uint)missing.Index >= source.Hashes.Length)
            throw new InvalidDataException("The sequence changed. Reopen it before repairing.");
        var sequence = project.Sequences.Single();
        CheckFrame(replacement, sequence.Width, sequence.Height);
        var digest = Convert.ToHexString(SHA256.HashData(replacement));
        if (digest != source.Hashes[missing.Index])
            throw new InvalidDataException("Choose an exact copy of the original PNG. The sequence was kept.");
        var destination = Path.Combine(Path.GetDirectoryName(path)!, $"{missing.Index:D4}.png");
        var pending = destination + "." + Guid.NewGuid().ToString("N") + ".partial";
        var owned = false;
        try
        {
            await using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                owned = true;
                await stream.WriteAsync(replacement, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
            }
            var current = _store.Load(ProjectPath(missing.ProjectId));
            if (current.ProjectId != project.ProjectId || current.Revision != project.Revision ||
                current.Generated is not { } original || original.AssetId != source.AssetId ||
                !original.Hashes.SequenceEqual(source.Hashes) || new FileInfo(destination).LinkTarget is not null)
                throw new InvalidDataException("The project changed. Review the source before continuing.");
            token.ThrowIfCancellationRequested();
            File.Move(pending, destination, false);
            owned = false;
        }
        finally { if (owned) File.Delete(pending); }
    }

    public async Task VerifyDeliveryAsync(MotionProject captured, int start, byte[][] frames, CancellationToken token)
    {
        var path = ProjectPath(captured.ProjectId);
        var current = _store.Load(path);
        if (current.ProjectId != captured.ProjectId || current.Revision != captured.Revision ||
            current.ModifiedAt != captured.ModifiedAt || current.Generated is not { } source ||
            captured.Generated is not { } original || original.AssetId != source.AssetId || start < 0 || frames.Length == 0 ||
            start > source.Hashes.Length - frames.Length ||
            !source.Hashes.SequenceEqual(original.Hashes))
            throw new InvalidDataException("The sequence changed. Reopen it to review the new range.");
        for (var i = 0; i < frames.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var item = Path.Combine(Path.GetDirectoryName(path)!, $"{start + i:D4}.png");
            if (new FileInfo(item) is not { Exists: true, LinkTarget: null, Length: >= 40 and <= 4000000 } file ||
                file.Length != frames[i].Length)
                throw new InvalidDataException($"Check the source for frame {start + i + 1}.");
            await using var stream = File.OpenRead(item);
            var expected = source.Hashes[start + i];
            if (Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)) != expected ||
                Convert.ToHexString(SHA256.HashData(frames[i])) != expected)
                throw new InvalidDataException($"Frame {start + i + 1} changed. Reopen the sequence.");
        }
    }

    public void Trim(MotionEditSession session, int first, int last) =>
        session.Apply(project => _store.SetGeneratedRange(project, project.Revision, first, last));
}
