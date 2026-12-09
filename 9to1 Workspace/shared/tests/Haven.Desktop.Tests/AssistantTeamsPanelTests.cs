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
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static void Click(Control root, string name) =>
        Control<Button>(root, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static string Status(Control root) => Control<TextBlock>(root, "team-status").Text ?? "";

    private static async Task WaitUntilAsync(Func<bool> ready, CancellationToken token)
    {
        while (!ready())
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10, token);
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

    [AvaloniaFact]
    public async Task Editor_creates_binds_edits_and_deletes_team_through_real_store()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("assistant-teams-panel-");
        var conversationId = Guid.NewGuid();
        var (bridge, _) = RosterBridgeFixture.Create(new AssistantCatalogueObservation(
        [
            Definition("coder-def", "Coder"),
            Definition("video-def", "Video"),
            Definition("other-def", "Other"),
        ], []));
        var panel = new AssistantTeamsPanel(new AssistantTeamStore(new Paths(root.FullName)), bridge, conversationId);
        var window = new Window { Width = 640, Height = 1000 };
        try
        {
            await ShowPanelAsync(window, panel, token);
            Assert.Contains("ns-1:coder-def", Control<TextBlock>(panel, "team-catalogue").Text);
            Assert.Empty((System.Collections.IEnumerable)Control<ComboBox>(panel, "team-teams").ItemsSource!);

            Click(panel, "team-new");
            Control<TextBox>(panel, "team-name").Text = "Review crew";
            Control<TextBox>(panel, "team-participants").Text = "ns-1:coder-def\nns-1:video-def";
            Control<TextBox>(panel, "team-leader").Text = "ns-1:coder-def";
            Control<ComboBox>(panel, "team-mode").SelectedIndex = 1; // DesignatedLeader
            Control<ComboBox>(panel, "team-visibility").SelectedIndex = 0; // All
            Control<TextBox>(panel, "team-rounds").Text = "3";
            Click(panel, "team-bind-current");
            Assert.Equal(conversationId.ToString("D"), Control<TextBox>(panel, "team-conversation").Text);

            Click(panel, "team-save");
            await WaitUntilAsync(() => Status(panel).Contains("Saved 'Review crew' (revision 1)"), token);

            var reopened = Assert.Single(await new AssistantTeamStore(new Paths(root.FullName)).ListAsync(token));
            Assert.Equal("Review crew", reopened.Name);
            Assert.Equal(["ns-1:coder-def", "ns-1:video-def"], reopened.ParticipantIds);
            Assert.Equal("ns-1:coder-def", reopened.LeaderParticipantId);
            Assert.Equal(CollaborativeCoordinationMode.DesignatedLeader, reopened.CoordinationMode);
            Assert.Equal(AssistantAssistantChatVisibility.All, reopened.AssistantAssistantVisibility);
            Assert.Equal(3, reopened.MaximumRounds);
            Assert.Equal(conversationId, reopened.ConversationId);
            Assert.Equal(1, reopened.Revision);

            // The saved team reloads into the editor; renaming saves revision 2 under the same id.
            Control<TextBox>(panel, "team-name").Text = "Renamed crew";
            Click(panel, "team-save");
            await WaitUntilAsync(() => Status(panel).Contains("(revision 2)"), token);
            var renamed = Assert.Single(await new AssistantTeamStore(new Paths(root.FullName)).ListAsync(token));
            Assert.Equal(reopened.TeamId, renamed.TeamId);
            Assert.Equal("Renamed crew", renamed.Name);
            Assert.Equal(2, renamed.Revision);

            Click(panel, "team-delete");
            await WaitUntilAsync(() => Status(panel).Contains("Team deleted."), token);
            Assert.Empty(await new AssistantTeamStore(new Paths(root.FullName)).ListAsync(token));
        }
        finally { panel.Dispose(); window.Content = null; window.Close(); root.Delete(true); }
    }

    [AvaloniaFact]
    public async Task Editor_reports_validation_and_binding_conflicts_without_writing()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("assistant-teams-panel-");
        var bound = Guid.NewGuid();
        var panel = new AssistantTeamsPanel(new AssistantTeamStore(new Paths(root.FullName)));
        var window = new Window { Width = 640, Height = 1000 };
        try
        {
            await ShowPanelAsync(window, panel, token);
            Click(panel, "team-new");
            Control<TextBox>(panel, "team-name").Text = "Broken crew";
            Control<TextBox>(panel, "team-participants").Text = "ns-1:coder-def";
            Control<TextBox>(panel, "team-leader").Text = "ns-1:missing-def";
            Control<ComboBox>(panel, "team-mode").SelectedIndex = 1;
            Click(panel, "team-save");
            await WaitUntilAsync(() => Status(panel).StartsWith("Team not saved:"), token);
            Assert.Contains("leader", Status(panel), StringComparison.OrdinalIgnoreCase);
            Assert.Empty(await new AssistantTeamStore(new Paths(root.FullName)).ListAsync(token));

            Control<TextBox>(panel, "team-leader").Text = "ns-1:coder-def";
            Control<TextBox>(panel, "team-conversation").Text = bound.ToString("D");
            Click(panel, "team-save");
            await WaitUntilAsync(() => Status(panel).Contains("Saved 'Broken crew'"), token);

            Click(panel, "team-new");
            Control<TextBox>(panel, "team-name").Text = "Second crew";
            Control<TextBox>(panel, "team-participants").Text = "ns-1:video-def";
            Control<TextBox>(panel, "team-conversation").Text = bound.ToString("D");
            Click(panel, "team-save");
            await WaitUntilAsync(() => Status(panel).Contains("already bound"), token);
            var persisted = await new AssistantTeamStore(new Paths(root.FullName)).ListAsync(token);
            Assert.Equal("Broken crew", Assert.Single(persisted).Name);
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
