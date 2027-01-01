using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Infrastructure;
using HavenOS.Apps.Assistants.Contracts;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>Roster editing UI over the real persistent store: create/edit/bind/delete through
/// the actual panel controls, with save/reopen proven through a fresh store instance on the
/// same directory. Validation and binding conflicts surface in place and write nothing.</summary>
public sealed class AssistantTeamsPanelTests
{
    private static AssistantDefinitionSnapshot Definition(string definitionId, string name = "Helper")
        => new(new AssistantIdentity("den-1", "ns-1", definitionId), 1, ConfiguredIdentityKind.Assistant,
            new AssistantConfiguration { Name = name, Instructions = "help", Enabled = true }, []);

    private static T Control<T>(Control root, string name) where T : Control =>
        Assert.Single(AuthoredCuiControls.Enumerate(root).OfType<T>(), control => control.Name == name);

    private static void Click(Control root, string name) =>
        Control<Button>(root, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static string Status(Control root) => Control<TextBlock>(root, "team-status").Text ?? "";

    private static async Task WaitUntilAsync(Func<bool> ready, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!ready())
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10, timeout.Token);
        }
    }

    private static async Task<AssistantTeamsPanel> ShowPanelAsync(
        Window window, AssistantTeamsPanel panel, CancellationToken token)
    {
        window.Content = panel;
        window.Show();
        await panel.RefreshAsync(token);
        Dispatcher.UIThread.RunJobs();
        return panel;
    }

    private static void Choose(Control panel, string id, string label)
    {
        var choices = Control<ComboBox>(panel, id);
        int index = choices.Items.IndexOf(label);
        Assert.True(index >= 0, $"No {label} in {id}");
        choices.SelectedIndex = index;
        Dispatcher.UIThread.RunJobs();
    }

    private static void AddMember(Control panel, string label)
    {
        Choose(panel, "team-available", label);
        Click(panel, "team-add");
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(label, Control<TextBlock>(panel, "team-catalogue").Text);
    }

    private static AssistantTeamsPanel CreatePanel(IAppPaths paths, Guid id)
    {
        var (bridge, _) = RosterBridgeFixture.Create(new AssistantCatalogueObservation(
        [
            Definition("coder-def", "Coder"),
            Definition("video-def", "Video"),
            Definition("other-def", "Other"),
        ], []));
        return new AssistantTeamsPanel(new AssistantTeamStore(paths), bridge, id);
    }

    [AvaloniaFact]
    public async Task Editor_creates_binds_edits_and_deletes_team_through_real_store()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("assistant-teams-panel-");
        var paths = new Paths(root.FullName);
        var conversationId = Guid.NewGuid();
        await AssistantTeamStoreTests.InitializeChatAsync(paths, conversationId, token);
        var panel = CreatePanel(paths, conversationId);
        var window = new Window { Width = 640, Height = 1000 };
        try
        {
            await ShowPanelAsync(window, panel, token);
            Assert.Contains("No saved teams", Status(panel));
            Click(panel, "team-new");
            Control<TextBox>(panel, "team-name").Text = "Review crew";
            AddMember(panel, "Coder");
            AddMember(panel, "Video");
            Control<ComboBox>(panel, "team-mode").SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            Choose(panel, "team-leader", "Coder");
            Control<ComboBox>(panel, "team-visibility").SelectedIndex = 0;
            Control<TextBox>(panel, "team-rounds").Text = "3";
            Choose(panel, "team-conversation", "This chat");
            Click(panel, "team-save");
            await WaitUntilAsync(() => Status(panel) == "Saved “Review crew” in this chat.", token);
            var reopened = Assert.Single(await new AssistantTeamStore(paths).ListAsync(token));
            Assert.Equal("Review crew", reopened.Name);
            Assert.Equal(new[] { "ns-1:coder-def", "ns-1:video-def" }, reopened.ParticipantIds);
            Assert.Equal(CollaborativeCoordinationMode.DesignatedLeader, reopened.CoordinationMode);
            Assert.Equal("ns-1:coder-def", reopened.LeaderParticipantId);
            Assert.Equal(AssistantAssistantChatVisibility.All, reopened.AssistantAssistantVisibility);
            Assert.Equal(3, reopened.MaximumRounds);
            Assert.Equal(conversationId, reopened.ConversationId);
            Assert.Equal(1, reopened.Revision);

            Control<TextBox>(panel, "team-name").Text = "Renamed crew";
            Click(panel, "team-save");
            await WaitUntilAsync(() => Status(panel) == "Saved “Renamed crew” in this chat.", token);
            var renamed = Assert.Single(await new AssistantTeamStore(paths).ListAsync(token));
            Assert.Equal(reopened.TeamId, renamed.TeamId);
            Assert.Equal("Renamed crew", renamed.Name);
            Assert.Equal(2, renamed.Revision);

            Click(panel, "team-delete");
            await WaitUntilAsync(() => Status(panel).Contains("Confirm delete"), token);
            Assert.Single(await new AssistantTeamStore(paths).ListAsync(token));
            Click(panel, "team-delete");
            await WaitUntilAsync(() => Status(panel) == "Team deleted.", token);
            Assert.Empty(await new AssistantTeamStore(paths).ListAsync(token));
        }
        finally { panel.Dispose(); window.Content = null; window.Close(); root.Delete(true); }
    }

    [AvaloniaFact]
    public async Task Editor_reports_validation_and_binding_conflicts_without_writing()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("assistant-teams-panel-");
        var paths = new Paths(root.FullName);
        var bound = Guid.NewGuid();
        await AssistantTeamStoreTests.InitializeChatAsync(paths, bound, token);
        var panel = CreatePanel(paths, bound);
        var window = new Window { Width = 640, Height = 1000 };
        try
        {
            await ShowPanelAsync(window, panel, token);
            Click(panel, "team-new");
            Control<TextBox>(panel, "team-name").Text = "First crew";
            AddMember(panel, "Coder");
            AddMember(panel, "Video");
            Control<ComboBox>(panel, "team-mode").SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            Click(panel, "team-save");
            await WaitUntilAsync(() => Status(panel).Contains("lead the swarm"), token);
            Assert.Empty(await new AssistantTeamStore(paths).ListAsync(token));

            Choose(panel, "team-leader", "Coder");
            Choose(panel, "team-conversation", "This chat");
            Click(panel, "team-save");
            await WaitUntilAsync(() => Status(panel) == "Saved “First crew” in this chat.", token);

            Click(panel, "team-new");
            Control<TextBox>(panel, "team-name").Text = "Second crew";
            AddMember(panel, "Video");
            AddMember(panel, "Other");
            Choose(panel, "team-conversation", "This chat");
            Click(panel, "team-save");
            await WaitUntilAsync(() => Status(panel).Contains("couldn’t be saved"), token);
            var persisted = await new AssistantTeamStore(paths).ListAsync(token);
            Assert.Equal("First crew", Assert.Single(persisted).Name);
        }
        finally { panel.Dispose(); window.Content = null; window.Close(); root.Delete(true); }
    }

    private sealed class Paths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "unused.db");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "legacy.json");
    }
}
