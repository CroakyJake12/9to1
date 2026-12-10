using System.Buffers.Binary;
using System.Text;
using System.Security.Cryptography;
using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Xunit;

namespace Haven.Application.Tests;

public sealed class GodotProjectFileOperationsTests
{
    public static bool IsLinux => OperatingSystem.IsLinux();
    private sealed class Rig : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-godot-files-" + Guid.NewGuid().ToString("N"));
        public string Project => Path.Combine(Root, "project");
        public LocalGodotProjectWorkspace Workspace { get; } = new();
        public Rig()
        {
            Directory.CreateDirectory(Project);
            File.WriteAllText(Path.Combine(Project, "project.godot"), "config_version=5\n[application]\nconfig/name=\"File operations test\"\n");
        }
        public void Dispose() => Directory.Delete(Root, true);
        public void AssertNoTemporaryFiles() => Assert.Empty(Directory.EnumerateFileSystemEntries(Project, ".9to1-save-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Created_folder_and_utf8_script_reopen_without_changing_project_configuration()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var configuration = File.ReadAllBytes(Path.Combine(rig.Project, "project.godot"));
        await rig.Workspace.CreateDirectoryAsync(rig.Project, "Scripts", token);
        const string text = "extends Node\r\n# café\r\n";
        var created = await rig.Workspace.CreateSourceAsync(rig.Project, "Scripts/player.gd", text, token);
        Assert.False(created.Utf8Bom);
        Assert.Equal(text, created.Text);
        var reopened = new LocalGodotProjectWorkspace();
        Assert.Equal(created, await reopened.ReadAsync(rig.Project, "Scripts/player.gd", token));
        var project = await reopened.OpenAsync(rig.Project, token);
        Assert.Equal(GodotFileKind.Script, Assert.Single(project.Files, x => x.RelativePath == "Scripts/player.gd").Kind);
        Assert.Equal(configuration, File.ReadAllBytes(Path.Combine(rig.Project, "project.godot")));
        rig.AssertNoTemporaryFiles();
    }

    [Fact]
    public async Task Scene_copy_retains_BOM_and_original_and_clears_only_the_scene_UID()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        const string source = "[gd_scene format=3 uid=\"uid://original\"]\r\n"
            + "[ext_resource type=\"Script\" uid=\"uid://external\" path=\"res://player.cs\" id=\"1\"]\r\n"
            + "[node name=\"World\" type=\"Node2D\"]\r\nscript = ExtResource(\"1\")\r\n";
        var originalPath = Path.Combine(rig.Project, "Original.tscn");
        File.WriteAllText(originalPath, source, new UTF8Encoding(true));
        var original = await rig.Workspace.ReadAsync(rig.Project, "Original.tscn", token);
        var copy = await rig.Workspace.CopySceneAsync(rig.Project, original, "Copy.tscn", token);
        Assert.True(copy.Utf8Bom);
        Assert.Equal(source.Replace(" uid=\"uid://original\"", ""), copy.Text);
        Assert.Equal(original, await rig.Workspace.ReadAsync(rig.Project, "Original.tscn", token));
        Assert.Equal(copy, await rig.Workspace.ReadAsync(rig.Project, "Copy.tscn", token));
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.CopySceneAsync(rig.Project, original, "Copy.tscn", token));
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.CopySceneAsync(rig.Project, original, "../Escape.tscn", token));
        File.WriteAllText(originalPath, source + "; changed\n");
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.CopySceneAsync(rig.Project, original, "Stale.tscn", token));
        Assert.False(File.Exists(Path.Combine(rig.Project, "Stale.tscn")));
        rig.AssertNoTemporaryFiles();
    }

    [Fact]
    public async Task Linux_asset_copy_refuses_swapped_source_and_overwrite()
    {
        if (!IsLinux) return;
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var source = Path.Combine(rig.Project, "Sprite.png");
        File.WriteAllBytes(source, [0, 1, 2, 3, 255]);
        var row = Assert.Single((await rig.Workspace.OpenAsync(rig.Project, token)).Files,
            file => file.RelativePath == "Sprite.png");
        await using var first = rig.Workspace.OpenAssetCopy(rig.Project, row, token);
        var copy = await first.CopyAsync("Sprite copy.png", token);
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(Path.Combine(rig.Project, copy.RelativePath)));
        await using var collision = rig.Workspace.OpenAssetCopy(rig.Project, row, token);
        await Assert.ThrowsAsync<IOException>(() => collision.CopyAsync(copy.RelativePath, token));
        await using var stale = rig.Workspace.OpenAssetCopy(rig.Project, row, token);
        File.Move(source, source + ".before");
        File.WriteAllBytes(source, [255, 2, 1, 0, 3]);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => stale.CopyAsync("Stale.png", token));
        Assert.False(File.Exists(Path.Combine(rig.Project, "Stale.png")));
        File.Delete(source);
        File.CreateSymbolicLink(source, source + ".before");
        Assert.Throws<IOException>(() => rig.Workspace.OpenAssetCopy(rig.Project, row, token));
        rig.AssertNoTemporaryFiles();
    }

    [Fact]
    public async Task Attached_CSharp_witness_refuses_same_bytes_on_a_replacement_inode()
    {
        if (!IsLinux) return;
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(rig.Project, "Player.cs");
        const string code = "public partial class Player { }\n";
        File.WriteAllText(path, code, new UTF8Encoding(true));
        var file = Assert.Single((await rig.Workspace.OpenAsync(rig.Project, token)).Files, row => row.RelativePath == "Player.cs");
        using var original = rig.Workspace.RetainAttachedCsharpRead(rig.Project, file, token);
        var saved = await original.ReadSavedAsync(token);
        Assert.True(saved.Utf8Bom);
        Assert.Equal(code, saved.Text);
        Assert.Equal(await rig.Workspace.ReadAsync(rig.Project, "Player.cs", token), saved);
        File.Move(path, path + ".old");
        File.WriteAllText(path, code, new UTF8Encoding(true));
        Assert.Throws<UnauthorizedAccessException>(() => original.DemandCurrent());
        using var replacement = rig.Workspace.RetainAttachedCsharpRead(rig.Project, file, token);
        Assert.Equal(saved, await replacement.ReadSavedAsync(token));
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            stream.Seek(5, SeekOrigin.End);
            stream.Seek(-7, SeekOrigin.Current);
            stream.WriteByte((byte)'!');
            stream.Flush(flushToDisk: true);
        }
        await Assert.ThrowsAsync<IOException>(() => replacement.ReadSavedAsync(token));
    }

    [Fact]
    public async Task Import_copies_exact_asset_bytes_and_never_replaces_a_collision_or_original()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var original = Path.Combine(rig.Root, "original sprite.png");
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII=");
        File.WriteAllBytes(original, bytes);
        await rig.Workspace.CreateDirectoryAsync(rig.Project, "Art", token);
        var asset = await rig.Workspace.ImportAssetAsync(rig.Project, original, "Art/sprite.png", token);
        Assert.Equal(GodotFileKind.Asset, asset.Kind);
        Assert.False(asset.CanEdit);
        Assert.Equal(bytes.Length, asset.Bytes);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(rig.Project, "Art/sprite.png")));
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.ImportAssetAsync(rig.Project, original, "Art/sprite.png", token));
        var preview = await new LocalGodotProjectWorkspace().ReadAssetPreviewAsync(rig.Project, "Art/sprite.png", token);
        Assert.Equal("image/png", preview.MimeType);
        Assert.Equal((1, 1), (preview.Width, preview.Height));
        Assert.Equal(bytes, preview.Bytes);
        Assert.Equal(bytes, File.ReadAllBytes(original));
        rig.AssertNoTemporaryFiles();
    }

    [Fact]
    public async Task Script_and_folder_creation_refuse_existing_files_and_folders()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        await rig.Workspace.CreateSourceAsync(rig.Project, "existing.gd", "extends Node\n", token);
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.CreateSourceAsync(rig.Project, "existing.gd", "replacement", token));
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.CreateDirectoryAsync(rig.Project, "existing.gd", token));
        await rig.Workspace.CreateDirectoryAsync(rig.Project, "scene.tscn", token);
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.CreateSourceAsync(rig.Project, "scene.tscn", "replacement", token));
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.CreateDirectoryAsync(rig.Project, "scene.tscn", token));
        Assert.Equal("extends Node\n", File.ReadAllText(Path.Combine(rig.Project, "existing.gd")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(rig.Project, "scene.tscn")));
        rig.AssertNoTemporaryFiles();
    }

    [Theory]
    [InlineData("../outside.gd")]
    [InlineData("nested/../../outside.gd")]
    [InlineData(".godot/cache.gd")]
    [InlineData(".git/config.gd")]
    [InlineData("nested\\outside.gd")]
    [InlineData("/absolute.gd")]
    [InlineData("C:/outside.gd")]
    [InlineData("script.gd:stream.gd")]
    [InlineData("bad*/script.gd")]
    [InlineData(".9to1-save-hidden.gd")]
    [InlineData("NUL.gd")]
    [InlineData("COM1.gd")]
    public async Task Additions_refuse_escaping_generated_and_ambiguous_paths(string path)
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var original = Path.Combine(rig.Root, "source.gd");
        File.WriteAllText(original, "original");
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.CreateSourceAsync(rig.Project, path, "source", token));
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.CreateDirectoryAsync(rig.Project, path, token));
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.ImportAssetAsync(rig.Project, original, path, token));
        Assert.Single(Directory.EnumerateFileSystemEntries(rig.Project));
        Assert.Equal("original", File.ReadAllText(original));
    }

    [Fact]
    public async Task Missing_parent_or_missing_project_refuses_publication()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.CreateSourceAsync(rig.Project, "missing/player.gd", "source", token));
        Assert.False(Directory.Exists(Path.Combine(rig.Project, "missing")));
        await Assert.ThrowsAnyAsync<IOException>(() => rig.Workspace.CreateSourceAsync(rig.Root, "player.gd", "source", token));
        Assert.False(File.Exists(Path.Combine(rig.Root, "player.gd")));
        rig.AssertNoTemporaryFiles();
    }

    [Fact]
    public async Task Invalid_text_leaves_no_partial_files()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.CreateSourceAsync(rig.Project, "null.gd", "text\0", token));
        await Assert.ThrowsAsync<EncoderFallbackException>(() => rig.Workspace.CreateSourceAsync(rig.Project, "invalid.gd", new string((char)0xd800, 1), token));
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.CreateSourceAsync(rig.Project, "huge.gd", new string('é', LocalGodotProjectWorkspace.MaximumSourceBytes), token));
        Assert.Single(Directory.EnumerateFileSystemEntries(rig.Project));
        rig.AssertNoTemporaryFiles();
    }

    [Fact]
    public async Task Streaming_import_accepts_assets_beyond_the_previous_fixed_size_ceiling()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var original = Path.Combine(rig.Root, "large.bin");
        // Deliberately bounded regression: one byte past the former 256 MiB ceiling.
        const long size = 256L * 1024 * 1024 + 1;
        using (var stream = File.Create(original))
        {
            stream.SetLength(size);
            stream.WriteByte(0xA5);
            stream.Position = size - 1;
            stream.WriteByte(0x5A);
        }
        var imported = await rig.Workspace.ImportAssetAsync(rig.Project, original, "large.bin", token);
        Assert.Equal(size, imported.Bytes);
        Assert.False(imported.CanEdit);
        Assert.Equal(GodotFileKind.Asset, imported.Kind);
        var destination = Path.Combine(rig.Project, "large.bin");
        await using var source = File.OpenRead(original);
        await using var copied = File.OpenRead(destination);
        Assert.Equal(size, copied.Length);
        Assert.Equal(await SHA256.HashDataAsync(source, token), await SHA256.HashDataAsync(copied, token));
        var project = await rig.Workspace.OpenAsync(rig.Project, token);
        Assert.Equal(imported, Assert.Single(project.Files, file => file.RelativePath == "large.bin"));
        rig.AssertNoTemporaryFiles();
    }

    [Fact]
    public async Task Empty_asset_import_remains_valid_and_does_not_overwrite()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var original = Path.Combine(rig.Root, "empty.bin");
        File.WriteAllBytes(original, []);
        var imported = await rig.Workspace.ImportAssetAsync(rig.Project, original, "empty.bin", token);
        Assert.Equal(0, imported.Bytes);
        Assert.Empty(File.ReadAllBytes(Path.Combine(rig.Project, "empty.bin")));
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.ImportAssetAsync(rig.Project, original, "empty.bin", token));
        rig.AssertNoTemporaryFiles();
    }

    [Fact]
    public async Task Already_cancelled_additions_leave_the_project_unchanged()
    {
        using var rig = new Rig();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var token = cancellation.Token;
        var original = Path.Combine(rig.Root, "asset.dat");
        File.WriteAllText(original, "asset");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Workspace.CreateSourceAsync(rig.Project, "cancelled.gd", "source", token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Workspace.CreateDirectoryAsync(rig.Project, "cancelled", token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Workspace.ImportAssetAsync(rig.Project, original, "cancelled.dat", token));
        Assert.Single(Directory.EnumerateFileSystemEntries(rig.Project));
    }

    [Fact]
    public async Task Concurrent_creators_publish_exactly_one_complete_file()
    {
        using var rig = new Rig();
        async Task<string?> Create(int index)
        {
            var source = "extends Node\n# " + index + "\n";
            try
            {
                await new LocalGodotProjectWorkspace().CreateSourceAsync(rig.Project, "shared.gd", source, TestContext.Current.CancellationToken);
                return source;
            }
            catch (IOException) { return null; }
        }
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(Create));
        var written = Assert.Single(results, x => x is not null);
        Assert.Equal(written, File.ReadAllText(Path.Combine(rig.Project, "shared.gd")));
        rig.AssertNoTemporaryFiles();
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Linux symbolic-link filesystem fixture.")]
    public async Task Linked_import_sources_parents_destinations_and_project_paths_are_refused()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var original = Path.Combine(rig.Root, "original.png");
        File.WriteAllText(original, "preserved");
        var sourceLink = Path.Combine(rig.Root, "source.png");
        File.CreateSymbolicLink(sourceLink, original);
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.ImportAssetAsync(rig.Project, sourceLink, "image.png", token));
        var destinationLink = Path.Combine(rig.Project, "linked.png");
        File.CreateSymbolicLink(destinationLink, original);
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.ImportAssetAsync(rig.Project, original, "linked.png", token));
        File.CreateSymbolicLink(Path.Combine(rig.Project, "dangling.gd"), Path.Combine(rig.Root, "missing.gd"));
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.CreateSourceAsync(rig.Project, "dangling.gd", "source", token));
        var outside = Path.Combine(rig.Root, "outside");
        Directory.CreateDirectory(outside);
        Directory.CreateSymbolicLink(Path.Combine(rig.Project, "linked"), outside);
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.CreateSourceAsync(rig.Project, "linked/source.gd", "source", token));
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.CreateDirectoryAsync(rig.Project, "linked/child", token));
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.ReadAssetPreviewAsync(rig.Project, "linked.png", token));
        var projectLink = Path.Combine(rig.Root, "project-link");
        Directory.CreateSymbolicLink(projectLink, rig.Project);
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.CreateDirectoryAsync(projectLink, "child", token));
        Assert.Equal("preserved", File.ReadAllText(original));
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
    }

    [Fact]
    public async Task Ignored_directory_refuses_additions_and_becomes_available_after_marker_removal()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var ignored = Directory.CreateDirectory(Path.Combine(rig.Project, "Excluded")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(ignored, "nested")).FullName;
        var marker = Path.Combine(ignored, ".gdignore");
        File.WriteAllText(marker, "");
        var original = Path.Combine(rig.Root, "asset.bin");
        File.WriteAllText(original, "original");
        var project = await rig.Workspace.OpenAsync(rig.Project, token);
        Assert.DoesNotContain(project.Files, f => f.RelativePath.StartsWith("Excluded/", StringComparison.Ordinal));
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.CreateSourceAsync(rig.Project, "Excluded/nested/new.gd", "extends Node", token));
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.CreateDirectoryAsync(rig.Project, "Excluded/nested/new", token));
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.ImportAssetAsync(rig.Project, original, "Excluded/nested/asset.bin", token));
        Assert.Empty(Directory.EnumerateFileSystemEntries(nested));
        Assert.Equal("original", File.ReadAllText(original));
        File.Delete(marker);
        var added = await rig.Workspace.CreateSourceAsync(rig.Project, "Excluded/nested/new.gd", "extends Node", token);
        Assert.Equal(added, await rig.Workspace.ReadAsync(rig.Project, added.RelativePath, token));
        Assert.Contains((await rig.Workspace.OpenAsync(rig.Project, token)).Files, f => f.RelativePath == added.RelativePath);
        rig.AssertNoTemporaryFiles();
    }

    [Fact]
    public async Task New_ignore_marker_invalidates_stale_source_and_preview_without_changing_saved_files()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var parent = Directory.CreateDirectory(Path.Combine(rig.Project, "Art")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(parent, "nested")).FullName;
        var script = Path.Combine(nested, "player.gd");
        var image = Path.Combine(nested, "sprite.png");
        File.WriteAllText(script, "extends Node");
        var png = PngHeader(1, 1);
        File.WriteAllBytes(image, png);
        var source = await rig.Workspace.ReadAsync(rig.Project, "Art/nested/player.gd", token);
        Assert.Equal(png, (await rig.Workspace.ReadAssetPreviewAsync(rig.Project, "Art/nested/sprite.png", token)).Bytes);
        File.WriteAllText(Path.Combine(parent, ".gdignore"), "");
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.ReadAsync(rig.Project, source.RelativePath, token));
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.SaveAsync(rig.Project, source, "extends Node2D", token));
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.ReadAssetPreviewAsync(rig.Project, "Art/nested/sprite.png", token));
        Assert.Equal("extends Node", File.ReadAllText(script));
        Assert.Equal(png, File.ReadAllBytes(image));
        Assert.DoesNotContain((await rig.Workspace.OpenAsync(rig.Project, token)).Files, f => f.RelativePath.StartsWith("Art/", StringComparison.Ordinal));
        rig.AssertNoTemporaryFiles();
    }

    [Fact]
    public async Task Reserved_save_artifact_is_not_an_editable_or_previewable_project_file()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var script = Path.Combine(rig.Project, ".9to1-save-stale.gd");
        var image = Path.Combine(rig.Project, ".9to1-save-stale.png");
        File.WriteAllText(script, "extends Node");
        var png = PngHeader(1, 1);
        File.WriteAllBytes(image, png);
        Assert.DoesNotContain((await rig.Workspace.OpenAsync(rig.Project, token)).Files,
            f => f.RelativePath.StartsWith(".9to1-save-", StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.ReadAsync(rig.Project, ".9to1-save-stale.gd", token));
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.ReadAssetPreviewAsync(rig.Project, ".9to1-save-stale.png", token));
        Assert.Equal("extends Node", File.ReadAllText(script));
        Assert.Equal(png, File.ReadAllBytes(image));
    }

    [Fact]
    public async Task Image_dimensions_are_bounded_before_a_native_decoder_is_called()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(rig.Project, "oversized.png");
        File.WriteAllBytes(path, PngHeader(8193, 1));
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.ReadAssetPreviewAsync(rig.Project, "oversized.png", token));
        File.WriteAllBytes(path, PngHeader(8192, 8192));
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.ReadAssetPreviewAsync(rig.Project, "oversized.png", token));
        File.WriteAllBytes(path, PngHeader(uint.MaxValue, 1));
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.ReadAssetPreviewAsync(rig.Project, "oversized.png", token));
        using (var stream = File.Create(path)) stream.SetLength(LocalGodotProjectWorkspace.MaximumPreviewBytes + 1);
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.ReadAssetPreviewAsync(rig.Project, "oversized.png", token));
        File.WriteAllBytes(path, [0, 1, 2, 3]);
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.ReadAssetPreviewAsync(rig.Project, "oversized.png", token));
    }

    [Fact]
    public async Task Jpeg_and_webp_header_dimensions_are_read_without_executing_or_decoding_assets()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        // Header fixtures test admission only, not successful image decoding.
        File.WriteAllBytes(Path.Combine(rig.Project, "sample.jpg"), [0xff, 0xd8, 0xff, 0xc0, 0, 11, 8, 0, 32, 0, 64, 1, 1, 0x11, 0, 0xff, 0xd9]);
        var jpeg = await rig.Workspace.ReadAssetPreviewAsync(rig.Project, "sample.jpg", token);
        Assert.Equal((64, 32), (jpeg.Width, jpeg.Height));
        Assert.Equal("image/jpeg", jpeg.MimeType);
        File.WriteAllBytes(Path.Combine(rig.Project, "sample.webp"), WebpHeader(64, 32));
        var webp = await rig.Workspace.ReadAssetPreviewAsync(rig.Project, "sample.webp", token);
        Assert.Equal((64, 32), (webp.Width, webp.Height));
        Assert.Equal("image/webp", webp.MimeType);
        File.WriteAllBytes(Path.Combine(rig.Project, "wrong.png"), WebpHeader(64, 32));
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.ReadAssetPreviewAsync(rig.Project, "wrong.png", token));
        File.WriteAllText(Path.Combine(rig.Project, "drawing.svg"), "<svg/>");
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.ReadAssetPreviewAsync(rig.Project, "drawing.svg", token));
    }

    private static byte[] PngHeader(uint width, uint height)
    {
        var header = new byte[33];
        new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), 13);
        "IHDR"u8.CopyTo(header.AsSpan(12));
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(16), width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(20), height);
        return header;
    }

    private static byte[] WebpHeader(int width, int height)
    {
        var header = new byte[26];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 18);
        "WEBPVP8L"u8.CopyTo(header.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), 5);
        header[20] = 0x2f;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(21), (uint)((width - 1) | (height - 1) << 14));
        return header;
    }
}
