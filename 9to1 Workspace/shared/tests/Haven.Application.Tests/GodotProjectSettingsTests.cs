using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Xunit;

namespace Haven.Application.Tests;

public sealed class GodotProjectSettingsTests
{
    [Fact]
    public async Task Identity_accepts_spaces_comments_and_escaped_quotes()
    {
        var text = """
            config_version = 5
            [application] ; actual project
            config/name = "Shop; \"Quoted\"" ; comment
            run/main_scene = "res://levels/Main shop.tscn" ; comment
            [rendering]
            config/name = "Not the application"
            """;
        using var fixture = new Fixture();
        File.WriteAllText(Path.Combine(fixture.Root, "project.godot"), text);
        var result = await new LocalGodotProjectWorkspace().OpenAsync(fixture.Root, TestContext.Current.CancellationToken);
        Assert.Equal("Shop; \"Quoted\"", result.Name);
        Assert.Equal("res://levels/Main shop.tscn", result.MainScene);
    }

    [Fact]
    public async Task Identity_ignores_lookalike_settings_in_multiline_values_and_other_sections()
    {
        var text = """
            [application]
            config/name="Correct name"
            run/main_scene="res://correct.tscn"
            example = {
            "[application]": [
            "config/name=\"Not a setting\"",
            "run/main_scene=\"res://wrong.tscn\""
            ]
            }
            [other]
            payload = "this is a multiline string
            [application]
            run/main_scene=\"res://wrong.tscn\"
            end of string"
            config/name="Wrong section"
            """;
        using var fixture = new Fixture();
        File.WriteAllText(Path.Combine(fixture.Root, "project.godot"), text);
        var result = await new LocalGodotProjectWorkspace().OpenAsync(fixture.Root, TestContext.Current.CancellationToken);
        Assert.Equal("Correct name", result.Name);
        Assert.Equal("res://correct.tscn", result.MainScene);
    }

    [Theory]
    [InlineData("[application]\nconfig/name=123\nrun/main_scene=true")]
    [InlineData(";[application]\nconfig/name=\"Wrong\"\nrun/main_scene=\"res://wrong.tscn\"")]
    [InlineData("[rendering]\nconfig/name=\"Wrong\"\nrun/main_scene=\"res://wrong.tscn\"")]
    public async Task Unsupported_or_unrelated_settings_are_not_guessed(string text)
    {
        using var fixture = new Fixture();
        File.WriteAllText(Path.Combine(fixture.Root, "project.godot"), text);
        var result = await new LocalGodotProjectWorkspace().OpenAsync(fixture.Root, TestContext.Current.CancellationToken);
        Assert.Equal(Path.GetFileName(fixture.Root), result.Name);
        Assert.Null(result.MainScene);
    }

    private sealed class Fixture : IDisposable
    {
        public const string Uid = "uid://b8m8x9a8b7c6d";
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-config-" + Guid.NewGuid().ToString("N"));

        public Fixture()
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, "project.godot"),
                "config_version=5\n[application] ; comment\nconfig/name = \"Shop; \\\"Quoted\\\"\" ; comment\nrun/main_scene = \"" + Uid + "\" ; comment\n");
            File.WriteAllText(Path.Combine(Root, "main.gd"),
                "extends Node\nfunc _ready():\n\tprint(\"NINETOONE_CONFIG_IDENTITY_OK \", ProjectSettings.get_setting(\"application/config/name\"))\n\tget_tree().quit()\n");
            var scene = "[gd_scene load_steps=2 format=3 uid=\"" + Uid + "\"]\n[ext_resource type=\"Script\" path=\"res://main.gd\" id=\"1\"]\n[node name=\"Main\" type=\"Node\"]\nscript=ExtResource(\"1\")\n";
            File.WriteAllText(Path.Combine(Root, "main.tscn"), scene);
            var ignored = Directory.CreateDirectory(Path.Combine(Root, "ignored")).FullName;
            File.WriteAllText(Path.Combine(ignored, ".gdignore"), "");
            File.WriteAllText(Path.Combine(ignored, "duplicate.tscn"), scene);
        }

        public void Dispose() => Directory.Delete(Root, true);
    }

    [Fact]
    public async Task Open_uses_formatted_config_and_excludes_gdignore_without_writing()
    {
        using var fixture = new Fixture();
        var before = Directory.GetFiles(fixture.Root, "*", SearchOption.AllDirectories)
            .ToDictionary(x => x, File.ReadAllBytes);
        var project = await new LocalGodotProjectWorkspace().OpenAsync(fixture.Root, TestContext.Current.CancellationToken);
        Assert.Equal("Shop; \"Quoted\"", project.Name);
        Assert.Equal("res://main.tscn", project.MainScene);
        Assert.DoesNotContain(project.Files, x => x.RelativePath.StartsWith("ignored/", StringComparison.Ordinal));
        Assert.Equal(before.Count, Directory.GetFiles(fixture.Root, "*", SearchOption.AllDirectories).Length);
        foreach (var (path, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, ".godot")));
    }

    public static bool HasInstalledGodot => File.Exists(Environment.GetEnvironmentVariable("NINETOONE_GODOT_EXECUTABLE"));

    [Fact(SkipUnless = nameof(HasInstalledGodot), Skip = "Requires a real installed Godot engine.")]
    public async Task Installed_engine_agrees_with_native_project_identity()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        var workspace = new LocalGodotProjectWorkspace();
        var project = await workspace.OpenAsync(fixture.Root, token);
        Assert.Equal("Shop; \"Quoted\"", project.Name);
        Assert.Equal("res://main.tscn", project.MainScene);
        var config = File.ReadAllBytes(Path.Combine(fixture.Root, "project.godot"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var runner = new GodotProcessRunner();
        var exe = Environment.GetEnvironmentVariable("NINETOONE_GODOT_EXECUTABLE")!;
        var check = await runner.RunAsync(exe, fixture.Root, GodotLaunchMode.Check, token: timeout.Token);
        Assert.Equal(0, check.ExitCode);
        Assert.False(check.Stopped);
        Assert.Equal(0, GodotDiagnostics.Parse(check.Output).ErrorCount);
        var run = await runner.RunAsync(exe, fixture.Root, GodotLaunchMode.Run, token: timeout.Token);
        Assert.False(run.Stopped);
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("NINETOONE_CONFIG_IDENTITY_OK Shop; \"Quoted\"", run.Output);
        Assert.Equal(0, GodotDiagnostics.Parse(run.Output).ErrorCount);
        Assert.Equal(config, File.ReadAllBytes(Path.Combine(fixture.Root, "project.godot")));
        Assert.Equal(project.MainScene, (await workspace.OpenAsync(fixture.Root, token)).MainScene);
    }
}
