using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesAssetPickerAdmissionTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    [AvaloniaFact]
    public async Task Returned_local_asset_imports_through_the_real_writer_and_preview_without_overwriting_a_collision()
    {
        var token = TestContext.Current.CancellationToken;
        var admissions = 0;
        using var rig = new Rig(token, _ => { admissions++; return Task.CompletedTask; });
        await rig.OpenAsync(token);
        var before = admissions;
        rig.Get<TextBox>("new-path").Text = "assets/";
        FilePickerOpenOptions? actualOptions = null;
        await rig.Page.ImportAssetFromPickerAsync(options =>
        {
            actualOptions = options;
            return Task.FromResult<IReadOnlyList<IStorageFile>>([rig.StorageFile()]);
        }, token);
        rig.Refresh();

        Assert.NotNull(actualOptions);
        Assert.False(actualOptions.AllowMultiple);
        Assert.Equal("Import an asset into Picker fixture", actualOptions.Title);
        Assert.True(admissions > before);
        Assert.Equal(rig.AssetBytes, File.ReadAllBytes(rig.Imported));
        Assert.Equal(rig.AssetBytes, File.ReadAllBytes(rig.ExternalAsset));
        Assert.NotNull(rig.Get<Image>("asset-preview").Source);
        await rig.ShowAsync("development");
        Assert.Equal("assets/texture.png", rig.Get<TextBlock>("file-heading").Text);
        await rig.ShowAsync("assets");
        Assert.Equal(Rig.Script, File.ReadAllText(rig.ScriptPath));

        rig.Get<TextBox>("new-path").Text = "assets/";
        var collision = await Record.ExceptionAsync(() => rig.Page.ImportAssetFromPickerAsync(
            _ => Task.FromResult<IReadOnlyList<IStorageFile>>([rig.StorageFile()]), token));
        Assert.NotNull(collision);
        Assert.Contains("already exists", collision.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(rig.AssetBytes, File.ReadAllBytes(rig.Imported));
        Assert.Equal(rig.AssetBytes, File.ReadAllBytes(rig.ExternalAsset));
    }

    [AvaloniaFact]
    public async Task Actor_withdrawal_while_the_picker_is_open_refuses_before_project_mutation()
    {
        var token = TestContext.Current.CancellationToken;
        var denied = false;
        var reads = 0;
        using var rig = new Rig(token, _ =>
        {
            reads++;
            return denied ? Task.FromException(new UnauthorizedAccessException("Original Games actor changed.")) : Task.CompletedTask;
        });
        await rig.OpenAsync(token);
        await rig.ShowAsync("development");
        var source = rig.Get<TextBox>("source");
        await rig.ShowAsync("assets");
        rig.Get<TextBox>("new-path").Text = "assets/";
        var picker = NewSignal<IReadOnlyList<IStorageFile>>();
        var before = reads;
        var pending = rig.Track(rig.Page.ImportAssetFromPickerAsync(_ => picker.Task, token));
        Exception? failure;
        try
        {
            Assert.False(pending.IsCompleted);
            Assert.Equal(before, reads);
            denied = true;
        }
        finally
        {
            picker.TrySetResult([rig.StorageFile()]);
            failure = await Record.ExceptionAsync(() => pending.WaitAsync(Deadline, CancellationToken.None));
        }
        Assert.IsType<UnauthorizedAccessException>(failure);
        Assert.Equal(before + 1, reads);
        Assert.False(File.Exists(rig.Imported));
        Assert.Equal(Rig.Script, source.Text);
        Assert.Equal(Rig.Script, File.ReadAllText(rig.ScriptPath));
        Assert.Equal(rig.AssetBytes, File.ReadAllBytes(rig.ExternalAsset));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Selection_or_draft_change_during_renewed_authorization_cannot_retarget_the_import(bool changeProject)
    {
        var token = TestContext.Current.CancellationToken;
        var hold = false;
        var entered = NewSignal();
        var release = NewSignal();
        using var rig = new Rig(token, _ =>
        {
            if (!hold) return Task.CompletedTask;
            hold = false;
            entered.TrySetResult();
            return release.Task;
        });
        await rig.OpenAsync(token);
        rig.Get<TextBox>("new-path").Text = "assets/";
        hold = true;
        var pending = rig.Track(rig.Page.ImportAssetFromPickerAsync(
            _ => Task.FromResult<IReadOnlyList<IStorageFile>>([rig.StorageFile()]), token));
        Exception? failure;
        try
        {
            await entered.Task.WaitAsync(Deadline, token);
            Assert.False(pending.IsCompleted);
            if (changeProject) await rig.Page.OpenProjectAsync(rig.OtherProject, token);
            else { await rig.ShowAsync("development"); rig.Get<TextBox>("source").Text = Rig.Script + "# unsaved current draft\n"; }
        }
        finally
        {
            release.TrySetResult();
            failure = await Record.ExceptionAsync(() => pending.WaitAsync(Deadline, CancellationToken.None));
        }
        var refusal = Assert.IsType<InvalidOperationException>(failure);
        Assert.Contains(changeProject ? "project or source changed" : "source changed", refusal.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(rig.Imported));
        Assert.False(File.Exists(Path.Combine(rig.OtherProject, "assets", "texture.png")));
        Assert.Equal(Rig.Script, File.ReadAllText(rig.ScriptPath));
        Assert.Equal(rig.AssetBytes, File.ReadAllBytes(rig.ExternalAsset));
        if (changeProject) Assert.Equal("Other fixture", rig.Get<TextBlock>("project").Text);
        else
        {
            Assert.True(rig.Page.HasDirtySource);
            Assert.Equal(Rig.Script + "# unsaved current draft\n", rig.Get<TextBox>("source").Text);
        }
    }

    [AvaloniaFact]
    public async Task Cancellation_while_a_noncancelable_picker_is_open_joins_its_return_without_importing()
    {
        var token = TestContext.Current.CancellationToken;
        var reads = 0;
        using var rig = new Rig(token, _ => { reads++; return Task.CompletedTask; });
        await rig.OpenAsync(token);
        rig.Get<TextBox>("new-path").Text = "assets/";
        using var withdrawal = CancellationTokenSource.CreateLinkedTokenSource(token);
        var picker = NewSignal<IReadOnlyList<IStorageFile>>();
        var before = reads;
        var pending = rig.Track(rig.Page.ImportAssetFromPickerAsync(_ => picker.Task, withdrawal.Token));
        Exception? failure;
        try
        {
            withdrawal.Cancel();
            Assert.False(pending.IsCompleted); // No abandoned native picker task.
        }
        finally
        {
            picker.TrySetResult([rig.StorageFile()]);
            failure = await Record.ExceptionAsync(() => pending.WaitAsync(Deadline, CancellationToken.None));
        }
        var canceled = Assert.IsAssignableFrom<OperationCanceledException>(failure);
        Assert.Equal(withdrawal.Token, canceled.CancellationToken);
        Assert.True(pending.IsCanceled);
        Assert.Equal(before, reads);
        Assert.False(File.Exists(rig.Imported));
        await rig.ShowAsync("development");
        Assert.Equal(Rig.Script, rig.Get<TextBox>("source").Text);
        Assert.Equal(rig.AssetBytes, File.ReadAllBytes(rig.ExternalAsset));
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static TaskCompletionSource<T> NewSignal<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Paths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "state.db");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "legacy.json");
    }

    private sealed class Rig : IDisposable
    {
        internal const string Script = "extends Node\n# preserved picker fixture\n";
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-games-picker-" + Guid.NewGuid().ToString("N"));
        internal string Project => Path.Combine(Root, "project");
        internal string OtherProject => Path.Combine(Root, "other-project");
        internal string ExternalAsset => Path.Combine(Root, "texture.png");
        internal string Imported => Path.Combine(Project, "assets", "texture.png");
        internal string ScriptPath => Path.Combine(Project, "main.gd");
        internal byte[] AssetBytes { get; } = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII=");
        internal GamesWorkspacePage Page { get; }
        private readonly Window _window;
        private readonly List<Task> _pending = [];

        internal Rig(CancellationToken token, Func<CancellationToken, Task> authorize)
        {
            Directory.CreateDirectory(Path.Combine(Project, "assets"));
            Directory.CreateDirectory(Path.Combine(OtherProject, "assets"));
            File.WriteAllText(Path.Combine(Project, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Picker fixture\"\n");
            File.WriteAllText(Path.Combine(OtherProject, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Other fixture\"\n");
            File.WriteAllText(ScriptPath, Script);
            File.WriteAllBytes(ExternalAsset, AssetBytes);
            Page = new GamesWorkspacePage(new Paths(Path.Combine(Root, "profile")), "picker-test", authorize, token);
            _window = new Window { Content = Page, Width = 1180, Height = 900 };
            _window.Show(); Refresh();
        }

        internal async Task OpenAsync(CancellationToken token)
        {
            await Page.InitializeAsync(token);
            await Page.OpenProjectAsync(Project, token);
            await Page.ActAsync("assets");
            Refresh();
            var files = Get<SelectingItemsControl>("files");
            files.SelectedItem = files.Items.Cast<object>().Single(value => value.ToString()!.EndsWith(" · main.gd", StringComparison.Ordinal));
            await Page.ActAsync("open-file");
            await Page.ActAsync("development");
            Refresh();
            Assert.Equal(Script, Get<TextBox>("source").Text);
            await Page.ActAsync("assets");
            Refresh();
            // Add and Import live in the contextual Contents dialog; open it once
            // so the real mounted path field is part of the exercised UI.
            await Page.ActAsync("contents-add");
            Refresh();
        }

        internal async Task ShowAsync(string destination) { await Page.ActAsync(destination); Refresh(); }

        internal IStorageFile StorageFile()
        {
            // Same maintained Avalonia local storage item used by the overlay's
            // picker-lifetime tests. The platform dialog itself is not simulated
            // as native acceptance; only its actual returned-item continuation is.
            var type = typeof(IStorageFile).Assembly.GetType("Avalonia.Platform.Storage.FileIO.BclStorageFile")
                ?? throw new InvalidOperationException("The maintained local storage-file type is unavailable.");
            return (IStorageFile)(Activator.CreateInstance(type, new FileInfo(ExternalAsset))
                ?? throw new InvalidOperationException("The actual local storage file was not created."));
        }

        internal Task Track(Task task) { _pending.Add(task); return task; }
        internal void Refresh() { Dispatcher.UIThread.RunJobs(); _window.UpdateLayout(); }
        internal T Get<T>(string key) where T : Control =>
            Page.GetVisualDescendants().OfType<T>().Single(control => control.Name == "games-" + key);
        public void Dispose()
        {
            if (_pending.Any(task => !task.IsCompleted))
                throw new InvalidOperationException("A picker continuation did not settle; its disposable fixture was retained at " + Root);
            // Restore only this test's deliberately edited, unsaved control text;
            // source and preservation assertions run before fixture cleanup.
            if (Page.HasDirtySource) Get<TextBox>("source").Text = Script;
            Page.Dispose();
            _window.Close();
            Directory.Delete(Root, true);
        }
    }

    [AvaloniaFact]
    public async Task Dropped_local_files_import_through_the_real_writer_and_keep_an_existing_file()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig(token, _ => Task.CompletedTask);
        await rig.OpenAsync(token);
        await rig.Page.ImportDroppedFilesAsync([rig.ExternalAsset], token);
        rig.Refresh();
        Assert.Equal(rig.AssetBytes, File.ReadAllBytes(Path.Combine(rig.Project, "texture.png")));
        Assert.Equal(rig.AssetBytes, File.ReadAllBytes(rig.ExternalAsset));
        Assert.Contains("Imported 1 dropped file", rig.Get<TextBlock>("status").Text, StringComparison.Ordinal);

        File.WriteAllText(Path.Combine(rig.Project, "texture.png"), "kept");
        await rig.Page.ImportDroppedFilesAsync([rig.ExternalAsset], token);
        rig.Refresh();
        Assert.Contains("kept 1 existing file", rig.Get<TextBlock>("status").Text, StringComparison.Ordinal);
        Assert.Equal("kept", File.ReadAllText(Path.Combine(rig.Project, "texture.png")));
    }
}
