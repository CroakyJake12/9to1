using Haven.Application;
using Haven.Desktop.Services;
using HavenOS.Apps.Spaces;

namespace Haven.Desktop.Tests;

/// <summary>Durable, profile-scoped V7 Space selector preference. These tests use the real
/// versioned settings store and never render or select a Space.</summary>
public sealed class SpacesSelectorPreferencesTests
{
    private sealed class Paths : IAppPaths
    {
        public Paths() { Directory.CreateDirectory(DataDirectory); }
        public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "spaces-selector-" + Guid.NewGuid().ToString("N"));
        public string DatabasePath => Path.Combine(DataDirectory, "fixture.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");
    }

    [Fact]
    public async Task Defaults_to_the_sidebar_and_persists_a_saved_dropdown_choice()
    {
        var paths = new Paths();
        var store = new VersionedAtomicSettingsStore(paths);
        var preferences = new SpacesSelectorPreferences(store, "profile-a", _ => Task.CompletedTask);
        var initial = await preferences.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, initial.Preference.Revision);
        Assert.Equal(SpacesSelectorPresentation.Sidebar, initial.Preference.Presentation);

        var saved = await preferences.SaveAsync(initial, initial.Preference with
        {
            Presentation = SpacesSelectorPresentation.Dropdown
        }, TestContext.Current.CancellationToken);
        Assert.True(saved.Saved);
        Assert.Equal(1, saved.Current.Preference.Revision);
        Assert.Equal(SpacesSelectorPresentation.Dropdown, saved.Current.Preference.Presentation);

        var reopened = new SpacesSelectorPreferences(new VersionedAtomicSettingsStore(paths), "profile-a",
            _ => Task.CompletedTask);
        var reread = await reopened.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SpacesSelectorPresentation.Dropdown, reread.Preference.Presentation);
        Assert.Equal(1, reread.Preference.Revision);
    }

    [Fact]
    public async Task Saved_presentation_is_scoped_to_the_authenticated_profile()
    {
        var store = new VersionedAtomicSettingsStore(new Paths());
        var first = new SpacesSelectorPreferences(store, "profile-a", _ => Task.CompletedTask);
        var second = new SpacesSelectorPreferences(store, "profile-b", _ => Task.CompletedTask);
        var initial = await first.ReadAsync(TestContext.Current.CancellationToken);
        Assert.True((await first.SaveAsync(initial, initial.Preference with
        {
            Presentation = SpacesSelectorPresentation.Dropdown
        }, TestContext.Current.CancellationToken)).Saved);

        var other = await second.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SpacesSelectorPresentation.Sidebar, other.Preference.Presentation);
        Assert.Equal(0, other.Preference.Revision);
    }

    [Fact]
    public async Task A_stale_revision_is_refused_and_the_saved_value_is_preserved()
    {
        var store = new VersionedAtomicSettingsStore(new Paths());
        var preferences = new SpacesSelectorPreferences(store, "profile-a", _ => Task.CompletedTask);
        var initial = await preferences.ReadAsync(TestContext.Current.CancellationToken);
        var first = await preferences.SaveAsync(initial, initial.Preference with
        {
            Presentation = SpacesSelectorPresentation.Dropdown
        }, TestContext.Current.CancellationToken);
        Assert.True(first.Saved);

        var stale = await preferences.SaveAsync(initial, initial.Preference with
        {
            Presentation = SpacesSelectorPresentation.Sidebar
        }, TestContext.Current.CancellationToken);
        Assert.False(stale.Saved);
        Assert.Equal(SpacesSelectorPresentation.Dropdown, stale.Current.Preference.Presentation);
        Assert.Equal(1, stale.Current.Preference.Revision);
    }

    [Fact]
    public async Task Invalid_saved_data_is_refused_without_overwriting_it()
    {
        var store = new VersionedAtomicSettingsStore(new Paths());
        await store.SetAsync("haven.spaces.selector.v1." + Hash("profile-a"), new InvalidSavedValue
        {
            SchemaVersion = 99,
            Revision = 4,
            Presentation = "Sideways"
        }, TestContext.Current.CancellationToken);
        var preferences = new SpacesSelectorPreferences(store, "profile-a", _ => Task.CompletedTask);
        await Assert.ThrowsAsync<InvalidDataException>(() => preferences.ReadAsync(TestContext.Current.CancellationToken));
        var raw = await store.GetAsync<InvalidSavedValue>("haven.spaces.selector.v1." + Hash("profile-a"),
            TestContext.Current.CancellationToken);
        Assert.NotNull(raw);
        Assert.Equal(4, raw!.Revision);
    }

    private sealed record InvalidSavedValue
    {
        public int SchemaVersion { get; init; }
        public long Revision { get; init; }
        public string Presentation { get; init; } = "";
    }

    private static string Hash(string profileId) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(profileId)));
}
