using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Tests;

public sealed class UserPreferencesServiceTaskScopeTests : IDisposable
{
    private readonly Paths _paths = new();
    [Fact]
    public void Shown_tasks_defaults_to_all_tasks_and_persists_explicit_changes()
    {
        var preferences = new UserPreferencesService(_paths);
        Assert.Equal(TaskShownScope.AllTasks, preferences.ShownTasks);
        preferences.SetShownTasks(TaskShownScope.TaskSpaceOnly);
        Assert.Equal(TaskShownScope.TaskSpaceOnly, new UserPreferencesService(_paths).ShownTasks);
        preferences.SetShownTasks(TaskShownScope.AllTasks);
        Assert.Equal(TaskShownScope.AllTasks, new UserPreferencesService(_paths).ShownTasks);
    }
    [Fact]
    public void Task_scope_is_isolated_to_the_existing_preference_store_and_preserves_other_space_settings()
    {
        using var other = new Paths();
        var first = new UserPreferencesService(_paths);
        var second = new UserPreferencesService(other);
        var space = Guid.NewGuid();
        first.SetSpaceSubmitMode(space, SpaceSubmitMode.Queue);
        first.SetShownTasks(TaskShownScope.TaskSpaceOnly);
        Assert.Equal(TaskShownScope.TaskSpaceOnly, new UserPreferencesService(_paths).ShownTasks);
        Assert.Equal(TaskShownScope.AllTasks, second.ShownTasks);
        Assert.Equal(SpaceSubmitMode.Queue, new UserPreferencesService(_paths).GetSpaceSubmitMode(space, false));
        Assert.Null(second.GetSpaceSubmitMode(space, false));
    }
    [Fact]
    public void Unsupported_saved_scope_is_not_applied_and_survives_unrelated_preference_saves()
    {
        Directory.CreateDirectory(_paths.DataDirectory);
        var path = Path.Combine(_paths.DataDirectory, "preferences.json");
        File.WriteAllText(path, "{\"shownTasks\":99,\"futureOwnerPreference\":{\"keep\":true}}");
        var preferences = new UserPreferencesService(_paths);
        Assert.Equal(TaskShownScope.AllTasks, preferences.ShownTasks);
        preferences.SetDefaultTabAppKey("keep-owner-choice");
        using var saved = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(99, saved.RootElement.GetProperty("shownTasks").GetInt32());
        Assert.True(saved.RootElement.GetProperty("futureOwnerPreference").GetProperty("keep").GetBoolean());
        Assert.Throws<ArgumentOutOfRangeException>(() => preferences.SetShownTasks((TaskShownScope)99));
    }
    [Fact]
    public void Malformed_permissions_and_runtime_options_are_safe_without_rewriting_unknown_values()
    {
        Directory.CreateDirectory(_paths.DataDirectory);
        var file = Path.Combine(_paths.DataDirectory, "preferences.json");
        File.WriteAllText(file, """
            {
              "havenUiAppearanceVersion": 2, "filePermission": "2", "commandPermission": "Ask,FullAccess",
              "browserPermission": "999", "computerPermission": "autosafe", "defaultEffort": "77",
              "dulchePolicy": "unrecognised", "alwaysLoaded": true, "future": 42
            }
            """);

        var first = new UserPreferencesService(_paths);
        Assert.Equal(PermissionMode.Ask, first.FilePermission);
        Assert.Equal(PermissionMode.Ask, first.CommandPermission);
        Assert.Equal(PermissionMode.Ask, first.BrowserPermission);
        Assert.Equal(PermissionMode.AutoSafe, first.ComputerPermission);
        Assert.Equal(EffortLevel.Medium, first.DefaultEffort);
        Assert.Equal("never", first.DulchePolicy);
        Assert.False(first.AlwaysLoaded);
        first.SetDefaultTabAppKey("files");
        using var saved = JsonDocument.Parse(File.ReadAllText(file));
        Assert.Equal("2", saved.RootElement.GetProperty("filePermission").GetString());
        Assert.Equal("unrecognised", saved.RootElement.GetProperty("dulchePolicy").GetString());
        Assert.Equal(42, saved.RootElement.GetProperty("future").GetInt32());
    }

    [Fact]
    public void Rejected_changes_cannot_poison_the_next_commit_or_change_effective_access()
    {
        var prefs = new UserPreferencesService(_paths);
        prefs.SetModelDefaults("local", EffortLevel.High);
        prefs.SetToolPermissions(PermissionMode.Ask, PermissionMode.AutoSafe, PermissionMode.Ask, PermissionMode.Ask);
        prefs.SetAdvancedModelOptions(0.6, 8192, 15);
        var file = Path.Combine(_paths.DataDirectory, "preferences.json");
        var before = File.ReadAllBytes(file);
        foreach (var invalid in new[] { double.NaN, double.NegativeInfinity, double.PositiveInfinity })
            Assert.Throws<ArgumentOutOfRangeException>(() => prefs.SetAdvancedModelOptions(invalid, 2048, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => prefs.SetModelDefaults(null, (EffortLevel)999));
        Assert.Throws<ArgumentOutOfRangeException>(() => prefs.SetToolPermissions(
            PermissionMode.FullAccess, PermissionMode.Ask, PermissionMode.Ask, (PermissionMode)999));
        Assert.Throws<ArgumentOutOfRangeException>(() => prefs.SetDulchePolicy("unknown"));
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Equal(PermissionMode.Ask, prefs.FilePermission);
        Assert.Equal(0.6, prefs.GenerationOptions.Temperature);
        prefs.SetDulchePolicy("active");
        var restored = new UserPreferencesService(_paths);
        Assert.Equal("active", restored.DulchePolicy);
        Assert.Equal(PermissionMode.AutoSafe, restored.CommandPermission);
        Assert.Equal(EffortLevel.High, restored.DefaultEffort);
        Assert.Equal(8192, restored.GenerationOptions.ContextLimit);
        Assert.Equal(15, restored.GenerationOptions.ActionLimit);
    }

    [Fact]
    public void Newer_preferences_are_preserved_when_a_legacy_setter_is_invoked()
    {
        Directory.CreateDirectory(_paths.DataDirectory);
        var file = Path.Combine(_paths.DataDirectory, "preferences.json");
        const string original = """{"havenUiAppearanceVersion":100,"newSetting":true}""";
        File.WriteAllText(file, original);
        var prefs = new UserPreferencesService(_paths);
        Assert.Equal(UserPreferenceRecoveryState.Incompatible, prefs.RecoveryState);
        Assert.Throws<InvalidOperationException>(() => prefs.SetDulchePolicy("always"));
        Assert.False(prefs.AlwaysLoaded);
        Assert.Equal(original, File.ReadAllText(file));
    }

    public void Dispose() => _paths.Dispose();
    private sealed class Paths : IAppPaths, IDisposable
    {
        public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "tasks-scope-preferences-" + Guid.NewGuid().ToString("N"));
        public string DatabasePath => Path.Combine(DataDirectory, "unused.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");
        public void Dispose() { if (Directory.Exists(DataDirectory)) Directory.Delete(DataDirectory, true); }
    }
}
