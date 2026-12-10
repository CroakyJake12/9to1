using System.Reflection;
using Haven.Application;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Assistants.Contracts;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>Canonical catalogue -> collaborative roster mapping for the Chat Space team send:
/// only enabled Assistants participate, identities/memory scopes are stable per assistant,
/// and the async factory resolves through the canonical bridge at send time.</summary>
public sealed class ChatSpaceCollaborativeRosterTests
{
    private static AssistantDefinitionSnapshot Definition(string definitionId, ConfiguredIdentityKind kind = ConfiguredIdentityKind.Assistant,
        string name = "Helper", string role = "", string instructions = "", string purpose = "", string description = "",
        bool enabled = true, bool archived = false, string[]? tools = null, string? modelId = null)
        => new(new AssistantIdentity("den-1", "ns-1", definitionId), 1, kind,
            new AssistantConfiguration
            {
                Name = name, Role = role, Instructions = instructions, Purpose = purpose, Description = description,
                Enabled = enabled, Archived = archived,
                ToolIds = tools ?? [],
                Model = new AssistantModelPreferences(ModelId: modelId),
            }, []);

    private static AssistantCatalogueObservation Catalogue(params AssistantDefinitionSnapshot[] definitions) =>
        new(definitions, []);

    [Fact]
    public void Build_includes_only_enabled_non_archived_assistants_with_stable_identity_and_private_scope()
    {
        var conversationId = Guid.NewGuid();
        var built = ChatSpaceCollaborativeRoster.Build(conversationId, Catalogue(
            Definition("video-def", name: "Video", role: "video", instructions: "cut video", tools: ["create-video"], modelId: "shared-model"),
            Definition("coder-def", name: "Coder", role: "programming", instructions: "write code"),
            Definition("helper-def", kind: ConfiguredIdentityKind.Specialist, name: "Specialist"),
            Definition("off-def", name: "Disabled", enabled: false),
            Definition("old-def", name: "Archived", archived: true)));

        Assert.NotNull(built);
        Assert.Equal(conversationId.ToString("D"), built.ConversationId);
        Assert.Equal(["ns-1:coder-def", "ns-1:video-def"],
            built.Participants.Select(p => p.ParticipantId).OrderBy(id => id, StringComparer.Ordinal).ToArray());
        var video = built.Participants.Single(p => p.ParticipantId == "ns-1:video-def");
        Assert.Equal("Video", video.DisplayName);
        Assert.Equal("video", video.Role);
        Assert.Equal("cut video", video.Instructions);
        Assert.Equal("assistant:ns-1:video-def", video.MemoryScopeId);
        Assert.Equal("shared-model", video.ModelId);
        Assert.Contains("create-video", video.ToolPermissions);
        Assert.NotEqual(video.MemoryScopeId,
            built.Participants.Single(p => p.ParticipantId == "ns-1:coder-def").MemoryScopeId);
    }

    [Fact]
    public void Build_falls_back_through_instructions_purpose_description_role()
    {
        var built = ChatSpaceCollaborativeRoster.Build(Guid.NewGuid(), Catalogue(
            Definition("a-def", instructions: "  ", purpose: "purpose text", description: "description text"),
            Definition("b-def", instructions: "", purpose: "", description: "description only", role: "reviewer")));
        Assert.NotNull(built);
        Assert.Equal("purpose text", built.Participants.Single(p => p.ParticipantId.EndsWith("a-def")).Instructions);
        Assert.Equal("description only", built.Participants.Single(p => p.ParticipantId.EndsWith("b-def")).Instructions);
    }

    [Fact]
    public void Build_returns_null_when_no_eligible_assistants_exist()
    {
        Assert.Null(ChatSpaceCollaborativeRoster.Build(Guid.NewGuid(), Catalogue()));
        Assert.Null(ChatSpaceCollaborativeRoster.Build(Guid.NewGuid(),
            Catalogue(Definition("off-def", enabled: false))));
    }

    [Fact]
    public async Task Factory_resolves_roster_through_canonical_bridge_at_send_time()
    {
        var (bridge, source) = BridgeSource.Create();
        var conversationId = Guid.NewGuid();
        source.Catalogue = Catalogue(Definition("coder-def", name: "Coder", instructions: "write code"));
        var factory = ChatSpaceCollaborativeRoster.Factory(bridge);

        var built = await factory(conversationId, CancellationToken.None);

        Assert.NotNull(built);
        Assert.Equal(conversationId.ToString("D"), built.ConversationId);
        Assert.Equal("ns-1:coder-def", Assert.Single(built.Participants).ParticipantId);
        Assert.Equal(1, source.ListCalls);
    }

    internal class BridgeSource : DispatchProxy
    {
        internal AssistantCatalogueObservation Catalogue { get; set; } = new([], []);
        internal int ListCalls;
        internal static (IAssistantCanonicalBridge Bridge, BridgeSource Source) Create()
        {
            var actual = DispatchProxy.Create<IAssistantCanonicalBridge, BridgeSource>();
            return (actual, (BridgeSource)(object)actual);
        }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IAssistantCanonicalBridge.ListAsync))
            {
                ListCalls++;
                return Task.FromResult(Catalogue);
            }
            throw new NotSupportedException("Unexpected bridge call: " + targetMethod?.Name);
        }
    }
}

/// <summary>Shared fake canonical bridge for roster/page integration tests.</summary>
internal static class RosterBridgeFixture
{
    internal static (IAssistantCanonicalBridge Bridge, ChatSpaceCollaborativeRosterTests.BridgeSource Source) Create(
        AssistantCatalogueObservation catalogue)
    {
        var (bridge, source) = ChatSpaceCollaborativeRosterTests.BridgeSource.Create();
        source.Catalogue = catalogue;
        return (bridge, source);
    }

    internal static AssistantDefinitionSnapshot Definition(string definitionId, string name = "Helper", string instructions = "")
        => new(new AssistantIdentity("den-1", "ns-1", definitionId), 1, ConfiguredIdentityKind.Assistant,
            new AssistantConfiguration { Name = name, Instructions = instructions, Enabled = true }, []);
}
