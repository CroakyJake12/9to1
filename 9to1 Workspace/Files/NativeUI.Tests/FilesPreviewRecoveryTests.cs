using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using HavenOS.Files.NativeUI;

namespace Haven.Desktop.Tests;

public sealed partial class FilesNativeBrowserMutationTests
{
    [AvaloniaTheory]
    [InlineData(false, "The file is missing or has changed since this copy was recorded.")]
    [InlineData(true, "The file has changed since this copy was recorded.")]
    public async Task Restore_shows_the_precise_revision_refusal_without_reading_replacement_text_into_the_view(
        bool replace, string expected)
    {
        var token = TestContext.Current.CancellationToken;
        await using var h = await Harness.CreateAsync(token);
        var actor = h.Workspace.Actor;
        var file = await CreatePresentationFileAsync(h, "restore-revision.txt", token);
        var row = (await h.Workspace.Provider.GetAsync(file, token)).Value!;
        var folder = (await h.Workspace.Directories.ResolveProfileAsync(Guid.Parse(actor.ProfileId), "write", token)).Value!;
        var path = Path.Combine(folder.DirectoryPath, row.Name);
        var bytes = await File.ReadAllBytesAsync(path, token);
        if (replace)
        {
            // Keep the size unchanged, so the content check catches the replacement.
            bytes[0] ^= 1;
            await File.WriteAllBytesAsync(path, bytes, token);
        }
        else File.Delete(path);
        var before = await h.Workspace.Provider.GetStoreEvidenceAsync(h.Workspace.Configuration.StoreId, token);
        await using var view = new FilesNativeBrowserSurface(h.Browser, null, actor,
            new OriginalPreviewFixtureReadiness(h), CancellationToken.None);
        var window = new Window { Content = view, Width = 1060, Height = 800 };
        window.Show();
        try
        {
            await view.OpenOriginalTextPreviewLocationAsync(h.Workspace.Configuration.StoreId,
                h.Parent.Value, file.Value, row.CurrentRevisionId!.Value.Value, token);
            window.UpdateLayout();
            Assert.True(view.OriginalPublicationIsAlive);
            Assert.True(view.TryGetOriginalLocation(out var store, out var parent, out _));
            Assert.Equal(h.Workspace.Configuration.StoreId, store);
            Assert.Equal(h.Parent.Value, parent);
            Assert.False(view.TryGetOriginalTextPreviewLocation(out _, out _, out _));
            Assert.Equal(row.Name, ReadNativeValue(view, "TextPreviewTitle"));
            Assert.Equal("", ReadNativeValue(view, "TextPreviewContent"));
            Assert.Equal(expected, ReadNativeValue(view, "TextPreviewMessage"));
            var notice = Assert.Single(view.GetVisualDescendants().OfType<TextBlock>(),
                item => item.Name == "files-preview-message");
            Assert.True(notice.IsEffectivelyVisible);
            Assert.Equal(expected, notice.Text);
            Assert.True(view.CanPrepareOriginalClose());
            var close = view.CloseAndDrainAsync();
            Assert.Same(close, view.CloseAndDrainAsync());
            await close;
            Assert.False(view.OriginalPublicationIsAlive);
            Assert.Equal(before, await h.Workspace.Provider.GetStoreEvidenceAsync(h.Workspace.Configuration.StoreId, token));
            if (replace) Assert.Equal(bytes, await File.ReadAllBytesAsync(path, token));
            else Assert.False(File.Exists(path));
        }
        finally { await view.CloseAndDrainAsync(); window.Close(); }
    }
}
