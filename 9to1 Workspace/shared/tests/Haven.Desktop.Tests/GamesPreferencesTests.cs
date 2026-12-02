using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesPreferencesTests
{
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
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-games-preferences-" + Guid.NewGuid().ToString("N"));
        public Paths Paths { get; }
        public Rig() { Directory.CreateDirectory(Root); Paths = new(Path.Combine(Root, "profile")); }
        public string Project(string name, string script = "main.gd")
        {
            var root = Path.Combine(Root, name); Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "project.godot"), $"config_version=5\n[application]\nconfig/name=\"{name}\"\n");
            File.WriteAllText(Path.Combine(root, script), "extends Node\n");
            return root;
        }
        public string PreferencesPath => Assert.Single(Directory.GetFiles(Path.Combine(Paths.DataDirectory, "Games"), "workspace-*.json"));
        public JsonObject Read() => JsonNode.Parse(File.ReadAllText(PreferencesPath))!.AsObject();
        public void Dispose() => Directory.Delete(Root, true);
    }

    private sealed class Mounted(Rig rig) : IDisposable
    {
        public GamesWorkspacePage Page { get; } = new(rig.Paths, "shared-preferences-test", _ => Task.CompletedTask,
            TestContext.Current.CancellationToken);
        private Window? _window;
        public async Task InitializeAsync()
        {
            _window = new Window { Content = Page, Width = 1180, Height = 800 };
            _window.Show(); _window.UpdateLayout();
            await Page.InitializeAsync(TestContext.Current.CancellationToken);
            Layout();
        }
        public void Layout() { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); _window?.UpdateLayout(); }
        public void Dispose() { Page.Dispose(); _window?.Close(); }
    }

    private static Task Open(Mounted host, string root) => host.Page.OpenProjectAsync(root, TestContext.Current.CancellationToken);
    private static JsonObject ProjectEntry(JsonObject preferences, string root) => preferences["Projects"]!.AsArray()
        .Select(x => x!.AsObject()).Single(x => x["Root"]!.GetValue<string>() == root);
    private static string? Value(JsonObject preferences, string name) => preferences[name]?.GetValue<string>();
    private static async Task ChooseRecent(Mounted host, string root)
    {
        await host.Page.ActAsync("projects");
        host.Layout();
        var list = host.Page.GetVisualDescendants().OfType<ComboBox>().Single(x => x.Name == "games-recent");
        list.SelectedItem = list.Items.Cast<object>().Single(x => x.ToString()!.EndsWith(root, StringComparison.Ordinal));
    }
    private static async Task ChooseFile(Mounted host, string relative)
    {
        await host.Page.ActAsync("development");
        host.Layout();
        var list = host.Page.GetVisualDescendants().OfType<ListBox>().Single(x => x.Name == "games-files");
        list.SelectedItem = list.Items.Cast<object>().Single(x => x.ToString()!.EndsWith(relative, StringComparison.Ordinal));
    }
    // The picker is a separate host boundary. Supply its resolved path to the actual
    // private preference record, then exercise the production save and disk restart path.
    private static void SetRuntime(GamesWorkspacePage page, string executable)
    {
        var field = typeof(GamesWorkspacePage).GetField("_preferences", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var json = JsonSerializer.SerializeToNode(field.GetValue(page), field.FieldType)!.AsObject();
        json["Executable"] = executable;
        field.SetValue(page, JsonSerializer.Deserialize(json.ToJsonString(), field.FieldType));
    }
    private static Task Save(GamesWorkspacePage page, CancellationToken token) => (Task)typeof(GamesWorkspacePage)
        .GetMethod("SavePreferencesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, [token])!;

    [AvaloniaFact]
    public async Task Interleaved_tabs_preserve_both_projects_and_pins_after_restart()
    {
        using var rig = new Rig();
        var projectA = rig.Project("A"); var projectB = rig.Project("B");
        using (var first = new Mounted(rig))
        using (var second = new Mounted(rig))
        {
            await first.InitializeAsync(); await second.InitializeAsync();
            await Open(first, projectA); await Open(second, projectB);
            await ChooseRecent(first, projectA); await first.Page.ActAsync("pin");
            await ChooseRecent(second, projectB); await second.Page.ActAsync("pin");
            var saved = rig.Read();
            Assert.Equal(2, saved["Projects"]!.AsArray().Count);
            Assert.True(ProjectEntry(saved, projectA)["Pinned"]!.GetValue<bool>());
            Assert.True(ProjectEntry(saved, projectB)["Pinned"]!.GetValue<bool>());
            Assert.Equal(projectB, Value(saved, "SelectedRoot"));
        }
        using var restarted = new Mounted(rig);
        await restarted.InitializeAsync();
        var current = rig.Read();
        Assert.True(ProjectEntry(current, projectA)["Pinned"]!.GetValue<bool>());
        Assert.True(ProjectEntry(current, projectB)["Pinned"]!.GetValue<bool>());
        Assert.Equal(projectB, Value(current, "SelectedRoot"));
    }

    [AvaloniaFact]
    public async Task Project_name_refresh_keeps_another_tabs_new_pin_for_the_same_root()
    {
        using var rig = new Rig(); var root = rig.Project("Original");
        using var first = new Mounted(rig); using var second = new Mounted(rig);
        await first.InitializeAsync(); await Open(first, root); await second.InitializeAsync();
        await ChooseRecent(first, root); await first.Page.ActAsync("pin");
        File.WriteAllText(Path.Combine(root, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Renamed\"\n");
        await Open(second, root);
        var project = ProjectEntry(rig.Read(), root);
        Assert.Equal("Renamed", project["Name"]!.GetValue<string>());
        Assert.True(project["Pinned"]!.GetValue<bool>());
        await ChooseRecent(second, root); await second.Page.ActAsync("pin");
        Assert.False(ProjectEntry(rig.Read(), root)["Pinned"]!.GetValue<bool>());
    }

    [AvaloniaFact]
    public async Task Explicit_reopen_of_an_unchanged_local_selection_becomes_the_saved_selection()
    {
        using var rig = new Rig();
        var projectA = rig.Project("A"); var projectB = rig.Project("B");
        using (var first = new Mounted(rig))
        using (var second = new Mounted(rig))
        {
            await first.InitializeAsync(); await second.InitializeAsync();
            await Open(first, projectA); await Open(second, projectB);
            Assert.Equal(projectB, Value(rig.Read(), "SelectedRoot"));
            // A/null equals first's old baseline, but this is an explicit user selection.
            await Open(first, projectA);
            var saved = rig.Read();
            Assert.Equal(projectA, Value(saved, "SelectedRoot"));
            Assert.Null(Value(saved, "SelectedFile"));
            Assert.Equal(2, saved["Projects"]!.AsArray().Count);
        }
        using var restarted = new Mounted(rig); await restarted.InitializeAsync();
        Assert.Equal(projectA, Value(rig.Read(), "SelectedRoot"));
        var title = restarted.Page.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "games-project").Text;
        Assert.Equal("A", title);
    }

    [AvaloniaFact]
    public async Task Unrelated_pin_save_preserves_latest_runtime_and_the_complete_selected_project_file_pair()
    {
        using var rig = new Rig();
        var rootA = rig.Project("A", "first.gd"); var rootB = rig.Project("B", "second.gd");
        File.WriteAllText(Path.Combine(rootA, "alternate.gd"), "extends Node\n");
        using var first = new Mounted(rig); using var second = new Mounted(rig);
        await first.InitializeAsync(); await second.InitializeAsync();
        await Open(first, rootA); await ChooseFile(first, "first.gd"); await first.Page.ActAsync("open-file");
        await Open(second, rootB); await ChooseFile(second, "second.gd"); await second.Page.ActAsync("open-file");
        var runtime = Path.Combine(rig.Root, "owner-selected-godot");
        SetRuntime(second.Page, runtime); await Save(second.Page, TestContext.Current.CancellationToken);
        await ChooseRecent(first, rootA); await first.Page.ActAsync("pin");
        var saved = rig.Read();
        Assert.Equal(runtime, Value(saved, "Executable"));
        Assert.Equal(rootB, Value(saved, "SelectedRoot"));
        Assert.Equal("second.gd", Value(saved, "SelectedFile"));
        // First's merged preferences now name B, while its actual open project remains A.
        // Selecting another file must publish A/alternate.gd as one pair.
        await ChooseFile(first, "alternate.gd"); await first.Page.ActAsync("open-file");
        saved = rig.Read();
        Assert.Equal(rootA, Value(saved, "SelectedRoot"));
        Assert.Equal("alternate.gd", Value(saved, "SelectedFile"));
        Assert.Equal(runtime, Value(saved, "Executable"));
    }

    [AvaloniaFact]
    public async Task Cancellation_preserves_original_bytes_and_does_not_advance_the_unsaved_runtime_baseline()
    {
        using var rig = new Rig(); using var host = new Mounted(rig);
        await host.InitializeAsync(); await Open(host, rig.Project("A"));
        var before = File.ReadAllBytes(rig.PreferencesPath);
        var runtime = Path.Combine(rig.Root, "another-godot"); SetRuntime(host.Page, runtime);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Save(host.Page, cancellation.Token));
        Assert.Equal(before, File.ReadAllBytes(rig.PreferencesPath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(rig.PreferencesPath)!, "*.tmp"));
        await Save(host.Page, TestContext.Current.CancellationToken);
        Assert.Equal(runtime, Value(rig.Read(), "Executable"));
    }

    [AvaloniaFact]
    public async Task Corrupt_saved_preferences_are_preserved_and_the_operation_reports_failure()
    {
        using var rig = new Rig(); using var host = new Mounted(rig);
        var root = rig.Project("A"); await host.InitializeAsync(); await Open(host, root);
        const string corrupt = "{ deliberately interrupted external write";
        File.WriteAllText(rig.PreferencesPath, corrupt);
        await ChooseRecent(host, root); await host.Page.ActAsync("pin");
        Assert.Equal(corrupt, File.ReadAllText(rig.PreferencesPath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(rig.PreferencesPath)!, "*.tmp"));
        var status = host.Page.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "games-status").Text;
        Assert.NotNull(status);
        Assert.DoesNotContain("Project opened", status);
        Assert.DoesNotContain("Source saved", status);
    }

    [AvaloniaFact]
    public async Task Full_recent_list_retains_a_pin_and_the_new_selected_project_at_the_hundred_project_limit()
    {
        using var rig = new Rig();
        using (var seed = new Mounted(rig))
        { await seed.InitializeAsync(); await Open(seed, rig.Project("Seed")); }
        var preferences = rig.Read();
        var items = new JsonArray();
        for (var index = 0; index < 100; index++) items.Add(new JsonObject
        {
            ["Root"] = Path.Combine(rig.Root, "old-" + index), ["Name"] = "Old " + index, ["Pinned"] = index == 99
        });
        preferences["Projects"] = items; preferences["SelectedRoot"] = null; preferences["SelectedFile"] = null;
        File.WriteAllText(rig.PreferencesPath, preferences.ToJsonString());
        using var host = new Mounted(rig); await host.InitializeAsync();
        var newest = rig.Project("Newest"); await Open(host, newest);
        var saved = rig.Read();
        Assert.Equal(100, saved["Projects"]!.AsArray().Count);
        Assert.True(ProjectEntry(saved, Path.Combine(rig.Root, "old-99"))["Pinned"]!.GetValue<bool>());
        Assert.Equal("Newest", ProjectEntry(saved, newest)["Name"]!.GetValue<string>());
        Assert.Equal(newest, Value(saved, "SelectedRoot"));
    }
}
