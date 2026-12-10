using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Spaces;
using HavenOS.Apps.Spaces;

namespace Haven.Desktop.Tests;

/// <summary>
/// The V7 exclusive Space selector preference survives through the real Spaces Home page: the
/// authored surface renders the saved presentation on load, a toggle persists the new
/// presentation, and a refused or unauthorised save keeps the retained one instead of letting
/// the rendered selector silently disagree with durable state. Nothing here selects, renames or
/// archives a Space.
/// </summary>
public sealed class SpacesSelectorPersistenceTests
{
    private sealed class Paths : IAppPaths
    {
        public Paths() { Directory.CreateDirectory(DataDirectory); }
        public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "spaces-selector-page-" + Guid.NewGuid().ToString("N"));
        public string DatabasePath => Path.Combine(DataDirectory, "fixture.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");
    }

    [AvaloniaFact]
    public async Task Saved_dropdown_presentation_is_rendered_and_a_toggle_persists_the_rail()
    {
        var paths = new Paths();
        var preferences = new SpacesSelectorPreferences(
            new VersionedAtomicSettingsStore(paths), "profile-a", _ => Task.CompletedTask);
        var initial = await preferences.ReadAsync(TestContext.Current.CancellationToken);
        Assert.True((await preferences.SaveAsync(initial, initial.Preference with
        {
            Presentation = SpacesSelectorPresentation.Dropdown
        }, TestContext.Current.CancellationToken)).Saved);

        var registry = new SpaceRegistry(new Settings());
        var selected = await registry.CreateAsync("Selector Space");
        await registry.SetCurrentSpaceIdAsync(selected.Id);
        var page = new SpacesHomePage(registry, new NoOpActionHost(), SpacesHomePage.ImmediateReadinessInstance,
            selectorPreferences: preferences);
        var window = new Window { Width = 1280, Height = 900, Content = page };
        try
        {
            window.Show();
            await page.ActivateAsync(CancellationToken.None);
            Settle(window);
            Assert.Equal(SpacesSelectorPresentation.Dropdown, page.Controller.State.SelectorPresentation);
            var switcher = page.GetVisualDescendants().OfType<Control>()
                .Where(control => control.Name == "space-switcher").ToArray();
            Assert.True(IsRendered(page, "space-switcher"),
                $"Dropdown selector must render. found={switcher.Length}; visible={string.Join(",", switcher.Select(control => $"{control.IsVisible}/{control.IsEffectivelyVisible}/{control.Bounds}"))}; header={page.GetVisualDescendants().OfType<Control>().Where(control => control.Name == "space-app-header").Select(control => $"{control.IsVisible}/{control.IsEffectivelyVisible}/{control.Bounds}").FirstOrDefault()}; status={page.Controller.State.StatusMessage}");
            Assert.False(IsRendered(page, "spaces-sidebar"));
            Assert.Equal(selected.Id, page.Controller.State.Selection?.Id);

            await page.DispatchAsync("spaces.toggle-selector-presentation", null);
            Settle(window);
            Assert.Equal(SpacesSelectorPresentation.Sidebar, page.Controller.State.SelectorPresentation);
            Assert.True(IsRendered(page, "spaces-sidebar"));
            Assert.False(IsRendered(page, "space-switcher"));
            Assert.Equal(selected.Id, page.Controller.State.Selection?.Id);

            // The durable record is the actual authority: a reopened owner reads the saved rail.
            var reopened = new SpacesSelectorPreferences(
                new VersionedAtomicSettingsStore(paths), "profile-a", _ => Task.CompletedTask);
            var reread = await reopened.ReadAsync(TestContext.Current.CancellationToken);
            Assert.Equal(SpacesSelectorPresentation.Sidebar, reread.Preference.Presentation);
            Assert.Equal(2, reread.Preference.Revision);
        }
        finally
        {
            _ = await Record.ExceptionAsync(page.CloseAndDrainAsync);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task A_refused_save_keeps_the_saved_presentation_and_reports_why()
    {
        var store = new ReadOnlySettings(SpacesSelectorPresentation.Dropdown);
        var preferences = new SpacesSelectorPreferences(store, "profile-a", _ => Task.CompletedTask);
        Assert.False(preferences.CanEdit);
        var registry = new SpaceRegistry(new Settings());
        var selected = await registry.CreateAsync("Retained Space");
        await registry.SetCurrentSpaceIdAsync(selected.Id);
        var page = new SpacesHomePage(registry, new NoOpActionHost(), SpacesHomePage.ImmediateReadinessInstance,
            selectorPreferences: preferences);
        var window = new Window { Width = 1280, Height = 900, Content = page };
        try
        {
            window.Show();
            await page.ActivateAsync(CancellationToken.None);
            Settle(window);
            Assert.Equal(SpacesSelectorPresentation.Dropdown, page.Controller.State.SelectorPresentation);

            await page.DispatchAsync("spaces.toggle-selector-presentation", null);
            Settle(window);
            Assert.Equal(SpacesSelectorPresentation.Sidebar, page.Controller.State.SelectorPresentation);
            Assert.Contains("cannot save", page.Controller.State.StatusMessage);
            Assert.Equal(SpacesSelectorPresentation.Dropdown,
                (await preferences.ReadAsync(TestContext.Current.CancellationToken)).Preference.Presentation);
        }
        finally
        {
            _ = await Record.ExceptionAsync(page.CloseAndDrainAsync);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task A_changed_profile_keeps_the_current_presentation_instead_of_claiming_the_toggle()
    {
        var paths = new Paths();
        var preferences = new SpacesSelectorPreferences(
            new VersionedAtomicSettingsStore(paths), "profile-a", _ => Task.CompletedTask);
        var initial = await preferences.ReadAsync(TestContext.Current.CancellationToken);
        Assert.True((await preferences.SaveAsync(initial, initial.Preference with
        {
            Presentation = SpacesSelectorPresentation.Dropdown
        }, TestContext.Current.CancellationToken)).Saved);
        var changed = new SpacesSelectorPreferences(
            new VersionedAtomicSettingsStore(paths), "profile-a",
            _ => throw new UnauthorizedAccessException("The profile changed."));

        var registry = new SpaceRegistry(new Settings());
        var page = new SpacesHomePage(registry, new NoOpActionHost(), SpacesHomePage.ImmediateReadinessInstance,
            selectorPreferences: changed);
        var window = new Window { Width = 1280, Height = 900, Content = page };
        try
        {
            window.Show();
            await page.ActivateAsync(CancellationToken.None);
            Settle(window);
            Assert.Contains("unavailable", page.Controller.State.StatusMessage);
            Assert.Equal(SpacesSelectorPresentation.Sidebar, page.Controller.State.SelectorPresentation);

            await page.DispatchAsync("spaces.toggle-selector-presentation", null);
            Settle(window);
            Assert.Equal(SpacesSelectorPresentation.Sidebar, page.Controller.State.SelectorPresentation);
            Assert.Contains("retained", page.Controller.State.StatusMessage);
        }
        finally
        {
            _ = await Record.ExceptionAsync(page.CloseAndDrainAsync);
            window.Close();
        }
    }

    private static void Settle(Window window)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static bool IsRendered(Control root, string name) =>
        root.GetVisualDescendants().OfType<Control>()
            .Any(control => control.Name == name && control.IsEffectivelyVisible);

    private sealed class ReadOnlySettings(SpacesSelectorPresentation presentation) : IVersionedSettingsStore
    {
        private static string Key => "haven.spaces.selector.v1." + Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("profile-a")));

        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken) where T : class =>
            throw new NotSupportedException();

        public Task SetAsync<T>(string key, T value, CancellationToken cancellationToken) where T : class =>
            throw new NotSupportedException();

        public Task RemoveAsync(string key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SettingsExportManifest> ExportAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new SettingsExportManifest
            {
                Settings = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [Key] = JsonSerializer.Serialize(new { SchemaVersion = 1, Revision = 1, Presentation = presentation })
                }
            });

        public Task<SettingsImportResult> ImportAsync(SettingsExportManifest manifest, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Settings : IVersionedSettingsStore
    {
        private readonly Dictionary<string, object> _values = [];

        public Task<T?> GetAsync<T>(string key, CancellationToken token) where T : class =>
            Task.FromResult(_values.TryGetValue(key, out var value) ? value as T : null);

        public Task SetAsync<T>(string key, T value, CancellationToken token) where T : class
        {
            _values[key] = value;
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string key, CancellationToken token)
        {
            _values.Remove(key);
            return Task.CompletedTask;
        }

        public Task<SettingsExportManifest> ExportAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<SettingsImportResult> ImportAsync(SettingsExportManifest manifest, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class NoOpActionHost : ISpacesActionHost
    {
        public Task ExecuteAsync(SpacesAction action, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
