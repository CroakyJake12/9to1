using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using HavenOS.Apps.Spaces.Chat;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>
/// Adapts the configured model inventory to the Chat Space's governed model catalog contract.
/// </summary>
public sealed class HavenChatSpaceModelCatalog(IOllamaClient models, UserPreferencesService preferences) : IChatSpaceModelCatalog
{
    private readonly IOllamaClient _models = models ?? throw new ArgumentNullException(nameof(models));
    private readonly UserPreferencesService _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));

    public async Task<ChatSpaceModelInventory> GetProviderInventoryAsync(string providerId, CancellationToken token)
    {
        if (_models is not IProviderScopedModelInventory scoped)
            return new([], null, PreventImplicitFallback: true, PolicyNotice: "The provider catalogue is unavailable on this host.");
        var eligible = await scoped.GetProviderModelsAsync(providerId, token).ConfigureAwait(false);
        return new(eligible, _preferences.DefaultModel);
    }

    public async Task<ChatSpaceModelInventory> GetInventoryAsync(CancellationToken cancellationToken)
    {
        var descriptors = await _models.GetModelsAsync(cancellationToken).ConfigureAwait(false);
        return new ChatSpaceModelInventory(descriptors, _preferences.DefaultModel);
    }
}
