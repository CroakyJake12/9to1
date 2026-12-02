using System.Text.Json;
using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Xunit;

namespace Haven.Application.Tests;

/// <summary>
/// Bounded, disposable fixtures for the 9to1 game-project manifest. Both entry
/// points are exercised against real temporary folders; nothing here stages a
/// product project or starts the engine.
/// </summary>
public sealed class GameProjectManifestTests
{
    private const string SceneRelative = "scenes/main.tscn";

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-manifest-" + Guid.NewGuid().ToString("N"));
        public string Project => Path.Combine(Root, "Disposable game");
        public string WorkspacePath => Path.Combine(Project, "project.godot");
        public string ManifestPath => Path.Combine(Project, GameProjectManifest.FileName);
        public Fixture() => Directory.CreateDirectory(Project);
        public void SeedEngineProject(string name = "Disposable engine project", string? extra = null)
        {
            File.WriteAllText(WorkspacePath, "config_version=5\n[application]\nconfig/name=\"" + name + "\"\n" + extra);
            File.WriteAllText(Path.Combine(Project, "main.gd"), "extends Node\n");
        }
        public string[] Entries(string pattern = "*") => Directory.GetFileSystemEntries(Project, pattern);
        public void Dispose() => Directory.Delete(Root, true);
    }

    [Fact]
    public async Task A_new_project_writes_a_valid_manifest_and_both_entry_points_open_one_identity()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        var workspace = new LocalGodotProjectWorkspace();
        var folder = Path.Combine(fixture.Root, "New game");
        Directory.CreateDirectory(folder);

        await workspace.CreateProjectAsync(folder, "New game", SceneRelative, token);

        Assert.True(File.Exists(Path.Combine(folder, "project.godot")));
        Assert.True(File.Exists(Path.Combine(folder, GameProjectManifest.FileName)));
        var manifest = GameProjectManifest.Parse(File.ReadAllText(Path.Combine(folder, GameProjectManifest.FileName)));
        Assert.Equal("New game", manifest.Name);
        Assert.Equal("project.godot", manifest.EngineProject);
        Assert.True(Guid.TryParseExact(manifest.Id, "N", out _));
        using (var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, GameProjectManifest.FileName))))
        {
            Assert.Equal(1, json.RootElement.GetProperty("version").GetInt32());
            Assert.Equal("9to1.game-project", json.RootElement.GetProperty("schema").GetString());
            Assert.Equal(JsonValueKind.Object, json.RootElement.GetProperty("metadata").ValueKind);
            Assert.Equal("project.godot", json.RootElement.GetProperty("engine").GetProperty("project").GetString());
        }
        Assert.DoesNotContain(Directory.GetFileSystemEntries(folder), entry => Path.GetFileName(entry).StartsWith(".9to1-save-", StringComparison.Ordinal));

        var opened = await workspace.OpenAsync(folder, token);
        var byEngine = await workspace.OpenAsync(Path.Combine(folder, "project.godot"), token);
        var byManifest = await workspace.OpenAsync(Path.Combine(folder, GameProjectManifest.FileName), token);
        Assert.Equal(folder, opened.Root);
        Assert.Equal(opened.Root, byEngine.Root);
        Assert.Equal(opened.Root, byManifest.Root);
        Assert.Equal(opened.Name, byEngine.Name);
        Assert.Equal(opened.Name, byManifest.Name);
        Assert.Equal("New game", opened.Name);
        Assert.Contains(opened.Files, file => file.RelativePath == GameProjectManifest.FileName
            && file.Kind == GodotFileKind.Project && file.CanEdit);
        Assert.Equal(folder, Path.GetDirectoryName(Path.GetFullPath(Path.Combine(folder, manifest.EngineProject))));
    }

    [Fact]
    public async Task Existing_engine_projects_open_without_a_manifest_or_mutation()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        fixture.SeedEngineProject();
        var before = File.ReadAllBytes(fixture.WorkspacePath);
        var opened = await new LocalGodotProjectWorkspace().OpenAsync(fixture.Project, token);
        Assert.Equal(fixture.Project, opened.Root);
        Assert.Equal("Disposable engine project", opened.Name);
        Assert.False(File.Exists(fixture.ManifestPath));
        Assert.Equal(before, File.ReadAllBytes(fixture.WorkspacePath));
    }

    [Fact]
    public async Task Explicit_conversion_adds_only_the_manifest_and_refuses_replacement()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        fixture.SeedEngineProject("Converted engine project");
        var engine = File.ReadAllBytes(fixture.WorkspacePath);
        var workspace = new LocalGodotProjectWorkspace();

        var converted = await workspace.CreateManifestAsync(fixture.Project, "ignored name", token);

        Assert.Equal(GameProjectManifest.FileName, converted.RelativePath);
        Assert.Equal("Converted engine project", converted.Name);
        Assert.Equal(engine, File.ReadAllBytes(fixture.WorkspacePath));
        var byEngine = await workspace.OpenAsync(fixture.WorkspacePath, token);
        var byManifest = await workspace.OpenAsync(fixture.ManifestPath, token);
        Assert.Equal(fixture.Project, byEngine.Root);
        Assert.Equal(byEngine.Root, byManifest.Root);
        Assert.Equal("Converted engine project", byManifest.Name);
        var published = File.ReadAllBytes(fixture.ManifestPath);
        Assert.True(File.Exists(fixture.ManifestPath));
        await Assert.ThrowsAsync<InvalidDataException>(() => workspace.CreateManifestAsync(fixture.Project, "again", token));
        Assert.Equal(published, File.ReadAllBytes(fixture.ManifestPath));
        Assert.Equal(engine, File.ReadAllBytes(fixture.WorkspacePath));
    }

    [Fact]
    public async Task A_malformed_or_unsupported_manifest_is_refused_without_touching_the_project()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        fixture.SeedEngineProject();
        var engine = File.ReadAllBytes(fixture.WorkspacePath);
        var workspace = new LocalGodotProjectWorkspace();
        var cases = new (string Text, string Reason)[]
        {
            ("{ not json", "valid 9to1 game project manifest"),
            ("[]", "object"),
            ("{\"schema\":\"other\",\"version\":1,\"id\":\"" + Guid.NewGuid().ToString("N") + "\",\"name\":\"x\",\"engine\":{\"project\":\"project.godot\"}}", "schema"),
            ("{\"schema\":\"9to1.game-project\",\"version\":999,\"id\":\"" + Guid.NewGuid().ToString("N") + "\",\"name\":\"x\",\"engine\":{\"project\":\"project.godot\"}}", "newer version"),
            ("{\"schema\":\"9to1.game-project\",\"version\":1,\"id\":\"not-an-id\",\"name\":\"x\",\"engine\":{\"project\":\"project.godot\"}}", "identity"),
            ("{\"schema\":\"9to1.game-project\",\"version\":1,\"id\":\"" + Guid.NewGuid().ToString("N") + "\",\"name\":\"x\",\"engine\":{\"project\":\"../outside.godot\"}}", "engine entry point"),
            ("{\"schema\":\"9to1.game-project\",\"version\":1,\"id\":\"" + Guid.NewGuid().ToString("N") + "\",\"name\":\"x\",\"engine\":{\"project\":\"/tmp/outside.godot\"}}", "engine entry point"),
            ("{\"schema\":\"9to1.game-project\",\"version\":1,\"id\":\"" + Guid.NewGuid().ToString("N") + "\",\"name\":\"x\",\"engine\":{\"project\":\"missing.godot\"}}", "missing"),
        };
        foreach (var (text, reason) in cases)
        {
            File.WriteAllText(fixture.ManifestPath, text);
            var error = await Assert.ThrowsAnyAsync<Exception>(() => workspace.OpenAsync(fixture.ManifestPath, token));
            Assert.True(error is InvalidDataException or IOException, text);
            Assert.Contains(reason, error.Message, StringComparison.OrdinalIgnoreCase);
            // The folder route reads the same manifest, so it reports the same
            // refusal instead of silently opening around a malformed one.
            var folderError = await Assert.ThrowsAnyAsync<Exception>(() => workspace.OpenAsync(fixture.Project, token));
            Assert.Equal(error.Message, folderError.Message);
            Assert.Equal(engine, File.ReadAllBytes(fixture.WorkspacePath));
            Assert.Equal(text, File.ReadAllText(fixture.ManifestPath));
        }
    }

    [Fact]
    public async Task An_oversized_manifest_is_refused_before_it_is_parsed()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        fixture.SeedEngineProject();
        File.WriteAllText(fixture.ManifestPath, new string(' ', GameProjectManifest.MaximumBytes + 1));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new LocalGodotProjectWorkspace().OpenAsync(fixture.ManifestPath, token));
        Assert.Contains("64 KiB", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_linked_manifest_is_refused_instead_of_followed()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        fixture.SeedEngineProject();
        var outside = Path.Combine(fixture.Root, "outside.9to1game");
        File.WriteAllText(outside, GameProjectManifest.Serialize(Guid.NewGuid().ToString("N"), "Linked"));
        File.CreateSymbolicLink(fixture.ManifestPath, outside);
        var error = await Assert.ThrowsAnyAsync<Exception>(() =>
            new LocalGodotProjectWorkspace().OpenAsync(fixture.ManifestPath, token));
        Assert.Contains("linked", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FailingPublisher : IGameProjectManifestPublisher
    {
        private readonly bool _publish;
        public FailingPublisher(bool publish) => _publish = publish;
        public Task PublishAsync(string root, string relativePath, byte[] bytes, CancellationToken token)
        {
            if (_publish) File.WriteAllBytes(Path.Combine(root, relativePath), bytes);
            throw new IOException("Simulated manifest publication failure.");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failed_manifest_publication_rolls_the_new_project_back_to_an_empty_folder(bool writesFirst)
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        var folder = Path.Combine(fixture.Root, "Rolled back");
        Directory.CreateDirectory(folder);
        var workspace = new LocalGodotProjectWorkspace(new FailingPublisher(writesFirst));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            workspace.CreateProjectAsync(folder, "Rolled back", SceneRelative, token));

        Assert.Contains(GameProjectManifest.FileName, error.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
        await Assert.ThrowsAsync<InvalidDataException>(() => workspace.OpenAsync(folder, token));
    }

    [Fact]
    public async Task The_parser_accepts_a_canonical_identity_and_rejects_an_empty_name()
    {
        var id = Guid.NewGuid().ToString("N");
        var parsed = GameProjectManifest.Parse(GameProjectManifest.Serialize(id, "Named project"));
        Assert.Equal(id, parsed.Id);
        Assert.Equal("Named project", parsed.Name);
        Assert.Equal("project.godot", parsed.EngineProject);
        var empty = GameProjectManifest.Serialize(id, "  ");
        Assert.Throws<InvalidDataException>(() => GameProjectManifest.Parse(empty));
    }
}
