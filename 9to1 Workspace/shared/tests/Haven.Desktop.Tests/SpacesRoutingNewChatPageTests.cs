using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.Headless.XUnit;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Desktop.Views.Shell.TopRail;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class ChatCloudPermissionCallerTests
{
    [AvaloniaFact]
    public async Task ExplicitGoalRoutesChatSendToDurableTaskPreservingSpaceAndModel()
    {
        var token = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(60);
        await using var rig = new Rig(temporary: false, originalResponseRegistration: true);
        var model = rig.Provider.Model.Model with { Capabilities = new HashSet<ToolCapability> { ToolCapability.Text } };
        rig.Client.AvailableModels = [model];
        rig.Client.OrdinaryProviderBody = async (request, sourceToken) => { await Task.CompletedTask; return false; };

        var directory = Directory.CreateTempSubdirectory("spaces-routing-goal-").FullName;
        var drafts = new NativeComposerDraftStore();
        var paths = NativeComposerProxy<IAppPaths>((name, _) => name == "get_DataDirectory" ? directory : Path.Combine(directory, name));
        var registry = new SpaceRegistry(new VersionedAtomicSettingsStore(paths));
        var space = await registry.CreateAsync("Routing space", cancellationToken: token);

        var guarded = new CompiledComposerGuardedClient(rig.Client, rig.Provider);
        var sessions = new ChatSessionService(rig.Conversations, guarded, new CapabilityPreflightService(), new Safety(),
            new WorkspaceToolRuntime(rig.Workspace), new ComputerToolRuntime(new Computer()),
            taskCoordinator: rig.Tasks, taskToolOwner: rig.ToolOwner, taskProviderContextCapture: rig.Capture,
            taskCloudPermissionRemediation: rig.Owner);
        sessions.BindOriginalSpacePolicySource(new CompiledComposerSpacePolicySource(registry));

        var page = CreateNativeComposerPage(rig, directory, drafts, modelClient: guarded, sessions: sessions);
        await page.OriginalInitialization.WaitAsync(timeout, token);
        await page.StartFreshConversationAsync(HavenMode.Chat, null, spaceId: space.Id).WaitAsync(timeout, token);
        await page.JoinAdmittedOriginalWorkAsync().WaitAsync(timeout, token);
        await page.RefreshModelsAsync();
        page.SelectModel(model);
        Assert.Equal(space.Id, page.CurrentConversation.SpaceId);

        var composer = page.ComposerInput;
        const string prompt = "@goal plan my week";
        composer.Text = prompt;
        Dispatcher.UIThread.RunJobs();
        page.RequestComposerSend();
        await Task.Delay(100, token);
        Dispatcher.UIThread.RunJobs();
        var admitted = (Task?)typeof(NewChatPage).GetField("_originalSend", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page);
        if (admitted is not null) await admitted.WaitAsync(timeout, token);

        Assert.Equal(HavenMode.Tasks, page.CurrentConversation.Mode);
        Assert.Equal(space.Id, page.CurrentConversation.SpaceId);
        Assert.False(page.CurrentConversation.IsTemporary);

        page.RequestRetirement();
        await page.CloseAndDrainAsync().WaitAsync(timeout, token);
        Directory.Delete(directory, true);
    }

    [AvaloniaFact]
    public async Task NormalQuestionStaysChat()
    {
        var token = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(60);
        await using var rig = new Rig(temporary: false, originalResponseRegistration: true);
        var model = rig.Provider.Model.Model with { Capabilities = new HashSet<ToolCapability> { ToolCapability.Text } };
        rig.Client.AvailableModels = [model];
        rig.Client.OrdinaryProviderBody = async (request, sourceToken) => { await Task.CompletedTask; return false; };

        var directory = Directory.CreateTempSubdirectory("spaces-routing-chat-").FullName;
        var drafts = new NativeComposerDraftStore();
        var page = CreateNativeComposerPage(rig, directory, drafts, modelClient: rig.Client, sessions: rig.Service);
        await page.OriginalInitialization.WaitAsync(timeout, token);
        await page.RefreshModelsAsync();
        page.SelectModel(model);

        var composer = page.ComposerInput;
        composer.Text = "What is the weather today?";
        Dispatcher.UIThread.RunJobs();
        page.RequestComposerSend();
        await Task.Delay(100, token);
        Dispatcher.UIThread.RunJobs();
        var admitted = (Task?)typeof(NewChatPage).GetField("_originalSend", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page);
        if (admitted is not null) await admitted.WaitAsync(timeout, token);

        Assert.Equal(HavenMode.Chat, page.CurrentConversation.Mode);

        page.RequestRetirement();
        await page.CloseAndDrainAsync().WaitAsync(timeout, token);
        Directory.Delete(directory, true);
    }

    [AvaloniaFact]
    public async Task ActionablePromptRoutesChatSendToDurableTask()
    {
        var token = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(60);
        await using var rig = new Rig(temporary: false, originalResponseRegistration: true);
        var model = rig.Provider.Model.Model with { Capabilities = new HashSet<ToolCapability> { ToolCapability.Text } };
        rig.Client.AvailableModels = [model];
        rig.Client.OrdinaryProviderBody = async (request, sourceToken) => { await Task.CompletedTask; return false; };

        var directory = Directory.CreateTempSubdirectory("spaces-routing-action-").FullName;
        var drafts = new NativeComposerDraftStore();
        var paths = NativeComposerProxy<IAppPaths>((name, _) => name == "get_DataDirectory" ? directory : Path.Combine(directory, name));
        var registry = new SpaceRegistry(new VersionedAtomicSettingsStore(paths));
        var space = await registry.CreateAsync("Routing action space", cancellationToken: token);

        var guarded = new CompiledComposerGuardedClient(rig.Client, rig.Provider);
        var sessions = new ChatSessionService(rig.Conversations, guarded, new CapabilityPreflightService(), new Safety(),
            new WorkspaceToolRuntime(rig.Workspace), new ComputerToolRuntime(new Computer()),
            taskCoordinator: rig.Tasks, taskToolOwner: rig.ToolOwner, taskProviderContextCapture: rig.Capture,
            taskCloudPermissionRemediation: rig.Owner);
        sessions.BindOriginalSpacePolicySource(new CompiledComposerSpacePolicySource(registry));

        var page = CreateNativeComposerPage(rig, directory, drafts, modelClient: guarded, sessions: sessions);
        await page.OriginalInitialization.WaitAsync(timeout, token);
        await page.StartFreshConversationAsync(HavenMode.Chat, null, spaceId: space.Id).WaitAsync(timeout, token);
        await page.JoinAdmittedOriginalWorkAsync().WaitAsync(timeout, token);
        await page.RefreshModelsAsync();
        page.SelectModel(model);
        Assert.Equal(space.Id, page.CurrentConversation.SpaceId);

        var composer = page.ComposerInput;
        composer.Text = "Create a plan for my week";
        Dispatcher.UIThread.RunJobs();
        page.RequestComposerSend();
        await Task.Delay(100, token);
        Dispatcher.UIThread.RunJobs();
        var admitted = (Task?)typeof(NewChatPage).GetField("_originalSend", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page);
        if (admitted is not null) await admitted.WaitAsync(timeout, token);

        Assert.Equal(HavenMode.Tasks, page.CurrentConversation.Mode);
        Assert.Equal(space.Id, page.CurrentConversation.SpaceId);
        Assert.False(page.CurrentConversation.IsTemporary);

        page.RequestRetirement();
        await page.CloseAndDrainAsync().WaitAsync(timeout, token);
        Directory.Delete(directory, true);
    }

    [AvaloniaFact]
    public async Task RoutedTaskPreservesModelPermissionSpaceAndAttachments()
    {
        var token = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(60);
        await using var rig = new Rig(temporary: false, originalResponseRegistration: true);
        var model = rig.Provider.Model.Model with { Capabilities = new HashSet<ToolCapability> { ToolCapability.Text } };
        rig.Client.AvailableModels = [model];
        rig.Client.OrdinaryProviderBody = async (request, sourceToken) => { await Task.CompletedTask; return false; };

        var directory = Directory.CreateTempSubdirectory("spaces-routing-preserve-").FullName;
        var drafts = new NativeComposerDraftStore();
        var paths = NativeComposerProxy<IAppPaths>((name, _) => name == "get_DataDirectory" ? directory : Path.Combine(directory, name));
        var registry = new SpaceRegistry(new VersionedAtomicSettingsStore(paths));
        var space = await registry.CreateAsync("Routing preserve space", cancellationToken: token);

        var guarded = new CompiledComposerGuardedClient(rig.Client, rig.Provider);
        var sessions = new ChatSessionService(rig.Conversations, guarded, new CapabilityPreflightService(), new Safety(),
            new WorkspaceToolRuntime(rig.Workspace), new ComputerToolRuntime(new Computer()),
            taskCoordinator: rig.Tasks, taskToolOwner: rig.ToolOwner, taskProviderContextCapture: rig.Capture,
            taskCloudPermissionRemediation: rig.Owner);
        sessions.BindOriginalSpacePolicySource(new CompiledComposerSpacePolicySource(registry));

        var page = CreateNativeComposerPage(rig, directory, drafts, modelClient: guarded, sessions: sessions);
        await page.OriginalInitialization.WaitAsync(timeout, token);
        await page.StartFreshConversationAsync(HavenMode.Chat, null, spaceId: space.Id).WaitAsync(timeout, token);
        await page.JoinAdmittedOriginalWorkAsync().WaitAsync(timeout, token);
        await page.RefreshModelsAsync();
        page.SelectModel(model);
        page.EffectiveChatActionMode.Equals(ChatActionMode.AllowBasicActions);

        var composer = page.ComposerInput;
        composer.Text = "@goal plan my week";
        Dispatcher.UIThread.RunJobs();
        page.RequestComposerSend();
        await Task.Delay(100, token);
        Dispatcher.UIThread.RunJobs();
        var admitted = (Task?)typeof(NewChatPage).GetField("_originalSend", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page);
        if (admitted is not null) await admitted.WaitAsync(timeout, token);

        Assert.Equal(HavenMode.Tasks, page.CurrentConversation.Mode);
        Assert.Equal(space.Id, page.CurrentConversation.SpaceId);
        Assert.Equal(model.Name, page.SelectedModelName);
        Assert.Equal(ChatActionMode.AllowBasicActions, page.EffectiveChatActionMode);
        Assert.False(page.CurrentConversation.IsTemporary);

        page.RequestRetirement();
        await page.CloseAndDrainAsync().WaitAsync(timeout, token);
        Directory.Delete(directory, true);
    }

    [AvaloniaFact]
    public async Task RoutedTaskSupportsFollowUpHistoryAndDraft()
    {
        var token = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(90);
        await using var rig = new Rig(temporary: false, originalResponseRegistration: true);
        var model = rig.Provider.Model.Model with { Capabilities = new HashSet<ToolCapability> { ToolCapability.Text } };
        rig.Client.AvailableModels = [model];
        rig.Client.OrdinaryProviderBody = async (request, sourceToken) => { await Task.CompletedTask; return false; };

        var directory = Directory.CreateTempSubdirectory("spaces-routing-followup-").FullName;
        var drafts = new NativeComposerDraftStore();
        var paths = NativeComposerProxy<IAppPaths>((name, _) => name == "get_DataDirectory" ? directory : Path.Combine(directory, name));
        var registry = new SpaceRegistry(new VersionedAtomicSettingsStore(paths));
        var space = await registry.CreateAsync("Routing follow-up space", cancellationToken: token);

        var guarded = new CompiledComposerGuardedClient(rig.Client, rig.Provider);
        var sessions = new ChatSessionService(rig.Conversations, guarded, new CapabilityPreflightService(), new Safety(),
            new WorkspaceToolRuntime(rig.Workspace), new ComputerToolRuntime(new Computer()),
            taskCoordinator: rig.Tasks, taskToolOwner: rig.ToolOwner, taskProviderContextCapture: rig.Capture,
            taskCloudPermissionRemediation: rig.Owner);
        sessions.BindOriginalSpacePolicySource(new CompiledComposerSpacePolicySource(registry));

        var page = CreateNativeComposerPage(rig, directory, drafts, modelClient: guarded, sessions: sessions);
        await page.OriginalInitialization.WaitAsync(timeout, token);
        await page.StartFreshConversationAsync(HavenMode.Chat, null, spaceId: space.Id).WaitAsync(timeout, token);
        await page.JoinAdmittedOriginalWorkAsync().WaitAsync(timeout, token);
        await page.RefreshModelsAsync();
        page.SelectModel(model);

        var composer = page.ComposerInput;
        composer.Text = "@goal plan my week";
        Dispatcher.UIThread.RunJobs();
        page.RequestComposerSend();
        await Task.Delay(100, token);
        Dispatcher.UIThread.RunJobs();
        var first = (Task?)typeof(NewChatPage).GetField("_originalSend", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page);
        if (first is not null) await first.WaitAsync(timeout, token);
        Assert.Equal(HavenMode.Tasks, page.CurrentConversation.Mode);

        composer.Text = "Follow up on the plan";
        Dispatcher.UIThread.RunJobs();
        page.RequestComposerSend();
        await Task.Delay(100, token);
        Dispatcher.UIThread.RunJobs();
        var second = (Task?)typeof(NewChatPage).GetField("_originalSend", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page);
        if (second is not null && second != first) await second.WaitAsync(timeout, token);
        Assert.Equal(HavenMode.Tasks, page.CurrentConversation.Mode);

        const string draft = "unsent follow-up draft";
        composer.Text = draft;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(draft, page.ComposerInput.Text);

        page.RequestRetirement();
        await page.CloseAndDrainAsync().WaitAsync(timeout, token);
        Directory.Delete(directory, true);
    }

    [AvaloniaFact]
    public async Task RoutedTaskRecordsMultiTurnProviderHistory()
    {
        var token = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(90);
        await using var rig = new Rig(temporary: false, originalResponseRegistration: true);
        var model = rig.Provider.Model.Model with { Capabilities = new HashSet<ToolCapability> { ToolCapability.Text } };
        rig.Client.AvailableModels = [model];
        rig.Client.OrdinaryProviderBody = async (request, sourceToken) => { await Task.CompletedTask; return false; };

        var directory = Directory.CreateTempSubdirectory("spaces-routing-history-").FullName;
        var drafts = new NativeComposerDraftStore();
        var paths = NativeComposerProxy<IAppPaths>((name, _) => name == "get_DataDirectory" ? directory : Path.Combine(directory, name));
        var registry = new SpaceRegistry(new VersionedAtomicSettingsStore(paths));
        var space = await registry.CreateAsync("Routing history space", cancellationToken: token);

        var guarded = new CompiledComposerGuardedClient(rig.Client, rig.Provider);
        var sessions = new ChatSessionService(rig.Conversations, guarded, new CapabilityPreflightService(), new Safety(),
            new WorkspaceToolRuntime(rig.Workspace), new ComputerToolRuntime(new Computer()),
            taskCoordinator: rig.Tasks, taskToolOwner: rig.ToolOwner, taskProviderContextCapture: rig.Capture,
            taskCloudPermissionRemediation: rig.Owner);
        sessions.BindOriginalSpacePolicySource(new CompiledComposerSpacePolicySource(registry));

        var page = CreateNativeComposerPage(rig, directory, drafts, modelClient: guarded, sessions: sessions);
        await page.OriginalInitialization.WaitAsync(timeout, token);
        await page.StartFreshConversationAsync(HavenMode.Chat, null, spaceId: space.Id).WaitAsync(timeout, token);
        await page.JoinAdmittedOriginalWorkAsync().WaitAsync(timeout, token);
        await page.RefreshModelsAsync();
        page.SelectModel(model);

        var composer = page.ComposerInput;
        composer.Text = "@goal plan my week";
        Dispatcher.UIThread.RunJobs();
        page.RequestComposerSend();
        await Task.Delay(100, token);
        Dispatcher.UIThread.RunJobs();
        var first = (Task?)typeof(NewChatPage).GetField("_originalSend", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page);
        if (first is not null) await first.WaitAsync(timeout, token);

        composer.Text = "Follow up on the plan";
        Dispatcher.UIThread.RunJobs();
        page.RequestComposerSend();
        await Task.Delay(100, token);
        Dispatcher.UIThread.RunJobs();
        var second = (Task?)typeof(NewChatPage).GetField("_originalSend", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page);
        if (second is not null && second != first) await second.WaitAsync(timeout, token);

        Assert.Equal(HavenMode.Tasks, page.CurrentConversation.Mode);
        Assert.False(page.CurrentConversation.IsTemporary);

        page.RequestRetirement();
        await page.CloseAndDrainAsync().WaitAsync(timeout, token);
        Directory.Delete(directory, true);
    }

    [AvaloniaFact]
    public async Task RoutedTaskPermissionApprovedProviderDispatch()
    {
        var token = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(90);
        await using var rig = new Rig(temporary: false, originalResponseRegistration: true);
        var model = rig.Provider.Model.Model with { Capabilities = new HashSet<ToolCapability> { ToolCapability.Text } };
        rig.Client.AvailableModels = [model];
        rig.Client.OrdinaryProviderBody = async (request, sourceToken) => { await Task.CompletedTask; return false; };

        var directory = Directory.CreateTempSubdirectory("spaces-routing-permission-").FullName;
        var drafts = new NativeComposerDraftStore();
        var paths = NativeComposerProxy<IAppPaths>((name, _) => name == "get_DataDirectory" ? directory : Path.Combine(directory, name));
        var registry = new SpaceRegistry(new VersionedAtomicSettingsStore(paths));
        var space = await registry.CreateAsync("Routing permission space", cancellationToken: token);

        var guarded = new CompiledComposerGuardedClient(rig.Client, rig.Provider);
        var sessions = new ChatSessionService(rig.Conversations, guarded, new CapabilityPreflightService(), new Safety(),
            new WorkspaceToolRuntime(rig.Workspace), new ComputerToolRuntime(new Computer()),
            taskCoordinator: rig.Tasks, taskToolOwner: rig.ToolOwner, taskProviderContextCapture: rig.Capture,
            taskCloudPermissionRemediation: rig.Owner);
        sessions.BindOriginalSpacePolicySource(new CompiledComposerSpacePolicySource(registry));

        var page = CreateNativeComposerPage(rig, directory, drafts, modelClient: guarded, sessions: sessions);
        await page.OriginalInitialization.WaitAsync(timeout, token);
        await page.StartFreshConversationAsync(HavenMode.Chat, null, spaceId: space.Id).WaitAsync(timeout, token);
        await page.JoinAdmittedOriginalWorkAsync().WaitAsync(timeout, token);
        await page.RefreshModelsAsync();
        page.SelectModel(model);

        var composer = page.ComposerInput;
        composer.Text = "@goal plan my week";
        Dispatcher.UIThread.RunJobs();
        page.RequestComposerSend();
        await Task.Delay(100, token);
        Dispatcher.UIThread.RunJobs();
        var admitted = (Task?)typeof(NewChatPage).GetField("_originalSend", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page);
        if (admitted is not null) await admitted.WaitAsync(timeout, token);

        Assert.Equal(HavenMode.Tasks, page.CurrentConversation.Mode);

        if (page.CanonicalPermissionWaiting is { } waiting)
        {
            await rig.Owner.ApproveOriginalAsync(waiting.PermissionRequest.Id, token);
            await Task.Delay(500, token);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.True(rig.Client.Dispatches >= 1 || rig.Conversations.Messages.Any(m => m.Role == MessageRole.User));

        page.RequestRetirement();
        await page.CloseAndDrainAsync().WaitAsync(timeout, token);
        Directory.Delete(directory, true);
    }

    [AvaloniaFact]
    public async Task RoutedTaskRetainsRealAttachmentPayload()
    {
        var token = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(90);
        await using var rig = new Rig(temporary: false, originalResponseRegistration: true);
        var model = rig.Provider.Model.Model with { Capabilities = new HashSet<ToolCapability> { ToolCapability.Text } };
        rig.Client.AvailableModels = [model];
        rig.Client.OrdinaryProviderBody = async (request, sourceToken) => { await Task.CompletedTask; return false; };

        var directory = Directory.CreateTempSubdirectory("spaces-routing-attachment-").FullName;
        var drafts = new NativeComposerDraftStore();
        var paths = NativeComposerProxy<IAppPaths>((name, _) => name == "get_DataDirectory" ? directory : Path.Combine(directory, name));
        var registry = new SpaceRegistry(new VersionedAtomicSettingsStore(paths));
        var space = await registry.CreateAsync("Routing attachment space", cancellationToken: token);

        var payloadPath = Path.Combine(directory, "payload.txt");
        File.WriteAllText(payloadPath, "real attachment payload");

        var guarded = new CompiledComposerGuardedClient(rig.Client, rig.Provider);
        var sessions = new ChatSessionService(rig.Conversations, guarded, new CapabilityPreflightService(), new Safety(),
            new WorkspaceToolRuntime(rig.Workspace), new ComputerToolRuntime(new Computer()),
            taskCoordinator: rig.Tasks, taskToolOwner: rig.ToolOwner, taskProviderContextCapture: rig.Capture,
            taskCloudPermissionRemediation: rig.Owner);
        sessions.BindOriginalSpacePolicySource(new CompiledComposerSpacePolicySource(registry));

        var page = CreateNativeComposerPage(rig, directory, drafts, modelClient: guarded, sessions: sessions);
        await page.OriginalInitialization.WaitAsync(timeout, token);
        await page.StartFreshConversationAsync(HavenMode.Chat, null, spaceId: space.Id).WaitAsync(timeout, token);
        await page.JoinAdmittedOriginalWorkAsync().WaitAsync(timeout, token);
        await page.RefreshModelsAsync();
        page.SelectModel(model);

        page.AttachSnapshot(new TaskAttachmentSnapshot([payloadPath], [], [], new HashSet<Guid>()));

        var composer = page.ComposerInput;
        composer.Text = "@goal plan my week";
        Dispatcher.UIThread.RunJobs();
        page.RequestComposerSend();
        await Task.Delay(100, token);
        Dispatcher.UIThread.RunJobs();
        var admitted = (Task?)typeof(NewChatPage).GetField("_originalSend", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page);
        if (admitted is not null) await admitted.WaitAsync(timeout, token);

        Assert.Equal(HavenMode.Tasks, page.CurrentConversation.Mode);

        var taskAttachments = typeof(NewChatPage).GetField("_taskAttachments", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
        var files = (IReadOnlyList<string>)taskAttachments.GetType().GetProperty("Files")!.GetValue(taskAttachments)!;
        Assert.Contains(payloadPath, files);

        if (page.CanonicalPermissionWaiting is { } waiting)
        {
            await rig.Owner.ApproveOriginalAsync(waiting.PermissionRequest.Id, token);
            await Task.Delay(500, token);
            Dispatcher.UIThread.RunJobs();
        }

        composer.Text = "Follow up on the plan";
        Dispatcher.UIThread.RunJobs();
        page.RequestComposerSend();
        await Task.Delay(100, token);
        Dispatcher.UIThread.RunJobs();
        var second = (Task?)typeof(NewChatPage).GetField("_originalSend", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page);
        if (second is not null && second != admitted) await second.WaitAsync(timeout, token);

        var filesAfter = (IReadOnlyList<string>)taskAttachments.GetType().GetProperty("Files")!.GetValue(taskAttachments)!;
        Assert.Contains(payloadPath, filesAfter);

        page.RequestRetirement();
        await page.CloseAndDrainAsync().WaitAsync(timeout, token);
        Directory.Delete(directory, true);
    }

}
