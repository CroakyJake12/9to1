using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Xunit;

namespace Haven.Infrastructure.Tests;

/// <summary>Only filesystem observations. The editor fixture is inert and is never started.</summary>
public sealed class GamesEngineQualificationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("9to1-ue6-qualification-");
    private const string Build = """{"MajorVersion":6,"MinorVersion":0,"PatchVersion":0,"BranchName":"ue6-main"}""";

    public void Dispose() => _root.Delete(recursive: true);

    private Ue6EngineProbe Fixture(string revision, string build = Build, bool executable = false)
    {
        File.WriteAllText(Path.Combine(_root.CreateSubdirectory(".git").FullName, "HEAD"), revision);
        File.WriteAllText(Path.Combine(_root.CreateSubdirectory("Engine/Build").FullName, "Build.version"), build);
        if (executable && OperatingSystem.IsLinux())
        {
            var fixture = Path.Combine(_root.CreateSubdirectory("Engine/Binaries/Linux").FullName, "UnrealEditor");
            File.WriteAllText(fixture, "inert metadata fixture");
            File.SetUnixFileMode(fixture, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }
        return new Ue6EngineProbe(_root.FullName);
    }

    [Fact]
    public void Single_engine_catalogue_allows_offline_authoring_without_claiming_an_editor_session()
    {
        var catalog = new DefaultGameEngineCatalog();
        var engine = Assert.Single(catalog.Discover());
        Assert.Equal(GameEngineKind.Unreal, engine.Kind);
        Assert.Equal(1, (int)engine.Kind);
        Assert.True(engine.CanCreateCanonicalProject);
        Assert.False(engine.IsAvailable);
        Assert.False(engine.CanAuthorProjects);
        Assert.False(engine.OwnsPlay);
        Assert.False(engine.SupportsVerseTransactions);
        Assert.NotEmpty(engine.UnavailableReason!);
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.Get(default));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.Get((GameEngineKind)99));
        Assert.Null(new Ue6EngineProbe("relative").Qualify().Root);
        Assert.Null(new Ue6EngineProbe("bad\0path").Qualify().Root);
    }

    [Fact]
    public void Pinned_source_alone_does_not_qualify_the_editor()
    {
        var observed = Fixture(GameEngineFoundation.PinnedUe6Revision).Qualify();
        Assert.Equal(Ue6EngineState.SourceOnly, observed.State);
        Assert.True(observed.SourcePinned);
        Assert.False(observed.EditorAvailable);
        Assert.NotEmpty(observed.UnavailableReason!);
    }

    [Theory]
    [InlineData(GameEngineFoundation.PinnedUe6Revision)]
    [InlineData(GameEngineFoundation.PinnedUe6BaselineRevision)]
    public void Linux_editor_metadata_accepts_only_a_consistent_pin_and_numeric_version(string revision)
    {
        if (!OperatingSystem.IsLinux()) return;
        var observed = Fixture(revision, executable: true).Qualify();
        Assert.True(observed.EditorAvailable, observed.Detail);
        Assert.Equal("6.0.0", observed.EngineVersion);
        Assert.Contains("ue6-main", observed.Detail);
        Assert.False((observed with { EngineVersion = "6.0.1" }).EditorAvailable);
        Assert.False((observed with { ActualRevision = null }).EditorAvailable);
        Assert.False((observed with { EditorPath = null }).EditorAvailable);
        Assert.False((observed with { EditorPresent = false }).EditorAvailable);
        Assert.False((observed with { PinnedRevision = new string('0', 40) }).EditorAvailable);
    }

    [Theory]
    [InlineData("unreadable")]
    [InlineData("0000000000000000000000000000000000000000")]
    [InlineData("ref: ../outside")]
    public void Unverified_revision_never_advertises_editor_access(string revision)
    {
        var observed = Fixture(revision, executable: true).Qualify();
        Assert.False(observed.SourcePinned);
        Assert.False(observed.EditorAvailable);
        Assert.NotEmpty(observed.UnavailableReason!);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"MajorVersion":5,"MinorVersion":0,"PatchVersion":0}""")]
    [InlineData("""{"MajorVersion":5,"MajorVersion":6,"MinorVersion":0,"PatchVersion":0}""")]
    [InlineData("""{"MajorVersion":6,"MinorVersion":0,"PatchVersion":1}""")]
    public void Invalid_or_incompatible_versions_cannot_enable_launch(string build)
    {
        var observed = Fixture(GameEngineFoundation.PinnedUe6Revision, build, executable: true).Qualify();
        Assert.False(observed.EditorAvailable);
        Assert.NotEmpty(observed.UnavailableReason!);
    }

    [Fact]
    public void Git_reference_and_metadata_sizes_are_checked_before_qualification()
    {
        var probe = Fixture("ref: refs/heads/dev", executable: true);
        var file = Path.Combine(_root.CreateSubdirectory(".git/refs/heads").FullName, "dev");
        File.WriteAllText(file, GameEngineFoundation.PinnedUe6Revision + "\n");
        Assert.True(probe.Qualify().SourcePinned);
        File.WriteAllText(file, GameEngineFoundation.PinnedUe6Revision + new string(' ', GameEngineFoundation.MaximumMetadataBytes));
        Assert.False(probe.Qualify().SourcePinned);
        Assert.False(probe.Qualify().EditorAvailable);
    }
}
