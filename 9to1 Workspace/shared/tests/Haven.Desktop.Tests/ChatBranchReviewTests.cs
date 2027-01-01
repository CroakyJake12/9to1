using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Haven.Core;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Infrastructure;
using Haven.Infrastructure.Tests;
using Haven.UI;
using Xunit;
using HavenButton = Haven.UI.Components.Button;
using HavenContainer = Haven.UI.Components.Container;
using Avalonia.VisualTree;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Tests;

public sealed partial class ChatCloudPermissionCallerTests
{
    [AvaloniaFact]
    public async Task Native_branch_review_cancel_keeps_saved_history_and_the_source_draft()
    {
        var token = TestContext.Current.CancellationToken;
        using var database = await CompactionTestDatabase.CreateAsync(token);
        await using var rig = new Rig(temporary: false);
        var wire = CaptureCompactionWire(rig);
        var client = new CompactionModelClient(rig.Client);
        var (source, history, sourceBranch) = await SeedBranchReviewAsync(database, token);
        var page = CreateCompactionPage(rig, database, client);
        await using var scope = new OptionsChatPageScope(page);
        try
        {
            await PrepareBranchReviewPageAsync(page, scope, source, token);
            await OpenNativeBranchReviewAsync(page, scope.Window, history[1], token);
            AssertBranchReviewDescription(page, source, history);
            Assert.Single(await database.Conversations.GetRecentAsync(source.Mode, 20, token));
            await CaptureBranchReviewAsync(scope.Window, "spaces-branch-review-cancel", token);

            await ClickBranchReviewAsync(page, scope.Window, BranchReviewButton(page, "Cancel"), token);

            Assert.DoesNotContain(page.Scene.Root!.DescendantsAndSelf(), item => item.Name == "ChatModalOverlay");
            Assert.Equal(source.Id, page.ConversationId);
            Assert.Equal(history, await database.Conversations.GetMessagesAsync(source.Id, token));
            Assert.Equal(BranchReviewDraft, page.ComposerInput.Text);
            Assert.Equal(BranchReviewDraft, (await database.Production.GetDraftAsync(source.Id, sourceBranch.Id, token))!.Content);
            Assert.Single(await database.Conversations.GetRecentAsync(source.Mode, 20, token));
            Assert.Empty(wire); Assert.Empty(client.CompactionRequests); Assert.Equal(0, rig.ToolOwner.Preparations);
        }
        catch (Exception error) { scope.TestFailure = error; throw; }
    }

    [AvaloniaFact]
    public async Task Native_branch_review_confirmation_copies_the_exact_prefix_and_scope_without_transferring_the_source_draft()
    {
        var token = TestContext.Current.CancellationToken;
        using var database = await CompactionTestDatabase.CreateAsync(token);
        await using var rig = new Rig(temporary: false);
        var wire = CaptureCompactionWire(rig);
        var client = new CompactionModelClient(rig.Client);
        var (source, history, sourceBranch) = await SeedBranchReviewAsync(database, token);
        var page = CreateCompactionPage(rig, database, client);
        await using var scope = new OptionsChatPageScope(page);
        try
        {
            await PrepareBranchReviewPageAsync(page, scope, source, token);
            await OpenNativeBranchReviewAsync(page, scope.Window, history[1], token);
            AssertBranchReviewDescription(page, source, history);
            Assert.Single(await database.Conversations.GetRecentAsync(source.Mode, 20, token));
            await CaptureBranchReviewAsync(scope.Window, "spaces-branch-review-confirm-before", token);

            // A harmless store timestamp update is not a different reviewed scope.
            await database.Conversations.UpsertConversationAsync(source with { UpdatedAt = source.UpdatedAt.AddSeconds(1) }, token);
            await ClickBranchReviewAsync(page, scope.Window, BranchReviewButton(page, "Create branch"), token);

            var conversations = await database.Conversations.GetRecentAsync(source.Mode, 20, token);
            Assert.Equal(2, conversations.Count);
            var destination = Assert.Single(conversations, item => item.ParentConversationId == source.Id);
            Assert.Equal(destination.Id, page.ConversationId);
            Assert.Equal(source.Mode, destination.Mode); Assert.Equal(source.Kind, destination.Kind);
            Assert.Equal(source.SpaceId, destination.SpaceId); Assert.Equal(source.ContainerId, destination.ContainerId);
            Assert.Equal(source.LessonId, destination.LessonId);
            Assert.False(destination.IsTemporary);
            Assert.Equal("Branch of " + source.Title, destination.Title);
            var copied = await database.Conversations.GetMessagesAsync(destination.Id, token);
            Assert.Equal(history.Take(2).Select(item => (item.Role, item.Content)), copied.Select(item => (item.Role, item.Content)));
            Assert.All(copied, item =>
            {
                Assert.Equal(destination.Id, item.ConversationId);
                Assert.DoesNotContain(history, original => original.Id == item.Id);
            });
            Assert.Equal(history, await database.Conversations.GetMessagesAsync(source.Id, token));
            Assert.Equal(BranchReviewDraft, (await database.Production.GetDraftAsync(source.Id, sourceBranch.Id, token))!.Content);
            Assert.True(string.IsNullOrEmpty(page.ComposerInput.Text));
            Assert.Empty(page.PendingComposerAttachments);
            var destinationBranch = Assert.IsType<ConversationBranch>(await database.Production.GetCurrentBranchAsync(destination.Id, token));
            Assert.Null(await database.Production.GetDraftAsync(destination.Id, destinationBranch.Id, token));
            Assert.Empty(wire); Assert.Empty(client.CompactionRequests); Assert.Equal(0, rig.ToolOwner.Preparations);
            await CaptureBranchReviewAsync(scope.Window, "spaces-branch-review-confirm-after", token);

            // The canonical load must finish and the source must reopen with its own draft.
            await page.LoadConversationAsync((await database.Conversations.GetAsync(source.Id, token))!)
                .WaitAsync(TimeSpan.FromSeconds(15), token);
            Assert.Equal(BranchReviewDraft, page.ComposerInput.Text);
            Assert.Equal(history.Select(item => item.Id), page.ProjectionState.Messages.Select(item => item.Id));
        }
        catch (Exception error) { scope.TestFailure = error; throw; }
    }

    [AvaloniaTheory]
    [InlineData("page_scope")]
    [InlineData("stored_scope")]
    [InlineData("current_branch")]
    public async Task Native_branch_review_refuses_a_changed_source_scope_or_canonical_branch(string change)
    {
        var token = TestContext.Current.CancellationToken;
        using var database = await CompactionTestDatabase.CreateAsync(token);
        await using var rig = new Rig(temporary: false);
        var wire = CaptureCompactionWire(rig);
        var client = new CompactionModelClient(rig.Client);
        var (source, history, sourceBranch) = await SeedBranchReviewAsync(database, token);
        var page = CreateCompactionPage(rig, database, client);
        await using var scope = new OptionsChatPageScope(page);
        try
        {
            await PrepareBranchReviewPageAsync(page, scope, source, token);
            await OpenNativeBranchReviewAsync(page, scope.Window, history[1], token);
            var expectedBranch = sourceBranch.Id;
            if (change == "page_scope")
                await page.AssignSpaceAsync(Guid.NewGuid()).WaitAsync(TimeSpan.FromSeconds(15), token);
            else if (change == "stored_scope")
                await database.Conversations.UpsertConversationAsync(source with { SpaceId = Guid.NewGuid() }, token);
            else
            {
                var other = await database.Production.CreateBranchAsync(source.Id, sourceBranch.Id, history[1].Id,
                    "Different canonical branch with the same prefix", ConversationBranchReason.Manual, token);
                await database.Production.SetCurrentBranchAsync(source.Id, other.Id, token);
                expectedBranch = other.Id;
                Assert.Equal(history.Take(2), await database.Conversations.GetMessagesAsync(source.Id, token));
            }
            // Keep the exact issued dialog and click its real native confirmation surface.
            AssertBranchReviewDescription(page, source, history);
            await CaptureBranchReviewAsync(scope.Window, "spaces-branch-review-stale-" + change, token);
            var confirm = ClickBranchReviewAsync(page, scope.Window, BranchReviewButton(page, "Create branch"), token);
            if (change == "stored_scope")
            {
                var denied = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => confirm);
                Assert.Equal("The admitted persisted conversation scope changed.", denied.Message);
                await SettleBranchReviewAsync(scope.Window, token);
            }
            else await confirm;

            Assert.Equal(source.Id, page.ConversationId);
            Assert.Single(await database.Conversations.GetRecentAsync(source.Mode, 20, token));
            Assert.Equal(expectedBranch, (await database.Production.GetCurrentBranchAsync(source.Id, token))!.Id);
            Assert.Contains("review the branch again", page.ProjectionState.StatusText, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(history.Select(item => item.Id), page.ProjectionState.Messages.Select(item => item.Id));
            Assert.Equal(BranchReviewDraft, page.ComposerInput.Text);
            Assert.Equal(BranchReviewDraft, (await database.Production.GetDraftAsync(source.Id, sourceBranch.Id, token))!.Content);
            Assert.Empty(wire); Assert.Empty(client.CompactionRequests); Assert.Equal(0, rig.ToolOwner.Preparations);
            if (change is "page_scope" or "stored_scope")
            {
                // The closing draft writer checks the same persisted owner.
                // Changing the scope must reject its write without losing the source draft.
                var close = page.CloseAndDrainAsync();
                var refusal = await Record.ExceptionAsync(() => close.WaitAsync(TimeSpan.FromSeconds(15), token));
                Assert.NotNull(refusal);
                Assert.True(close.IsFaulted);
                Assert.All(close.Exception!.Flatten().InnerExceptions, cause =>
                    Assert.Equal("The admitted persisted conversation scope changed.",
                        Assert.IsType<UnauthorizedAccessException>(cause).Message));
                scope.ObservedCloseFailure = refusal;
                Assert.Equal(BranchReviewDraft, (await database.Production.GetDraftAsync(source.Id, sourceBranch.Id, token))!.Content);
            }
        }
        catch (Exception error) { scope.TestFailure = error; throw; }
    }

    [AvaloniaFact]
    public async Task Native_branch_review_rechecks_the_page_scope_after_a_held_canonical_read()
    {
        var token = TestContext.Current.CancellationToken;
        using var database = await CompactionTestDatabase.CreateAsync(token);
        await using var rig = new Rig(temporary: false);
        var wire = CaptureCompactionWire(rig);
        var client = new CompactionModelClient(rig.Client);
        var (source, history, sourceBranch) = await SeedBranchReviewAsync(database, token);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold = false;
        async Task<Conversation?> ReadHeldSourceAsync(Guid id, CancellationToken cancellationToken)
        {
            var snapshot = await database.Conversations.GetAsync(id, cancellationToken);
            entered.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return snapshot;
        }
        var repository = NativeComposerProxy<ICompactionReadRepository>((name, arguments) =>
            hold && name == nameof(ConversationRepository.GetAsync) && Equals(arguments![0], source.Id)
                ? ReadHeldSourceAsync((Guid)arguments![0]!, (CancellationToken)arguments[1]!)
                : typeof(ConversationRepository).GetMethod(name)!.Invoke(database.Conversations, arguments));
        var page = CreateCompactionPage(rig, database, client, repository);
        await using var scope = new OptionsChatPageScope(page) { Release = () => release.TrySetResult() };
        try
        {
            await PrepareBranchReviewPageAsync(page, scope, source, token);
            await OpenNativeBranchReviewAsync(page, scope.Window, history[1], token);
            hold = true;
            var confirming = ClickBranchReviewAsync(page, scope.Window, BranchReviewButton(page, "Create branch"), token);
            scope.AdditionalOriginals.Add(confirming);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
            var newSpace = Guid.NewGuid();
            await page.AssignSpaceAsync(newSpace).WaitAsync(TimeSpan.FromSeconds(15), token);
            release.TrySetResult();
            await confirming.WaitAsync(TimeSpan.FromSeconds(15), token);

            Assert.Equal(source.Id, page.ConversationId);
            Assert.Equal(newSpace, page.CurrentConversation.SpaceId);
            Assert.Single(await database.Conversations.GetRecentAsync(source.Mode, 20, token));
            Assert.Contains("review the branch again", page.ProjectionState.StatusText, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(history, await database.Conversations.GetMessagesAsync(source.Id, token));
            Assert.Equal(BranchReviewDraft, page.ComposerInput.Text);
            Assert.Equal(BranchReviewDraft, (await database.Production.GetDraftAsync(source.Id, sourceBranch.Id, token))!.Content);
            Assert.Empty(wire); Assert.Empty(client.CompactionRequests); Assert.Equal(0, rig.ToolOwner.Preparations);
        }
        catch (Exception error) { scope.TestFailure = error; throw; }
    }

    private const string BranchReviewDraft = "Keep this unsent draft only in the source conversation.";

    private static async Task<(Conversation Source, ChatMessage[] History, ConversationBranch Branch)> SeedBranchReviewAsync(
        CompactionTestDatabase database, CancellationToken token)
    {
        var (source, history) = CompactionTestDatabase.History(temporary: false, count: 4);
        source = source with { Title = "Reviewed source chat", SpaceId = Guid.NewGuid(), ContainerId = Guid.NewGuid() };
        await database.StoreAsync(source, history, token);
        source = (await database.Conversations.GetAsync(source.Id, token))!;
        var branch = Assert.IsType<ConversationBranch>(await database.Production.GetCurrentBranchAsync(source.Id, token));
        await database.Production.SaveDraftAsync(new ConversationDraft(source.Id, branch.Id, BranchReviewDraft, "[]", DateTimeOffset.UtcNow), token);
        return (source, history, branch);
    }

    private static async Task PrepareBranchReviewPageAsync(NewChatPage page, OptionsChatPageScope scope,
        Conversation source, CancellationToken token)
    {
        scope.Window.Show();
        await page.OriginalInitialization.WaitAsync(TimeSpan.FromSeconds(15), token);
        await page.LoadConversationAsync(source).WaitAsync(TimeSpan.FromSeconds(15), token);
        await scope.PrepareComposerAsync(token);
        await page.JoinAdmittedOriginalWorkAsync().WaitAsync(TimeSpan.FromSeconds(15), token);
        await SettleBranchReviewAsync(scope.Window, token);
        Assert.Equal(BranchReviewDraft, page.ComposerInput.Text);
    }

    private static async Task OpenNativeBranchReviewAsync(NewChatPage page, Window window,
        ChatMessage through, CancellationToken token)
    {
        var scene = MessageActionScene(page);
        await SettleBranchReviewAsync(window, token);
        var row = TranscriptControls.Message(scene, through.Id);
        var branch = TranscriptControls.Action(row, "branch");
        await ClickChoiceAsync(branch);
        var newChat = Assert.Single(window.GetVisualDescendants().OfType<Button>(),
            button => Equals(button.Content, "Branch in new chat"));
        await ClickChoiceAsync(newChat);
        Assert.NotNull(BranchReviewButton(page, "Create branch"));

        async Task ClickChoiceAsync(Button button)
        {
            button.BringIntoView();
            await SettleBranchReviewAsync(window, token);
            Assert.True(button.IsEffectivelyEnabled && button.IsEffectivelyVisible);
            var point = TranscriptControls.Bounds(button, window).Center;
            Assert.True(new Rect(window.ClientSize).Contains(point));
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            await SettleBranchReviewAsync(window, token);
            await page.JoinAdmittedOriginalWorkAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
        }
    }

    private static HavenContainer BranchReviewCard(NewChatPage page) =>
        Assert.Single(TranscriptControls.Modal(Assert.IsType<Window>(TopLevel.GetTopLevel(page))).DescendantsAndSelf()
            .OfType<HavenContainer>(), item => item.Name == "ChatModalCard");

    private static HavenButton BranchReviewButton(NewChatPage page, string label) =>
        Assert.Single(BranchReviewCard(page).DescendantsAndSelf().OfType<HavenButton>(), button => button.Content == label);

    private static void AssertBranchReviewDescription(NewChatPage page, Conversation source, ChatMessage[] history)
    {
        var text = string.Join("\n", BranchReviewCard(page).DescendantsAndSelf().OfType<HavenText>().Select(item => item.Content));
        Assert.Contains("Review new chat branch", text, StringComparison.Ordinal);
        Assert.Contains("Branch of " + source.Title, text, StringComparison.Ordinal);
        Assert.Contains("2 included messages", text, StringComparison.Ordinal);
        Assert.Contains("Same Space, group and lesson scope", text, StringComparison.Ordinal);
        Assert.Contains("No attached file sources", text, StringComparison.Ordinal);
        Assert.Contains(history[0].Content, text, StringComparison.Ordinal);
        Assert.Contains(history[1].Content, text, StringComparison.Ordinal);
        Assert.DoesNotContain(history[2].Content, text, StringComparison.Ordinal);
    }

    private static async Task ClickBranchReviewAsync(NewChatPage page, Window window, HavenElement element, CancellationToken token)
    {
        await SettleBranchReviewAsync(window, token);
        var host = TranscriptControls.ModalHost(window);
        var bounds = element.Bounds;
        Assert.True(bounds.Width > 0 && bounds.Height > 0);
        Assert.True(bounds.X >= 0 && bounds.Y >= 0 && bounds.Right <= host.Bounds.Width + .5 && bounds.Bottom <= host.Bounds.Height + .5);
        var point = new HavenPoint(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        Assert.Same(element, new HavenInputRouter(host.Root!).HitTest(point));
        var native = host.TranslatePoint(new Point(point.X, point.Y), window);
        Assert.NotNull(native);
        window.MouseMove(native.Value);
        window.MouseDown(native.Value, MouseButton.Left);
        window.MouseUp(native.Value, MouseButton.Left);
        // The test is the external observer. The confirmation original itself never joins its own cohort.
        await page.JoinAdmittedOriginalWorkAsync().WaitAsync(TimeSpan.FromSeconds(15), token);
        await SettleBranchReviewAsync(window, token);
    }

    private static async Task SettleBranchReviewAsync(Window window, CancellationToken token)
    {
        for (var index = 0; index < 4; index++)
        {
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(1, token);
        }
    }

    private static async Task CaptureBranchReviewAsync(Window window, string name, CancellationToken token)
    {
        var directory = Environment.GetEnvironmentVariable("HAVEN_VISUAL_CAPTURE_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        await SettleBranchReviewAsync(window, token);
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Directory.CreateDirectory(directory);
        frame.Save(Path.Combine(directory, name + ".png"));
    }
}
