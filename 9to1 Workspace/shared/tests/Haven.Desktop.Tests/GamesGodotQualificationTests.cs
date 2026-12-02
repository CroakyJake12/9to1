using System.Text;
using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>
/// Games qualification against the engine actually installed on this machine. Every
/// fixture lives in the OS temporary directory, never in the owner's project, and a
/// missing engine skips rather than failing the build.
/// </summary>
public sealed class GamesGodotQualificationTests
{
    private static string? Engine => GodotProcessRunner.FindExecutable();

    /// <summary>A real 1x1 PNG so the preview path decodes an actual supported format.</summary>
    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static string NewProject(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "games-qualification", name + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "project.godot"), """
            ; Engine configuration file.
            config_version=5

            [application]

            config/name="Qualification"
            run/main_scene="res://main.tscn"

            [rendering]

            renderer/rendering_method="mobile"
            """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.WriteAllText(Path.Combine(root, "main.tscn"), """
            [gd_scene format=3]

            [node name="Main" type="Node2D"]
            """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.WriteAllText(Path.Combine(root, "main.gd"), """
            extends Node2D

            func _ready() -> void:
                print("games qualification")
            """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return root;
    }

    [Fact]
    public void Installed_engine_is_discoverable()
    {
        if (Engine is null) Assert.Skip("No Godot engine is installed or discoverable on this machine.");
        Assert.True(Path.IsPathFullyQualified(Engine));
        Assert.True(File.Exists(Engine));
    }

    [Fact]
    public async Task Disposable_project_opens_and_round_trips_authoring()
    {
        var root = NewProject("roundtrip");
        try
        {
            var workspace = new LocalGodotProjectWorkspace();
            var project = await workspace.OpenAsync(root, TestContext.Current.CancellationToken);
            Assert.Equal(root, project.Root);
            Assert.Contains(project.Files, file => file.RelativePath == "main.tscn" && file.Kind == GodotFileKind.Scene);
            Assert.Contains(project.Files, file => file.RelativePath == "main.gd" && file.Kind == GodotFileKind.Script);

            var scene = await workspace.ReadAsync(root, "main.tscn", TestContext.Current.CancellationToken);
            var saved = await workspace.SaveAsync(root, scene, scene.Text.Replace("Main", "Authored", StringComparison.Ordinal), TestContext.Current.CancellationToken);
            Assert.Contains("Authored", saved.Text);
            var reopened = await workspace.ReadAsync(root, "main.tscn", TestContext.Current.CancellationToken);
            Assert.Equal(saved.Sha256, reopened.Sha256);
            Assert.Contains("Authored", reopened.Text);

            var script = await workspace.CreateSourceAsync(root,
                "player.gd", "extends CharacterBody2D\n\nfunc _ready() -> void:\n\tprint(\"ready\")\n", TestContext.Current.CancellationToken);
            Assert.Equal("player.gd", script.RelativePath);

            // An explicit, non-overwriting import: the parent folder is created first,
            // exactly as the Games asset picker does for a new destination.
            await workspace.CreateDirectoryAsync(root, "art", TestContext.Current.CancellationToken);
            var assetPath = Path.Combine(root, "icon.png");
            await File.WriteAllBytesAsync(assetPath, OnePixelPng, TestContext.Current.CancellationToken);
            var imported = await workspace.ImportAssetAsync(root, assetPath, "art/icon.png", TestContext.Current.CancellationToken);
            Assert.Equal("art/icon.png", imported.RelativePath);
            var preview = await workspace.ReadAssetPreviewAsync(root, "art/icon.png", TestContext.Current.CancellationToken);
            Assert.Equal("image/png", preview.MimeType);
            Assert.Equal(1, preview.Width);
            Assert.Equal(1, preview.Height);
            Assert.Equal(OnePixelPng, preview.Bytes);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task Disposable_project_imports_and_checks_headless()
    {
        var engine = Engine;
        if (engine is null) Assert.Skip("No Godot engine is installed or discoverable on this machine.");
        var root = NewProject("check");
        try
        {
            var runner = new GodotProcessRunner();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(
                TestContext.Current.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromMinutes(3));
            var result = await runner.RunAsync(engine, root, GodotLaunchMode.Check, token: deadline.Token);
            Assert.Equal(0, result.ExitCode);
            Assert.DoesNotContain("SCRIPT ERROR", result.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("ERROR: Parse Error", result.Output, StringComparison.Ordinal);
        }
        finally { TryDelete(root); }
    }

    private static void TryDelete(string root)
    {
        try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
