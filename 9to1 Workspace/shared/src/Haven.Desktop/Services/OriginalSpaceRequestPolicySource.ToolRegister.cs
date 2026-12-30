using Haven.Application;
using Haven.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

internal sealed partial class OriginalSpaceRequestPolicySource : IChatSpaceToolCatalogue
{
    public Task<CapabilityOriginalCatalogueObservation> ReadChatToolsAsync(IOriginalSpaceRequestPolicyInput input,
        Conversation conversation, Action<Action> acquire, CancellationToken token) => Run(acquire, async originals =>
    {
        var captured = RequireInput(input, conversation);
        await ValidateCoreAsync(captured, originals, token).ConfigureAwait(false);
        var catalogue = await ReadCatalogueAsync(captured.Authority.Actor, originals, token).ConfigureAwait(false);
        await DemandAuthorityAsync(captured.Owners, captured.Authority, originals, token).ConfigureAwait(false);
        return catalogue;
    });

    private async Task<CapabilityOriginalCatalogueObservation> ReadCatalogueAsync(AuthenticatedResourceActor expected,
        CloudflareOriginalTaskLedger originals, CancellationToken token)
    {
        var registry = originals.Invoke(() => _services.GetRequiredService<CapabilityRegistryService>());
        var source = originals.Invoke(() => _services.GetRequiredService<ICapabilityOriginalRepositoryReadSource>());
        var catalogue = await originals.AwaitAsync(originals.Invoke(() =>
            registry.DiscoverWithinOriginalSourceAsync(source, expected, CapabilityRegistryCatalog.CurrentPlatform,
                body => originals.Invoke(() => { body(); return true; }), task => originals.Track(task), token)))
            .ConfigureAwait(false);
        if (catalogue.Actor != expected || !registry.IsIssuedOriginalCatalogue(catalogue))
            throw new UnauthorizedAccessException("The current profile could not verify the tool library.");
        return catalogue;
    }

    // This inspection uses the same authenticated, existing-store catalogue
    // as Team. Never capture a file, private memory or active chat text just
    // to list the registered global schemas.
    internal Task<ChatToolRegisterPreview> ReadToolRegisterAsync(Conversation chat, AuthenticatedResourceActor expected,
        ModelDescriptor model, ChatActionMode mode, ConversationApprovalSnapshot policy, Action<Action> acquire,
        CancellationToken token) => Run(acquire, async originals =>
    {
        var owners = originals.Invoke(CurrentOwners);
        var authority = await ReadAuthorityAsync(owners, originals, token).ConfigureAwait(false);
        if (authority.Actor != expected || chat.SpaceId != SpaceRegistry.ChatSpaceId)
            return ChatToolRegisterPreview.Unavailable("The active profile changed. Reopen Chat.");
        var space = await ReadPolicyAsync(owners, SpaceRegistry.ChatSpaceId, originals, token).ConfigureAwait(false);
        await DemandVersionPinsAsync(space, originals, token).ConfigureAwait(false);
        var catalogue = await ReadCatalogueAsync(expected, originals, token).ConfigureAwait(false);
        var sessions = originals.Invoke(() => _services.GetRequiredService<ChatSessionService>());
        var result = await originals.AwaitAsync(originals.Invoke(() =>
            sessions.InspectGlobalToolsAsync(chat, model, mode, policy, space, catalogue, token))).ConfigureAwait(false);
        var current = await ReadPolicyAsync(owners, SpaceRegistry.ChatSpaceId, originals, token).ConfigureAwait(false);
        await DemandAuthorityAsync(owners, authority, originals, token).ConfigureAwait(false);
        return current.Lineage.Equals(space.Lineage) ? result :
            ChatToolRegisterPreview.Unavailable("The Space policy changed. Reopen the register.");
    });
}
