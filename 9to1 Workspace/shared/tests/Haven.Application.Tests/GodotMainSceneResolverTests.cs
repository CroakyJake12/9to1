using System.Text;
using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Xunit;

namespace Haven.Application.Tests;

public sealed class GodotMainSceneResolverTests
{
    private const string Uid = "uid://b8m8x9a8b7c6d";
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-main-scene-" + Guid.NewGuid().ToString("N"));
        public LocalGodotProjectWorkspace Workspace { get; } = new();
        public Fixture()
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, "project.godot"),
                $"config_version=5\n[application]\nconfig/name=\"UID fixture\"\nrun/main_scene=\"{Uid}\"\n");
        }
        public void Scene(string path, string header, bool bom = false)
        {
            var full = Path.Combine(Root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, header + "\n[node name=\"Main\" type=\"Node\"]\n", new UTF8Encoding(bom));
        }
        public void Dispose() => Directory.Delete(Root, true);
    }

    [Fact]
    public async Task Opens_configured_uid_scene_not_first_alphabetic_scene_without_modifying_any_files()
    {
        using var fixture = new Fixture();
        fixture.Scene("a-first.tscn", "[gd_scene format=3 uid=\"uid://other\"]");
        fixture.Scene("levels/Main shop.tscn", $"; scene comment\r\n\r\n[gd_scene load_steps=1 uid=\"{Uid}\" format=3]", bom: true);
        var before = Directory.GetFiles(fixture.Root, "*", SearchOption.AllDirectories)
            .ToDictionary(x => x, File.ReadAllBytes);
        var project = await fixture.Workspace.OpenAsync(fixture.Root, TestContext.Current.CancellationToken);
        Assert.Equal("res://levels/Main shop.tscn", project.MainScene);
        Assert.Equal(3, project.Files.Count);
        foreach (var (path, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, ".godot")));
    }

    [Fact]
    public async Task Deep_scene_is_indexed_and_configured_uid_resolves_without_writes()
    {
        using var fixture = new Fixture();
        var relative = string.Join('/', Enumerable.Repeat("d", 40)) + "/main.tscn";
        fixture.Scene(relative, $"[gd_scene format=3 uid=\"{Uid}\"]");
        var original = File.ReadAllBytes(Path.Combine(fixture.Root, relative));
        var token = TestContext.Current.CancellationToken;
        var project = await fixture.Workspace.OpenAsync(fixture.Root, token);
        Assert.False(project.Truncated);
        Assert.Equal("res://" + relative, project.MainScene);
        Assert.Contains(project.Files, f => f.RelativePath == relative && f.CanEdit);
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(fixture.Root, relative)));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, ".godot")));
    }

    [Fact]
    public async Task Deep_duplicate_remains_unresolved_and_ignored_duplicate_does_not_count()
    {
        using var fixture = new Fixture();
        var header = $"[gd_scene format=3 uid=\"{Uid}\"]";
        var deep = string.Join('/', Enumerable.Repeat("d", 40));
        fixture.Scene("main.tscn", header);
        fixture.Scene(deep + "/duplicate.tscn", header);
        var token = TestContext.Current.CancellationToken;
        var duplicate = await fixture.Workspace.OpenAsync(fixture.Root, token);
        Assert.False(duplicate.Truncated);
        Assert.Equal(Uid, duplicate.MainScene);
        Assert.Contains(duplicate.Files, f => f.RelativePath == deep + "/duplicate.tscn");
        File.WriteAllText(Path.Combine(fixture.Root, deep, ".gdignore"), "");
        var ignored = await fixture.Workspace.OpenAsync(fixture.Root, token);
        Assert.False(ignored.Truncated);
        Assert.Equal("res://main.tscn", ignored.MainScene);
        Assert.DoesNotContain(ignored.Files, f => f.RelativePath == deep + "/duplicate.tscn");
    }

    [Fact]
    public async Task Duplicate_scene_uids_remain_unresolved_and_never_choose_arbitrarily()
    {
        using var fixture = new Fixture();
        fixture.Scene("first.tscn", $"[gd_scene format=3 uid=\"{Uid}\"]");
        fixture.Scene("second.tscn", $"[gd_scene format=3 uid=\"{Uid}\"]");
        var project = await fixture.Workspace.OpenAsync(fixture.Root, TestContext.Current.CancellationToken);
        Assert.Equal(Uid, project.MainScene);
    }

    [Theory]
    [InlineData("[gd_scene format=3] ; uid=\"uid://b8m8x9a8b7c6d\"")]
    [InlineData("[gd_scene format=3 other=\"uid://b8m8x9a8b7c6d\"]")]
    [InlineData("[gd_scene format=2 uid=\"uid://b8m8x9a8b7c6d\"]")]
    [InlineData("[gd_scene format=3 uid=\"uid://b8m8x9a8b7c6d\" uid=\"uid://other\"]")]
    [InlineData("[gd_scene format=3 uid=\"uid://b8m8x9a8b7c6d\"")]
    [InlineData("[gd_scene format=3]\n[ext_resource type=\"PackedScene\" uid=\"uid://b8m8x9a8b7c6d\" path=\"res://another.tscn\" id=\"1\"]")]
    public async Task Unrelated_or_malformed_uid_text_does_not_become_main_scene(string header)
    {
        using var fixture = new Fixture();
        fixture.Scene("not-main.tscn", header);
        Assert.Equal(Uid, (await fixture.Workspace.OpenAsync(fixture.Root, TestContext.Current.CancellationToken)).MainScene);
    }

    [Fact]
    public async Task Generated_cache_and_linked_scenes_cannot_supply_uid()
    {
        using var fixture = new Fixture();
        fixture.Scene(".godot/ignored.tscn", $"[gd_scene format=3 uid=\"{Uid}\"]");
        if (!OperatingSystem.IsWindows())
            File.CreateSymbolicLink(Path.Combine(fixture.Root, "linked.tscn"), Path.Combine(fixture.Root, ".godot/ignored.tscn"));
        Assert.Equal(Uid, (await fixture.Workspace.OpenAsync(fixture.Root, TestContext.Current.CancellationToken)).MainScene);
    }

    [Fact]
    public async Task Overlong_header_is_bounded_without_scanning_into_node_text()
    {
        using var fixture = new Fixture();
        fixture.Scene("large.tscn", ";" + new string('x', 8192) + $"\n[gd_scene format=3 uid=\"{Uid}\"]");
        Assert.Equal(Uid, (await fixture.Workspace.OpenAsync(fixture.Root, TestContext.Current.CancellationToken)).MainScene);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Incomplete_scene_header_prevents_unique_uid_claim_even_when_another_scene_matches(bool prefixEndsAtBoundary)
    {
        using var fixture = new Fixture();
        var header = $"[gd_scene format=3 uid=\"{Uid}\"]";
        fixture.Scene("a-known-match.tscn", header);
        var prefix = prefixEndsAtBoundary ? new string('\n', 8192) : ";" + new string('x', 8192) + "\n";
        fixture.Scene("b-possible-duplicate.tscn", prefix + header);

        var project = await fixture.Workspace.OpenAsync(fixture.Root, TestContext.Current.CancellationToken);

        Assert.False(project.Truncated); // The incomplete header, not the file index, prevents resolution.
        Assert.Equal(Uid, project.MainScene);
    }

    [Fact]
    public async Task Complete_header_remains_resolvable_when_the_scene_body_exceeds_the_read_bound()
    {
        using var fixture = new Fixture();
        fixture.Scene("main.tscn", $"[gd_scene format=3 uid=\"{Uid}\"]\n;" + new string('x', 8192));

        var project = await fixture.Workspace.OpenAsync(fixture.Root, TestContext.Current.CancellationToken);

        Assert.False(project.Truncated);
        Assert.Equal("res://main.tscn", project.MainScene);
    }

    [Fact]
    public async Task Truncated_index_does_not_claim_unique_uid()
    {
        using var fixture = new Fixture();
        fixture.Scene("main.tscn", $"[gd_scene format=3 uid=\"{Uid}\"]");
        // Exhaust the maintained file-count capacity, not an artificial folder-depth cutoff.
        var extras = Directory.CreateDirectory(Path.Combine(fixture.Root, "extras")).FullName;
        for (var i = 0; i < LocalGodotProjectWorkspace.MaximumFiles; i++)
            File.WriteAllText(Path.Combine(extras, $"asset-{i}.txt"), "");
        fixture.Scene("extras/possible-duplicate.tscn", $"[gd_scene format=3 uid=\"{Uid}\"]");
        var project = await fixture.Workspace.OpenAsync(fixture.Root, TestContext.Current.CancellationToken);
        Assert.True(project.Truncated);
        Assert.Equal(LocalGodotProjectWorkspace.MaximumFiles, project.Files.Count);
        Assert.Equal(Uid, project.MainScene);
    }

    public static bool HasInstalledGodot => File.Exists(Environment.GetEnvironmentVariable("NINETOONE_GODOT_EXECUTABLE"));

    [Fact(SkipUnless = nameof(HasInstalledGodot), Skip = "Requires a real installed Godot engine.")]
    public async Task Engine_and_native_project_index_agree_on_the_configured_uid_scene()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        fixture.Scene("a-first.tscn", "[gd_scene format=3 uid=\"uid://other\"]");
        File.WriteAllText(Path.Combine(fixture.Root, "actual.gd"),
            "extends Node\nfunc _ready():\n\tprint(\"NINETOONE_UID_MAIN_OK\")\n\tget_tree().quit()\n");
        File.WriteAllText(Path.Combine(fixture.Root, "actual.tscn"),
            $"[gd_scene load_steps=2 format=3 uid=\"{Uid}\"]\n[ext_resource type=\"Script\" path=\"res://actual.gd\" id=\"1\"]\n[node name=\"Main\" type=\"Node\"]\nscript = ExtResource(\"1\")\n");
        Assert.Equal("res://actual.tscn", (await fixture.Workspace.OpenAsync(fixture.Root, token)).MainScene);
        var config = File.ReadAllBytes(Path.Combine(fixture.Root, "project.godot"));
        var exe = Environment.GetEnvironmentVariable("NINETOONE_GODOT_EXECUTABLE")!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var runner = new GodotProcessRunner();
        var check = await runner.RunAsync(exe, fixture.Root, GodotLaunchMode.Check, token: timeout.Token);
        Assert.Equal(0, check.ExitCode);
        Assert.False(check.Stopped);
        Assert.Equal(0, GodotDiagnostics.Parse(check.Output).ErrorCount);
        var run = await runner.RunAsync(exe, fixture.Root, GodotLaunchMode.Run, token: timeout.Token);
        Assert.False(run.Stopped);
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("NINETOONE_UID_MAIN_OK", run.Output);
        Assert.Equal(config, File.ReadAllBytes(Path.Combine(fixture.Root, "project.godot")));
        Assert.Equal("res://actual.tscn", (await fixture.Workspace.OpenAsync(fixture.Root, token)).MainScene);
    }
}
