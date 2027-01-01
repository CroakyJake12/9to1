using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Spaces.Chat;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>Check roster admission on the desktop and the effective tool ceiling
/// on directed, assignment and procedure calls in the real chat service. Provider
/// replies and messages are local fixtures. The workspace runtime writes real files.</summary>
public sealed class HavenChatSpaceExecutorToolsTests
{
    private sealed record Rig(
        HavenChatSpaceTurnExecutor Executor,
        ChatSessionService Sessions,
        StubConversations Conversations,
        string WorkspaceRoot,
        Conversation Conversation,
        CollaborativeConversation Collaboration);

    private static Rig CreateRig(string root)
    {
        var prefsRoot = Path.Combine(root, "prefs");
        var wsRoot = Path.Combine(root, "ws");
        Directory.CreateDirectory(prefsRoot);
        Directory.CreateDirectory(wsRoot);
        // FullAccess permissions so the canonical plan offers workspace mutations.
        File.WriteAllText(Path.Combine(prefsRoot, "preferences.json"),
            """{"filePermission":"FullAccess","commandPermission":"FullAccess","browserPermission":"FullAccess"}""");
        var preferences = new UserPreferencesService(new Paths(prefsRoot));
        var model = new ModelDescriptor("executor-tools-model", 1, "test", "test", "test",
            new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Tools }, DateTimeOffset.UtcNow);
        var conversations = new StubConversations();
        var service = new ChatSessionService(
            conversations, new ExecutorFakeOllama(model), new CapabilityPreflightService(), new StubSafety(),
            new WorkspaceToolRuntime(new StubWorkspaceTools()), new ComputerToolRuntime(new StubComputerTools()));
        var executor = new HavenChatSpaceTurnExecutor(service, preferences);
        var now = DateTimeOffset.UtcNow;
        var conversation = new Conversation(Guid.NewGuid(), HavenMode.Studio, ConversationKind.StudioChat,
            "Team tools", null, null, false, false, now, now);
        var collaboration = new CollaborativeConversation(conversation.Id.ToString("D"),
        [
            CollaborativeParticipant.Create("coder-participant", "Coder", "worker", "CODER-MARKER instructions",
                "memory-coder", ["write_file"], modelId: "executor-tools-model"),
            CollaborativeParticipant.Create("video-participant", "Video", "worker", "VIDEO-MARKER instructions",
                "memory-video", modelId: "executor-tools-model"),
        ]);
        return new Rig(executor, service, conversations, wsRoot, conversation, collaboration);
    }

    private static ChatSpaceCollaborativeTurnRequest Request(Rig rig, string prompt) =>
        new(rig.Conversation, prompt,
            new ModelDescriptor("executor-tools-model", 1, "test", "test", "test",
                new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Tools }, DateTimeOffset.UtcNow),
            ToolGrant: new HashSet<string> { "write_file" }, WorkspaceRoot: rig.WorkspaceRoot);

    [Fact]
    public async Task Executor_assignment_runs_workspace_tool_and_completes_with_evidence()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("executor-assignment-");
        try
        {
            var rig = CreateRig(root.FullName);
            rig.Collaboration.AssignTask("task-exec", "coder-participant",
                CollaborativeConversation.UserAuthorId, "Create the file");

            var outcome = await rig.Executor.ExecuteAssignmentAsync(
                Request(rig, "Create the file"), rig.Collaboration, "task-exec", "coder-participant", null, token);

            Assert.Equal(CollaborativeAssignmentState.Completed, outcome.State);
            Assert.Contains(outcome.Activities, activity => activity.Succeeded);
            Assert.Equal("created-by-coder", File.ReadAllText(Path.Combine(rig.WorkspaceRoot, "collab-coder.txt")));
            var persisted = Assert.Single(rig.Conversations.Messages, message => message.AgentName == "Coder");
            Assert.Contains("task-exec", persisted.MetadataJson, StringComparison.Ordinal);
            Assert.Contains("toolActivities", persisted.MetadataJson, StringComparison.Ordinal);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task Executor_refuses_a_missing_or_stale_chat_roster_before_tools_or_messages()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("executor-admission-");
        try
        {
            var rig = CreateRig(root.FullName);
            var request = Request(rig, "create the file") with
                { DirectedParticipantIds = ["coder-participant"], DirectedToAllAgents = false };
            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                rig.Executor.ExecuteCollaborativeAsync(request, rig.Collaboration, null, token));
            Assert.Equal("Open the saved roster first.", missing.Message);

            var paths = new Paths(root.FullName);
            await AssistantTeamStoreTests.InitializeChatAsync(paths, rig.Conversation.Id, token);
            var saved = await new AssistantTeamStore(paths).SaveAsync(
                AssistantTeam.Create("Updated team", ["coder-participant", "other-participant"], rig.Conversation.Id), token);
            var snapshot = new ChatCoordinationSnapshot(rig.Conversation, Guid.NewGuid(), saved, false);
            var stale = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                rig.Executor.ExecuteCollaborativeAsync(request with { Coordination = snapshot }, rig.Collaboration, null, token));
            Assert.Contains("Choose and save the participants", stale.Message);
            Assert.Empty(rig.Conversations.Messages);
            Assert.Empty(Directory.EnumerateFileSystemEntries(rig.WorkspaceRoot));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task Directed_collaborative_service_forwards_tool_context_only_to_the_selected_participant()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("executor-collab-");
        try
        {
            var rig = CreateRig(root.FullName);
            var request = Request(rig, "create the file") with
            {
                DirectedParticipantIds = ["coder-participant"],
                DirectedToAllAgents = false,
            };

            var outcome = await rig.Sessions.SendCollaborativeAsync(request.Conversation, rig.Collaboration,
                request.Prompt, request.Model, EffortLevel.Medium, request.ToolGrant, request.DirectedParticipantIds,
                request.DirectedToAllAgents, workspaceRoot: request.WorkspaceRoot, cancellationToken: token);

            Assert.Equal(["coder-participant"], outcome.RespondedParticipantIds);
            Assert.Equal("created-by-coder", File.ReadAllText(Path.Combine(rig.WorkspaceRoot, "collab-coder.txt")));
            var persisted = Assert.Single(rig.Conversations.Messages, message => message.AgentName == "Coder");
            Assert.Contains("toolActivities", persisted.MetadataJson, StringComparison.Ordinal);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task Executor_procedure_sequences_steps_with_tool_context_to_completion()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("executor-procedure-");
        try
        {
            var rig = CreateRig(root.FullName);
            rig.Collaboration.AssignTask("task-1", "coder-participant",
                CollaborativeConversation.UserAuthorId, "Create the file");
            rig.Collaboration.AssignTask("task-2", "video-participant",
                CollaborativeConversation.UserAuthorId, "Summarize it");
            var graph = new CollaborativeProcedureGraph(
            [
                new("s2", "task-2", "video-participant", "Summarize it", ["s1"]),
                new("s1", "task-1", "coder-participant", "Create the file"),
            ]);

            var outcome = await rig.Executor.ExecuteProcedureAsync(
                Request(rig, "Create the file"), rig.Collaboration, graph, null, token);

            Assert.True(outcome.Completed);
            Assert.Equal(["s1", "s2"], outcome.Steps.Select(step => step.StepId).ToArray());
            Assert.Equal("created-by-coder", File.ReadAllText(Path.Combine(rig.WorkspaceRoot, "collab-coder.txt")));
            Assert.All(rig.Collaboration.Participants.SelectMany(p => rig.Collaboration.AssignmentsFor(p.ParticipantId)),
                record => Assert.Equal(CollaborativeAssignmentState.Completed, record.State));
            var persisted = rig.Conversations.Messages.Where(message => message.Role == MessageRole.Assistant).ToArray();
            Assert.Equal(2, persisted.Length);
            Assert.Contains(persisted, message => message.AgentName == "Coder"
                && message.MetadataJson!.Contains("task-1", StringComparison.Ordinal)
                && message.MetadataJson.Contains("toolActivities", StringComparison.Ordinal));
            Assert.Contains(persisted, message => message.AgentName == "Video"
                && message.MetadataJson!.Contains("task-2", StringComparison.Ordinal));
        }
        finally { root.Delete(true); }
    }

    private sealed class ExecutorFakeOllama(ModelDescriptor model) : IOllamaClient
    {
        private int _toolCalls;

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<IReadOnlyList<ModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ModelDescriptor>>([model]);

        public async IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield return (request.SystemPrompt ?? "").Contains("CODER-MARKER", StringComparison.Ordinal)
                ? "coder text reply" : "video text reply";
        }

        public Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(string.Empty);

        public Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken)
        {
            _toolCalls++;
            if (_toolCalls == 1 && (request.SystemPrompt ?? "").Contains("CODER-MARKER", StringComparison.Ordinal))
            {
                using var document = JsonDocument.Parse(
                    """{"path":"collab-coder.txt","content":"created-by-coder"}""");
                var call = new OllamaToolCall("write_file",
                    document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone()));
                return Task.FromResult(new OllamaToolResponse(string.Empty, [call]));
            }
            return Task.FromResult(new OllamaToolResponse("Coder used the file tool.", []));
        }
    }

    private sealed class StubConversations : IConversationRepository
    {
        public List<ChatMessage> Messages { get; } = [];
        public Task<IReadOnlyList<Conversation>> GetRecentAsync(HavenMode? mode, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Conversation>>([]);
        public Task<Conversation?> GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult<Conversation?>(null);
        public Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(Guid conversationId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ChatMessage>>(Messages.Where(m => m.ConversationId == conversationId).ToArray());
        public Task UpsertConversationAsync(Conversation conversation, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task AddMessageAsync(ChatMessage message, CancellationToken cancellationToken)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }
        public Task DeleteConversationAsync(Guid id, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class StubSafety : IConversationSafetyService
    {
        public Task<ConversationSafetySnapshot> GetSnapshotAsync(Guid conversationId, CancellationToken cancellationToken) =>
            Task.FromResult(new ConversationSafetySnapshot(conversationId, 0, ConversationSafetyState.Active, null, 0));
        public Task<ConversationSafetyFlagResult> RecordConfirmedFlagAsync(Guid conversationId, ConfirmedSafetyFlag flag, CancellationToken cancellationToken) =>
            Task.FromResult(new ConversationSafetyFlagResult(true, false, new ConversationSafetySnapshot(conversationId, 1, ConversationSafetyState.Active, null, 1)));
        public Task EnsureMayActAsync(Guid conversationId, string operation, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class StubWorkspaceTools : IWorkspaceToolService
    {
        public string ResolveWorkspacePath(string workspaceRoot, string relativePath)
        {
            var root = Path.GetFullPath(workspaceRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var result = Path.GetFullPath(Path.Combine(root, relativePath));
            if (!result.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new UnauthorizedAccessException("outside workspace");
            return result;
        }
        public Task<string> ReadTextAsync(string workspaceRoot, string relativePath, CancellationToken cancellationToken) =>
            File.ReadAllTextAsync(ResolveWorkspacePath(workspaceRoot, relativePath), cancellationToken);
        public async Task WriteTextAtomicAsync(string workspaceRoot, string relativePath, string content, CancellationToken cancellationToken)
        {
            var path = ResolveWorkspacePath(workspaceRoot, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, content, cancellationToken);
        }
        public Task<IReadOnlyList<string>> SearchFilesAsync(string workspaceRoot, string searchPattern, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([]);
        public Task<ProcessResult> RunProcessAsync(ProcessRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class StubComputerTools : IComputerToolService
    {
        public bool IsSupported => false;
        public Task<string> SnapshotAsync(CancellationToken cancellationToken) => Task.FromResult("");
        public Task<string> ListWindowsAsync(CancellationToken cancellationToken) => Task.FromResult("[]");
        public Task<string> LaunchAppAsync(string name, CancellationToken cancellationToken) => Task.FromResult("");
        public Task<string> FocusWindowAsync(string title, CancellationToken cancellationToken) => Task.FromResult("");
        public Task<string> InvokeAsync(string windowTitle, string name, string automationId, CancellationToken cancellationToken) => Task.FromResult("");
        public Task<string> ClickAsync(string windowTitle, int x, int y, string button, CancellationToken cancellationToken) => Task.FromResult("");
        public Task<string> TypeAsync(string windowTitle, string text, CancellationToken cancellationToken) => Task.FromResult("");
        public Task<string> PressAsync(string windowTitle, string keys, CancellationToken cancellationToken) => Task.FromResult("");
        public Task<string> CloseWindowAsync(string title, CancellationToken cancellationToken) => Task.FromResult("");
    }

    private sealed class Paths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "conversations.db");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "legacy.json");
    }
}
