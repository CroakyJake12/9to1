using NineToOne.V10.Contracts;
using NineToOne.V10.Product;

namespace Haven.Desktop.Services;

/// <summary>Product-side ownership declaration for the Organise section. The
/// named Files, Connect, Planner and Automations products, the task-activity
/// experience, its capability and authority are registered against existing
/// owners in the canonical SectionOwnership service. The Build declaration is
/// checked first so both product section declarations remain audited together
/// once per product V10 runtime boot and before the runtime is published.</summary>
internal static class OrganiseSectionOwnershipService
{
    internal static readonly SectionAuthorityDeclaration Declaration = new(
        "s4.C.d",
        "Organise",
        [
            new SectionOwnedItem("product", "product.organise.files", "F-INFO"),
            new SectionOwnedItem("product", "product.organise.connect", "F-INFO"),
            new SectionOwnedItem("product", "product.organise.planner", "F-INFO"),
            new SectionOwnedItem("product", "product.organise.automations", "F-INFO"),
            new SectionOwnedItem("experience", "experience.organise.task-activity", "F-PLAT"),
            new SectionOwnedItem("capability", "capability.organise.items", "F-INFO"),
            new SectionOwnedItem("authority", "authority.organise.effects", "F-TRUST")
        ],
        CompetingCapabilities: ["capability.organise.existing"]);

    internal static async Task<SectionAuthorityAuditResult> EnsureOnRuntimeAsync(V10Runtime runtime,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        // R-0011 integrates with the R-0007 Build declaration: the product
        // Build section audit must already exist and be valid on this runtime.
        var build = await runtime.SectionOwnership.InspectSectionAsync(
            BuildSectionOwnershipService.Declaration.SectionId, runtime.OwnerContext, token).ConfigureAwait(false);
        if (!build.Valid)
            throw new InvalidOperationException(
                "The Organise section ownership declaration requires the valid Build section declaration on the same runtime.");

        await RegisterExistingCapabilityOwnerAsync(runtime, "capability.organise.items", "F-INFO", token)
            .ConfigureAwait(false);
        await RegisterExistingCapabilityOwnerAsync(runtime, "capability.organise.existing", "F-INFO", token)
            .ConfigureAwait(false);
        foreach (var item in Declaration.NamedItems.Where(item => item.Kind != "capability"))
        {
            await runtime.SectionOwnership.RegisterOwnerAsync(item, runtime.OwnerContext, token)
                .ConfigureAwait(false);
        }
        var result = await runtime.SectionOwnership.AuditSectionAsync(Declaration, runtime.OwnerContext, token)
            .ConfigureAwait(false);
        if (!result.Valid)
            throw new InvalidOperationException("The Organise section ownership declaration is invalid: " + result.Message);
        return result;
    }

    private static Task RegisterExistingCapabilityOwnerAsync(V10Runtime runtime, string capabilityId, string owner,
        CancellationToken token) =>
        runtime.Ownership.RegisterAsync(new CapabilityDescriptor
        {
            CapabilityId = capabilityId,
            Version = V10Runtime.RuntimeVersion,
            Owner = owner,
            Provider = "haven-organise",
            Consumers = ["F-PLAT", "F-INFO"],
            EntryPoints = [capabilityId],
            Effects = [EffectClass.LocalWrite],
            RequiredScopes = ["use"],
            PlatformMatrix = ["linux-x64", "windows-x64", "macos-arm64"],
            BackendMatrix = ["in-process"],
            Description = $"Existing Organise section capability owner declaration for {capabilityId}."
        }, runtime.OwnerContext, token);

    public static async Task<SectionAuthorityAuditResult> InspectAsync(V10FoundationService foundation,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(foundation);
        var runtime = await foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.SectionOwnership.InspectSectionAsync(Declaration.SectionId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }
}
