using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Infrastructure;
using HavenOS.Apps.Assistants.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>Teams share the Chat database. A missing chat, eligible leader
/// or explicit roster cannot silently expand the set of recipients.</summary>
public sealed class AssistantTeamStoreTests
{
    internal static async Task InitializeChatAsync(IAppPaths paths, Guid? conversationId, CancellationToken token)
    {
        var database = new SqliteDatabase(paths);
        await new ConversationProductionDatabase(database).InitializeAsync(token);
        if (conversationId is { } id)
        {
            var now = DateTimeOffset.UtcNow;
            var chat = new Conversation(id, HavenMode.Chat, ConversationKind.Chat, "Review chat",
                null, null, false, false, now, now);
            await new ConversationRepository(database).UpsertConversationAsync(chat, token);
        }
    }

    private static AssistantTeam Team(Guid conversationId, params string[] participants) =>
        AssistantTeam.Create("Review team", participants, conversationId: conversationId,
            coordinationMode: CollaborativeCoordinationMode.DesignatedLeader,
            leaderParticipantId: participants[0],
            assistantAssistantVisibility: AssistantAssistantChatVisibility.All, maximumRounds: 3);

    private static AssistantDefinitionSnapshot Definition(string definitionId, string name = "Helper",
        string instructions = "", bool enabled = true)
        => new(new AssistantIdentity("den-1", "ns-1", definitionId), 1, ConfiguredIdentityKind.Assistant,
            new AssistantConfiguration { Name = name, Instructions = instructions, Enabled = enabled }, []);

    [Fact]
    public async Task Save_then_new_store_instance_reopens_identical_team()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("assistant-teams-");
        try
        {
            var paths = new Paths(root.FullName);
            var conversationId = Guid.NewGuid();
            await InitializeChatAsync(new Paths(root.FullName), conversationId, token);
            var saved = await new AssistantTeamStore(paths).SaveAsync(
                Team(conversationId, "ns-1:coder-def", "ns-1:video-def"), token);

            Assert.Equal(1, saved.Revision);
            Assert.NotEqual(default, saved.CreatedAt);
            Assert.True(saved.UpdatedAt >= saved.CreatedAt);

            var reopened = await new AssistantTeamStore(paths).ListAsync(token);
            var team = Assert.Single(reopened);
            Assert.Equal(saved.TeamId, team.TeamId);
            Assert.Equal("Review team", team.Name);
            Assert.Equal(["ns-1:coder-def", "ns-1:video-def"], team.ParticipantIds);
            Assert.Equal(conversationId, team.ConversationId);
            Assert.Equal(CollaborativeCoordinationMode.DesignatedLeader, team.CoordinationMode);
            Assert.Equal("ns-1:coder-def", team.LeaderParticipantId);
            Assert.Equal(AssistantAssistantChatVisibility.All, team.AssistantAssistantVisibility);
            Assert.Equal(3, team.MaximumRounds);
            Assert.Equal(1, team.Revision);
            Assert.Equal(saved.CreatedAt, team.CreatedAt);

            Assert.Equal(team.TeamId,
                (await new AssistantTeamStore(paths).FindByConversationAsync(conversationId, token))?.TeamId);
            Assert.Equal(team.TeamId,
                (await new AssistantTeamStore(paths).GetAsync(team.TeamId, token))?.TeamId);
            Assert.Null(await new AssistantTeamStore(paths).GetAsync(Guid.NewGuid(), token));
            Assert.Null(await new AssistantTeamStore(paths).FindByConversationAsync(Guid.NewGuid(), token));

            // Update assigns the next revision and preserves the original creation instant.
            var updated = await new AssistantTeamStore(paths).SaveAsync(saved with { Name = "Renamed team" }, token);
            Assert.Equal(2, updated.Revision);
            Assert.Equal(saved.CreatedAt, updated.CreatedAt);
            Assert.Equal("Renamed team",
                Assert.Single(await new AssistantTeamStore(paths).ListAsync(token)).Name);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task Save_rejects_second_team_bound_to_same_conversation_and_invalid_teams()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("assistant-teams-");
        try
        {
            var store = new AssistantTeamStore(new Paths(root.FullName));
            var conversationId = Guid.NewGuid();
            await InitializeChatAsync(new Paths(root.FullName), conversationId, token);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                store.SaveAsync(Team(conversationId, "ns-1:coder-def"), token));
            Assert.Empty(await store.ListAsync(token));
            await store.SaveAsync(Team(conversationId, "ns-1:coder-def", "ns-1:video-def"), token);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                store.SaveAsync(Team(conversationId, "ns-1:video-def", "ns-1:other-def"), token));

            Assert.Throws<ArgumentException>(() =>
                AssistantTeam.Create("Dupes", ["ns-1:a-def", "ns-1:a-def"]));
            Assert.Throws<ArgumentException>(() =>
                AssistantTeam.Create("No leader", ["ns-1:a-def"],
                    coordinationMode: CollaborativeCoordinationMode.DesignatedLeader,
                    leaderParticipantId: "ns-1:other-def"));
            Assert.Throws<ArgumentException>(() => AssistantTeam.Create("Empty", []));
            Assert.Throws<ArgumentException>(() => AssistantTeam.Create(" ", ["ns-1:a-def"]));

            Assert.True(await store.DeleteAsync(
                Assert.Single(await store.ListAsync(token)).TeamId, token));
            Assert.False(await store.DeleteAsync(Guid.NewGuid(), token));
            Assert.Empty(await new AssistantTeamStore(new Paths(root.FullName)).ListAsync(token));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task Corrupt_legacy_file_survives_refused_import_and_reopen()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("assistant-teams-");
        try
        {
            var paths = new Paths(root.FullName);
            await InitializeChatAsync(paths, null, token);
            var file = Path.Combine(root.FullName, "assistant-teams.json");
            await File.WriteAllTextAsync(file, "this is not json", token);
            var store = new AssistantTeamStore(paths);

            var error = await Assert.ThrowsAsync<InvalidDataException>(() => store.ListAsync(token));
            Assert.Contains("original file is intact", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("this is not json", await File.ReadAllTextAsync(file, token));
            await Assert.ThrowsAsync<InvalidDataException>(() => new AssistantTeamStore(paths).ListAsync(token));
            Assert.Equal("this is not json", await File.ReadAllTextAsync(file, token));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task Store_backed_factory_refuses_missing_leader_and_does_not_expand_an_unbound_team()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("assistant-teams-");
        try
        {
            var (bridge, source) = RosterBridgeFixture.Create(new AssistantCatalogueObservation(
            [
                Definition("coder-def", "Coder", "write code"),
                Definition("video-def", "Video", "cut video"),
                Definition("other-def", "Other", "misc"),
            ], []));
            var conversationId = Guid.NewGuid();
            await InitializeChatAsync(new Paths(root.FullName), conversationId, token);
            var store = new AssistantTeamStore(new Paths(root.FullName));
            await store.SaveAsync(Team(conversationId, "ns-1:coder-def", "ns-1:video-def"), token);
            // Reopen through a fresh instance: production resolves from disk at send time.
            var factory = ChatSpaceCollaborativeRoster.Factory(bridge,
                new AssistantTeamStore(new Paths(root.FullName)));

            var built = await factory(conversationId, token);
            Assert.NotNull(built);
            Assert.Equal(["ns-1:coder-def", "ns-1:video-def"],
                built.Participants.Select(p => p.ParticipantId).OrderBy(id => id, StringComparer.Ordinal).ToArray());
            Assert.Equal(CollaborativeCoordinationMode.DesignatedLeader, built.CoordinationMode);
            Assert.Equal("ns-1:coder-def", built.LeaderParticipantId);
            Assert.Equal(AssistantAssistantChatVisibility.All, built.AssistantAssistantVisibility);
            Assert.Equal(3, built.MaximumRounds);

            // The original coordinator cannot be replaced implicitly.
            source.Catalogue = new AssistantCatalogueObservation(
            [
                Definition("coder-def", "Coder", "write code", enabled: false),
                Definition("video-def", "Video", "cut video"),
                Definition("other-def", "Other", "misc"),
            ], []);
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => factory(conversationId, token));
            Assert.Contains("coordinator", failure.Message, StringComparison.OrdinalIgnoreCase);
            var original = await store.FindByConversationAsync(conversationId, token);
            Assert.Equal("ns-1:coder-def", original!.LeaderParticipantId);
            Assert.Equal(CollaborativeCoordinationMode.DesignatedLeader, original.CoordinationMode);
            Assert.Null(await factory(Guid.NewGuid(), token));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task Production_infrastructure_registration_resolves_the_team_store()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("assistant-teams-");
        try
        {
            var services = new ServiceCollection();
            services.AddHavenInfrastructure();
            services.AddSingleton<IAppPaths>(new Paths(root.FullName));
            using var provider = services.BuildServiceProvider();

            var store = provider.GetRequiredService<IAssistantTeamStore>();
            Assert.IsType<AssistantTeamStore>(store);
            var conversationId = Guid.NewGuid();
            await InitializeChatAsync(new Paths(root.FullName), conversationId, token);
            await store.SaveAsync(Team(conversationId, "ns-1:coder-def", "ns-1:video-def"), token);

            var reopened = await new AssistantTeamStore(new Paths(root.FullName)).ListAsync(token);
            Assert.Equal(conversationId, Assert.Single(reopened).ConversationId);
        }
        finally { root.Delete(true); }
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
