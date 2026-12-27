using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Desktop.Views.Pages.Spaces;
using HavenOS.Apps.Spaces.Builder;
using Xunit;

namespace HavenOS.Browse.Host.Tests;

public sealed class SpaceBuilderClosePreparationRestoreTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(15);

    [AvaloniaFact]
    public async Task Canceling_dirty_close_preparation_restores_content_grid_without_visual_parent_error()
    {
        using var paths = new RestorePaths();
        var registry = new SpaceRegistry(new VersionedAtomicSettingsStore(paths));
        var space = await registry.CreateAsync("Restore check");
        var page = new SpaceBuilderPage(registry, space.Id, new ReadyReadiness());
        var window = new Window { Content = page, Width = 1200, Height = 900 };
        try
        {
            window.Show();
            await page.ActivateAsync().WaitAsync(Bound);
            var originalContent = Assert.IsType<Grid>(page.Content);
            Assert.Contains(page.Host, originalContent.Children);

            Assert.True(page.TryEdit(SpaceBuilderField.Description, "Unsaved change"));
            Assert.True(page.State.HasChanges);

            var prepare = page.PrepareCloseAsync();
            using var deadline = new CancellationTokenSource(Bound);
            while (page.DecisionHost?.Availability?.State != CuiSceneAvailabilityState.Ready ||
                   !ReferenceEquals(page.Content, page.DecisionHost))
            {
                deadline.Token.ThrowIfCancellationRequested();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.SystemIdle).GetTask().WaitAsync(deadline.Token);
            }

            var root = Assert.IsAssignableFrom<Control>(page.DecisionHost!.Content);
            var cancel = root.GetVisualDescendants().Prepend(root).OfType<Button>()
                .Single(b => b.Name == "space-details-close-cancel" ||
                             AutomationProperties.GetAutomationId(b) == "space-details-close-cancel" ||
                             string.Equals(b.Content?.ToString(), "Cancel", StringComparison.OrdinalIgnoreCase));
            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.Null(await prepare.WaitAsync(Bound));
            Dispatcher.UIThread.RunJobs();

            Assert.Same(originalContent, page.Content);
            Assert.Same(originalContent, page.Host.Parent);
            Assert.True(page.State.HasChanges);
        }
        finally
        {
            window.Close();
            await page.DisposeAsync();
        }
    }

    private sealed class ReadyReadiness : ICuiSceneReadiness
    {
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return new(new CuiSceneAvailability(CuiSceneAvailabilityState.Ready, "UNIT_READY", "Unit fixture."));
        }
    }

    private sealed class RestorePaths : IAppPaths, IDisposable
    {
        public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "space-builder-restore-" + Guid.NewGuid().ToString("N"));
        public string DatabasePath => Path.Combine(DataDirectory, "unused.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");
        public void Dispose() { if (Directory.Exists(DataDirectory)) Directory.Delete(DataDirectory, true); }
    }
}
