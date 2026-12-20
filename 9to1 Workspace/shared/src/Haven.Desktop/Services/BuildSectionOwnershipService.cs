using NineToOne.V10.Contracts;
using NineToOne.V10.Product;

namespace Haven.Desktop.Services;

/// <summary>Product-side ownership declaration for the Build section. Existing
/// product, experience and authority owners are registered through the canonical
/// V10 SectionOwnership service; capabilities are checked against the canonical
/// runtime ownership registry. The declaration is applied once per product V10
/// runtime boot and audited before the runtime is published to product services.</summary>
internal static class BuildSectionOwnershipService
{
    internal static readonly SectionAuthorityDeclaration Declaration = new(
        "s4.C.c",
        "Build",
        [
            new SectionOwnedItem("product", "product.build", "F-PLAT"),
            new SectionOwnedItem("experience", "experience.build.start", "F-IFACE"),
            new SectionOwnedItem("capability", "platform.app.activate", "F-PLAT"),
            new SectionOwnedItem("capability", "deploy.apply", "F-DEV"),
            new SectionOwnedItem("authority", "authority.build.policy", "F-TRUST")
        ],
        CompetingCapabilities: ["platform.app.register"]);

    internal static async Task<SectionAuthorityAuditResult> EnsureOnRuntimeAsync(V10Runtime runtime,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        foreach (var capability in Declaration.NamedItems.Where(item => item.Kind == "capability"))
            await RegisterExistingCapabilityOwnerAsync(runtime, capability.Id, capability.Owner, token).ConfigureAwait(false);
        foreach (var competing in Declaration.CompetingCapabilities ?? [])
            await RegisterExistingCapabilityOwnerAsync(runtime, competing, "F-PLAT", token).ConfigureAwait(false);
        foreach (var item in Declaration.NamedItems.Where(item => item.Kind != "capability"))
        {
            await runtime.SectionOwnership.RegisterOwnerAsync(item, runtime.OwnerContext, token)
                .ConfigureAwait(false);
        }
        var result = await runtime.SectionOwnership.AuditSectionAsync(Declaration, runtime.OwnerContext, token)
            .ConfigureAwait(false);
        if (!result.Valid)
            throw new InvalidOperationException("The Build section ownership declaration is invalid: " + result.Message);
        return result;
    }

    private static Task RegisterExistingCapabilityOwnerAsync(V10Runtime runtime, string capabilityId, string owner,
        CancellationToken token) =>
        runtime.Ownership.RegisterAsync(new CapabilityDescriptor
        {
            CapabilityId = capabilityId,
            Version = V10Runtime.RuntimeVersion,
            Owner = owner,
            Provider = "haven-build",
            Consumers = ["F-PLAT"],
            EntryPoints = [capabilityId],
            Effects = [capabilityId is "deploy.apply" ? EffectClass.ExternalReversible : EffectClass.LocalWrite],
            RequiredScopes = ["use"],
            PlatformMatrix = ["linux-x64", "windows-x64", "macos-arm64"],
            BackendMatrix = ["in-process"],
            Description = $"Existing Build section capability owner declaration for {capabilityId}."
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
