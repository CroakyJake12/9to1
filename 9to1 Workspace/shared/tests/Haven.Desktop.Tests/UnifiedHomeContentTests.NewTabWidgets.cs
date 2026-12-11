using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Home;
using Haven.Infrastructure;

namespace Haven.Desktop.Tests;

public sealed partial class UnifiedHomeContentTests
{
    [AvaloniaFact]
    public async Task New_Tab_shows_no_widgets_and_preserves_saved_widget_records()
    {
        // Spec s3.B.b.ii.4: New Tab has no widgets/pickers/configuration; Dashboard owns
        // widgets. Saved New Tab widget records are preserved untouched (s3.B.b.ii.8).
        var token = TestContext.Current.CancellationToken;
        var paths = new LayoutPaths();
        var preferences = new NewTabLayoutPreferences(new VersionedAtomicSettingsStore(paths), "original-home-profile", _ => Task.CompletedTask);
        var before = await preferences.ReadAsync(token);
        var existing = new NewTabWidgetPlacement("up-next", "planner:calendar", IsWide: true, IsPinned: true, IsLocked: true);
        Assert.True((await preferences.SaveAsync(before, before.Layout with { Widgets = [existing] }, token)).Saved);
        var revision = (await preferences.ReadAsync(token)).Layout.Revision;
        var page = CreateWidgetPublicationPage(preferences);
        Window? window = null;
        try
        {
            await page.InitializeAsync(token);
            window = Show(page);
            SettleFixtureLayout(window);
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(),
                button => button.Name?.StartsWith("newtab-widget", StringComparison.Ordinal) == true && button.IsEffectivelyVisible);
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == "Widgets");
            var after = (await preferences.ReadAsync(token)).Layout;
            Assert.Equal(revision, after.Revision);
            Assert.Equal(existing, Assert.Single(after.Widgets));
        }
        finally
        {
            await page.CloseAndDrainAsync();
            window?.Close();
            Directory.Delete(paths.DataDirectory, recursive: true);
        }
    }


    [Fact]
    public async Task New_Tab_widget_sources_read_and_mutate_only_the_selected_real_owner_records()
    {
        var token = TestContext.Current.CancellationToken;
        var paths = new LayoutPaths();
        try
        {
            var database = new SqliteDatabase(paths);
            await database.InitializeAsync(token);
            var planner = new PlannerRepository(database);
            var conversations = new ConversationRepository(database);
            await planner.EnsureDefaultsAsync(token);
            var sources = new NewTabWidgetSources(planner, conversations, null, null, _ => Task.CompletedTask, libraryAvailable: true);
            var list = $"list:{PlannerDefaults.PersonalCollectionId:D}";
            var tasks = new NewTabWidgetPlacement("my-tasks", list);
            var calendar = new NewTabWidgetPlacement("up-next", "planner:calendar");
            var definition = Assert.Single(NewTabWidgetSources.Catalogue, item => item.Id == "continue-working");
            Assert.Equal(NewTabWidgetSources.LibrarySource, definition.InitialSource);
            var choices = await sources.ChoicesAsync(definition.Id, token);
            Assert.Equal(new[] { NewTabWidgetSources.LibrarySource, NewTabWidgetSources.SpacesRecentSource },
                choices.Select(choice => choice.Id));
            var libraryPlacement = new NewTabWidgetPlacement(definition.Id, definition.InitialSource);
            var library = await sources.ReadAsync(libraryPlacement, token);
            Assert.Contains("Recently opened documents are unavailable", library.Status);
            Assert.Equal("browse://home/library", Assert.Single(library.Items).Address?.Value);
            var absentLibrary = new NewTabWidgetSources(planner, conversations, null, null, _ => Task.CompletedTask);
            Assert.Equal(NewTabWidgetSources.SpacesRecentSource,
                Assert.Single(await absentLibrary.ChoicesAsync(definition.Id, token)).Id);
            Assert.Empty((await absentLibrary.ReadAsync(libraryPlacement, token)).Items);
            var recent = new NewTabWidgetPlacement(definition.Id, NewTabWidgetSources.SpacesRecentSource);
            Assert.Empty((await sources.ReadAsync(tasks, token)).Items);
            Assert.Empty((await sources.ReadAsync(calendar, token)).Items);
            Assert.Empty((await sources.ReadAsync(recent, token)).Items);

            var now = DateTimeOffset.UtcNow;
            var task = new PlannerTask(Guid.NewGuid(), PlannerDefaults.PersonalCollectionId, null, "Prepare notes", "", PlannerPriority.Medium,
                PlannerTaskStatus.Planned, "[]", 30, null, now.AddDays(1), null, null, null, 0, now, now);
            var saved = new Conversation(Guid.NewGuid(), HavenMode.Chat, ConversationKind.Chat, "Saved discussion",
                null, null, false, false, now, now);
            var temporary = saved with { Id = Guid.NewGuid(), Title = "Temporary discussion", IsTemporary = true };
            await planner.UpsertTaskAsync(task, token);
            await planner.UpsertEventAsync(new PlannerEvent(
                Guid.NewGuid(), PlannerDefaults.LocalCalendarId, "Seminar", "", "", now.AddHours(1), now.AddHours(2), false,
                null, null, false, null, null, now, now, null, "UTC"), token);
            await conversations.UpsertConversationAsync(saved, token);
            await conversations.UpsertConversationAsync(temporary, token);

            Assert.Equal("Seminar", Assert.Single((await sources.ReadAsync(calendar, token)).Items).Title);
            Assert.Equal($"9to1://spaces/chat/{saved.Id:D}",
                Assert.Single((await sources.ReadAsync(recent, token)).Items).Address?.Value);
            Assert.Equal(task.Id, Assert.Single((await sources.ReadAsync(tasks, token)).Items).TaskId);
            Assert.NotNull(await sources.CompleteTaskAsync($"list:{Guid.NewGuid():D}", task.Id, token));
            Assert.Equal(PlannerTaskStatus.Planned, (await planner.GetTaskAsync(task.Id, token))?.Status);
            Assert.Null(await sources.CompleteTaskAsync(list, task.Id, token));
            Assert.Equal(PlannerTaskStatus.Completed, (await planner.GetTaskAsync(task.Id, token))?.Status);
            Assert.Empty((await sources.ReadAsync(tasks, token)).Items);
        }
        finally { Directory.Delete(paths.DataDirectory, recursive: true); }
    }
    private static UnifiedHomePage CreateWidgetPublicationPage(NewTabLayoutPreferences preferences) => new(
        Request("browse://newtab"), new Registry(),
        () => throw new InvalidOperationException("Widget ordering must not create Dashboard."),
        () => throw new InvalidOperationException("Widget ordering must not create Discover."),
        (_, _) => throw new InvalidOperationException("Widget ordering must not navigate to another workspace."),
        (_, _) => throw new InvalidOperationException("Widget ordering must not prepare an AI draft."),
        newTabLayout: preferences,
        newTabWidgets: new NewTabWidgetSources(null, null, null, null, _ => Task.CompletedTask));

}
