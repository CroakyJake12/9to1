using System.Security.Cryptography;
using System.Text;
using Haven.Infrastructure.Media;
using Reader = Haven.Infrastructure.Media.PcmWaveformReader;

namespace HavenOS.Apps.Wave;

/// <summary>Profile-owned mix sources. Never stores a path from a picker, media provider
/// or project outside the active profile. WaveProjectStore owns the editable state.</summary>
public sealed class WaveGeneratedProjects
{
    private readonly string _root;
    public WaveGeneratedProjects(string dataDirectory, string profile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        _root = Path.Combine(Path.GetFullPath(dataDirectory), "Wave",
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(profile))));
    }

    private string Folder(Guid id) => Path.Combine(_root, id.ToString("N"));
    private string PathFor(Guid id) => Path.Combine(Folder(id), "session.9to1wave");

    private static void CheckFolder(string path)
    {
        for (var parent = new DirectoryInfo(path); parent is not null; parent = parent.Parent)
            if (parent.LinkTarget is not null || parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Wave requires an unlinked project folder.");
    }

    private void ValidateLocal(WaveProject project)
    {
        WaveProjectStore.Validate(project);
        var folder = Folder(project.ProjectId);
        CheckFolder(folder);
        if (project.Channels != 1 || project.SampleRate != WaveSoundDesign.SampleRate ||
            project.Tracks.Count is < 1 or > 32 || project.Tracks.Any(t => t.Clips.Count == 0) ||
            project.Tracks.Sum(t => t.Clips.Count) > 96)
            throw new InvalidDataException("Use the original Wave workspace to open this type of project.");
        foreach (var clip in project.Tracks.SelectMany(t => t.Clips))
        {
            if (clip.Generated is null || clip.SourceFileID is not null || clip.AudioDerivation is not null ||
                Path.GetDirectoryName(clip.SourcePath) != folder || !clip.SourcePath.EndsWith(".wav", StringComparison.Ordinal) ||
                !Guid.TryParseExact(Path.GetFileNameWithoutExtension(clip.SourcePath), "N", out _) ||
                new FileInfo(clip.SourcePath) is not { Exists: true, LinkTarget: null, Length: > 44 and < 10000000 } ||
                clip.TimelineStartFrame + clip.FrameCount > 1800L * project.SampleRate)
                throw new InvalidDataException("One of the generated sources is unavailable or outside this project.");
        }
    }

    private WaveProject Read(Guid id)
    {
        CheckFolder(Folder(id));
        var path = PathFor(id);
        if (new FileInfo(path) is not { Exists: true, LinkTarget: null, Length: > 0 and <= 1048576 })
            throw new InvalidDataException("Wave could not open this project.");
        var value = WaveProjectStore.Open(path);
        if (value.ProjectId != id) throw new InvalidDataException("The stored project identity changed.");
        ValidateLocal(value);
        return value;
    }

    public Task<IReadOnlyList<WaveProject>> RecentAsync(CancellationToken token) => Task.Run<IReadOnlyList<WaveProject>>(() =>
    {
        var results = new List<WaveProject>();
        CheckFolder(_root);
        if (!Directory.Exists(_root)) return results;
        foreach (var path in Directory.EnumerateDirectories(_root))
        {
            token.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileName(path), "N", out var id)) continue;
            try { results.Add(Read(id)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // Keep a damaged project in place. It cannot hide other sessions.
                System.Diagnostics.Trace.TraceWarning("A Wave project needs repair.");
            }
        }
        return results.OrderByDescending(p => p.ModifiedAt).Take(100).ToArray();
    }, token);

    public async Task<WaveEditSession> OpenAsync(Guid id, CancellationToken token) =>
        new(await Task.Run(() => Read(id), token).ConfigureAwait(false), PublishAsync);

    private Task PublishAsync(WaveProject value, long expected, CancellationToken token) => Task.Run(() =>
    {
        ValidateLocal(value);
        WaveProjectStore.CheckManifestSize(value, 1048576);
        token.ThrowIfCancellationRequested();
        WaveProjectStore.Save(PathFor(value.ProjectId), value, expected);
    }, token);

    public async Task<WaveEditSession> AddAsync(WaveEditSession? current, string name,
        WaveGenerationInfo generation, float[] samples, bool mix, CancellationToken token)
    {
        var original = current?.Project ?? WaveProjectStore.Create(name, WaveSoundDesign.SampleRate, 1);
        if (original.Tracks.Count >= 32) throw new InvalidOperationException("Start another project after 32 tracks.");
        if (original.Tracks.Sum(track => track.Clips.Count) >= 96)
            throw new InvalidOperationException("Start another project after 96 clips.");
        var folder = Folder(original.ProjectId);
        var file = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".wav");
        CheckFolder(folder);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
        else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        CheckFolder(folder);
        var updated = await Task.Run(() =>
        {
            WaveSoundDesign.SaveMono(file, samples, token, normalize: generation.Kind != "import");
            var project = current is null ? original : WaveProjectEdits.AddTrack(original, original.Revision, name);
            var at = mix ? 0 : original.Tracks.SelectMany(t => t.Clips)
                .Select(c => c.TimelineStartFrame + c.FrameCount).DefaultIfEmpty().Max();
            var added = WaveProjectStore.AddWavClip(project, project.Tracks[^1].TrackId, file, at / (double)project.SampleRate);
            var track = added.Tracks[^1];
            var clip = track.Clips.Single() with { Generated = generation };
            added.Tracks[^1] = track with { Clips = [clip] };
            ValidateLocal(added);
            return added;
        }, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (current is null)
        {
            await PublishAsync(updated, -1, token).ConfigureAwait(false);
            return new WaveEditSession(updated, PublishAsync);
        }
        current.Apply(generation.Kind == "import" ? "Import track" : "Add generated track", source => source.ProjectId == original.ProjectId && source.Revision == original.Revision
            ? updated : throw new InvalidOperationException("Wave changed while adding a track. Reopen the project."));
        await current.SaveAsync(token).ConfigureAwait(false);
        return current;
    }

    public Task<Dictionary<Guid, PcmWaveformRange>> AnalyzeAsync(WaveProject project, CancellationToken token) => Task.Run(() =>
    {
        ValidateLocal(project);
        var peaks = new Dictionary<Guid, PcmWaveformRange>();
        foreach (var clip in project.Tracks.SelectMany(t => t.Clips))
        {
            token.ThrowIfCancellationRequested();
            using var source = File.OpenRead(clip.SourcePath);
            if (!Convert.ToHexString(SHA256.HashData(source)).Equals(clip.SourceSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A source changed. Wave preserved the project and stopped the analysis.");
            peaks.Add(clip.ClipId, Reader.AnalyzeRange(clip.SourcePath, clip.SourceStartFrame, clip.FrameCount, 800, token));
        }
        return peaks;
    }, token);

    public void VerifyRevision(WaveProject project, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var saved = Read(project.ProjectId);
        if (saved.Revision != project.Revision || saved.ModifiedAt != project.ModifiedAt ||
            !saved.Tracks.SelectMany(t => t.Clips).SequenceEqual(project.Tracks.SelectMany(t => t.Clips)))
            throw new InvalidDataException("The mix changed. Reopen it to export the updated revision.");
        foreach (var clip in saved.Tracks.SelectMany(t => t.Clips))
        {
            token.ThrowIfCancellationRequested();
            using var source = File.OpenRead(clip.SourcePath);
            if (!Convert.ToHexString(SHA256.HashData(source)).Equals(clip.SourceSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Audio changed during export. Reopen the project.");
        }
    }

    public void Render(WaveProject project, string destination, CancellationToken token) =>
        Render(project, destination, 0, null, token);

    public void Render(WaveProject project, string destination, long start, long? count, CancellationToken token)
    {
        ValidateLocal(project);
        if (count is null) { WaveProjectExporter.ExportPcm16(project, destination, token); return; }
        var end = project.Tracks.SelectMany(track => track.Clips).Max(clip => checked(clip.TimelineStartFrame + clip.FrameCount));
        if (start < 0 || count.Value < 1 || start > end - count.Value)
            throw new ArgumentException("Choose a range inside the mix.");
        var ranged = WaveTimelineAnnotations.AddRegion(project, project.Revision, start, count.Value, "Playback range");
        WaveProjectExporter.ExportRegionPcm16(ranged, ranged.Regions[^1].RegionId, destination, token);
    }
}
