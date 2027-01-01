using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Haven.Application;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Infrastructure;
using Haven.Infrastructure.Tests;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class ChatCloudPermissionCallerTests
{
    [AvaloniaFact]
    public async Task Native_approval_selection_uses_the_same_persisted_policy_as_its_real_chat_session_and_restores_by_scope()
    {
        var token = TestContext.Current.CancellationToken;
        using var database = await CompactionTestDatabase.CreateAsync(token);
        await using var rig = new Rig(temporary: false);
        CaptureCompactionWire(rig);
        var model = ConfigureCompactionModel(rig);
        var page = CreateCompactionPage(rig, database, new CompactionModelClient(rig.Client));
        var session = Assert.IsType<ChatSessionService>(typeof(NewChatPage)
            .GetField("_sessions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page));
        using var approval = new ConversationApprovalPolicyTests.PolicyRig(new SqliteConversationApprovalPolicyStore(database.Database));
        session.BindConversationApprovalPolicies(approval.Owner);
        await using var scope = new OptionsChatPageScope(page);
        try
        {
            scope.Window.Show();
            await PrepareCompactionPageAsync(page, model, token);
            await scope.PrepareComposerAsync(token);
            page.SetDraft("Keep the exact native draft.");
            var original = Assert.IsType<Haven.Core.Conversation>(typeof(NewChatPage)
                .GetField("_conversation", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page));
            var originalMode = page.EffectiveChatActionMode;
            await scope.Composer.Bindings.DispatchAsync("composer.permissions", null, token);
            scope.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var panel = Assert.IsAssignableFrom<Control>(scope.Composer.OptionsPopup!.Child);
            var owner = scope.Composer.Source.ConversationActions!;
            Assert.True(owner.Current!.SupportsApprovalPolicy);
            Assert.Equal(original.Id, owner.Current.ApprovalPolicy!.ConversationId);
            Assert.Equal(ConversationApprovalLevel.AlwaysAsk, owner.Current.ApprovalPolicy.Level);
            ChatComposerOptionsAtlasTests.ApprovalChoice(panel, ConversationApprovalLevel.AllowBasicCommands).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await scope.Composer.CaptureOriginalActionSettlement().WaitAsync(TimeSpan.FromSeconds(15), token);
            await page.JoinAdmittedOriginalWorkAsync().WaitAsync(TimeSpan.FromSeconds(15), token);
            scope.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.Null(scope.Composer.OptionsPopup);
            Assert.Equal(ConversationApprovalLevel.AllowBasicCommands, (await approval.Owner.ReadAsync(original, token)).Level);
            Assert.Equal(originalMode, page.EffectiveChatActionMode);
            Assert.Equal("Keep the exact native draft.", page.ComposerInput.Text);
            var saved = Assert.IsType<Haven.Core.Conversation>(await database.Conversations.GetAsync(original.Id, token));
            Assert.Equal(original.Id, saved.Id);
            Assert.False(saved.IsTemporary);
            Assert.Empty(await database.Conversations.GetMessagesAsync(original.Id, token));

            var (other, history) = CompactionTestDatabase.History(temporary: false, count: 0);
            await database.StoreAsync(other, history, token);
            await page.LoadConversationAsync(other);
            await page.JoinAdmittedOriginalWorkAsync().WaitAsync(TimeSpan.FromSeconds(15), token);
            Assert.Equal(other.Id, owner.Current!.ApprovalPolicy!.ConversationId);
            Assert.Equal(ConversationApprovalLevel.AlwaysAsk, owner.Current.ApprovalPolicy.Level);
            await page.LoadConversationAsync(original);
            await page.JoinAdmittedOriginalWorkAsync().WaitAsync(TimeSpan.FromSeconds(15), token);
            Assert.Equal(original.Id, owner.Current!.ApprovalPolicy!.ConversationId);
            Assert.Equal(ConversationApprovalLevel.AllowBasicCommands, owner.Current.ApprovalPolicy.Level);
            Assert.Equal(ConversationApprovalLevel.AllowBasicCommands,
                (await new SqliteConversationApprovalPolicyStore(database.Database).ReadAsync(original.Id, token)).Level);
            Assert.Empty(approval.Rows.Items);
        }
        catch (Exception error) { scope.TestFailure = error; throw; }
    }
}
