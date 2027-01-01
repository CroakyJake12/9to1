using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Application.Games;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesWorkspaceTests
{
    internal sealed record SavedGame(string Root, string Id, string RelativePath, string Preferences)
    {
        internal string Path => System.IO.Path.Combine(Root, RelativePath);
        internal GamesCodeDocumentRoute Code => GamesCodeDocumentRoute.Parse(GamesCodeDocumentRoute.For(Root, RelativePath));
    }

    internal sealed class Profile : IAppPaths, IDisposable
    {
        private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("games-source-");
        public string DataDirectory => _data.FullName;
        public string DatabasePath => Path.Combine(DataDirectory, "test.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "missing.json");
        public void Dispose() => _data.Delete(recursive: true);
    }

    internal static async Task<SavedGame> CreateSavedGame(IAppPaths profile, string text, CancellationToken token)
    {
        var directory = Directory.CreateDirectory(Path.Combine(profile.DataDirectory, "Games"));
        var created = await new GamesCanonicalProjectStore().CreateAsync(directory.FullName, "Journey", "3d",
            GameEngineFoundation.PinnedUe6Revision, token);
        var root = Path.Combine(directory.FullName, "Journey");
        var preferences = Path.Combine(directory.FullName,
            "workspace-" + Convert.ToHexStringLower(SHA256.HashData("test"u8)) + ".json");
        var game = new SavedGame(root, created.Id, "scripts/Logic.cs", preferences);
        await File.WriteAllTextAsync(game.Path, text, new UTF8Encoding(false), token);
        await File.WriteAllTextAsync(preferences, JsonSerializer.Serialize(new { Schema = 1, CanonicalProjects = new[] { root } }), token);
        return game;
    }

    internal static T Find<T>(GamesWorkspacePage page, string id) where T : Control =>
        Assert.Single(page.GetVisualDescendants().OfType<T>(), item => item.Name == "games-" + id);

    internal static async Task Click(GamesWorkspacePage page, string id, CancellationToken token)
    {
        var button = Find<Button>(page, id);
        Assert.True(button.IsEffectivelyVisible, id + " must be visible.");
        Assert.True(button.IsEffectivelyEnabled, id + " must be enabled.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var timeout = DateTime.UtcNow.AddSeconds(10);
        while (page.HasActiveWork && DateTime.UtcNow < timeout) await Task.Delay(10, token);
        Assert.False(page.HasActiveWork);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Saved_source_uses_the_embedded_editor_rechecks_authority_and_publishes_only_after_commit()
    {
        var token = TestContext.Current.CancellationToken;
        using var profile = new Profile();
        const string saved = "public class Logic { }\n";
        const string edit = "public class Logic { public int Count { get; set; } }\n";
        var game = await CreateSavedGame(profile, saved, token);
        var admitted = true;
        var publications = new List<string>();
        var page = new GamesWorkspacePage(profile, "test",
            _ => admitted ? Task.CompletedTask : Task.FromException(new UnauthorizedAccessException("Access expired.")),
            token, codeDocument: game.Code, engineCatalog: new DefaultGameEngineCatalog(),
            signalListingChange: root => { publications.Add(root); return publications.Count; });
        var window = new Window { Width = 1100, Height = 780, Content = page };
        TextBox? editor = null;
        try
        {
            await page.InitializeAsync(token);
            window.Show();
            window.UpdateLayout();
            editor = Find<TextBox>(page, "source");
            Assert.True(editor.IsEffectivelyVisible);
            Assert.Equal(saved, editor.Text);
            var clean = page.CaptureCloseSnapshot();
            Assert.NotNull(clean);
            editor.Text = edit;
            Assert.True(page.HasDirtySource);
            Assert.False(page.IsCloseSnapshotCurrent(clean));
            Assert.False(page.PrepareToClose());
            page.PersistDraftNow();
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(game.Preferences)!, "draft-*.json"));
            admitted = false;
            await Click(page, "source-save", token);
            Assert.True(page.HasDirtySource);
            Assert.Contains("Access expired", Find<TextBlock>(page, "source-notice").Text);
            Assert.Equal(saved, await File.ReadAllTextAsync(game.Path, token));
            Assert.Empty(publications);
            admitted = true;
            await Click(page, "source-save", token);
            Assert.False(page.HasDirtySource);
            Assert.True(page.PrepareToClose());
            Assert.Equal(edit, await File.ReadAllTextAsync(game.Path, token));
            Assert.Equal(game.Root, Assert.Single(publications));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(game.Preferences)!, "draft-*.json"));
            Assert.Empty(Directory.GetFiles(game.Root, "*.uproject"));
        }
        finally
        {
            if (editor is not null && page.HasDirtySource) editor.Text = saved;
            window.Close();
            page.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Recovery_refuses_external_changes_and_discard_requires_confirmation()
    {
        using var profile = new Profile();
        var token = TestContext.Current.CancellationToken;
        var game = await CreateSavedGame(profile, "original", token);
        using (var draft = new GamesDraftStore(game.Preferences, game.Root, game.Id, game.RelativePath))
            draft.Write(GamesSourceSnapshot.FromText(game.RelativePath, "original"), "draft");
        await File.WriteAllTextAsync(game.Path, "external", token);
        var page = new GamesWorkspacePage(profile, "test", _ => Task.CompletedTask, token,
            codeDocument: game.Code, engineCatalog: new DefaultGameEngineCatalog());
        var window = new Window { Width = 1000, Height = 720, Content = page };
        TextBox? editor = null;
        try
        {
            await page.InitializeAsync(token);
            window.Show();
            window.UpdateLayout();
            editor = Find<TextBox>(page, "source");
            Assert.True(page.HasDirtySource);
            Assert.Equal("draft", editor.Text);
            await Click(page, "source-save", token);
            Assert.Contains("changed on disk", Find<TextBlock>(page, "source-notice").Text);
            Assert.True(page.HasDirtySource);
            await Click(page, "source-discard", token);
            Assert.True(page.HasDirtySource);
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(game.Preferences)!, "draft-*.json"));
            await Click(page, "source-discard", token);
            Assert.False(page.HasDirtySource);
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(game.Preferences)!, "draft-*.json"));
            Assert.Equal("external", await File.ReadAllTextAsync(game.Path, token));
        }
        finally
        {
            if (editor is not null && page.HasDirtySource) editor.Text = "original";
            window.Close();
            page.Dispose();
        }
    }

    [Fact]
    public async Task Recovery_is_exclusive_bounded_and_bound_to_the_saved_project_identity()
    {
        using var profile = new Profile();
        var game = await CreateSavedGame(profile, "first", TestContext.Current.CancellationToken);
        var source = GamesSourceSnapshot.FromText(game.RelativePath, "first");
        using (var held = new GamesDraftStore(game.Preferences, game.Root, game.Id, game.RelativePath))
        {
            held.Write(source, "draft");
            Assert.Throws<IOException>(() =>
            {
                using var second = new GamesDraftStore(game.Preferences, game.Root, game.Id, game.RelativePath);
            });
            Assert.Throws<InvalidDataException>(() => held.Write(source, "damaged\0text"));
            Assert.Throws<InvalidDataException>(() => held.Write(source with { Sha256 = "bad" }, "draft"));
            Assert.Throws<InvalidDataException>(() => held.Write(source, new string('x', GamesCanonicalFormat.MaximumDocumentBytes + 1)));
        }
        using var replacement = new GamesDraftStore(game.Preferences, game.Root, Guid.NewGuid().ToString("N"), game.RelativePath);
        Assert.Null(replacement.Read());
        using var reopened = new GamesDraftStore(game.Preferences, game.Root, game.Id, game.RelativePath);
        Assert.Equal("draft", reopened.Read()!.Text);
        reopened.Clear();
        Assert.Null(reopened.Read());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"isPlaying":false,"isPaused":true}""")]
    [InlineData("""{"isPlaying":"true","isPaused":false}""")]
    [InlineData("""{"isPlaying":true}""")]
    [InlineData("null")]
    public void Unknown_play_state_is_not_confirmation(string json)
    {
        using var status = JsonDocument.Parse(json);
        Assert.Throws<InvalidOperationException>(() => GamesWorkspacePage.ReadConfirmedUe6Status(status.RootElement));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void Reads_consistent_status_from_the_bridge_contract(bool playing, bool paused)
    {
        var status = JsonSerializer.SerializeToElement(new { isPlaying = playing, isPaused = paused });
        Assert.Equal((playing, paused), GamesWorkspacePage.ReadConfirmedUe6Status(status));
    }
}
