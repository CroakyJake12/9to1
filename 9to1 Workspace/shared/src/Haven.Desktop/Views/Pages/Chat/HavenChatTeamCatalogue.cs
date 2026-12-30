#if !ANDROID
using System.Collections.Frozen;
using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Assistants.Contracts;

namespace Haven.Desktop.Views.Pages.Chat;

internal sealed class HavenChatTeamCatalogue : IChatTeamCatalogue
{
    public async Task<ChatTeamRoster> ResolveAsync(Conversation conversation, AssistantTeam roster, ChatActionMode actionMode, CancellationToken token)
    {
        if (conversation.Id != roster.ConversationId || conversation.IsArchived || conversation.IsTemporary)
            throw new InvalidOperationException("Select the current saved Chat roster.");
        if (global::Avalonia.Application.Current is not global::Haven.Desktop.App app)
            throw new InvalidOperationException("A current Home Assistants catalogue is required.");
        if (!Enum.IsDefined(actionMode)) throw new InvalidOperationException("Choose a supported chat action mode.");
        roster = roster.Validate();
        var instances = roster.ModelInstances.ToDictionary(item => item.ParticipantId, StringComparer.Ordinal);
        var modelsOnly = instances.Count == roster.ParticipantIds.Count;
        var (catalogue, tools, actor) = await app.ReadTeamSourcesAsync(
            actionMode != ChatActionMode.JustChat && (!modelsOnly || instances.Values.Any(item => item.ToolsEnabled)),
            modelsOnly, token).ConfigureAwait(false);
        var modelTools = (tools?.Definitions ?? []).Where(row => row.IsEnabled && row.IsAgentUsable &&
            row.Availability is CapabilityAvailability.Available or CapabilityAvailability.PermissionRequired &&
            (row.Platforms & CapabilityRegistryCatalog.CurrentPlatform) != 0 &&
            (actionMode == ChatActionMode.AllowAllActions || row.RiskClass <= CapabilityRiskClass.Low)).ToArray();
        var choices = new Dictionary<AssistantIdentity, CapabilityDefinition[]>();
        IEnumerable<string> ResolveTools(AssistantDefinitionSnapshot member)
        {
            var selection = AssistantCapabilityPreferences.Resolve(member.Configuration, tools?.Definitions ?? []);
            // Inheriting built-in tools cannot select an external account. A connection
            // must also have been selected by its exact capability or saved identity.
            var configured = member.Configuration;
            var selected = selection.Requested.Where(row => row.IsEnabled && row.IsAgentUsable &&
                row.Availability is CapabilityAvailability.Available or CapabilityAvailability.PermissionRequired &&
                (actionMode == ChatActionMode.AllowAllActions || row.RiskClass <= CapabilityRiskClass.Low) &&
                (row.IsBuiltIn || !selection.Inherited &&
                    configured.ConnectedAppIds.Concat(configured.ToolIds).Any(id =>
                        row.Key.Equals(id, StringComparison.OrdinalIgnoreCase) ||
                        Guid.TryParse(id, out var key) && key == row.Id))).ToArray();
            choices.Add(member.Identity, selected);
            return selected.Select(row => row.Key);
        }
        var active = ChatSpaceCollaborativeRoster.Build(conversation.Id, catalogue, roster, ResolveTools, modelTools.Select(row => row.Key));
        if (active is null || active.Participants.Count != roster.ParticipantIds.Count ||
            active.CoordinationMode != roster.CoordinationMode || active.LeaderParticipantId != roster.LeaderParticipantId)
            throw new InvalidOperationException("A selected assistant is unavailable. Choose enabled assistants for this roster.");

        var eligible = ChatSpaceCollaborativeRoster.Eligible(catalogue)
            .ToDictionary(ChatSpaceCollaborativeRoster.ParticipantKey, StringComparer.Ordinal);
        var profiles = new Dictionary<string, ChatParticipantProfile>(StringComparer.Ordinal);
        // One authenticated assignment scope. Mixed rosters retain
        // their actual Den identity. A model-only roster uses its chat.
        var stores = choices.Keys.Select(key => key.DenId).Distinct(StringComparer.Ordinal).ToArray();
        if (instances.Count > 0 && (modelsOnly ? stores.Length != 0 : stores.Length != 1))
            throw new InvalidOperationException("The participants do not share this Home profile.");
        var scope = modelsOnly ? $"chat:{conversation.Id:N}" : stores.FirstOrDefault();
        var permitted = modelTools.Select(item => item.Id).ToFrozenSet();
        foreach (var id in roster.ParticipantIds)
        {
            if (instances.TryGetValue(id, out var member))
            {
                profiles.Add(id, new(id, scope!, roster.Revision, member.Model.ProviderId, member.Model.ModelId,
                    !member.Model.IsLocal, false, member.Effort,
                    member.ToolsEnabled ? ConversationApprovalLevel.AlwaysAsk : ConversationApprovalLevel.BlockAllActions,
                    null, null, null, null, null, member.ToolsEnabled ? permitted : FrozenSet<Guid>.Empty)
                    { Instance = member });
                continue;
            }
            var original = eligible[id];
            var configuration = original.Configuration;
            var setup = configuration.Setup ?? new AssistantSetup();
            setup.Validate();
            var model = configuration.Model;
            var limits = configuration.Limits;
            profiles.Add(id, new(id, original.Identity.DenId, original.Revision, model.ProviderId, model.ModelId,
                model.AllowCloud, setup.AllowMesh, model.Effort, setup.Approval, limits.Time,
                limits.ToolCalls, limits.Steps, limits.Tokens, limits.Cost, choices[original.Identity].Select(item => item.Id).ToFrozenSet()));
        }
        return new(active, profiles.ToFrozenDictionary(StringComparer.Ordinal), tools) { Owner = actor };
    }
}
#endif
