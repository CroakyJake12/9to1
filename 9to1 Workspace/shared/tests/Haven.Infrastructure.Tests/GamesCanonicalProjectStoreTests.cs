using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Xunit;

namespace Haven.Infrastructure.Tests;

public sealed class GamesCanonicalProjectStoreTests : IDisposable
{
    private readonly DirectoryInfo _parent = Directory.CreateTempSubdirectory("9to1-games-");
    private readonly GamesCanonicalProjectStore _store = new();
    private const string Revision = GameEngineFoundation.PinnedUe6Revision;
    private string Root => Path.Combine(_parent.FullName, "Journey");
    private string Manifest => Path.Combine(Root, GamesCanonicalFormat.ProjectFileName);

    private Task<GamesCanonicalProject> Create(string dimension = "2d") =>
        _store.CreateAsync(_parent.FullName, "Journey", dimension, Revision, default);

    public void Dispose() => _parent.Delete(recursive: true);

    [Fact]
    public async Task Adding_a_HUD_preserves_existing_scripts_and_binds_only_the_saved_component()
    {
        var project = await Create();
        var existing = Path.Combine(Root, "scripts", "ButtonHandler.cs");
        await File.WriteAllTextAsync(existing, "public class MyExistingCode { }");
        var button = await _store.AddHudButtonAsync(Root, default);
        var reloaded = await new GamesCanonicalProjectStore().OpenProjectAsync(Root, default);
        Assert.Equal(project.Id, reloaded.Id);
        Assert.Equal(button.UiPath, Assert.Single(reloaded.Ui).Path);
        var scene = await _store.OpenSceneAsync(Root, Assert.Single(project.Scenes).Path, default);
        var components = Assert.Single(scene.Entities).Components;
        var handler = Assert.Single(components, item => item.Id == button.TargetComponentId);
        Assert.Equal("scripts/ButtonHandler2.cs", handler.Script);
        Assert.Contains(button.TargetMethod, await File.ReadAllTextAsync(Path.Combine(Root, handler.Script!)));
        Assert.Equal("public class MyExistingCode { }", await File.ReadAllTextAsync(existing));
        Assert.Equal(button, Assert.Single(await _store.GetHudButtonsAsync(Root, default)));
        await Assert.ThrowsAsync<GamesCanonicalException>(() => _store.AddHudButtonAsync(Root, default));
        Assert.Single((await _store.OpenProjectAsync(Root, default)).Ui);
        Assert.Empty(Directory.EnumerateFiles(Root, "*.9to1-save-*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Losing_write_access_during_HUD_creation_never_leaves_a_partial_component(int revokeAt)
    {
        var project = await Create();
        var scene = Path.Combine(Root, Assert.Single(project.Scenes).Path);
        var manifest = await File.ReadAllBytesAsync(Manifest);
        var before = await File.ReadAllBytesAsync(scene);
        var writes = 0;
        var store = new GamesCanonicalProjectStore(_ => ++writes < revokeAt ? Task.CompletedTask
            : Task.FromException(new UnauthorizedAccessException("Project access expired.")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.AddHudButtonAsync(Root, default));
        Assert.Equal(manifest, await File.ReadAllBytesAsync(Manifest));
        Assert.Equal(before, await File.ReadAllBytesAsync(scene));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(Root, "scripts")));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(Root, "ui")));
        Assert.Empty(Directory.EnumerateFiles(Root, "*.9to1-save-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task An_external_manifest_change_during_import_wins_and_the_source_is_retained()
    {
        await Create();
        var source = Path.Combine(_parent.FullName, "Photo.png");
        await File.WriteAllBytesAsync(source, [1, 2, 3, 4]);
        var before = await File.ReadAllTextAsync(Manifest);
        var changed = before.Replace("Journey", "External");
        Assert.NotEqual(before, changed);
        var store = new GamesCanonicalProjectStore(async token =>
        {
            if (Directory.EnumerateFiles(Path.Combine(Root, "assets")).Any())
                await File.WriteAllTextAsync(Manifest, changed, token);
        });
        await Assert.ThrowsAsync<GamesCanonicalException>(() =>
            store.ImportAssetAsync(Root, source, "Reference", "image", default));
        Assert.Equal(changed, await File.ReadAllTextAsync(Manifest));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, await File.ReadAllBytesAsync(source));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(Root, "assets")));
    }

    [Fact]
    public async Task Parallel_scene_edits_can_publish_only_one_revision_of_the_same_snapshot()
    {
        var token = CancellationToken.None;
        var scenePath = Assert.Single((await Create()).Scenes).Path;
        var entity = await _store.AddEntityAsync(Root, scenePath, "Marker", null, token);
        var before = await _store.OpenSceneAsync(Root, scenePath, token);
        var manifest = await File.ReadAllBytesAsync(Manifest, token);
        async Task<string?> Edit(string name)
        {
            var after = before with
            {
                Entities = before.Entities.Select(row => row.Id == entity.Id ? row with { Name = name } : row).ToArray()
            };
            try
            {
                await new GamesCanonicalProjectStore().ApplySceneRevisionAsync(Root, scenePath, before, after, token);
                return name;
            }
            catch (GamesCanonicalException error)
            {
                Assert.Contains("scene changed", error.Message);
                return null;
            }
        }
        var results = await Task.WhenAll(Edit("First"), Edit("Second"), Edit("Third"));
        var winner = Assert.Single(results, item => item is not null);
        var saved = await _store.OpenSceneAsync(Root, scenePath, token);
        Assert.Equal(winner, saved.Entities.Single(item => item.Id == entity.Id).Name);
        Assert.Equal(manifest, await File.ReadAllBytesAsync(Manifest, token));
        Assert.Empty(Directory.GetFiles(Path.Combine(Root, "scenes"), "*.9to1-save-*"));
    }

    [Fact]
    public async Task Loss_of_authority_or_replacement_during_scene_review_preserves_the_latest_file()
    {
        var token = CancellationToken.None;
        var scenePath = Assert.Single((await Create()).Scenes).Path;
        var file = Path.Combine(Root, scenePath);
        var entity = await _store.AddEntityAsync(Root, scenePath, "Marker", null, token);
        var before = await _store.OpenSceneAsync(Root, scenePath, token);
        var bytes = await File.ReadAllBytesAsync(file, token);
        GamesCanonicalScene Rename(string name) => before with
        {
            Entities = before.Entities.Select(row => row.Id == entity.Id ? row with { Name = name } : row).ToArray()
        };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _store.ApplySceneRevisionAsync(Root, scenePath, before,
            Rename("Denied"), token, _ => throw new UnauthorizedAccessException()));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(file, token));

        var external = Rename("Other editor");
        var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var replacement = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(external, options);
        var error = await Assert.ThrowsAsync<GamesCanonicalException>(() => _store.ApplySceneRevisionAsync(Root, scenePath,
            before, Rename("Stale"), token, ct => File.WriteAllBytesAsync(file, replacement, ct)));
        Assert.Contains("scene changed", error.Message);
        Assert.Equal(replacement, await File.ReadAllBytesAsync(file, token));
        Assert.Empty(Directory.GetFiles(Path.Combine(Root, "scenes"), "*.9to1-save-*"));
    }

    [Theory]
    [InlineData("2d")]
    [InlineData("3d")]
    public async Task Create_edit_reopen_and_stage_without_starting_an_engine(string dimension)
    {
        var project = await Create(dimension);
        var main = Assert.Single(project.Scenes);
        Assert.Equal(project.MainScene, main.Id);
        Assert.Equal("unreal-ue6", project.Engine.Kind);
        Assert.Equal(Revision, project.Engine.Revision);
        var original = await _store.OpenSceneAsync(Root, main.Path, default);
        var parent = Assert.Single(original.Entities);
        var child = await _store.AddEntityAsync(Root, main.Path, "Bridge", parent.Id, default);
        var extra = await _store.AddSceneAsync(Root, "Other", dimension, default);
        var reloaded = await new GamesCanonicalProjectStore().OpenProjectAsync(Root, default);
        Assert.Equal(project.Id, reloaded.Id);
        Assert.Contains(extra, reloaded.Scenes);
        var scene = await _store.OpenSceneAsync(Root, main.Path, default);
        Assert.Equal(parent.Id, scene.Entities.Single(entity => entity.Id == child.Id).Parent);
        var staged = await _store.StageAsync(Root, default);
        Assert.Equal(project.Id, staged.ProjectId);
        Assert.False(staged.Materialized);
        Assert.Contains(staged.Map, item => item.CanonicalId == child.Id && item.Kind == "entity");
        Assert.All(staged.Map, item =>
        {
            Assert.False(item.Materialized);
            Assert.Matches("^sha256:[a-f0-9]{64}$", item.CanonicalRevision);
        });
        Assert.Equal(staged.CanonicalDigest, (await _store.StageAsync(Root, default)).CanonicalDigest);
        Assert.Empty(Directory.EnumerateFiles(Root, "*.uproject", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Concurrent_creators_publish_one_complete_project_without_replacing_the_winner()
    {
        var attempts = Enumerable.Range(0, 5).Select(async _ =>
        {
            try { return await Create(); }
            catch (GamesCanonicalException) { return null; }
        });
        var created = Assert.Single((await Task.WhenAll(attempts)).OfType<GamesCanonicalProject>());
        Assert.Equal(created.Id, (await _store.OpenProjectAsync(Root, default)).Id);
        Assert.Equal(new[] { Root }, Directory.EnumerateFileSystemEntries(_parent.FullName));
        var content = File.ReadAllBytes(Manifest);
        await Assert.ThrowsAsync<GamesCanonicalException>(() => Create());
        Assert.Equal(content, File.ReadAllBytes(Manifest));
    }

    [Theory]
    [InlineData("../other", "3d", Revision)]
    [InlineData(" Old", "3d", Revision)]
    [InlineData("Bad.", "2d", Revision)]
    [InlineData("New", "4d", Revision)]
    [InlineData("New", "3d", "0000000000000000000000000000000000000000")]
    public async Task Refuse_unknown_inputs_before_creating_a_directory(string name, string dimension, string revision)
    {
        await Assert.ThrowsAsync<GamesCanonicalException>(() =>
            _store.CreateAsync(_parent.FullName, name, dimension, revision, default));
        Assert.Empty(_parent.EnumerateFileSystemInfos());
    }

    [Fact]
    public async Task Invalid_or_duplicate_manifest_fields_and_mismatched_scene_identity_stay_untouched()
    {
        var created = await Create();
        var json = File.ReadAllText(Manifest);
        foreach (var broken in new[]
        {
            json.Replace("unreal-ue6\"", "other\""),
            json.Insert(json.IndexOf('{') + 1, "\"id\":\"" + created.Id + "\","),
            json.Replace(created.MainScene!, Guid.NewGuid().ToString("N"))
        })
        {
            Assert.NotEqual(json, broken);
            File.WriteAllText(Manifest, broken);
            await Assert.ThrowsAsync<GamesCanonicalException>(() => _store.OpenProjectAsync(Root, default));
            Assert.Equal(broken, File.ReadAllText(Manifest));
            Assert.False(Directory.Exists(Path.Combine(Root, ".9to1")));
        }
    }

    [Fact]
    public async Task Reviewed_source_save_checks_project_text_cancellation_and_concurrent_edit()
    {
        var created = await Create();
        const string relative = "scripts/Logic.cs";
        var absolute = Path.Combine(Root, relative);
        File.WriteAllText(absolute, "before");
        Task Save(string id, string replacement, CancellationToken token = default) =>
            _store.WriteReviewedResourceAsync(Root, id, relative, "before", replacement, token);
        await Assert.ThrowsAsync<GamesCanonicalException>(() => Save(Guid.NewGuid().ToString("N"), "wrong game"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Save(created.Id, "cancelled", new(true)));
        await Assert.ThrowsAsync<GamesCanonicalException>(() => Save(created.Id, "bad\0text"));
        await Assert.ThrowsAsync<GamesCanonicalException>(() => Save(created.Id,
            new string('é', GamesCanonicalFormat.MaximumDocumentBytes / 2 + 1)));
        Assert.Equal("before", File.ReadAllText(absolute));
        async Task<string?> Compete(string text)
        {
            try { await Save(created.Id, text); return text; }
            catch (GamesCanonicalException) { return null; }
        }
        var winner = Assert.Single((await Task.WhenAll(Compete("local"), Compete("remote"))).OfType<string>());
        Assert.Equal(winner, await _store.ReadResourceAsync(Root, relative, default));
        await Assert.ThrowsAsync<GamesCanonicalException>(() => Save(created.Id, "stale"));
        Assert.Equal(winner, File.ReadAllText(absolute));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(absolute)!, "*.9to1-save-*"));
    }

    [Fact]
    public async Task Reviewed_cui_must_be_well_formed_with_unique_buttons_and_staging_binds_its_actual_bytes()
    {
        var project = await Create();
        await _store.AddHudButtonAsync(Root, default);
        var ui = Assert.Single((await _store.OpenProjectAsync(Root, default)).Ui);
        var before = await _store.ReadResourceAsync(Root, ui.Path, default);
        var originalStage = await _store.StageAsync(Root, default);
        foreach (var invalid in new[] { "<broken", "<Cui><Button id='a'/><Button id='a'/></Cui>" })
            await Assert.ThrowsAsync<GamesCanonicalException>(() =>
                _store.WriteReviewedResourceAsync(Root, project.Id, ui.Path, before, invalid, default));
        Assert.Equal(before, File.ReadAllText(Path.Combine(Root, ui.Path)));
        await _store.WriteReviewedResourceAsync(Root, project.Id, ui.Path, before, before + "\n", default);
        var after = await _store.StageAsync(Root, default);
        Assert.NotEqual(originalStage.CanonicalDigest, after.CanonicalDigest);
        var uiRevision = after.Map.Single(item => item.CanonicalId == ui.Id).CanonicalRevision;
        Assert.Matches("^sha256:[a-f0-9]{64}$", uiRevision);
        var handler = Assert.Single(Directory.GetFiles(Path.Combine(Root, "scripts"), "*.cs", SearchOption.AllDirectories));
        File.AppendAllText(handler, "\n// revision\n");
        Assert.NotEqual(after.CanonicalDigest, (await _store.StageAsync(Root, default)).CanonicalDigest);
    }

    [Fact]
    public async Task Image_preview_and_stage_require_the_registered_asset_digest_and_project()
    {
        var project = await Create();
        var source = Path.Combine(_parent.FullName, "asset.png");
        byte[] bytes = [137, 80, 78, 71, 13, 10, 26, 10];
        File.WriteAllBytes(source, bytes);
        var asset = await _store.ImportAssetAsync(Root, source, "Picture", "texture", default);
        Assert.Equal(bytes, await _store.ReadPictureResourceAsync(Root, project.Id, asset.Path, default));
        await Assert.ThrowsAsync<GamesCanonicalException>(() => _store.ReadPictureResourceAsync(Root, "wrong", asset.Path, default));
        await Assert.ThrowsAsync<GamesCanonicalException>(() => _store.WriteResourceAsync(Root, asset.Path, "overwrite", default));
        File.WriteAllText(Path.Combine(Root, asset.Path), "changed");
        await Assert.ThrowsAsync<GamesCanonicalException>(() => _store.ReadPictureResourceAsync(Root, project.Id, asset.Path, default));
        await Assert.ThrowsAsync<GamesCanonicalException>(() => _store.StageAsync(Root, default));
        Assert.False(Directory.Exists(Path.Combine(Root, ".9to1")));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("scripts/../assets/other")]
    [InlineData("scripts/sub/../../outside")]
    [InlineData("scripts//Logic.cs")]
    [InlineData("scripts/.local/Logic.cs")]
    [InlineData("scripts/obj/Logic.cs")]
    [InlineData("scripts\\other.cs")]
    [InlineData("/absolute.cs")]
    [InlineData("ui/aux.cui:stream")]
    public async Task Refuses_nonportable_resource_paths(string path)
    {
        var created = await Create();
        await Assert.ThrowsAsync<GamesCanonicalException>(() => _store.ReadResourceAsync(Root, path, default));
        await Assert.ThrowsAsync<GamesCanonicalException>(() =>
            _store.WriteReviewedResourceAsync(Root, created.Id, path, "", "changed", default));
    }

    [Fact]
    public async Task Linked_ancestor_cannot_redirect_reads_writes_staging_or_managed_components()
    {
        if (OperatingSystem.IsWindows()) return; // Creating links requires an OS privilege on some Windows hosts.
        var project = await Create();
        var other = _parent.CreateSubdirectory("other").FullName;
        var source = Path.Combine(other, "Logic.cs");
        File.WriteAllText(source, "original");
        const string relative = "scripts/alias/Logic.cs";
        Directory.CreateSymbolicLink(Path.Combine(Root, "scripts", "alias"), other);
        Directory.CreateSymbolicLink(Path.Combine(Root, ".9to1"), other);
        await Assert.ThrowsAsync<GamesCanonicalException>(() => _store.ReadResourceAsync(Root, relative, default));
        await Assert.ThrowsAsync<GamesCanonicalException>(() =>
            _store.WriteReviewedResourceAsync(Root, project.Id, relative, "original", "changed", default));
        await Assert.ThrowsAsync<GamesCanonicalException>(() => _store.StageAsync(Root, default));
        var component = new GamesCanonicalComponent("id", "csharp", "A", relative, null, null, null) { Methods = ["OnReady"] };
        Assert.Equal("invalid_script", Assert.Throws<GamesCsharpHostException>(() =>
            new GamesCsharpComponentHost(Root).Invoke(component, "OnReady", default)).Code);
        Assert.Equal("original", File.ReadAllText(source));
        Assert.Equal(new[] { source }, Directory.GetFileSystemEntries(other));
    }
}
